using System.Diagnostics;
using MiniAec.Diagnostics;

namespace MiniAec.Audio;

public sealed record PipelineConfig(
  ProcessingMode Mode,
  string MicrophoneEndpointId,
  string? RenderEndpointId,
  string CableInputEndpointId,
  string CableOutputEndpointId,
  NoiseSuppressionMode NoiseSuppression = NoiseSuppressionMode.Off);

public sealed class AudioPipeline : IDisposable
{
  private const int PacketScratchCapacity = 16_384;
  private const int ThreadJoinTimeoutMs = 3_000;

  private readonly Func<CaptureRole, string, IAudioCaptureSource> _captureFactory;
  private readonly Func<string, IAudioRenderSink> _renderFactory;
  private readonly Func<IEchoCanceller> _aecFactory;
  private readonly Func<NoiseSuppressionMode, INoiseSuppressor> _noiseSuppressorFactory;
  private readonly object _lifecycleGate = new();

  private CancellationTokenSource? _cts;
  private FrameRingQueue? _micQueue;
  private FrameRingQueue? _renderQueue;
  private readonly List<Thread> _threads = [];
  private int _terminalFailure;
  private bool _disposed;

  public PipelineMetrics Metrics { get; } = new();

  public event Action<EngineState, string?>? StateChanged;

  public AudioPipeline()
    : this(
      (role, endpointId) => new WasapiCaptureStream(role, endpointId),
      cableInputId => new WasapiRenderStream(cableInputId),
      () => new WebRtcEchoCanceller(),
      mode => DpdfnetNoiseSuppressor.Create(mode))
  {
  }

  internal AudioPipeline(
    Func<CaptureRole, string, IAudioCaptureSource> captureFactory,
    Func<string, IAudioRenderSink> renderFactory,
    Func<IEchoCanceller> aecFactory,
    Func<NoiseSuppressionMode, INoiseSuppressor>? noiseSuppressorFactory = null)
  {
    _captureFactory = captureFactory;
    _renderFactory = renderFactory;
    _aecFactory = aecFactory;
    _noiseSuppressorFactory = noiseSuppressorFactory ?? (mode => DpdfnetNoiseSuppressor.Create(mode));
  }

  public bool Start(PipelineConfig config)
  {
    ArgumentNullException.ThrowIfNull(config);

    lock (_lifecycleGate)
    {
      ObjectDisposedException.ThrowIf(_disposed, this);
      StopCore(targetState: EngineState.Offline);

      var configError = ValidateBasicConfig(config);
      if (configError is not null)
      {
        Metrics.Reset();
        SetState(EngineState.Error, configError);
        return false;
      }

      Metrics.Reset();
      Interlocked.Exchange(ref _terminalFailure, 0);
      SetState(EngineState.Starting);

      var cts = new CancellationTokenSource();
      _cts = cts;

      var micQueue = new FrameRingQueue(AudioConstants.RingQueueCapacity, AudioConstants.FrameSamples);
      _micQueue = micQueue;

      if (config.Mode == ProcessingMode.Bypass)
      {
        return StartBypassLocked(config, cts, micQueue);
      }

      var renderQueue = new FrameRingQueue(AudioConstants.RingQueueCapacity, AudioConstants.RenderFrameSamples);
      _renderQueue = renderQueue;
      return StartAecLocked(config, cts, micQueue, renderQueue);
    }
  }

  public void Stop()
  {
    lock (_lifecycleGate)
    {
      if (_disposed)
      {
        return;
      }

      StopCore(targetState: EngineState.Offline);
    }
  }

  public void Dispose()
  {
    lock (_lifecycleGate)
    {
      if (_disposed)
      {
        return;
      }

      _disposed = true;
      StopCore(targetState: EngineState.Offline);
    }
  }

