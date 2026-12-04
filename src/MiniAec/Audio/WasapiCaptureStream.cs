using System.Runtime.InteropServices;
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
  private readonly int _nativeChannels;
  private readonly int _outputChannels;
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

    var (audioClient, nativeChannels, outputChannels) = InitializeCaptureClient(device, role);
    AutoResetEvent? wakeEvent = null;
    try
    {
      wakeEvent = new AutoResetEvent(false);
      audioClient.SetEventHandle(wakeEvent.SafeWaitHandle.DangerousGetHandle());
      var captureClient = audioClient.AudioCaptureClient;
      audioClient.Start();

      _audioClient = audioClient;
      _captureClient = captureClient;
      _wakeEvent = wakeEvent;
      _nativeChannels = nativeChannels;
      _outputChannels = outputChannels;
    }
    catch
    {
      wakeEvent?.Dispose();
      audioClient.Dispose();
      throw;
    }
  }

  private static (AudioClient Client, int NativeChannels, int OutputChannels) InitializeCaptureClient(
    MMDevice device,
    CaptureRole role)
  {
    var flags = AudioClientStreamFlags.EventCallback
      | AudioClientStreamFlags.AutoConvertPcm
      | AudioClientStreamFlags.SrcDefaultQuality;
    if (role == CaptureRole.RenderLoopback)
    {
      flags |= AudioClientStreamFlags.Loopback;
    }

    AudioClient CreateAndInit(int channels)
    {
      var client = device.CreateAudioClient();
      try
      {
        var bufferDuration = Math.Max(
          client.DefaultDevicePeriod * AudioConstants.CaptureBufferPeriods,
          AudioConstants.FrameDuration100Ns * AudioConstants.CaptureBufferPeriods);
        var format = WaveFormat.CreateIeeeFloatWaveFormat(AudioConstants.SampleRateHz, channels);
        client.Initialize(AudioClientShareMode.Shared, flags, bufferDuration, 0, format, Guid.Empty);
        return client;
      }
      catch
      {
        client.Dispose();
        throw;
      }
    }

    if (role == CaptureRole.Microphone)
    {
      return (CreateAndInit(AudioConstants.Channels), AudioConstants.Channels, AudioConstants.Channels);
    }

    try
    {
      return (CreateAndInit(AudioConstants.RenderChannels), AudioConstants.RenderChannels, AudioConstants.RenderChannels);
    }
    catch (COMException)
    {
      return (CreateAndInit(AudioConstants.Channels), AudioConstants.Channels, AudioConstants.RenderChannels);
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
      var outputSamples = numFrames * _outputChannels;
      if (outputSamples > destination.Length)
      {
        throw new InvalidOperationException(
          $"WASAPI packet contains {outputSamples} samples, exceeding capacity {destination.Length}.");
      }

      var isSilent = (flags & AudioClientBufferFlags.Silent) != 0;
      if (isSilent)
      {
        destination[..outputSamples].Clear();
      }
      else if (numFrames > 0)
      {
        if (_nativeChannels == _outputChannels)
        {
          new ReadOnlySpan<float>((void*)bufferPtr, outputSamples).CopyTo(destination);
        }
        else
        {
          var src = new ReadOnlySpan<float>((void*)bufferPtr, numFrames);
          for (var i = 0; i < numFrames; i++)
          {
            var sample = src[i];
            var offset = i * 2;
            destination[offset] = sample;
            destination[offset + 1] = sample;
          }
        }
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
