using SoundFlow.Extensions.WebRtc.Apm;

namespace MiniAec.Audio;

public sealed class WebRtcEchoCanceller : IEchoCanceller
{
  private readonly StreamConfig _streamConfig = new(AudioConstants.SampleRateHz, AudioConstants.Channels);
  private readonly float[][] _renderIn = [new float[AudioConstants.FrameSamples]];
  private readonly float[][] _renderOut = [new float[AudioConstants.FrameSamples]];
  private readonly float[][] _captureIn = [new float[AudioConstants.FrameSamples]];
  private readonly float[][] _captureOut = [new float[AudioConstants.FrameSamples]];
  private AudioProcessingModule _apm;
  private bool _disposed;

  public WebRtcEchoCanceller()
  {
    _apm = CreateModule();
  }

  public void Process(ReadOnlySpan<float> render, ReadOnlySpan<float> capture, Span<float> output)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    render[..AudioConstants.FrameSamples].CopyTo(_renderIn[0]);
    var renderErr = _apm.ProcessReverseStream(_renderIn, _streamConfig, _streamConfig, _renderOut);
    if (renderErr != ApmError.NoError)
    {
      throw new InvalidOperationException($"WebRTC render processing failed: {renderErr}");
    }

    capture[..AudioConstants.FrameSamples].CopyTo(_captureIn[0]);
    var captureErr = _apm.ProcessStream(_captureIn, _streamConfig, _streamConfig, _captureOut);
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
    _apm = CreateModule();
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _apm.Dispose();
    _streamConfig.Dispose();
  }

  private static AudioProcessingModule CreateModule()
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
        multiChannelRender: false,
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
