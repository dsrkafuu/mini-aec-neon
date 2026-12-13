using Microsoft.Win32;

namespace MiniAec.Tray;

internal static class StartupManager
{
  private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
  private const string ValueName = "MiniAec";

  private static string? ReadPath(RegistryKey? key) =>
    ParsePath(key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);

  // Only migrate the single executable command written by this app.
  internal static string? ParsePath(string? command)
  {
    if (string.IsNullOrWhiteSpace(command)) return null;
    var path = command.Trim();
    if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
      path = path[1..^1];
    else if (path.Any(char.IsWhiteSpace))
      return null;

    return !path.Contains('"') && Path.IsPathFullyQualified(path)
      && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
  }

  internal static bool Matches(string? path, string? executable) =>
    path is not null && string.Equals(path, executable, StringComparison.OrdinalIgnoreCase);

  public static bool IsEnabled()
  {
    try
    {
      using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
      return Matches(ReadPath(key), Environment.ProcessPath);
    }
    catch
    {
      return false;
    }
  }

  public static void RefreshPath()
  {
    if (Environment.ProcessPath is not { } executable) return;
    using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
    if (key is not null) RefreshPath(key, executable);
  }

  internal static void RefreshPath(RegistryKey key, string executable)
  {
    var path = ReadPath(key);
    if (path is not null && !Matches(path, executable) && key.GetValueKind(ValueName) == RegistryValueKind.String)
      key.SetValue(ValueName, $"\"{executable}\"", RegistryValueKind.String);
  }

  public static void SetEnabled(bool enabled)
  {
    using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
    if (enabled)
    {
      var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path.");
      key.SetValue(ValueName, $"\"{executable}\"", RegistryValueKind.String);
    }
    else
    {
      key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
  }
}
