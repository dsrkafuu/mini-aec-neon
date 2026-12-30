using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MiniAec.Audio;

internal static class NativeLibraries
{
  private static readonly HashSet<string> Loaded = [];

  public static void Load(string fileName)
  {
    lock (Loaded)
    {
      if (Loaded.Contains(fileName)) return;

      var resourceName = $"MiniAec.Native.{fileName}";
      using var stream = typeof(NativeLibraries).Assembly.GetManifestResourceStream(resourceName)
        ?? throw new InvalidOperationException($"Embedded library '{fileName}' was not found.");
      var file = new EmbeddedFile(resourceName, fileName, stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
      var directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniAec", "native");

      // Keep the verified module loaded for the process lifetime, including across pipeline restarts.
      NativeLibrary.Load(file.EnsureExtracted(directory));
      Loaded.Add(fileName);
    }
  }
}
