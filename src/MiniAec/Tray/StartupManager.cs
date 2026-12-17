using Microsoft.Win32;

namespace MiniAec.Tray;

internal static class StartupManager
{
  private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
  private const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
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

  internal static bool IsApproved(RegistryKey? approvedKey) =>
    approvedKey?.GetValue(ValueName) is not byte[] data || data.Length == 0 || (data[0] & 1) == 0;

  internal static bool IsEnabled(RegistryKey? runKey, RegistryKey? approvedKey, string? executable) =>
    Matches(ReadPath(runKey), executable) && IsApproved(approvedKey);

  public static bool IsEnabled()
  {
    try
    {
      using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath);
      using var approvedKey = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath);
      return IsEnabled(runKey, approvedKey, Environment.ProcessPath);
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
    using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
    using var approvedKey = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: true);
    var executable = enabled
      ? Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path.")
      : string.Empty;
    SetEnabled(runKey, approvedKey, enabled, executable);
  }

  internal static void SetEnabled(RegistryKey runKey, RegistryKey? approvedKey, bool enabled, string executable)
  {
    if (enabled)
    {
      runKey.SetValue(ValueName, $"\"{executable}\"", RegistryValueKind.String);
      if (!IsApproved(approvedKey))
        approvedKey!.DeleteValue(ValueName, throwOnMissingValue: false);
    }
    else
    {
      runKey.DeleteValue(ValueName, throwOnMissingValue: false);
      approvedKey?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
  }
}
