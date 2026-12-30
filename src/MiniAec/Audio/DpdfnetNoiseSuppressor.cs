using System.IO;
using System.Runtime.InteropServices;
using SherpaOnnx;

namespace MiniAec.Audio;

public sealed class DpdfnetNoiseSuppressor : INoiseSuppressor
{
  [StructLayout(LayoutKind.Sequential)]
  private readonly struct NativeDenoisedAudio
  {
    public readonly nint Samples;
    public readonly int NumSamples;
    public readonly int SampleRate;
  }

  private readonly OnlineSpeechDenoiser _denoiser;
  private readonly float[] _inputScratch = new float[AudioConstants.FrameSamples];
  private bool _disposed;

  public static DpdfnetNoiseSuppressor Create(NoiseSuppressionMode mode, string? modelDirectory = null)
  {
    var modelPath = ModelStore.EnsureModelFile(mode, modelDirectory);
    return new DpdfnetNoiseSuppressor(modelPath);
  }

  public DpdfnetNoiseSuppressor(string modelPath)
  {
    if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
    {
      throw new FileNotFoundException($"DPDFNet ONNX model not found: {modelPath}", modelPath);
    }

    // Load the runtime first so Sherpa resolves its native dependency from the verified cache.
    NativeLibraries.Load("onnxruntime.dll");
    NativeLibraries.Load("sherpa-onnx-c-api.dll");
    var config = new OnlineSpeechDenoiserConfig();
    config.Model.Dpdfnet.Model = modelPath;
    config.Model.Dpdfnet.AttenuationLimitDb = 0.0f;
    config.Model.NumThreads = 1;
    config.Model.Provider = "cpu";

    var denoiser = new OnlineSpeechDenoiser(config);
    try
    {
      if (denoiser.SampleRate != AudioConstants.SampleRateHz)
      {
        throw new InvalidOperationException(
          $"DPDFNet model sample rate {denoiser.SampleRate} Hz does not match required {AudioConstants.SampleRateHz} Hz.");
      }

      if (denoiser.FrameShiftInSamples != AudioConstants.FrameSamples)
      {
        throw new InvalidOperationException(
          $"DPDFNet model frame shift {denoiser.FrameShiftInSamples} samples does not match required {AudioConstants.FrameSamples} samples.");
      }

      // Warm up ONNX Runtime once during initialization so the first real audio frame does not stall.
      var warmup = denoiser.Run(_inputScratch, AudioConstants.SampleRateHz);
      warmup.Dispose();
      denoiser.Reset();
      _denoiser = denoiser;
    }
    catch
    {
      denoiser.Dispose();
      throw;
    }
  }

  public void Process(ReadOnlySpan<float> input, Span<float> output)
  {
    ObjectDisposedException.ThrowIf(_disposed, this);

    if (input.Length < AudioConstants.FrameSamples)
    {
      throw new ArgumentException($"Input frame must contain at least {AudioConstants.FrameSamples} samples.", nameof(input));
    }

    if (output.Length < AudioConstants.FrameSamples)
    {
      throw new ArgumentException($"Output frame must have capacity for at least {AudioConstants.FrameSamples} samples.", nameof(output));
    }

    input[..AudioConstants.FrameSamples].CopyTo(_inputScratch);
    var denoised = _denoiser.Run(_inputScratch, AudioConstants.SampleRateHz);
    try
    {
      CopySamples(denoised, output);
    }
    finally
    {
      denoised.Dispose();
    }
  }

  private static unsafe void CopySamples(DenoisedAudio denoised, Span<float> output)
  {
    var handle = denoised.Handle;
    if (handle != 0)
    {
      var native = *(NativeDenoisedAudio*)handle;
      if (native.SampleRate == AudioConstants.SampleRateHz && native.NumSamples >= 0)
      {
        if (native.NumSamples == 0 || native.Samples == 0)
        {
          // OnlineSpeechDenoiser primes STFT overlap on the first 10 ms frame after construction or Reset().
          output[..AudioConstants.FrameSamples].Clear();
          return;
        }

        CopyClamped(new ReadOnlySpan<float>((void*)native.Samples, native.NumSamples), output);
        return;
      }
    }

    var samples = denoised.Samples;
    if (samples is null || samples.Length == 0)
    {
      output[..AudioConstants.FrameSamples].Clear();
      return;
    }

    CopyClamped(samples, output);
  }

  private static void CopyClamped(ReadOnlySpan<float> samples, Span<float> output)
  {
    var count = Math.Min(samples.Length, AudioConstants.FrameSamples);
    for (var i = 0; i < count; i++)
    {
      var s = samples[i];
      output[i] = float.IsFinite(s) ? Math.Clamp(s, -1.0f, 1.0f) : s;
    }

    if (count < AudioConstants.FrameSamples)
    {
      output[count..AudioConstants.FrameSamples].Clear();
    }
  }

  public void Reset()
  {
    ObjectDisposedException.ThrowIf(_disposed, this);
    _denoiser.Reset();
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _denoiser.Dispose();
  }
}
