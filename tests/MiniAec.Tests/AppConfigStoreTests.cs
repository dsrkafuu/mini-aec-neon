using System.IO;
using System.Text.Json;
using Xunit;

namespace MiniAec.Tests;

public sealed class AppConfigStoreTests : IDisposable
{
  private readonly string _tempRoot = Path.Combine(
    Path.GetTempPath(),
    "mini-aec-neon-tests",
    Guid.NewGuid().ToString("N"));

  [Fact]
  public void RoundTripsAndIgnoresIncompleteTmpFile()
  {
    var store = new AppConfigStore(Path.Combine(_tempRoot, "config.json"));
    Assert.Null(store.Load());

    var expected = new AppConfig(
      AppConfig.CurrentVersion,
      ProcessingMode.Aec,
      "mic-id",
      MicrophoneFollowsDefault: true,
      "render-id",
      RenderFollowsDefault: false,
      "cable-in",
      "cable-out");

    store.Save(expected);
    File.WriteAllText(store.Path + ".tmp", "{incomplete");

    var loaded = store.Load();
    Assert.Equal(expected, loaded);

    // Save a second time to verify File.Replace branch cleanly overwrites and removes .bak.
    var updated = expected with { Mode = ProcessingMode.Bypass, RenderEndpointId = null };
    store.Save(updated);
    Assert.Equal(updated, store.Load());
    Assert.False(File.Exists(store.Path + ".bak"));
  }

  [Fact]
  public void RejectsUnsupportedVersionUnknownFieldsAndMissingRenderInAecMode()
  {
    var path = Path.Combine(_tempRoot, "config.json");
    var store = new AppConfigStore(path);

    var badVersion = new AppConfig(99, ProcessingMode.Bypass, "mic", false, null, false, "in", "out");
    Assert.Throws<InvalidDataException>(() => store.Save(badVersion));

    var badAec = new AppConfig(1, ProcessingMode.Aec, "mic", false, null, false, "in", "out");
    Assert.Throws<InvalidDataException>(() => store.Save(badAec));

    Directory.CreateDirectory(_tempRoot);
    File.WriteAllText(
      path,
      """
      {
        "version": 1,
        "mode": "Bypass",
        "microphoneEndpointId": "mic",
        "microphoneFollowsDefault": true,
        "renderEndpointId": null,
        "renderFollowsDefault": true,
        "cableInputEndpointId": "in",
        "cableOutputEndpointId": "out",
        "unexpectedAudioContent": "forbidden"
      }
      """);

    Assert.Throws<JsonException>(() => store.Load());
  }

  [Fact]
  public void LoadsLegacyConfigWithoutNoiseSuppressionAsOffAndRoundTripsModes()
  {
    var path = Path.Combine(_tempRoot, "config.json");
    var store = new AppConfigStore(path);
    Directory.CreateDirectory(_tempRoot);

    File.WriteAllText(
      path,
      """
      {
        "version": 1,
        "mode": "Aec",
        "microphoneEndpointId": "mic-1",
        "microphoneFollowsDefault": true,
        "renderEndpointId": "render-1",
        "renderFollowsDefault": false,
        "cableInputEndpointId": "in-1",
        "cableOutputEndpointId": "out-1"
      }
      """);

    var loaded = store.Load();
    Assert.NotNull(loaded);
    Assert.Equal(NoiseSuppressionMode.Off, loaded.NoiseSuppression);
    Assert.False(loaded.DiagnosticLogging);

    var dpdf2 = loaded with { NoiseSuppression = NoiseSuppressionMode.Dpdfnet2, DiagnosticLogging = true };
    store.Save(dpdf2);
    Assert.Equal(dpdf2, store.Load());

    var dpdf8 = loaded with { NoiseSuppression = NoiseSuppressionMode.Dpdfnet8, DiagnosticLogging = false };
    store.Save(dpdf8);
    Assert.Equal(dpdf8, store.Load());

    var badNs = loaded with { NoiseSuppression = (NoiseSuppressionMode)99 };
    Assert.Throws<InvalidDataException>(() => store.Save(badNs));
  }

  public void Dispose()
  {
    if (Directory.Exists(_tempRoot))
    {
      Directory.Delete(_tempRoot, recursive: true);
    }
  }
}
