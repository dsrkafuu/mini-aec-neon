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
}
