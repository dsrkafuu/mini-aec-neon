namespace MiniAec.Diagnostics;

public enum EngineState
{
  Offline,
  Starting,
  RunningBypass,
  RunningAec,
  Degraded,
  Error
}

public sealed record PipelineMetricsSnapshot(
  EngineState State,
  string? LastError,
  long MicPackets,
  long MicFrames,
  long RenderPackets,
  long RenderFrames,
  long PairedFrames,
  long SilentRenderFrames,
  long StaleRenderFrames,
  long Discontinuities,
  long TimestampErrors,
  long SanitizedSamples,
  long MicQueueOverflows,
  long RenderQueueOverflows,
  long AecProcessedFrames,
  long AecRebuilds,
  long AecNonFiniteOutputs,
  long DenoiseProcessedFrames,
  long DenoiseRebuilds,
  long DenoiseNonFiniteOutputs,
  long OutputFrames,
  long OutputUnderruns,
  long LastProcessingUs,
  long MaxProcessingUs,
  long LastDenoiseUs,
  long MaxDenoiseUs);

public sealed class PipelineMetrics
{
  private int _state = (int)EngineState.Offline;
  private string? _lastError;
  private long _micPackets;
  private long _micFrames;
  private long _renderPackets;
  private long _renderFrames;
  private long _pairedFrames;
  private long _silentRenderFrames;
  private long _staleRenderFrames;
  private long _discontinuities;
  private long _timestampErrors;
  private long _sanitizedSamples;
  private long _micQueueOverflows;
  private long _renderQueueOverflows;
  private long _aecProcessedFrames;
  private long _aecRebuilds;
  private long _aecNonFiniteOutputs;
  private long _denoiseProcessedFrames;
  private long _denoiseRebuilds;
  private long _denoiseNonFiniteOutputs;
  private long _outputFrames;
  private long _outputUnderruns;
  private long _lastProcessingUs;
  private long _maxProcessingUs;
  private long _lastDenoiseUs;
  private long _maxDenoiseUs;

  public EngineState State => (EngineState)Volatile.Read(ref _state);

  public string? LastError => Volatile.Read(ref _lastError);

  public void Reset()
  {
    Volatile.Write(ref _state, (int)EngineState.Offline);
    Volatile.Write(ref _lastError, null);
    Interlocked.Exchange(ref _micPackets, 0);
    Interlocked.Exchange(ref _micFrames, 0);
    Interlocked.Exchange(ref _renderPackets, 0);
    Interlocked.Exchange(ref _renderFrames, 0);
    Interlocked.Exchange(ref _pairedFrames, 0);
    Interlocked.Exchange(ref _silentRenderFrames, 0);
    Interlocked.Exchange(ref _staleRenderFrames, 0);
    Interlocked.Exchange(ref _discontinuities, 0);
    Interlocked.Exchange(ref _timestampErrors, 0);
    Interlocked.Exchange(ref _sanitizedSamples, 0);
    Interlocked.Exchange(ref _micQueueOverflows, 0);
    Interlocked.Exchange(ref _renderQueueOverflows, 0);
    Interlocked.Exchange(ref _aecProcessedFrames, 0);
    Interlocked.Exchange(ref _aecRebuilds, 0);
    Interlocked.Exchange(ref _aecNonFiniteOutputs, 0);
    Interlocked.Exchange(ref _denoiseProcessedFrames, 0);
    Interlocked.Exchange(ref _denoiseRebuilds, 0);
    Interlocked.Exchange(ref _denoiseNonFiniteOutputs, 0);
    Interlocked.Exchange(ref _outputFrames, 0);
    Interlocked.Exchange(ref _outputUnderruns, 0);
    Interlocked.Exchange(ref _lastProcessingUs, 0);
    Interlocked.Exchange(ref _maxProcessingUs, 0);
    Interlocked.Exchange(ref _lastDenoiseUs, 0);
    Interlocked.Exchange(ref _maxDenoiseUs, 0);
  }

  public void SetState(EngineState state, string? error = null)
  {
    Volatile.Write(ref _lastError, error);
    Volatile.Write(ref _state, (int)state);
  }

  public void RecordMicPacket(bool discontinuity, bool timestampError, int sanitizedSamples)
  {
    Interlocked.Increment(ref _micPackets);
    if (discontinuity) Interlocked.Increment(ref _discontinuities);
    if (timestampError) Interlocked.Increment(ref _timestampErrors);
    if (sanitizedSamples > 0) Interlocked.Add(ref _sanitizedSamples, sanitizedSamples);
  }