  private bool StartBypassLocked(PipelineConfig config, CancellationTokenSource cts, FrameRingQueue micQueue)
  {
    using var micReady = new ManualResetEventSlim(false);
    using var outputReady = new ManualResetEventSlim(false);
    Exception? micStartError = null;
    Exception? outputStartError = null;

    var micThread = SpawnWorker("MiniAec-Mic", () =>
      CaptureLoop(
        CaptureRole.Microphone,
        config.MicrophoneEndpointId,
        micQueue,
        peerQueue: null,
        micReady,
        ex => micStartError = ex,
        cts.Token));

    var outputThread = SpawnWorker("MiniAec-Output", () =>
      BypassOutputLoop(
        config.CableInputEndpointId,
        config.NoiseSuppression,
        micQueue,
        outputReady,
        ex => outputStartError = ex,
        cts.Token));

    _threads.Add(micThread);
    _threads.Add(outputThread);

    if (!WaitForWorkers(
      [(micReady, () => micStartError), (outputReady, () => outputStartError)],
      out var startupError))
    {
      StopCore(targetState: EngineState.Error, error: startupError);
      return false;
    }

    if (Volatile.Read(ref _terminalFailure) == 0)
    {
      SetState(EngineState.RunningBypass);
    }

    return Metrics.State is EngineState.RunningBypass or EngineState.Degraded;
  }

  private bool StartAecLocked(
    PipelineConfig config,
    CancellationTokenSource cts,
    FrameRingQueue micQueue,
    FrameRingQueue renderQueue)
  {
    using var micReady = new ManualResetEventSlim(false);
    using var renderReady = new ManualResetEventSlim(false);
    using var processReady = new ManualResetEventSlim(false);
    Exception? micStartError = null;
    Exception? renderStartError = null;
    Exception? processStartError = null;

    var micThread = SpawnWorker("MiniAec-Mic", () =>
      CaptureLoop(
        CaptureRole.Microphone,
        config.MicrophoneEndpointId,
        micQueue,
        renderQueue,
        micReady,
        ex => micStartError = ex,
        cts.Token));

    var renderThread = SpawnWorker("MiniAec-Render", () =>
      CaptureLoop(
        CaptureRole.RenderLoopback,
        config.RenderEndpointId!,
        renderQueue,
        micQueue,
        renderReady,
        ex => renderStartError = ex,
        cts.Token));

    var processThread = SpawnWorker("MiniAec-Process", () =>
      AecProcessingLoop(
        config.CableInputEndpointId,
        config.NoiseSuppression,
        micQueue,
        renderQueue,
        processReady,
        ex => processStartError = ex,
        cts.Token));

    _threads.Add(micThread);
    _threads.Add(renderThread);
    _threads.Add(processThread);

    if (!WaitForWorkers(
      [
        (micReady, () => micStartError),
        (renderReady, () => renderStartError),
        (processReady, () => processStartError)
      ],
      out var startupError))
    {
      StopCore(targetState: EngineState.Error, error: startupError);
      return false;
    }

    if (Volatile.Read(ref _terminalFailure) == 0)
    {
      SetState(EngineState.RunningAec);
    }

    return Metrics.State is EngineState.RunningAec or EngineState.Degraded;
  }

  private void CaptureLoop(
    CaptureRole role,
    string endpointId,
    FrameRingQueue targetQueue,
    FrameRingQueue? peerQueue,
    ManualResetEventSlim ready,
    Action<Exception> setStartError,
    CancellationToken ct)
  {
    using var mmcss = MmcssScope.Enter("Pro Audio");

    IAudioCaptureSource source;
    try
    {
      source = _captureFactory(role, endpointId);
    }
    catch (Exception ex)
    {
      setStartError(ex);
      ready.Set();
      targetQueue.Complete();
      return;
    }

    ready.Set();
    using (source)
    {
      var packetBuffer = new float[PacketScratchCapacity];
      var accumulator = new FrameAccumulator(
        role == CaptureRole.RenderLoopback ? AudioConstants.RenderChannels : AudioConstants.Channels);

      try
      {
        while (!ct.IsCancellationRequested)
        {
          if (!source.TryReadPacket(packetBuffer, AudioConstants.CaptureWaitMs, out var meta))
          {
            continue;
          }

          var sanitized = accumulator.PushPacket(
            packetBuffer,
            meta,
            (samples, qpc, pos, resetEpoch) =>
            {
              var (_, overflows) = targetQueue.Push(samples, qpc, pos, resetEpoch);
              if (role == CaptureRole.Microphone)
              {
                Metrics.RecordMicFrame();
                Metrics.SetMicQueueOverflows(overflows);
              }
              else
              {
                Metrics.RecordRenderFrame();
                Metrics.SetRenderQueueOverflows(overflows);
              }
            });

          if (role == CaptureRole.Microphone)
          {
            Metrics.RecordMicPacket(meta.DataDiscontinuity, meta.TimestampError, sanitized);
          }
          else
          {
            Metrics.RecordRenderPacket(meta.DataDiscontinuity, meta.TimestampError, sanitized);
          }
        }
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
      }
      catch (Exception ex)
      {
        FailRun($"{role} failed: {ex.Message}", targetQueue, peerQueue);
      }
      finally
      {
        accumulator.Clear();
        source.Stop();
        targetQueue.Complete();
      }
    }
  }

