using MiniAec.Audio;
using MiniAec.Diagnostics;
using Xunit;

namespace MiniAec.Tests;

public sealed class AudioPipelineTests
{
  [Fact]
  public void BypassModeForwardsFramesWithoutOpeningRenderOrAecAndStopsCleanly()
  {
    var openedRoles = new List<CaptureRole>();
    var aecCreated = 0;
    var sink = new FakeRenderSink(targetFrames: 5);
    var micSource = new FakeCaptureSource(frameValue: 0.25f, qpcStep: 100_000L);

    using var pipeline = new AudioPipeline(
      (role, _) =>
      {
        openedRoles.Add(role);
        return micSource;
      },
      _ => sink,
      () =>
      {
        aecCreated++;
        return new FakeEchoCanceller();
      });

    var started = pipeline.Start(new PipelineConfig(
      ProcessingMode.Bypass,
      "mic-1",
      null,
      "cable-in",
      "cable-out"));

    Assert.True(started);
    Assert.True(sink.WaitForTargetFrames(2_000));
    Assert.Equal([CaptureRole.Microphone], openedRoles);
    Assert.Equal(0, aecCreated);
    Assert.All(sink.WrittenFrames.First(), s => Assert.Equal(0.25f, s));

    pipeline.Stop();
    Assert.Equal(EngineState.Offline, pipeline.Metrics.State);
  }

  [Fact]
  public void AecModeProcessesRenderBeforeCaptureAndRecoversThenFailsOnRepeatedNonFinite()
  {
    var aec = new FakeEchoCanceller(emitNonFiniteOnCalls: [2, 3, 4, 5]);
    var sink = new FakeRenderSink(targetFrames: 4);
    var micSource = new FakeCaptureSource(frameValue: 0.4f, qpcStep: 100_000L);
    var renderSource = new FakeCaptureSource(frameValue: 0.6f, qpcStep: 100_000L, channels: AudioConstants.RenderChannels);

    using var pipeline = new AudioPipeline(
      (role, _) => role == CaptureRole.Microphone ? micSource : renderSource,
      _ => sink,
      () => aec);

    var started = pipeline.Start(new PipelineConfig(
      ProcessingMode.Aec,
      "mic-1",
      "render-1",
      "cable-in",
      "cable-out"));

    Assert.True(started);
    Assert.True(SpinWait.SpinUntil(() => pipeline.Metrics.State == EngineState.Error, 3_000));

    var snapshot = pipeline.Metrics.Snapshot();
    Assert.Equal(EngineState.Error, snapshot.State);
    Assert.True(snapshot.AecProcessedFrames >= 1);
    Assert.Equal(AudioConstants.MaxConsecutiveAecFailures, snapshot.AecRebuilds);
    Assert.Equal(AudioConstants.MaxConsecutiveAecFailures, snapshot.AecNonFiniteOutputs);
    Assert.Equal(AudioConstants.MaxConsecutiveAecFailures - 1, aec.ResetCount);

    // Verify first frame was normal processed (0.4f * 0.5f = 0.2f), and next 2 failures wrote silence.
    var written = sink.WrittenFrames;
    Assert.True(written.Count >= 3);
    Assert.All(written[0], s => Assert.Equal(0.2f, s));
    Assert.All(written[1], s => Assert.Equal(0.0f, s));
    Assert.All(written[2], s => Assert.Equal(0.0f, s));
  }

  [Fact]
  public void BypassModeIgnoresNoiseSuppressionAndForwardsRawFrames()
  {
    var openedRoles = new List<CaptureRole>();
    var aecCreated = 0;
    var denoiserCreated = 0;
    var sink = new FakeRenderSink(targetFrames: 5);
    var micSource = new FakeCaptureSource(frameValue: 0.8f, qpcStep: 100_000L);

    using var pipeline = new AudioPipeline(
      (role, _) =>
      {
        openedRoles.Add(role);
        return micSource;
      },
      _ => sink,
      () =>
      {
        aecCreated++;
        return new FakeEchoCanceller();
      },
      _ =>
      {
        denoiserCreated++;
        return new FakeNoiseSuppressor(scale: 0.25f);
      });

    var started = pipeline.Start(new PipelineConfig(
      ProcessingMode.Bypass,
      "mic-1",
      null,
      "cable-in",
      "cable-out",
      NoiseSuppressionMode.Dpdfnet2));

    Assert.True(started);
    Assert.True(sink.WaitForTargetFrames(2_000));
    Assert.Equal([CaptureRole.Microphone], openedRoles);
    Assert.Equal(0, aecCreated);
    Assert.Equal(0, denoiserCreated);
    Assert.Equal(0, pipeline.Metrics.Snapshot().DenoiseProcessedFrames);
    Assert.All(sink.WrittenFrames.First(), s => Assert.Equal(0.8f, s));

    pipeline.Stop();
    Assert.Equal(EngineState.Offline, pipeline.Metrics.State);
  }

