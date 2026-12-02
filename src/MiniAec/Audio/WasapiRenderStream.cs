using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MiniAec.Audio;

internal sealed class WasapiRenderStream : IAudioRenderSink
{
  private readonly AudioClient _audioClient;
  private readonly AudioRenderClient _renderClient;
  private readonly AutoResetEvent _wakeEvent;
  private readonly WaitHandle[] _waitHandles = new WaitHandle[2];
  private readonly int _channels;
  private readonly int _bufferFrames;
  private readonly int _prefillFrames;
  private readonly long _underrunGraceTicks;
  private long _lastWriteTimestamp;
  private bool _started;
  private bool _stopped;
  private bool _disposed;

  public WasapiRenderStream(string cableInputEndpointId)
  {
    using var enumerator = new MMDeviceEnumerator();
    using var device = enumerator.GetDevice(cableInputEndpointId);

    if (device.State != DeviceState.Active)
    {
      throw new InvalidOperationException($"Output endpoint '{cableInputEndpointId}' is not active.");
    }

    if (device.DataFlow != DataFlow.Render)
    {
      throw new InvalidOperationException($"Endpoint '{cableInputEndpointId}' has data flow {device.DataFlow}, expected Render.");
    }

    if (!DeviceCatalog.IsVbAudioFamily(device.DeviceFriendlyName))
    {
      throw new InvalidOperationException($"Endpoint '{device.FriendlyName}' is not a VB-Audio output endpoint.");
    }

    (_audioClient, _channels) = InitializeWithFallback(device);
    AutoResetEvent? wakeEvent = null;
    try
    {
      wakeEvent = new AutoResetEvent(false);
      _audioClient.SetEventHandle(wakeEvent.SafeWaitHandle.DangerousGetHandle());
      _renderClient = _audioClient.AudioRenderClient;
      _bufferFrames = _audioClient.BufferSize;
      _prefillFrames = Math.Min(_bufferFrames, AudioConstants.FrameSamples * 2);
      _underrunGraceTicks = (_prefillFrames * Stopwatch.Frequency) / AudioConstants.SampleRateHz;
      _wakeEvent = wakeEvent;
      _waitHandles[0] = wakeEvent;
    }
    catch
    {
      wakeEvent?.Dispose();
      _audioClient.Dispose();
      throw;
    }
  }

  private static (AudioClient Client, int Channels) InitializeWithFallback(MMDevice device)
  {
    const AudioClientStreamFlags flags =
      AudioClientStreamFlags.EventCallback |
      AudioClientStreamFlags.AutoConvertPcm |
      AudioClientStreamFlags.SrcDefaultQuality;

    var client = device.CreateAudioClient();
    try
    {
      var duration = Math.Max(client.DefaultDevicePeriod * 2, AudioConstants.FrameDuration100Ns * 2);
      var monoFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioConstants.SampleRateHz, 1);
      client.Initialize(AudioClientShareMode.Shared, flags, duration, 0, monoFormat, Guid.Empty);
      return (client, 1);
    }
    catch (COMException)
    {
      client.Dispose();
      client = device.CreateAudioClient();
      try
      {
        var duration = Math.Max(client.DefaultDevicePeriod * 2, AudioConstants.FrameDuration100Ns * 2);
        var stereoFormat = WaveFormat.CreateIeeeFloatWaveFormat(AudioConstants.SampleRateHz, 2);
        client.Initialize(AudioClientShareMode.Shared, flags, duration, 0, stereoFormat, Guid.Empty);
        return (client, 2);
      }
      catch
      {
        client.Dispose();
        throw;
      }
    }
    catch
    {
      client.Dispose();
      throw;
    }
  }

  public unsafe void WriteFrame(ReadOnlySpan<float> mono480, CancellationToken cancellationToken, out bool underrun)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    var startTimestamp = Stopwatch.GetTimestamp();
    var paddingBeforeWait = _audioClient.CurrentPadding;
    var available = _bufferFrames - paddingBeforeWait;
    underrun = _started
      && paddingBeforeWait == 0
      && _lastWriteTimestamp != 0
      && (startTimestamp - _lastWriteTimestamp) > _underrunGraceTicks;

    _waitHandles[1] = cancellationToken.WaitHandle;
    var timeoutTicks = (AudioConstants.OutputWaitMs * Stopwatch.Frequency) / 1000;

    while (available < AudioConstants.FrameSamples)
    {
      cancellationToken.ThrowIfCancellationRequested();
      var elapsedTicks = Stopwatch.GetTimestamp() - startTimestamp;
      var remainingTicks = timeoutTicks - elapsedTicks;
      if (remainingTicks <= 0)
      {
        throw new TimeoutException($"Timed out waiting for WASAPI output buffer space (available={available}).");
      }

      var remainingMs = Math.Max(1, (int)((remainingTicks * 1000) / Stopwatch.Frequency));
      var signaled = WaitHandle.WaitAny(_waitHandles, remainingMs);
      if (signaled == 1)
      {
        cancellationToken.ThrowIfCancellationRequested();
      }
      else if (signaled == WaitHandle.WaitTimeout)
      {
        throw new TimeoutException("Timed out waiting for WASAPI render event.");
      }

      available = _bufferFrames - _audioClient.CurrentPadding;
    }

    var ptr = _renderClient.GetBuffer(AudioConstants.FrameSamples);
    if (_channels == 1)
    {
      mono480[..AudioConstants.FrameSamples].CopyTo(new Span<float>((void*)ptr, AudioConstants.FrameSamples));
    }
    else
    {
      var dest = new Span<float>((void*)ptr, AudioConstants.FrameSamples * 2);
      for (var i = 0; i < AudioConstants.FrameSamples; i++)
      {
        var sample = mono480[i];
        var offset = i * 2;
        dest[offset] = sample;
        dest[offset + 1] = sample;
      }
    }

    _renderClient.ReleaseBuffer(AudioConstants.FrameSamples, AudioClientBufferFlags.None);
    _lastWriteTimestamp = Stopwatch.GetTimestamp();

    if (!_started && _audioClient.CurrentPadding >= _prefillFrames)
    {
      _audioClient.Start();
      _started = true;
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
      if (_started)
      {
        _audioClient.Stop();
      }

      _audioClient.Reset();
    }
    catch
    {
      // Ignore stop/reset errors if the endpoint was invalidated.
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
    _renderClient.Dispose();
    _wakeEvent.Dispose();
    _audioClient.Dispose();
  }
}
