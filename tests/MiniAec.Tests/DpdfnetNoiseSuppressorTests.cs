using System.IO;
using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class DpdfnetNoiseSuppressorTests : IDisposable
{
  private readonly string _tempRoot = Path.Combine(
    Path.GetTempPath(),
    "mini-aec-neon-model-tests",
    Guid.NewGuid().ToString("N"));

  [Theory]
  [InlineData(NoiseSuppressionMode.Dpdfnet2, "dpdfnet2_48khz_hr.onnx")]
  [InlineData(NoiseSuppressionMode.Dpdfnet8, "dpdfnet8_48khz_hr.onnx")]
  public void ExtractsEmbeddedModelAndRepairsCorruptedCache(NoiseSuppressionMode mode, string expectedFileName)
  {
    var path = ModelStore.EnsureModelFile(mode, _tempRoot);
    Assert.Equal(Path.Combine(_tempRoot, expectedFileName), path);
    Assert.True(File.Exists(path));
    var expectedSize = new FileInfo(path).Length;
    Assert.True(expectedSize > 1_000_000);

    // Corrupt cached file and verify ModelStore detects hash/size mismatch and re-extracts cleanly.
    File.WriteAllBytes(path, [1, 2, 3, 4]);
    var repairedPath = ModelStore.EnsureModelFile(mode, _tempRoot);
    Assert.Equal(path, repairedPath);
    Assert.Equal(expectedSize, new FileInfo(repairedPath).Length);
  }

  [Theory]
  [InlineData(NoiseSuppressionMode.Dpdfnet2)]
  [InlineData(NoiseSuppressionMode.Dpdfnet8)]
  public void Processes48kFramesWithFiniteOutputAndDeterministicReset(NoiseSuppressionMode mode)
  {
    using var denoiser = DpdfnetNoiseSuppressor.Create(mode, _tempRoot);
    var input = new float[AudioConstants.FrameSamples];
    var outputFirstPass = new float[AudioConstants.FrameSamples];
    var outputSecondPass = new float[AudioConstants.FrameSamples];

    for (var i = 0; i < input.Length; i++)
    {
      input[i] = 0.2f * MathF.Sin(2.0f * MathF.PI * 440.0f * i / AudioConstants.SampleRateHz);
    }

    // Frame 0 primes STFT overlap and emits silence.
    denoiser.Process(input, outputFirstPass);
    Assert.All(outputFirstPass, s => Assert.Equal(0.0f, s));

    // Steady-state frames emit finite clamped samples.
    for (var f = 0; f < 10; f++)
    {
      denoiser.Process(input, outputFirstPass);
      Assert.All(outputFirstPass, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));
    }

    // Reset restores clean initial state deterministically.
    denoiser.Reset();
    denoiser.Process(input, outputSecondPass);
    Assert.All(outputSecondPass, s => Assert.Equal(0.0f, s));

    for (var f = 0; f < 10; f++)
    {
      denoiser.Process(input, outputSecondPass);
    }

    for (var i = 0; i < AudioConstants.FrameSamples; i++)
    {
      Assert.Equal(outputFirstPass[i], outputSecondPass[i], precision: 5);
    }
  }

  [Fact]
  public void SteadyStateProcessingAvoidsPerFrameArrayAllocations()
  {
    using var denoiser = DpdfnetNoiseSuppressor.Create(NoiseSuppressionMode.Dpdfnet2, _tempRoot);
    var input = new float[AudioConstants.FrameSamples];
    var output = new float[AudioConstants.FrameSamples];
    for (var i = 0; i < input.Length; i++)
    {
      input[i] = 0.2f * MathF.Sin(2.0f * MathF.PI * 440.0f * i / AudioConstants.SampleRateHz);
    }

    // Prime STFT and JIT on the current thread.
    for (var i = 0; i < 5; i++)
    {
      denoiser.Process(input, output);
    }

    const int frames = 200;
    var allocBefore = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < frames; i++)
    {
      denoiser.Process(input, output);
    }
    var allocAfter = GC.GetAllocatedBytesForCurrentThread();

    var bytesPerFrame = (double)(allocAfter - allocBefore) / frames;
    Assert.True(
      bytesPerFrame < 256.0,
      $"Expected minimal steady-state managed allocations per frame, but observed {bytesPerFrame:F1} bytes/frame.");
    Assert.All(output, s => Assert.True(float.IsFinite(s) && s >= -1.0f && s <= 1.0f));
  }

  public void Dispose()
  {
    if (Directory.Exists(_tempRoot))
    {
      Directory.Delete(_tempRoot, recursive: true);
    }
  }
}
