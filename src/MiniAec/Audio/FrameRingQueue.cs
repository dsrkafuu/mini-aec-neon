namespace MiniAec.Audio;

internal readonly record struct PacketMetadata(
  int Frames,
  bool Silent,
  bool DataDiscontinuity,
  bool TimestampError,
  long DevicePosition,
  long QpcTimestamp100Ns);

internal delegate void FrameReadyHandler(
  ReadOnlySpan<float> samples,
  long qpcTimestamp100Ns,
  long devicePosition,
  bool resetEpoch);

internal sealed class FrameAccumulator
{
  private readonly int _channels;
  private readonly float[] _samples;
  private int _frames;
  private long _frameQpc;
  private long _framePosition;
  private bool _resetEpoch;

  public FrameAccumulator(int channels = AudioConstants.Channels)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
    _channels = channels;
    _samples = new float[AudioConstants.FrameSamples * channels];
  }

  public void Clear()
  {
    Array.Clear(_samples);
    _frames = 0;
    _resetEpoch = false;
  }

  public int PushPacket(
    ReadOnlySpan<float> samples,
    PacketMetadata metadata,
    FrameReadyHandler onFrame)
  {
    if (metadata.DataDiscontinuity || metadata.TimestampError)
    {
      Clear();
      if (metadata.TimestampError)
      {
        _resetEpoch = true;
      }
    }

    var sanitized = 0;
    var count = metadata.Silent
      ? metadata.Frames
      : Math.Min(metadata.Frames, samples.Length / _channels);

    for (var frameOffset = 0; frameOffset < count; frameOffset++)
    {
      if (_frames == 0)
      {
        _frameQpc = metadata.QpcTimestamp100Ns + SampleOffset100Ns(frameOffset);
        _framePosition = metadata.DevicePosition + frameOffset;
      }

      var srcBase = frameOffset * _channels;
      var dstBase = _frames * _channels;
      for (var ch = 0; ch < _channels; ch++)
      {
        float finite;
        if (metadata.Silent)
        {
          finite = 0.0f;
        }
        else
        {
          var raw = samples[srcBase + ch];
          if (float.IsFinite(raw))
          {
            if (raw < -1.0f || raw > 1.0f)
            {
              sanitized++;
              finite = Math.Clamp(raw, -1.0f, 1.0f);
            }
            else
            {
              finite = raw;
            }
          }
          else
          {
            sanitized++;
            finite = 0.0f;
          }
        }

        _samples[dstBase + ch] = finite;
      }

      _frames++;
      if (_frames == AudioConstants.FrameSamples)
      {
        onFrame(_samples, _frameQpc, _framePosition, _resetEpoch);
        Array.Clear(_samples);
        _frames = 0;
        _resetEpoch = false;
      }
    }

    return sanitized;
  }

  internal static long SampleOffset100Ns(long samples)
  {
    var numerator = (Int128)samples * AudioConstants.QpcTicksPerSecond;
    return (long)((numerator + AudioConstants.SampleRateHz / 2) / AudioConstants.SampleRateHz);
  }
}

internal enum PopStatus
{
  Frame,
  Timeout,
  Completed
}

internal sealed class FrameRingQueue
{
  private sealed class Slot(int frameSamples)
  {
    public readonly float[] Samples = new float[frameSamples];
    public long QpcTimestamp100Ns;
    public long DevicePosition;
    public bool ResetEpoch;
  }

  private readonly Slot[] _slots;
  private readonly int _frameSamples;
  private readonly object _gate = new();
  private int _head;
  private int _count;
  private bool _completed;
  private bool _failed;
  private long _overflows;
  private long _discarded;

  public FrameRingQueue(
    int capacity = AudioConstants.RingQueueCapacity,
    int frameSamples = AudioConstants.FrameSamples)
  {
    ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
    ArgumentOutOfRangeException.ThrowIfLessThan(frameSamples, 1);

    _frameSamples = frameSamples;
    _slots = new Slot[capacity];
    for (var i = 0; i < capacity; i++)
    {
      _slots[i] = new Slot(frameSamples);
    }
  }

