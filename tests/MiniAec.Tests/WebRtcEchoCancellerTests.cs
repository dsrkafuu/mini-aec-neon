using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class WebRtcEchoCancellerTests
{
  [Fact]
  public void ConvergesOnSynthetic40MsStereoEchoAndSupportsReset()
  {
    using var aec = new WebRtcEchoCanceller();
    var firstErle = MeasureStereoEchoSuppressionDb(aec);
    Assert.True(firstErle > 15.0, $"Expected stereo ERLE > 15 dB, got {firstErle:F2} dB");

    aec.Reset();
    var secondErle = MeasureStereoEchoSuppressionDb(aec);
    Assert.True(secondErle > 15.0, $"Expected stereo ERLE > 15 dB after reset, got {secondErle:F2} dB");
  }

  [Fact]
  public void MonoRenderModeConvergesOnSynthetic40MsEcho()
  {
    using var aec = new WebRtcEchoCanceller(renderChannels: 1);
    var erle = MeasureMonoEchoSuppressionDb(aec);
    Assert.True(erle > 15.0, $"Expected mono ERLE > 15 dB, got {erle:F2} dB");
  }

  private static double MeasureStereoEchoSuppressionDb(IEchoCanceller aec)
  {
    const int totalFrames = 500;
    const int delayLeft = 1_920; // 40 ms at 48 kHz
    const int delayRight = 2_160; // 45 ms at 48 kHz
    const int totalSamples = totalFrames * AudioConstants.FrameSamples;

    var farLeft = GenerateModulatedNoise(totalSamples, seed: 0x1234_5678u, modHz: 3.0);
    var farRight = GenerateModulatedNoise(totalSamples, seed: 0x9E37_79B9u, modHz: 4.3);

    var farInterleaved = new float[totalFrames * AudioConstants.RenderFrameSamples];
    var nearEnd = new float[totalSamples];
    for (var i = 0; i < totalSamples; i++)
    {
      farInterleaved[i * 2] = farLeft[i];
      farInterleaved[i * 2 + 1] = farRight[i];

      var echo = 0.0f;
      if (i >= delayLeft)
      {
        echo += farLeft[i - delayLeft] * 0.4f;
      }

      if (i >= delayRight)
      {
        echo += farRight[i - delayRight] * 0.35f;
      }

      nearEnd[i] = echo;
    }

    return EvaluateTailErleDb(aec, farInterleaved, AudioConstants.RenderFrameSamples, nearEnd, totalFrames);
  }

  private static double MeasureMonoEchoSuppressionDb(IEchoCanceller aec)
  {
    const int totalFrames = 500;
    const int delaySamples = 1_920; // 40 ms at 48 kHz
    const int totalSamples = totalFrames * AudioConstants.FrameSamples;

    var farEnd = GenerateModulatedNoise(totalSamples, seed: 0x1234_5678u, modHz: 3.0);
    var nearEnd = new float[totalSamples];
    for (var i = delaySamples; i < totalSamples; i++)
    {
      nearEnd[i] = farEnd[i - delaySamples] * 0.5f;
    }

    return EvaluateTailErleDb(aec, farEnd, AudioConstants.FrameSamples, nearEnd, totalFrames);
  }

  private static float[] GenerateModulatedNoise(int totalSamples, uint seed, double modHz)
  {
    var samples = new float[totalSamples];
    var rng = seed;
    for (var i = 0; i < totalSamples; i++)
    {
      rng ^= rng << 13;
      rng ^= rng >> 17;
      rng ^= rng << 5;
      var white = ((rng & 0x00FF_FFFF) / 8_388_608.0f) - 1.0f;
      var t = i / (double)AudioConstants.SampleRateHz;
      var envelope = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * modHz * t);
      samples[i] = white * (float)(0.4 * envelope);
    }

    return samples;
  }

  private static double EvaluateTailErleDb(
    IEchoCanceller aec,
    float[] renderStream,
    int renderFrameSamples,
    float[] nearEnd,
    int totalFrames)
  {
    var output = new float[AudioConstants.FrameSamples];
    double sumCaptureSq = 0;
    double sumOutputSq = 0;
    long tailCount = 0;

    for (var frame = 0; frame < totalFrames; frame++)
    {
      var renderSlice = renderStream.AsSpan(frame * renderFrameSamples, renderFrameSamples);
      var captureSlice = nearEnd.AsSpan(frame * AudioConstants.FrameSamples, AudioConstants.FrameSamples);

      aec.Process(renderSlice, captureSlice, output);

      for (var s = 0; s < AudioConstants.FrameSamples; s++)
      {
        Assert.True(float.IsFinite(output[s]));
        if (frame >= 300)
        {
          var c = captureSlice[s];
          var o = output[s];
          sumCaptureSq += c * c;
          sumOutputSq += o * o;
          tailCount++;
        }
      }
    }

    var rmsCapture = Math.Sqrt(sumCaptureSq / tailCount);
    var rmsOutput = Math.Sqrt(sumOutputSq / tailCount);
    return 20.0 * Math.Log10(rmsCapture / Math.Max(rmsOutput, 1e-12));
  }
}
