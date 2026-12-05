using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MiniAec;

public enum ProcessingMode
{
  Bypass,
  Aec
}

public enum NoiseSuppressionMode
{
  Off,
  Dpdfnet2,
  Dpdfnet8
}

public sealed record AppConfig(
  int Version,
  ProcessingMode Mode,
  string MicrophoneEndpointId,
  bool MicrophoneFollowsDefault,
  string? RenderEndpointId,
  bool RenderFollowsDefault,
  string CableInputEndpointId,
  string CableOutputEndpointId,
  NoiseSuppressionMode NoiseSuppression = NoiseSuppressionMode.Off,
  bool DiagnosticLogging = false)
{
  public const int CurrentVersion = 1;

  public void Validate()
  {
    if (Version != CurrentVersion)
    {
      throw new InvalidDataException($"Unsupported configuration version: {Version}");
    }

    if (!Enum.IsDefined(Mode))
    {
      throw new InvalidDataException($"Unsupported processing mode: {Mode}");
    }

    if (!Enum.IsDefined(NoiseSuppression))
    {
      throw new InvalidDataException($"Unsupported noise suppression mode: {NoiseSuppression}");
    }

    if (string.IsNullOrWhiteSpace(MicrophoneEndpointId))
    {
      throw new InvalidDataException("Microphone endpoint ID must not be empty.");
    }

    if (string.IsNullOrWhiteSpace(CableInputEndpointId))
    {
      throw new InvalidDataException("CABLE Input endpoint ID must not be empty.");
    }

    if (string.IsNullOrWhiteSpace(CableOutputEndpointId))
    {
      throw new InvalidDataException("CABLE Output endpoint ID must not be empty.");
    }

    if (RenderEndpointId is not null && string.IsNullOrWhiteSpace(RenderEndpointId))
    {
      throw new InvalidDataException("Render endpoint ID must not be whitespace.");
    }

    if (Mode == ProcessingMode.Aec && string.IsNullOrWhiteSpace(RenderEndpointId))
    {
      throw new InvalidDataException("AEC mode requires a physical render endpoint ID.");
    }
  }
}

public sealed class AppConfigStore
{
  private static readonly JsonSerializerOptions SerializerOptions = new()
  {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter() },
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
  };

  public string Path { get; }

  public AppConfigStore(string? path = null)
  {
    Path = string.IsNullOrWhiteSpace(path)
      ? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MiniAec",
        "config.json")
      : path;
  }

  public AppConfig? Load()
  {
    if (!File.Exists(Path))
    {
      return null;
    }

    var json = File.ReadAllBytes(Path);
    var config = JsonSerializer.Deserialize<AppConfig>(json, SerializerOptions)
      ?? throw new InvalidDataException("Configuration JSON deserialized to null.");
    config.Validate();
    return config;
  }

  public void Save(AppConfig config)
  {
    ArgumentNullException.ThrowIfNull(config);
    config.Validate();

    var directory = System.IO.Path.GetDirectoryName(Path);
    if (string.IsNullOrEmpty(directory))
    {
      throw new IOException("Configuration path has no parent directory.");
    }

    Directory.CreateDirectory(directory);
    var tempPath = Path + ".tmp";
    var backupPath = Path + ".bak";
    var bytes = JsonSerializer.SerializeToUtf8Bytes(config, SerializerOptions);
    File.WriteAllBytes(tempPath, bytes);

    if (File.Exists(Path))
    {
      File.Replace(tempPath, Path, backupPath, ignoreMetadataErrors: true);
      if (File.Exists(backupPath))
      {
        File.Delete(backupPath);
      }
    }
    else
    {
      File.Move(tempPath, Path, overwrite: true);
    }
  }
}
