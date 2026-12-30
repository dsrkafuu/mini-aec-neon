using System.IO;

namespace MiniAec.Audio;

internal static class ModelStore
{
  private static readonly EmbeddedFile Dpdfnet2Spec = new(
    ResourceName: "MiniAec.Models.dpdfnet2_48khz_hr.onnx",
    FileName: "dpdfnet2_48khz_hr.onnx",
    ExpectedLength: 10_596_848L,
    ExpectedSha256Hex: "0B399F8A58DC4D70D8CD97541F5C39869406145193B957D00A03B66070944928");

  private static readonly EmbeddedFile Dpdfnet8Spec = new(
    ResourceName: "MiniAec.Models.dpdfnet8_48khz_hr.onnx",
    FileName: "dpdfnet8_48khz_hr.onnx",
    ExpectedLength: 14_857_107L,
    ExpectedSha256Hex: "7B3AFBB260A08FE9AF3D16E3BDA992971BE1E7E951D1DEE7C2D235F5C43F5631");

  private static readonly object ExtractGate = new();
  private static readonly Dictionary<NoiseSuppressionMode, string> VerifiedDefaultPaths = [];

  public static string DefaultDirectory => Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "MiniAec",
    "models");

  public static string EnsureModelFile(NoiseSuppressionMode mode, string? directory = null)
  {
    var spec = GetSpec(mode);
    var useDefaultDir = string.IsNullOrWhiteSpace(directory);
    var targetDir = useDefaultDir ? DefaultDirectory : directory!;

    lock (ExtractGate)
    {
      if (useDefaultDir
        && VerifiedDefaultPaths.TryGetValue(mode, out var cachedPath)
        && spec.HasExpectedLength(cachedPath))
      {
        return cachedPath;
      }

      var targetPath = spec.EnsureExtracted(targetDir);

      if (useDefaultDir)
      {
        VerifiedDefaultPaths[mode] = targetPath;
      }

      return targetPath;
    }
  }

  private static EmbeddedFile GetSpec(NoiseSuppressionMode mode) => mode switch
  {
    NoiseSuppressionMode.Dpdfnet2 => Dpdfnet2Spec,
    NoiseSuppressionMode.Dpdfnet8 => Dpdfnet8Spec,
    _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Noise suppression mode does not use an ONNX model.")
  };
}
