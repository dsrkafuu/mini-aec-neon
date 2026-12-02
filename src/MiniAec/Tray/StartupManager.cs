using Microsoft.Win32;

namespace MiniAec.Tray;

internal static class StartupManager
{
  private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
  private const string ValueName = "MiniAec";

  public static bool IsEnabled()
  {
    try
    {
      using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
      return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
    }
    catch
    {
      return false;
    }
  }

  public static void SetEnabled(bool enabled)
  {
    using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
      ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
    if (key is null)
    {
      return;
    }

    if (enabled)
    {
      var exePath = Environment.ProcessPath;
      if (!string.IsNullOrWhiteSpace(exePath))
      {
        key.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
      }
    }
    else
    {
      key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
  }
}
