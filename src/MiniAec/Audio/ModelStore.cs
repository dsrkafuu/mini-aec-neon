using System.IO;
using System.Security.Cryptography;

namespace MiniAec.Audio;

internal static class ModelStore
{
  private sealed record ModelSpec(
    string ResourceName,
    string FileName,
    long ExpectedLength,
    string ExpectedSha256Hex);

  private static readonly ModelSpec Dpdfnet2Spec = new(
    ResourceName: "MiniAec.Models.dpdfnet2_48khz_hr.onnx",
    FileName: "dpdfnet2_48khz_hr.onnx",
    ExpectedLength: 10_596_848L,
    ExpectedSha256Hex: "0B399F8A58DC4D70D8CD97541F5C39869406145193B957D00A03B66070944928");

  private static readonly ModelSpec Dpdfnet8Spec = new(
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
        && HasExpectedLength(cachedPath, spec.ExpectedLength))
      {
        return cachedPath;
      }

      var targetPath = Path.Combine(targetDir, spec.FileName);
      if (IsValidModelFile(targetPath, spec))
      {
        if (useDefaultDir)
        {
          VerifiedDefaultPaths[mode] = targetPath;
        }

        return targetPath;
      }

      Directory.CreateDirectory(targetDir);
      var tempPath = Path.Combine(targetDir, $"{spec.FileName}.{Guid.NewGuid():N}.tmp");
      try
      {
        using var resource = typeof(ModelStore).Assembly.GetManifestResourceStream(spec.ResourceName)
          ?? throw new InvalidOperationException($"Embedded model resource '{spec.ResourceName}' was not found.");

        using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81_920))
        {
          resource.CopyTo(output);
        }

        if (!IsValidModelFile(tempPath, spec))
        {
          throw new InvalidDataException($"Extracted model '{spec.FileName}' failed integrity verification.");
        }

        File.Move(tempPath, targetPath, overwrite: true);
      }
      catch
      {
        TryDeleteFile(tempPath);
        throw;
      }

      if (useDefaultDir)
      {
        VerifiedDefaultPaths[mode] = targetPath;
      }

      return targetPath;
    }
  }

  private static ModelSpec GetSpec(NoiseSuppressionMode mode) => mode switch
  {
    NoiseSuppressionMode.Dpdfnet2 => Dpdfnet2Spec,
    NoiseSuppressionMode.Dpdfnet8 => Dpdfnet8Spec,
    _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Noise suppression mode does not use an ONNX model.")
  };

  private static bool HasExpectedLength(string path, long expectedLength)
  {
    if (!File.Exists(path))
    {
      return false;
    }

    return new FileInfo(path).Length == expectedLength;
  }

  private static bool IsValidModelFile(string path, ModelSpec spec)
  {
    if (!HasExpectedLength(path, spec.ExpectedLength))
    {
      return false;
    }

    using var stream = File.OpenRead(path);
    var hash = SHA256.HashData(stream);
    var hex = Convert.ToHexString(hash);
    return string.Equals(hex, spec.ExpectedSha256Hex, StringComparison.OrdinalIgnoreCase);
  }

  private static void TryDeleteFile(string path)
  {
    try
    {
      if (File.Exists(path))
      {
        File.Delete(path);
      }
    }
    catch
    {
      // Ignore best-effort temp file cleanup failures.
    }
  }
}