  public void RecordMicFrame() => Interlocked.Increment(ref _micFrames);

  public void RecordRenderPacket(bool discontinuity, bool timestampError, int sanitizedSamples)
  {
    Interlocked.Increment(ref _renderPackets);
    if (discontinuity) Interlocked.Increment(ref _discontinuities);
    if (timestampError) Interlocked.Increment(ref _timestampErrors);
    if (sanitizedSamples > 0) Interlocked.Add(ref _sanitizedSamples, sanitizedSamples);
  }

  public void RecordRenderFrame() => Interlocked.Increment(ref _renderFrames);

  public void SetMicQueueOverflows(long total) => Interlocked.Exchange(ref _micQueueOverflows, total);

  public void SetRenderQueueOverflows(long total) => Interlocked.Exchange(ref _renderQueueOverflows, total);

  public void RecordAlignment(bool paired, int staleFramesDiscarded)
  {
    if (paired)
    {
      Interlocked.Increment(ref _pairedFrames);
    }
    else
    {
      Interlocked.Increment(ref _silentRenderFrames);
    }

    if (staleFramesDiscarded > 0)
    {
      Interlocked.Add(ref _staleRenderFrames, staleFramesDiscarded);
    }
  }

  public void RecordAecProcessed(long processingUs)
  {
    Interlocked.Increment(ref _aecProcessedFrames);
    Volatile.Write(ref _lastProcessingUs, processingUs);

    long observed;
    while (processingUs > (observed = Volatile.Read(ref _maxProcessingUs)))
    {
      if (Interlocked.CompareExchange(ref _maxProcessingUs, processingUs, observed) == observed)
      {
        break;
      }
    }
  }

  public void RecordAecRebuild(bool nonFinite)
  {
    Interlocked.Increment(ref _aecRebuilds);
    if (nonFinite)
    {
      Interlocked.Increment(ref _aecNonFiniteOutputs);
    }
  }

  public void RecordDenoiseProcessed(long processingUs)
  {
    Interlocked.Increment(ref _denoiseProcessedFrames);
    Volatile.Write(ref _lastDenoiseUs, processingUs);

    long observed;
    while (processingUs > (observed = Volatile.Read(ref _maxDenoiseUs)))
    {
      if (Interlocked.CompareExchange(ref _maxDenoiseUs, processingUs, observed) == observed)
      {
        break;
      }
    }
  }

  public void RecordDenoiseRebuild(bool nonFinite)
  {
    Interlocked.Increment(ref _denoiseRebuilds);
    if (nonFinite)
    {
      Interlocked.Increment(ref _denoiseNonFiniteOutputs);
    }
  }

  public void RecordOutputFrame(bool underrun)
  {
    Interlocked.Increment(ref _outputFrames);
    if (underrun)
    {
      Interlocked.Increment(ref _outputUnderruns);
    }
  }

  public PipelineMetricsSnapshot Snapshot() => new(
    State,
    LastError,
    Interlocked.Read(ref _micPackets),
    Interlocked.Read(ref _micFrames),
    Interlocked.Read(ref _renderPackets),
    Interlocked.Read(ref _renderFrames),
    Interlocked.Read(ref _pairedFrames),
    Interlocked.Read(ref _silentRenderFrames),
    Interlocked.Read(ref _staleRenderFrames),
    Interlocked.Read(ref _discontinuities),
    Interlocked.Read(ref _timestampErrors),
    Interlocked.Read(ref _sanitizedSamples),
    Interlocked.Read(ref _micQueueOverflows),
    Interlocked.Read(ref _renderQueueOverflows),
    Interlocked.Read(ref _aecProcessedFrames),
    Interlocked.Read(ref _aecRebuilds),
    Interlocked.Read(ref _aecNonFiniteOutputs),
    Interlocked.Read(ref _denoiseProcessedFrames),
    Interlocked.Read(ref _denoiseRebuilds),
    Interlocked.Read(ref _denoiseNonFiniteOutputs),
    Interlocked.Read(ref _outputFrames),
    Interlocked.Read(ref _outputUnderruns),
    Volatile.Read(ref _lastProcessingUs),
    Volatile.Read(ref _maxProcessingUs),
    Volatile.Read(ref _lastDenoiseUs),
    Volatile.Read(ref _maxDenoiseUs));
}
