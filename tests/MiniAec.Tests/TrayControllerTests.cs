using MiniAec.Tray;
using Xunit;

namespace MiniAec.Tests;

public sealed class TrayControllerTests
{
  [Theory]
  [InlineData(ProcessingMode.Bypass, NoiseSuppressionMode.Off, NoiseSuppressionMode.Off)]
  [InlineData(ProcessingMode.Bypass, NoiseSuppressionMode.Dpdfnet2, NoiseSuppressionMode.Off)]
  [InlineData(ProcessingMode.Bypass, NoiseSuppressionMode.Dpdfnet8, NoiseSuppressionMode.Off)]
  [InlineData(ProcessingMode.Aec, NoiseSuppressionMode.Off, NoiseSuppressionMode.Off)]
  [InlineData(ProcessingMode.Aec, NoiseSuppressionMode.Dpdfnet2, NoiseSuppressionMode.Dpdfnet2)]
  [InlineData(ProcessingMode.Aec, NoiseSuppressionMode.Dpdfnet8, NoiseSuppressionMode.Dpdfnet8)]
  public void EffectiveNoiseSuppressionIsOffWhenAecIsDisabled(
    ProcessingMode mode,
    NoiseSuppressionMode configured,
    NoiseSuppressionMode expected)
  {
    Assert.Equal(expected, TrayController.GetEffectiveNoiseSuppression(mode, configured));
  }

  [Theory]
  [InlineData(ProcessingMode.Bypass, NoiseSuppressionMode.Off, "Bypass")]
  [InlineData(ProcessingMode.Bypass, NoiseSuppressionMode.Dpdfnet2, "Bypass")]
  [InlineData(ProcessingMode.Bypass, NoiseSuppressionMode.Dpdfnet8, "Bypass")]
  [InlineData(ProcessingMode.Aec, NoiseSuppressionMode.Off, "AEC3")]
  [InlineData(ProcessingMode.Aec, NoiseSuppressionMode.Dpdfnet2, "AEC3 + DPDFNet2")]
  [InlineData(ProcessingMode.Aec, NoiseSuppressionMode.Dpdfnet8, "AEC3 + DPDFNet8")]
  public void FormatModeTagReflectsAecBoundNoiseSuppression(
    ProcessingMode mode,
    NoiseSuppressionMode configured,
    string expected)
  {
    Assert.Equal(expected, TrayController.FormatModeTag(mode, configured));
  }

  [Fact]
  public void NoiseSuppressionMenuIsDisabledInBypassAndSelectableInAec()
  {
    var bypassMenu = TrayController.BuildNoiseSuppressionMenuItem(
      ProcessingMode.Bypass,
      NoiseSuppressionMode.Dpdfnet2,
      _ => { });

    Assert.False(bypassMenu.Enabled);
    Assert.NotNull(bypassMenu.SubItems);
    Assert.Equal(3, bypassMenu.SubItems.Count);
    Assert.All(bypassMenu.SubItems, item => Assert.False(item.Enabled));
    Assert.True(bypassMenu.SubItems[0].Checked);
    Assert.False(bypassMenu.SubItems[1].Checked);
    Assert.False(bypassMenu.SubItems[2].Checked);

    var selected = new List<NoiseSuppressionMode>();
    var aecMenu = TrayController.BuildNoiseSuppressionMenuItem(
      ProcessingMode.Aec,
      NoiseSuppressionMode.Dpdfnet8,
      selected.Add);

    Assert.True(aecMenu.Enabled);
    Assert.NotNull(aecMenu.SubItems);
    Assert.Equal(3, aecMenu.SubItems.Count);
    Assert.All(aecMenu.SubItems, item => Assert.True(item.Enabled));
    Assert.False(aecMenu.SubItems[0].Checked);
    Assert.False(aecMenu.SubItems[1].Checked);
    Assert.True(aecMenu.SubItems[2].Checked);

    foreach (var item in aecMenu.SubItems)
    {
      item.OnClick?.Invoke();
    }

    Assert.Equal(
      [NoiseSuppressionMode.Off, NoiseSuppressionMode.Dpdfnet2, NoiseSuppressionMode.Dpdfnet8],
      selected);
  }
}
