using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class DeviceCatalogTests
{
  [Fact]
  public void ExcludesVbAudioFromPhysicalListsAndPairsByFamily()
  {
    var mic = new AudioEndpointInfo("mic-1", "Microphone (K7)", "K7", true);
    var speaker = new AudioEndpointInfo("spk-1", "Speakers (Realtek)", "Realtek(R) Audio", true);
    var cableIn = new AudioEndpointInfo("cable-in", "CABLE Input (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);
    var cableOut = new AudioEndpointInfo("cable-out", "CABLE Output (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);

    var inventory = DeviceCatalog.BuildInventory(
      [mic, cableOut],
      [speaker, cableIn],
      defaultCapture: cableOut,
      defaultRender: cableIn);

    Assert.Null(inventory.DefaultMicrophone);
    Assert.Null(inventory.DefaultRender);
    Assert.Single(inventory.Microphones, mic);
    Assert.Single(inventory.Renders, speaker);

    var pair = Assert.Single(inventory.CablePairs);
    Assert.Equal(cableIn, pair.Playback);
    Assert.Equal(cableOut, pair.Recording);
    Assert.Equal("VB-Audio Virtual Cable", pair.FamilyName);
  }

  [Fact]
  public void RejectsFeedbackLoopsAndInvalidSelections()
  {
    var mic = new AudioEndpointInfo("mic-1", "Microphone (K7)", "K7", true);
    var speaker = new AudioEndpointInfo("spk-1", "Speakers (Realtek)", "Realtek(R) Audio", true);
    var cableIn = new AudioEndpointInfo("cable-in", "CABLE Input (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);
    var cableOut = new AudioEndpointInfo("cable-out", "CABLE Output (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);

    var inventory = DeviceCatalog.BuildInventory([mic, cableOut], [speaker, cableIn], mic, speaker);

    Assert.Null(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Bypass, "mic-1", null, "cable-in", "cable-out"));
    Assert.Null(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Aec, "mic-1", "spk-1", "cable-in", "cable-out"));

    Assert.NotNull(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Bypass, "cable-out", null, "cable-in", "cable-out"));
    Assert.NotNull(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Aec, "mic-1", "cable-in", "cable-in", "cable-out"));
    Assert.NotNull(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Aec, "mic-1", null, "cable-in", "cable-out"));
    Assert.NotNull(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Bypass, "missing-mic", null, "cable-in", "cable-out"));
    Assert.NotNull(DeviceCatalog.ValidateSelection(inventory, ProcessingMode.Bypass, "mic-1", null, "cable-in", "wrong-out"));
  }

  [Fact]
  public void PrioritizesStandardCableInputOver16chVariant()
  {
    var cableIn16 = new AudioEndpointInfo("cable-in-16", "CABLE In 16ch (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);
    var cableInStd = new AudioEndpointInfo("cable-in-std", "CABLE Input (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);
    var cableOut = new AudioEndpointInfo("cable-out", "CABLE Output (VB-Audio Virtual Cable)", "VB-Audio Virtual Cable", true);

    var pairs = DeviceCatalog.PairVbCableEndpoints([cableIn16, cableInStd], [cableOut]);

    Assert.Equal(2, pairs.Count);
    Assert.Equal(cableInStd, pairs[0].Playback);
    Assert.Equal(cableIn16, pairs[1].Playback);
  }

  [Fact]
  public void ResolvesMigratedEndpointOnlyOnUniqueReplacedIdMatch()
  {
    var k7 = new AudioEndpointInfo(
      "{0.0.1.00000000}.{new-k7}",
      "Microphone (K7)",
      "K7",
      true,
      ["{0.0.1.00000000}.{old-k7-a}", "{0.0.1.00000000}.{old-k7-b}"]);
    var other = new AudioEndpointInfo(
      "{0.0.1.00000000}.{other}",
      "Microphone (Other)",
      "Other",
      true,
      ["{0.0.1.00000000}.{shared-old}"]);
    var ambiguous = new AudioEndpointInfo(
      "{0.0.1.00000000}.{ambiguous}",
      "Microphone (Ambiguous)",
      "Ambiguous",
      true,
      ["{0.0.1.00000000}.{shared-old}"]);

    Assert.True(DeviceCatalog.TryResolveMigratedEndpoint([k7, other], "{0.0.1.00000000}.{OLD-K7-B}", out var resolved));
    Assert.Equal(k7, resolved);

    Assert.False(DeviceCatalog.TryResolveMigratedEndpoint([k7, other], k7.Id, out var alreadyActive));
    Assert.Null(alreadyActive);

    Assert.False(DeviceCatalog.TryResolveMigratedEndpoint([k7, other], "{0.0.1.00000000}.{missing}", out var missing));
    Assert.Null(missing);

    Assert.False(DeviceCatalog.TryResolveMigratedEndpoint([other, ambiguous], "{0.0.1.00000000}.{shared-old}", out var conflict));
    Assert.Null(conflict);
  }

  [Fact]
  public void ResolvesMigratedCablePairWhenEndpointsChangeIds()
  {
    var cableIn = new AudioEndpointInfo(
      "cable-in-new",
      "CABLE Input (VB-Audio Virtual Cable)",
      "VB-Audio Virtual Cable",
      true,
      ["cable-in-old"]);
    var cableOut = new AudioEndpointInfo(
      "cable-out-new",
      "CABLE Output (VB-Audio Virtual Cable)",
      "VB-Audio Virtual Cable",
      true,
      ["cable-out-old"]);

    var pairs = DeviceCatalog.PairVbCableEndpoints([cableIn], [cableOut]);

    Assert.True(DeviceCatalog.TryResolveMigratedCablePair(pairs, "cable-in-old", "cable-out-old", out var bothMigrated));
    Assert.Equal(pairs[0], bothMigrated);

    Assert.True(DeviceCatalog.TryResolveMigratedCablePair(pairs, "cable-in-old", "cable-out-new", out var oneMigrated));
    Assert.Equal(pairs[0], oneMigrated);

    Assert.False(DeviceCatalog.TryResolveMigratedCablePair(pairs, "cable-in-new", "cable-out-new", out var unchanged));
    Assert.Null(unchanged);

    Assert.False(DeviceCatalog.TryResolveMigratedCablePair(pairs, "cable-in-unknown", "cable-out-old", out var mismatch));
    Assert.Null(mismatch);
  }

  [Fact]
  public void BuildInventoryMatchesDefaultsFromActivePhysicalLists()
  {
    var mic = new AudioEndpointInfo("mic-1", "Microphone (K7)", "K7", true, ["mic-0"]);
    var staleDefault = new AudioEndpointInfo("mic-absent", "Microphone (Ghost)", "Ghost", true);

    var inventory = DeviceCatalog.BuildInventory(
      [mic],
      [],
      defaultCapture: staleDefault,
      defaultRender: null);

    Assert.Null(inventory.DefaultMicrophone);

    var matched = DeviceCatalog.BuildInventory(
      [mic],
      [],
      defaultCapture: new AudioEndpointInfo("mic-1", "Microphone (K7)", "K7", true),
      defaultRender: null);

    Assert.Equal(mic, matched.DefaultMicrophone);
  }
}