  private void BypassOutputLoop(
    string cableInputId,
    NoiseSuppressionMode noiseSuppression,
    FrameRingQueue micQueue,
    ManualResetEventSlim ready,
    Action<Exception> setStartError,
    CancellationToken ct)
  {
    using var mmcss = MmcssScope.Enter("Pro Audio");

    IAudioRenderSink sink;
    INoiseSuppressor? denoiser;
    try
    {
      sink = _renderFactory(cableInputId);
      try
      {
        denoiser = CreateOptionalNoiseSuppressor(noiseSuppression);
      }
      catch
      {
        sink.Dispose();
        throw;
      }
    }
    catch (Exception ex)
    {
      setStartError(ex);
      ready.Set();
      return;
    }

    ready.Set();
    using (sink)
    using (denoiser)
    {
      var frame = new float[AudioConstants.FrameSamples];
      var denoisedFrame = denoiser is not null ? new float[AudioConstants.FrameSamples] : null;
      var consecutiveDenoiseFailures = 0;

      try
      {
        while (!ct.IsCancellationRequested)
        {
          var status = micQueue.Pop(AudioConstants.OutputWaitMs, frame, out _, out _, out var micResetEpoch);
          if (status == PopStatus.Timeout)
          {
            continue;
          }

          if (status == PopStatus.Completed)
          {
            break;
          }

          if (denoiser is not null)
          {
            if (micResetEpoch)
            {
              Metrics.RecordDenoiseRebuild(nonFinite: false);
              try
              {
                denoiser.Reset();
              }
              catch (Exception ex)
              {
                FailRun($"Noise suppressor reset failed: {ex.Message}", micQueue, null);
                break;
              }
            }

            if (!TryRunDenoiser(
              denoiser,
              frame,
              denoisedFrame!,
              ref consecutiveDenoiseFailures,
              normalState: EngineState.RunningBypass,
              canRecover: true,
              micQueue,
              secondaryQueue: null))
            {
              break;
            }

            sink.WriteFrame(denoisedFrame!, ct, out var underrun);
            Metrics.RecordOutputFrame(underrun);
          }
          else
          {
            sink.WriteFrame(frame, ct, out var underrun);
            Metrics.RecordOutputFrame(underrun);
          }
        }
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
      }
      catch (Exception ex)
      {
        FailRun($"Output failed: {ex.Message}", micQueue, null);
      }
      finally
      {
        Array.Clear(frame);
        if (denoisedFrame is not null)
        {
          Array.Clear(denoisedFrame);
        }

        sink.Stop();
      }
    }
  }