  [Fact]
  public void AecModeNoiseSuppressorFailsOnRepeatedNonFinite()
  {
    var requestedModes = new List<NoiseSuppressionMode>();
    var denoiser = new FakeNoiseSuppressor(scale: 0.25f, emitNonFiniteOnCalls: [2, 3, 4]);
    var sink = new FakeRenderSink(targetFrames: 3);
    var micSource = new FakeCaptureSource(frameValue: 0.8f, qpcStep: 100_000L);
    var renderSource = new FakeCaptureSource(frameValue: 0.6f, qpcStep: 100_000L, channels: AudioConstants.RenderChannels);

    using var pipeline = new AudioPipeline(
      (role, _) => role == CaptureRole.Microphone ? micSource : renderSource,
      _ => sink,
      () => new FakeEchoCanceller(),
      mode =>
      {
        requestedModes.Add(mode);
        return denoiser;
      });

    var started = pipeline.Start(new PipelineConfig(
      ProcessingMode.Aec,
      "mic-1",
      "render-1",
      "cable-in",
      "cable-out",
      NoiseSuppressionMode.Dpdfnet2));

    Assert.True(started);
    Assert.True(SpinWait.SpinUntil(() => pipeline.Metrics.State == EngineState.Error, 3_000));

    var snapshot = pipeline.Metrics.Snapshot();
    Assert.Equal([NoiseSuppressionMode.Dpdfnet2], requestedModes);
    Assert.Equal(1, snapshot.DenoiseProcessedFrames);
    Assert.Equal(AudioConstants.MaxConsecutiveDenoiseFailures, snapshot.DenoiseRebuilds);
    Assert.Equal(AudioConstants.MaxConsecutiveDenoiseFailures, snapshot.DenoiseNonFiniteOutputs);
    Assert.Equal(AudioConstants.MaxConsecutiveDenoiseFailures - 1, denoiser.ResetCount);

    // 0.8f -> AEC (*0.5) = 0.4f -> NS (*0.25) = 0.1f, then 2 failures write silence.
    var written = sink.WrittenFrames;
    Assert.True(written.Count >= 3);
    Assert.All(written[0], s => Assert.Equal(0.1f, s, precision: 5));
    Assert.All(written[1], s => Assert.Equal(0.0f, s));
    Assert.All(written[2], s => Assert.Equal(0.0f, s));
  }

  [Fact]
  public void AecModeRunsNoiseSuppressorAfterAecAndSkipsFactoryWhenOff()
  {
    var factoryCalls = 0;
    var callOrder = new List<string>();
    var sinkOff = new FakeRenderSink(targetFrames: 3);
    var micOff = new FakeCaptureSource(frameValue: 0.4f, qpcStep: 100_000L);
    var renderOff = new FakeCaptureSource(frameValue: 0.6f, qpcStep: 100_000L, channels: AudioConstants.RenderChannels);

    using (var pipelineOff = new AudioPipeline(
      (role, _) => role == CaptureRole.Microphone ? micOff : renderOff,
      _ => sinkOff,
      () => new FakeEchoCanceller(),
      _ =>
      {
        factoryCalls++;
        return new FakeNoiseSuppressor(scale: 0.5f);
      }))
    {
      Assert.True(pipelineOff.Start(new PipelineConfig(
        ProcessingMode.Aec,
        "mic-1",
        "render-1",
        "cable-in",
        "cable-out",
        NoiseSuppressionMode.Off)));
      Assert.True(sinkOff.WaitForTargetFrames(2_000));
      Assert.Equal(0, factoryCalls);
      Assert.Equal(0, pipelineOff.Metrics.Snapshot().DenoiseProcessedFrames);
      pipelineOff.Stop();
    }

    var sinkOn = new FakeRenderSink(targetFrames: 3);
    var micOn = new FakeCaptureSource(frameValue: 0.4f, qpcStep: 100_000L);
    var renderOn = new FakeCaptureSource(frameValue: 0.6f, qpcStep: 100_000L, channels: AudioConstants.RenderChannels);
    NoiseSuppressionMode? chosenMode = null;

    using var pipelineOn = new AudioPipeline(
      (role, _) => role == CaptureRole.Microphone ? micOn : renderOn,
      _ => sinkOn,
      () => new FakeEchoCanceller(onProcess: () => callOrder.Add("aec")),
      mode =>
      {
        chosenMode = mode;
        return new FakeNoiseSuppressor(scale: 0.25f, onProcess: () => callOrder.Add("ns"));
      });

    Assert.True(pipelineOn.Start(new PipelineConfig(
      ProcessingMode.Aec,
      "mic-1",
      "render-1",
      "cable-in",
      "cable-out",
      NoiseSuppressionMode.Dpdfnet8)));
    Assert.True(sinkOn.WaitForTargetFrames(2_000));
    pipelineOn.Stop();

    Assert.Equal(NoiseSuppressionMode.Dpdfnet8, chosenMode);
    Assert.True(callOrder.Count >= 2);
    Assert.Equal("aec", callOrder[0]);
    Assert.Equal("ns", callOrder[1]);
    // 0.4f -> AEC (*0.5) = 0.2f -> NS (*0.25) = 0.05f
    Assert.All(sinkOn.WrittenFrames.First(), s => Assert.Equal(0.05f, s, precision: 5));
    Assert.True(pipelineOn.Metrics.Snapshot().DenoiseProcessedFrames >= 3);
  }

