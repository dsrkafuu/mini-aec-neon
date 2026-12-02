using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class WebRtcEchoCancellerTests
{
  [Fact]
  public void ConvergesOnSynthetic40MsEchoAndSupportsReset()
  {
    using var aec = new WebRtcEchoCanceller();
    var firstErle = MeasureEchoSuppressionDb(aec);
    Assert.True(firstErle > 15.0, $"Expected ERLE > 15 dB, got {firstErle:F2} dB");

    aec.Reset();
    var secondErle = MeasureEchoSuppressionDb(aec);
    Assert.True(secondErle > 15.0, $"Expected ERLE > 15 dB after reset, got {secondErle:F2} dB");
  }

  private static double MeasureEchoSuppressionDb(IEchoCanceller aec)
  {
    const int totalFrames = 500;
    const int delaySamples = 1_920; // 40 ms at 48 kHz
    const int totalSamples = totalFrames * AudioConstants.FrameSamples;

    var farEnd = new float[totalSamples];
    uint rng = 0x1234_5678;
    for (var i = 0; i < totalSamples; i++)
    {
      rng ^= rng << 13;
      rng ^= rng >> 17;
      rng ^= rng << 5;
      var white = ((rng & 0x00FF_FFFF) / 8_388_608.0f) - 1.0f;
      var t = i / (double)AudioConstants.SampleRateHz;
      var envelope = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 3.0 * t);
      farEnd[i] = white * (float)(0.4 * envelope);
    }

    var nearEnd = new float[totalSamples];
    for (var i = delaySamples; i < totalSamples; i++)
    {
      nearEnd[i] = farEnd[i - delaySamples] * 0.5f;
    }

    var output = new float[AudioConstants.FrameSamples];
    double sumCaptureSq = 0;
    double sumOutputSq = 0;
    long tailCount = 0;

    for (var frame = 0; frame < totalFrames; frame++)
    {
      var offset = frame * AudioConstants.FrameSamples;
      var renderSlice = farEnd.AsSpan(offset, AudioConstants.FrameSamples);
      var captureSlice = nearEnd.AsSpan(offset, AudioConstants.FrameSamples);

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