  private void AecProcessingLoop(
    string cableInputId,
    NoiseSuppressionMode noiseSuppression,
    FrameRingQueue micQueue,
    FrameRingQueue renderQueue,
    ManualResetEventSlim ready,
    Action<Exception> setStartError,
    CancellationToken ct)
  {
    using var mmcss = MmcssScope.Enter("Pro Audio");

    IAudioRenderSink sink;
    IEchoCanceller aec;
    INoiseSuppressor? denoiser;
    try
    {
      sink = _renderFactory(cableInputId);
      try
      {
        aec = _aecFactory();
        try
        {
          denoiser = CreateOptionalNoiseSuppressor(noiseSuppression);
        }
        catch
        {
          aec.Dispose();
          throw;
        }
      }
      catch
      {
        sink.Dispose();
        throw;
      }
    }
    catch (Exception ex)
    {
      setStartError(ex);
      ready.Set();
      return;
    }

    ready.Set();
    using (sink)
    using (aec)
    using (denoiser)
    {
      var micFrame = new float[AudioConstants.FrameSamples];
      var renderFrame = new float[AudioConstants.RenderFrameSamples];
      var outputFrame = new float[AudioConstants.FrameSamples];
      var denoisedFrame = denoiser is not null ? new float[AudioConstants.FrameSamples] : null;
      var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
      TryDequeueRenderDelegate tryDequeueRender = renderQueue.TryPop;
      var consecutiveAecFailures = 0;
      var consecutiveDenoiseFailures = 0;

      try
      {
        while (!ct.IsCancellationRequested)
        {
          var status = micQueue.Pop(
            AudioConstants.CaptureWaitMs,
            micFrame,
            out var micQpc,
            out _,
            out var micResetEpoch);
          if (status == PopStatus.Timeout)
          {
            continue;
          }

          if (status == PopStatus.Completed)
          {
            break;
          }

          var aligned = aligner.SelectRenderFrame(
            micQpc,
            micResetEpoch,
            renderFrame,
            tryDequeueRender);
          Metrics.RecordAlignment(aligned.Paired, aligned.StaleFramesDiscarded);

          if (aligned.SkewExceeded)
          {
            FailRun(
              "Render and microphone timestamps remained unpairable beyond the skew window.",
              micQueue,
              renderQueue);
            break;
          }

          if (aligned.ResetAec)
          {
            Metrics.RecordAecRebuild(nonFinite: false);
            try
            {
              aec.Reset();
            }
            catch (Exception ex)
            {
              FailRun($"Echo canceller reset failed: {ex.Message}", micQueue, renderQueue);
              break;
            }

            if (denoiser is not null)
            {
              Metrics.RecordDenoiseRebuild(nonFinite: false);
              try
              {
                denoiser.Reset();
              }
              catch (Exception ex)
              {
                FailRun($"Noise suppressor reset failed: {ex.Message}", micQueue, renderQueue);
                break;
              }
            }
          }

          if (aligned.Degraded)
          {
            SetState(EngineState.Degraded, "Render reference skew detected");
          }
          else if (aligned.Recovered && consecutiveAecFailures == 0 && consecutiveDenoiseFailures == 0)
          {
            SetState(EngineState.RunningAec);
          }

          var aecSucceeded = false;
          var t0 = Stopwatch.GetTimestamp();
          try
          {
            aec.Process(renderFrame, micFrame, outputFrame);
            var nonFinite = false;
            for (var i = 0; i < AudioConstants.FrameSamples; i++)
            {
              if (!float.IsFinite(outputFrame[i]))
              {
                nonFinite = true;
                break;
              }
            }

            if (nonFinite)
            {
              throw new InvalidOperationException("AEC produced a non-finite output sample.");
            }

            consecutiveAecFailures = 0;
            aecSucceeded = true;
            var elapsedUs = ((Stopwatch.GetTimestamp() - t0) * 1_000_000L) / Stopwatch.Frequency;
            Metrics.RecordAecProcessed(elapsedUs);
            if (denoiser is null && Metrics.State == EngineState.Degraded && !aligned.Degraded)
            {
              SetState(EngineState.RunningAec);
            }
          }
          catch (Exception ex)
          {
            Array.Clear(outputFrame);
            var isNonFinite = ex.Message.Contains("non-finite", StringComparison.OrdinalIgnoreCase);
            SetState(EngineState.Degraded, ex.Message);
            if (!TryResetAec(aec, ref consecutiveAecFailures, micQueue, renderQueue, isNonFinite))
            {
              break;
            }
          }

          if (denoiser is not null && aecSucceeded)
          {
            if (!TryRunDenoiser(
              denoiser,
              outputFrame,
              denoisedFrame!,
              ref consecutiveDenoiseFailures,
              normalState: EngineState.RunningAec,
              canRecover: !aligned.Degraded && consecutiveAecFailures == 0,
              micQueue,
              renderQueue))
            {
              break;
            }

            sink.WriteFrame(denoisedFrame!, ct, out var underrun);
            Metrics.RecordOutputFrame(underrun);
          }
          else
          {
            sink.WriteFrame(outputFrame, ct, out var underrun);
            Metrics.RecordOutputFrame(underrun);
          }
        }
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
      }
      catch (Exception ex)
      {
        FailRun($"Output failed: {ex.Message}", micQueue, renderQueue);
      }
      finally
      {
        Array.Clear(micFrame);
        Array.Clear(renderFrame);
        Array.Clear(outputFrame);
        if (denoisedFrame is not null)
        {
          Array.Clear(denoisedFrame);
        }

        aligner.Clear();
        sink.Stop();
      }
    }
  }

