namespace MiniAec.Audio;

internal delegate bool TryDequeueRenderDelegate(
  Span<float> destination,
  out long qpcTimestamp100Ns,
  out long devicePosition,
  out bool resetEpoch);

internal readonly record struct AlignResult(
  bool Paired,
  bool ResetAec,
  bool SkewExceeded,
  bool Degraded,
  bool Recovered,
  int StaleFramesDiscarded,
  long? Delta100Ns);

internal sealed class FrameAligner
{
  private readonly int _frameSamples;
  private readonly float[] _pendingSamples;
  private bool _hasPending;
  private long _pendingQpc;
  private long _pendingPos;
  private bool _pendingResetEpoch;
  private int _consecutiveSkewMisses;
  private int _healthyFrames;
  private bool _isDegraded;

  public FrameAligner(int frameSamples = AudioConstants.RenderFrameSamples)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(frameSamples, 1);
    _frameSamples = frameSamples;
    _pendingSamples = new float[frameSamples];
  }

  public void Clear()
  {
    Array.Clear(_pendingSamples);
    _hasPending = false;
    _pendingQpc = 0;
    _pendingPos = 0;
    _pendingResetEpoch = false;
    _consecutiveSkewMisses = 0;
    _healthyFrames = 0;
    _isDegraded = false;
  }

  public AlignResult SelectRenderFrame(
    long micQpc,
    bool micResetEpoch,
    Span<float> renderOut,
    TryDequeueRenderDelegate tryDequeueRender)
  {
    var resetAec = micResetEpoch;
    var staleDiscarded = 0;

    if (!_hasPending)
    {
      _hasPending = tryDequeueRender(
        _pendingSamples,
        out _pendingQpc,
        out _pendingPos,
        out _pendingResetEpoch);
    }

    while (_hasPending)
    {
      if (_pendingResetEpoch)
      {
        resetAec = true;
        _pendingResetEpoch = false;
      }

      var delta = _pendingQpc - micQpc;
      if (delta < -AudioConstants.AlignmentTolerance100Ns)
      {
        staleDiscarded++;
        _hasPending = tryDequeueRender(
          _pendingSamples,
          out _pendingQpc,
          out _pendingPos,
          out _pendingResetEpoch);
        continue;
      }

      if (delta <= AudioConstants.AlignmentTolerance100Ns)
      {
        _pendingSamples.AsSpan().CopyTo(renderOut);
        _hasPending = tryDequeueRender(
          _pendingSamples,
          out _pendingQpc,
          out _pendingPos,
          out _pendingResetEpoch);

        _consecutiveSkewMisses = 0;
        _healthyFrames++;
        var recovered = false;
        if (_isDegraded && _healthyFrames >= AudioConstants.HealthyRecoveryFrames)
        {
          _isDegraded = false;
          recovered = true;
        }

        return new AlignResult(
          Paired: true,
          ResetAec: resetAec,
          SkewExceeded: false,
          Degraded: _isDegraded,
          Recovered: recovered,
          StaleFramesDiscarded: staleDiscarded,
          Delta100Ns: delta);
      }

      // Render frame is ahead of microphone timeline: emit silence without consuming pending frame.
      renderOut[.._frameSamples].Clear();
      _consecutiveSkewMisses++;
      _healthyFrames = 0;
      if (_consecutiveSkewMisses >= AudioConstants.DegradedSkewMisses)
      {
        _isDegraded = true;
      }

      var skewExceeded = _consecutiveSkewMisses >= AudioConstants.MaxConsecutiveSkewMisses;
      return new AlignResult(
        Paired: false,
        ResetAec: resetAec,
        SkewExceeded: skewExceeded,
        Degraded: _isDegraded,
        Recovered: false,
        StaleFramesDiscarded: staleDiscarded,
        Delta100Ns: delta);
    }

    // No render frame available (idle/silent playback): emit silent reference without degrading.
    renderOut[.._frameSamples].Clear();
    _consecutiveSkewMisses = 0;
    var recoveredFromIdle = _isDegraded;
    _isDegraded = false;
    _healthyFrames = 0;
    return new AlignResult(
      Paired: false,
      ResetAec: resetAec,
      SkewExceeded: false,
      Degraded: false,
      Recovered: recoveredFromIdle,
      StaleFramesDiscarded: staleDiscarded,
      Delta100Ns: null);
  }
}
