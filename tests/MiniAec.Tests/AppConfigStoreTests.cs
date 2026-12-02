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

  public void Dispose()
  {
    if (Directory.Exists(_tempRoot))
    {
      Directory.Delete(_tempRoot, recursive: true);
    }
  }
}