  private INoiseSuppressor? CreateOptionalNoiseSuppressor(NoiseSuppressionMode mode) =>
    mode == NoiseSuppressionMode.Off ? null : _noiseSuppressorFactory(mode);

  private bool TryRunDenoiser(
    INoiseSuppressor denoiser,
    ReadOnlySpan<float> inputFrame,
    float[] outputFrame,
    ref int consecutiveFailures,
    EngineState normalState,
    bool canRecover,
    FrameRingQueue primaryQueue,
    FrameRingQueue? secondaryQueue)
  {
    var t0 = Stopwatch.GetTimestamp();
    try
    {
      denoiser.Process(inputFrame, outputFrame);
      var nonFinite = false;
      for (var i = 0; i < AudioConstants.FrameSamples; i++)
      {
        if (!float.IsFinite(outputFrame[i]))
        {
          nonFinite = true;
          break;
        }
      }

      if (nonFinite)
      {
        throw new InvalidOperationException("Noise suppressor produced a non-finite output sample.");
      }

      consecutiveFailures = 0;
      var elapsedUs = ((Stopwatch.GetTimestamp() - t0) * 1_000_000L) / Stopwatch.Frequency;
      Metrics.RecordDenoiseProcessed(elapsedUs);
      if (Metrics.State == EngineState.Degraded && canRecover)
      {
        SetState(normalState);
      }

      return true;
    }
    catch (Exception ex)
    {
      Array.Clear(outputFrame);
      var isNonFinite = ex.Message.Contains("non-finite", StringComparison.OrdinalIgnoreCase);
      SetState(EngineState.Degraded, ex.Message);
      return TryResetDenoiser(denoiser, ref consecutiveFailures, primaryQueue, secondaryQueue, isNonFinite);
    }
  }

  private bool TryResetDenoiser(
    INoiseSuppressor denoiser,
    ref int consecutiveFailures,
    FrameRingQueue primaryQueue,
    FrameRingQueue? secondaryQueue,
    bool nonFinite)
  {
    consecutiveFailures++;
    Metrics.RecordDenoiseRebuild(nonFinite);

    if (consecutiveFailures >= AudioConstants.MaxConsecutiveDenoiseFailures)
    {
      FailRun(
        $"Noise suppressor repeatedly failed ({consecutiveFailures} consecutive attempts).",
        primaryQueue,
        secondaryQueue);
      return false;
    }

    try
    {
      denoiser.Reset();
      return true;
    }
    catch (Exception ex)
    {
      FailRun($"Noise suppressor reset failed: {ex.Message}", primaryQueue, secondaryQueue);
      return false;
    }
  }

