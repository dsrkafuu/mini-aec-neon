using SoundFlow.Extensions.WebRtc.Apm;

namespace MiniAec.Audio;

public sealed class WebRtcEchoCanceller : IEchoCanceller
{
  private readonly int _renderChannels;
  private readonly StreamConfig _renderStreamConfig;
  private readonly StreamConfig _captureStreamConfig;
  private readonly float[][] _renderIn;
  private readonly float[][] _renderOut;
  private readonly float[][] _captureIn = [new float[AudioConstants.FrameSamples]];
  private readonly float[][] _captureOut = [new float[AudioConstants.FrameSamples]];
  private AudioProcessingModule _apm;
  private bool _disposed;

  public WebRtcEchoCanceller(int renderChannels = AudioConstants.RenderChannels)
  {
    if (renderChannels is not (1 or 2))
    {
      throw new ArgumentOutOfRangeException(nameof(renderChannels), "Render channels must be 1 or 2.");
    }

    NativeLibraries.Load("webrtc-apm.dll");
    _renderChannels = renderChannels;
    _renderStreamConfig = new StreamConfig(AudioConstants.SampleRateHz, renderChannels);
    _captureStreamConfig = new StreamConfig(AudioConstants.SampleRateHz, AudioConstants.Channels);
    _renderIn = CreateChannelBuffers(renderChannels);
    _renderOut = CreateChannelBuffers(renderChannels);
    _apm = CreateModule(renderChannels);
  }

  public void Process(ReadOnlySpan<float> render, ReadOnlySpan<float> capture, Span<float> output)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    var requiredRenderSamples = AudioConstants.FrameSamples * _renderChannels;
    if (render.Length < requiredRenderSamples)
    {
      throw new ArgumentException($"Render frame must contain at least {requiredRenderSamples} samples.", nameof(render));
    }

    if (capture.Length < AudioConstants.FrameSamples)
    {
      throw new ArgumentException($"Capture frame must contain at least {AudioConstants.FrameSamples} samples.", nameof(capture));
    }

    if (output.Length < AudioConstants.FrameSamples)
    {
      throw new ArgumentException($"Output frame must have capacity for at least {AudioConstants.FrameSamples} samples.", nameof(output));
    }

    if (_renderChannels == 1)
    {
      render[..AudioConstants.FrameSamples].CopyTo(_renderIn[0]);
    }
    else
    {
      var left = _renderIn[0];
      var right = _renderIn[1];
      for (var i = 0; i < AudioConstants.FrameSamples; i++)
      {
        var offset = i * 2;
        left[i] = render[offset];
        right[i] = render[offset + 1];
      }
    }

    var renderErr = _apm.ProcessReverseStream(_renderIn, _renderStreamConfig, _renderStreamConfig, _renderOut);
    if (renderErr != ApmError.NoError)
    {
      throw new InvalidOperationException($"WebRTC render processing failed: {renderErr}");
    }

    capture[..AudioConstants.FrameSamples].CopyTo(_captureIn[0]);
    var captureErr = _apm.ProcessStream(_captureIn, _captureStreamConfig, _captureStreamConfig, _captureOut);
    if (captureErr != ApmError.NoError)
    {
      throw new InvalidOperationException($"WebRTC capture processing failed: {captureErr}");
    }

    var processed = _captureOut[0];
    for (var i = 0; i < AudioConstants.FrameSamples; i++)
    {
      var sample = processed[i];
      if (!float.IsFinite(sample))
      {
        throw new InvalidOperationException("WebRTC produced a non-finite output sample.");
      }

      output[i] = Math.Clamp(sample, -1.0f, 1.0f);
    }
  }

  public void Reset()
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    _apm.Dispose();
    _apm = CreateModule(_renderChannels);
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _apm.Dispose();
    _renderStreamConfig.Dispose();
    _captureStreamConfig.Dispose();
  }

  private static float[][] CreateChannelBuffers(int channels)
  {
    var buffers = new float[channels][];
    for (var i = 0; i < channels; i++)
    {
      buffers[i] = new float[AudioConstants.FrameSamples];
    }

    return buffers;
  }

  private static AudioProcessingModule CreateModule(int renderChannels)
  {
    var apm = new AudioProcessingModule();
    try
    {
      using var config = new ApmConfig();
      config.SetEchoCanceller(enabled: true, mobileMode: false);
      config.SetNoiseSuppression(enabled: false, NoiseSuppressionLevel.Low);
      config.SetGainController1(
        enabled: false,
        GainControlMode.AdaptiveDigital,
        targetLevelDbfs: 3,
        compressionGainDb: 9,
        enableLimiter: false);
      config.SetGainController2(enabled: false);
      config.SetHighPassFilter(enabled: false);
      config.SetPreAmplifier(enabled: false, fixedGainFactor: 1.0f);
      config.SetPipeline(
        maxInternalRate: AudioConstants.SampleRateHz,
        multiChannelRender: renderChannels > 1,
        multiChannelCapture: false,
        DownmixMethod.AverageChannels);

      var applyErr = apm.ApplyConfig(config);
      if (applyErr != ApmError.NoError)
      {
        throw new InvalidOperationException($"Failed to apply WebRTC AEC config: {applyErr}");
      }

      var initErr = apm.Initialize();
      if (initErr != ApmError.NoError)
      {
        throw new InvalidOperationException($"Failed to initialize WebRTC AEC: {initErr}");
      }

      return apm;
    }
    catch
    {
      apm.Dispose();
      throw;
    }
  }
}
