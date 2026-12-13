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
}
