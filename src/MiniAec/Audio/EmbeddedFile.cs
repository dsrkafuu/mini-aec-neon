using System.Security.Cryptography;

namespace MiniAec.Audio;

internal sealed record EmbeddedFile(
  string ResourceName,
  string FileName,
  long ExpectedLength,
  string ExpectedSha256Hex)
{
  public bool HasExpectedLength(string path) =>
    File.Exists(path) && new FileInfo(path).Length == ExpectedLength;

  private bool IsValid(string path)
  {
    if (!HasExpectedLength(path)) return false;
    using var stream = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(stream)) == ExpectedSha256Hex;
  }

  public string EnsureExtracted(string directory)
  {
    var path = Path.Combine(directory, FileName);
    if (IsValid(path)) return path;

    Directory.CreateDirectory(directory);
    var tempPath = Path.Combine(directory, $"{FileName}.{Guid.NewGuid():N}.tmp");
    try
    {
      using var resource = typeof(EmbeddedFile).Assembly.GetManifestResourceStream(ResourceName)
        ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
      using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
      {
        resource.CopyTo(output);
      }

      if (!IsValid(tempPath))
        throw new InvalidDataException($"Extracted file '{FileName}' failed integrity verification.");

      File.Move(tempPath, path, overwrite: true);
      return path;
    }
    catch
    {
      try { File.Delete(tempPath); }
      catch { /* Preserve the extraction error. */ }
      throw;
    }
  }
}