  private sealed class FakeCaptureSource(float frameValue, long qpcStep, int channels = AudioConstants.Channels) : IAudioCaptureSource
  {
    private long _index;
    private volatile bool _stopped;

    public bool TryReadPacket(Span<float> destination, int timeoutMs, out PacketMetadata metadata)
    {
      if (_stopped)
      {
        metadata = default;
        return false;
      }

      Thread.Sleep(2);
      var idx = Interlocked.Increment(ref _index) - 1;
      destination[..(AudioConstants.FrameSamples * channels)].Fill(frameValue);
      metadata = new PacketMetadata(
        AudioConstants.FrameSamples,
        Silent: false,
        DataDiscontinuity: false,
        TimestampError: false,
        DevicePosition: idx * AudioConstants.FrameSamples,
        QpcTimestamp100Ns: 1_000_000L + idx * qpcStep);
      return true;
    }

    public void Stop() => _stopped = true;

    public void Dispose() => Stop();
  }

  private sealed class FakeRenderSink(int targetFrames) : IAudioRenderSink
  {
    private readonly List<float[]> _frames = [];
    private readonly ManualResetEventSlim _targetReached = new(false);

    public IReadOnlyList<float[]> WrittenFrames
    {
      get
      {
        lock (_frames)
        {
          return _frames.ToList();
        }
      }
    }

    public bool WaitForTargetFrames(int timeoutMs) => _targetReached.Wait(timeoutMs);

    public void WriteFrame(ReadOnlySpan<float> mono480, CancellationToken cancellationToken, out bool underrun)
    {
      underrun = false;
      lock (_frames)
      {
        _frames.Add(mono480.ToArray());
        if (_frames.Count >= targetFrames)
        {
          _targetReached.Set();
        }
      }
    }

    public void Stop()
    {
    }

    public void Dispose() => _targetReached.Dispose();
  }

  private sealed class FakeEchoCanceller : IEchoCanceller
  {
    private readonly HashSet<int> _badCalls;
    private readonly Action? _onProcess;
    private int _calls;

    public FakeEchoCanceller(int[]? emitNonFiniteOnCalls = null, Action? onProcess = null)
    {
      _badCalls = emitNonFiniteOnCalls is null ? [] : [.. emitNonFiniteOnCalls];
      _onProcess = onProcess;
    }

    public int ResetCount { get; private set; }

    public void Process(ReadOnlySpan<float> render, ReadOnlySpan<float> capture, Span<float> output)
    {
      Assert.Equal(AudioConstants.RenderFrameSamples, render.Length);
      Assert.Equal(AudioConstants.FrameSamples, capture.Length);

      _onProcess?.Invoke();
      _calls++;
      if (_badCalls.Contains(_calls))
      {
        output.Fill(float.NaN);
        return;
      }

      for (var i = 0; i < AudioConstants.FrameSamples; i++)
      {
        output[i] = capture[i] * 0.5f;
      }
    }

    public void Reset() => ResetCount++;

    public void Dispose()
    {
    }
  }

  private sealed class FakeNoiseSuppressor(
    float scale,
    int[]? emitNonFiniteOnCalls = null,
    Action? onProcess = null) : INoiseSuppressor
  {
    private readonly HashSet<int> _badCalls = emitNonFiniteOnCalls is null ? [] : [.. emitNonFiniteOnCalls];
    private int _calls;

    public int ResetCount { get; private set; }

    public void Process(ReadOnlySpan<float> input, Span<float> output)
    {
      Assert.Equal(AudioConstants.FrameSamples, input.Length);
      Assert.Equal(AudioConstants.FrameSamples, output.Length);

      onProcess?.Invoke();
      _calls++;
      if (_badCalls.Contains(_calls))
      {
        output.Fill(float.NaN);
        return;
      }

      for (var i = 0; i < AudioConstants.FrameSamples; i++)
      {
        output[i] = input[i] * scale;
      }
    }

    public void Reset() => ResetCount++;

    public void Dispose()
    {
    }
  }
}