  private bool TryResetAec(
    IEchoCanceller aec,
    ref int consecutiveFailures,
    FrameRingQueue micQueue,
    FrameRingQueue renderQueue,
    bool nonFinite)
  {
    consecutiveFailures++;
    Metrics.RecordAecRebuild(nonFinite);

    if (consecutiveFailures >= AudioConstants.MaxConsecutiveAecFailures)
    {
      FailRun(
        $"Echo canceller repeatedly failed ({consecutiveFailures} consecutive attempts).",
        micQueue,
        renderQueue);
      return false;
    }

    try
    {
      aec.Reset();
      return true;
    }
    catch (Exception ex)
    {
      FailRun($"Echo canceller reset failed: {ex.Message}", micQueue, renderQueue);
      return false;
    }
  }

  private void FailRun(string error, FrameRingQueue primaryQueue, FrameRingQueue? secondaryQueue)
  {
    if (Interlocked.CompareExchange(ref _terminalFailure, 1, 0) != 0)
    {
      return;
    }

    SetState(EngineState.Error, error);
    try
    {
      _cts?.Cancel();
    }
    catch
    {
      // Ignore cancellation races.
    }

    primaryQueue.Fail();
    secondaryQueue?.Fail();
  }

  private void StopCore(EngineState targetState, string? error = null)
  {
    try
    {
      _cts?.Cancel();
    }
    catch
    {
      // Ignore if already disposed.
    }

    _micQueue?.Complete();
    _renderQueue?.Complete();

    foreach (var thread in _threads)
    {
      if (thread.IsAlive)
      {
        thread.Join(ThreadJoinTimeoutMs);
      }
    }

    _threads.Clear();
    _micQueue?.Clear();
    _renderQueue?.Clear();
    _micQueue = null;
    _renderQueue = null;
    _cts?.Dispose();
    _cts = null;

    SetState(targetState, error);
  }

  private static bool WaitForWorkers(
    (ManualResetEventSlim Event, Func<Exception?> GetError)[] workers,
    out string errorMessage)
  {
    foreach (var (evt, getError) in workers)
    {
      if (!evt.Wait(AudioConstants.StartTimeoutMs))
      {
        errorMessage = "Audio worker timed out during startup.";
        return false;
      }

      var err = getError();
      if (err is not null)
      {
        errorMessage = err.Message;
        return false;
      }
    }

    errorMessage = string.Empty;
    return true;
  }

  private static Thread SpawnWorker(string name, ThreadStart entry)
  {
    var thread = new Thread(entry)
    {
      Name = name,
      IsBackground = true
    };
    thread.Start();
    return thread;
  }

  private static string? ValidateBasicConfig(PipelineConfig config)
  {
    if (string.IsNullOrWhiteSpace(config.MicrophoneEndpointId))
    {
      return "A physical microphone endpoint ID is required.";
    }

    if (string.IsNullOrWhiteSpace(config.CableInputEndpointId) || string.IsNullOrWhiteSpace(config.CableOutputEndpointId))
    {
      return "Exact CABLE Input and CABLE Output endpoint IDs are required.";
    }

    if (string.Equals(config.MicrophoneEndpointId, config.CableOutputEndpointId, StringComparison.Ordinal))
    {
      return "CABLE Output cannot be selected as the physical microphone.";
    }

    if (!Enum.IsDefined(config.NoiseSuppression))
    {
      return $"Unsupported noise suppression mode: {config.NoiseSuppression}";
    }

    if (config.Mode == ProcessingMode.Aec)
    {
      if (string.IsNullOrWhiteSpace(config.RenderEndpointId))
      {
        return "AEC mode requires a physical render endpoint ID.";
      }

      if (string.Equals(config.RenderEndpointId, config.CableInputEndpointId, StringComparison.Ordinal))
      {
        return "CABLE Input cannot be selected as the physical output reference.";
      }
    }

    return null;
  }

  private void SetState(EngineState newState, string? error = null)
  {
    var prevState = Metrics.State;
    var prevError = Metrics.LastError;
    Metrics.SetState(newState, error);
    if (prevState != newState || !string.Equals(prevError, error, StringComparison.Ordinal))
    {
      StateChanged?.Invoke(newState, error);
    }
  }
}