  public int Depth
  {
    get
    {
      lock (_gate)
      {
        return _count;
      }
    }
  }

  public long Overflows
  {
    get
    {
      lock (_gate)
      {
        return _overflows;
      }
    }
  }

  public long Discarded
  {
    get
    {
      lock (_gate)
      {
        return _discarded;
      }
    }
  }

  public (int Depth, long Overflows) Push(
    ReadOnlySpan<float> samples,
    long qpcTimestamp100Ns,
    long devicePosition,
    bool resetEpoch)
  {
    lock (_gate)
    {
      if (_failed || _completed)
      {
        return (_count, _overflows);
      }

      if (_count == _slots.Length)
      {
        _head = (_head + 1) % _slots.Length;
        _count--;
        _overflows++;
        _discarded++;
      }

      var tail = (_head + _count) % _slots.Length;
      var slot = _slots[tail];
      samples[.._frameSamples].CopyTo(slot.Samples);
      slot.QpcTimestamp100Ns = qpcTimestamp100Ns;
      slot.DevicePosition = devicePosition;
      slot.ResetEpoch = resetEpoch;
      _count++;

      Monitor.Pulse(_gate);
      return (_count, _overflows);
    }
  }

  public PopStatus Pop(
    int timeoutMs,
    Span<float> destination,
    out long qpcTimestamp100Ns,
    out long devicePosition,
    out bool resetEpoch)
  {
    lock (_gate)
    {
      if (_count == 0 && !_completed && !_failed && timeoutMs != 0)
      {
        Monitor.Wait(_gate, timeoutMs);
      }

      if (_failed)
      {
        qpcTimestamp100Ns = 0;
        devicePosition = 0;
        resetEpoch = false;
        return PopStatus.Completed;
      }

      if (_count > 0)
      {
        DequeueLocked(destination, out qpcTimestamp100Ns, out devicePosition, out resetEpoch);
        return PopStatus.Frame;
      }

      qpcTimestamp100Ns = 0;
      devicePosition = 0;
      resetEpoch = false;
      return _completed ? PopStatus.Completed : PopStatus.Timeout;
    }
  }

  public bool TryPop(
    Span<float> destination,
    out long qpcTimestamp100Ns,
    out long devicePosition,
    out bool resetEpoch)
  {
    lock (_gate)
    {
      if (_failed || _count == 0)
      {
        qpcTimestamp100Ns = 0;
        devicePosition = 0;
        resetEpoch = false;
        return false;
      }

      DequeueLocked(destination, out qpcTimestamp100Ns, out devicePosition, out resetEpoch);
      return true;
    }
  }

  public void Complete()
  {
    lock (_gate)
    {
      _completed = true;
      Monitor.PulseAll(_gate);
    }
  }

  public void Fail()
  {
    lock (_gate)
    {
      _failed = true;
      ClearLocked();
      Monitor.PulseAll(_gate);
    }
  }

  public void Clear()
  {
    lock (_gate)
    {
      ClearLocked();
    }
  }

  private void DequeueLocked(
    Span<float> destination,
    out long qpcTimestamp100Ns,
    out long devicePosition,
    out bool resetEpoch)
  {
    var slot = _slots[_head];
    slot.Samples.AsSpan().CopyTo(destination[.._frameSamples]);
    qpcTimestamp100Ns = slot.QpcTimestamp100Ns;
    devicePosition = slot.DevicePosition;
    resetEpoch = slot.ResetEpoch;
    Array.Clear(slot.Samples);
    _head = (_head + 1) % _slots.Length;
    _count--;
  }

  private void ClearLocked()
  {
    for (var i = 0; i < _slots.Length; i++)
    {
      Array.Clear(_slots[i].Samples);
      _slots[i].QpcTimestamp100Ns = 0;
      _slots[i].DevicePosition = 0;
      _slots[i].ResetEpoch = false;
    }

    _head = 0;
    _count = 0;
  }
}
