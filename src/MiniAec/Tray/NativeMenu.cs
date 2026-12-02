using System.Runtime.InteropServices;

namespace MiniAec.Tray;

internal sealed record TrayMenuItem(
  string Text,
  bool Enabled = true,
  bool Checked = false,
  Action? OnClick = null,
  IReadOnlyList<TrayMenuItem>? SubItems = null,
  bool IsSeparator = false)
{
  public static TrayMenuItem Separator() => new(string.Empty, Enabled: false, IsSeparator: true);
}

internal static partial class NativeMenu
{
  private const uint MfString = 0x0000_0000;
  private const uint MfGrayed = 0x0000_0001;
  private const uint MfDisabled = 0x0000_0002;
  private const uint MfChecked = 0x0000_0008;
  private const uint MfPopup = 0x0000_0010;
  private const uint MfSeparator = 0x0000_0800;

  private const uint TpmLeftAlign = 0x0000_0000;
  private const uint TpmRightButton = 0x0000_0002;
  private const uint TpmBottomAlign = 0x0000_0020;
  private const uint TpmReturnCmd = 0x0000_0100;
  private const uint WmNull = 0x0000;

  public static void ShowContextMenu(nint ownerHwnd, int x, int y, IReadOnlyList<TrayMenuItem> items)
  {
    var actions = new Dictionary<uint, Action>();
    uint nextId = 1000;
    var rootMenu = BuildMenu(items, actions, ref nextId);
    if (rootMenu == 0)
    {
      return;
    }

    int selectedCommand;
    try
    {
      SetForegroundWindow(ownerHwnd);
      selectedCommand = TrackPopupMenuEx(
        rootMenu,
        TpmReturnCmd | TpmRightButton | TpmLeftAlign | TpmBottomAlign,
        x,
        y,
        ownerHwnd,
        0);
      PostMessageW(ownerHwnd, WmNull, 0, 0);
    }
    finally
    {
      DestroyMenu(rootMenu);
    }

    if (selectedCommand > 0 && actions.TryGetValue((uint)selectedCommand, out var action))
    {
      action();
    }
  }

  private static nint BuildMenu(
    IReadOnlyList<TrayMenuItem> items,
    Dictionary<uint, Action> actions,
    ref uint nextId)
  {
    var menu = CreatePopupMenu();
    if (menu == 0)
    {
      return 0;
    }

    try
    {
      foreach (var item in items)
      {
        if (item.IsSeparator)
        {
          AppendMenuW(menu, MfSeparator, 0, null);
          continue;
        }

        if (item.SubItems is { Count: > 0 })
        {
          var subMenu = BuildMenu(item.SubItems, actions, ref nextId);
          if (subMenu == 0)
          {
            continue;
          }

          var flags = MfString | MfPopup | (item.Enabled ? 0u : MfGrayed | MfDisabled);
          if (!AppendMenuW(menu, flags, (nuint)subMenu, item.Text))
          {
            DestroyMenu(subMenu);
          }

          continue;
        }

        var id = nextId++;
        if (item.OnClick is not null)
        {
          actions[id] = item.OnClick;
        }

        var itemFlags = MfString
          | (item.Enabled ? 0u : MfGrayed | MfDisabled)
          | (item.Checked ? MfChecked : 0u);
        AppendMenuW(menu, itemFlags, id, item.Text);
      }

      return menu;
    }
    catch
    {
      DestroyMenu(menu);
      throw;
    }
  }

  [LibraryImport("user32.dll", SetLastError = true)]
  private static partial nint CreatePopupMenu();

  [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

  [LibraryImport("user32.dll", SetLastError = true)]
  private static partial int TrackPopupMenuEx(
    nint hMenu,
    uint uFlags,
    int x,
    int y,
    nint hwnd,
    nint lptpm);

  [LibraryImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool DestroyMenu(nint hMenu);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool SetForegroundWindow(nint hWnd);

  [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);
}
