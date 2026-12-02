using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MiniAec.Audio;

internal enum CaptureRole
{
  Microphone,
  RenderLoopback
}

internal interface IAudioCaptureSource : IDisposable
{
  bool TryReadPacket(Span<float> destination, int timeoutMs, out PacketMetadata metadata);

  void Stop();
}

internal interface IAudioRenderSink : IDisposable
{
  void WriteFrame(ReadOnlySpan<float> mono480, CancellationToken cancellationToken, out bool underrun);

  void Stop();
}

internal sealed class WasapiCaptureStream : IAudioCaptureSource
{
  private readonly AudioClient _audioClient;
  private readonly AudioCaptureClient _captureClient;
  private readonly AutoResetEvent _wakeEvent;
  private bool _stopped;
  private bool _disposed;

  public WasapiCaptureStream(CaptureRole role, string endpointId)
  {
    using var enumerator = new MMDeviceEnumerator();
    using var device = enumerator.GetDevice(endpointId);

    if (device.State != DeviceState.Active)
    {
      throw new InvalidOperationException($"{role} endpoint '{endpointId}' is not active.");
    }

    var expectedFlow = role == CaptureRole.Microphone ? DataFlow.Capture : DataFlow.Render;
    if (device.DataFlow != expectedFlow)
    {
      throw new InvalidOperationException($"Endpoint '{endpointId}' has data flow {device.DataFlow}, expected {expectedFlow}.");
    }

    var audioClient = device.CreateAudioClient();
    AutoResetEvent? wakeEvent = null;
    try
    {
      var format = WaveFormat.CreateIeeeFloatWaveFormat(AudioConstants.SampleRateHz, AudioConstants.Channels);
      var flags = AudioClientStreamFlags.EventCallback
        | AudioClientStreamFlags.AutoConvertPcm
        | AudioClientStreamFlags.SrcDefaultQuality;
      if (role == CaptureRole.RenderLoopback)
      {
        flags |= AudioClientStreamFlags.Loopback;
      }

      var bufferDuration = Math.Max(audioClient.MinimumDevicePeriod, AudioConstants.FrameDuration100Ns);
      audioClient.Initialize(AudioClientShareMode.Shared, flags, bufferDuration, 0, format, Guid.Empty);

      wakeEvent = new AutoResetEvent(false);
      audioClient.SetEventHandle(wakeEvent.SafeWaitHandle.DangerousGetHandle());
      var captureClient = audioClient.AudioCaptureClient;
      audioClient.Start();

      _audioClient = audioClient;
      _captureClient = captureClient;
      _wakeEvent = wakeEvent;
    }
    catch
    {
      wakeEvent?.Dispose();
      audioClient.Dispose();
      throw;
    }
  }

  public unsafe bool TryReadPacket(Span<float> destination, int timeoutMs, out PacketMetadata metadata)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    var nextFrames = _captureClient.GetNextPacketSize();
    if (nextFrames == 0)
    {
      if (!_wakeEvent.WaitOne(timeoutMs))
      {
        metadata = default;
        return false;
      }

      nextFrames = _captureClient.GetNextPacketSize();
      if (nextFrames == 0)
      {
        metadata = default;
        return false;
      }
    }

    var bufferPtr = _captureClient.GetBuffer(
      out var numFrames,
      out var flags,
      out var devicePosition,
      out var qpcPosition);
    try
    {
      if (numFrames > destination.Length)
      {
        throw new InvalidOperationException(
          $"WASAPI packet contains {numFrames} frames, exceeding capacity {destination.Length}.");
      }

      var isSilent = (flags & AudioClientBufferFlags.Silent) != 0;
      if (isSilent)
      {
        destination[..numFrames].Clear();
      }
      else if (numFrames > 0)
      {
        new ReadOnlySpan<float>((void*)bufferPtr, numFrames).CopyTo(destination);
      }

      metadata = new PacketMetadata(
        numFrames,
        isSilent,
        (flags & AudioClientBufferFlags.DataDiscontinuity) != 0,
        (flags & AudioClientBufferFlags.TimestampError) != 0,
        devicePosition,
        qpcPosition);
      return numFrames > 0;
    }
    finally
    {
      _captureClient.ReleaseBuffer(numFrames);
    }
  }

  public void Stop()
  {
    if (_stopped || _disposed)
    {
      return;
    }

    _stopped = true;
    try
    {
      _audioClient.Stop();
    }
    catch
    {
      // Ignore stop errors if the endpoint was invalidated.
    }
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    Stop();
    _disposed = true;
    _captureClient.Dispose();
    _wakeEvent.Dispose();
    _audioClient.Dispose();
  }
}
