using Microsoft.Win32;
using MiniAec.Tray;
using Xunit;

namespace MiniAec.Tests;

public sealed class StartupManagerTests
{
  private const string Current = @"D:\软件 目录\MiniAec-v1.1.3-win-x64.exe";

  [Theory]
  [InlineData(null, null)]
  [InlineData("", null)]
  [InlineData("MiniAec.exe", null)]
  [InlineData(@"C:\Tools\launcher.exe D:\MiniAec.exe", null)]
  [InlineData("\"C:\\MiniAec.exe\" --manual", null)]
  [InlineData("\"C:\\MiniAec.exe", null)]
  [InlineData("\"C:\\Old Folder\\MiniAec.exe\"", @"C:\Old Folder\MiniAec.exe")]
  [InlineData(@"C:\MiniAec.exe", @"C:\MiniAec.exe")]
  public void ReadsStandaloneExecutablePaths(string? command, string? expected)
  {
    Assert.Equal(expected, StartupManager.ParsePath(command));
  }

  [Fact]
  public void MatchesFullPathIgnoringCase()
  {
    Assert.True(StartupManager.Matches(Current.ToUpperInvariant(), Current));
    Assert.False(StartupManager.Matches(@"C:\MiniAec-v1.1.3-win-x64.exe", Current));
    Assert.False(StartupManager.Matches(null, null));
  }

  [Fact]
  public void MigratesExistingValueWithoutEnablingOrOverwritingCustomCommands()
  {
    var name = $@"Software\MiniAec.Tests-{Guid.NewGuid():N}";
    using var key = Registry.CurrentUser.CreateSubKey(name, writable: true);
    try
    {
      StartupManager.RefreshPath(key, Current);
      Assert.Null(key.GetValue("MiniAec"));

      const string custom = "\"C:\\Old\\MiniAec.exe\" --manual";
      key.SetValue("MiniAec", custom);
      StartupManager.RefreshPath(key, Current);
      Assert.Equal(custom, key.GetValue("MiniAec"));

      key.SetValue("MiniAec", "\"C:\\Old Folder\\MiniAec-v1.1.2-win-x64.exe\"");
      StartupManager.RefreshPath(key, Current);
      Assert.Equal($"\"{Current}\"", key.GetValue("MiniAec"));
      StartupManager.RefreshPath(key, Current);
      Assert.Equal($"\"{Current}\"", key.GetValue("MiniAec"));
    }
    finally
    {
      Registry.CurrentUser.DeleteSubKey(name);
    }
  }

  [Fact]
  public void DetectsAndClearsDisabledStartupApprovedEntries()
  {
    var id = Guid.NewGuid().ToString("N");
    var runSubkey = $@"Software\MiniAec.Tests.Run-{id}";
    var approvedSubkey = $@"Software\MiniAec.Tests.Approved-{id}";
    using var runKey = Registry.CurrentUser.CreateSubKey(runSubkey, writable: true, RegistryOptions.Volatile);
    using var approvedKey = Registry.CurrentUser.CreateSubKey(approvedSubkey, writable: true, RegistryOptions.Volatile);
    try
    {
      runKey.SetValue("MiniAec", $"\"{Current}\"", RegistryValueKind.String);
      Assert.True(StartupManager.IsEnabled(runKey, null, Current));
      Assert.True(StartupManager.IsEnabled(runKey, approvedKey, Current));

      approvedKey.SetValue("MiniAec", new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
      Assert.True(StartupManager.IsEnabled(runKey, approvedKey, Current));

      approvedKey.SetValue("MiniAec", new byte[] { 0x01, 0, 0, 0, 0x37, 0x23, 0x9C, 0x51, 0xD4, 0x8A, 0xDD, 0x01 }, RegistryValueKind.Binary);
      Assert.False(StartupManager.IsEnabled(runKey, approvedKey, Current));

      approvedKey.SetValue("MiniAec", new byte[] { 0x03, 0, 0, 0, 0x74, 0x6E, 0x89, 0xBC, 0xEB, 0x59, 0xDD, 0x01 }, RegistryValueKind.Binary);
      Assert.False(StartupManager.IsEnabled(runKey, approvedKey, Current));

      StartupManager.SetEnabled(runKey, approvedKey, enabled: true, Current);
      Assert.True(StartupManager.IsEnabled(runKey, approvedKey, Current));
      Assert.Null(approvedKey.GetValue("MiniAec"));

      approvedKey.SetValue("MiniAec", new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
      StartupManager.SetEnabled(runKey, approvedKey, enabled: false, Current);
      Assert.Null(runKey.GetValue("MiniAec"));
      Assert.Null(approvedKey.GetValue("MiniAec"));
    }
    finally
    {
      Registry.CurrentUser.DeleteSubKey(runSubkey, throwOnMissingSubKey: false);
      Registry.CurrentUser.DeleteSubKey(approvedSubkey, throwOnMissingSubKey: false);
    }
  }
}
