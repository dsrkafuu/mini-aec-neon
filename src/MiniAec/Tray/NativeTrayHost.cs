using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MiniAec.Tray;

internal sealed partial class NativeTrayHost : IDisposable
{
  private const string WindowClassName = "MiniAecNativeTrayHostWindow";
  private const string LightIconResource = "MiniAec.Assets.icon.ico";
  private const string DarkIconResource = "MiniAec.Assets.tray-dark.ico";

  private const uint WmTimer = 0x0113;
  private const uint WmSettingChange = 0x001A;
  private const uint WmDpiChanged = 0x02E0;
  private const uint WmApp = 0x8000;
  private const uint WmAppTray = WmApp + 1;
  private const uint WmAppInvoke = WmApp + 2;
  private const uint WmContextMenu = 0x007B;

  private const uint NimAdd = 0x0000_0000;
  private const uint NimModify = 0x0000_0001;
  private const uint NimDelete = 0x0000_0002;
  private const uint NimSetVersion = 0x0000_0004;
  private const uint NotifyIconVersion4 = 4;

  private const uint NifMessage = 0x0000_0001;
  private const uint NifIcon = 0x0000_0002;
  private const uint NifTip = 0x0000_0004;
  private const uint NifShowTip = 0x0000_0080;

  private const uint SmCxSmIcon = 49;
  private const nuint TimerDebounceId = 1;
  private const uint TrayIconId = 1;

  private delegate nint WndProcDelegate(nint hWnd, uint msg, nuint wParam, nint lParam);

  private readonly Func<IReadOnlyList<TrayMenuItem>> _buildMenu;
  private readonly Action _onDebounceElapsed;
  private readonly ConcurrentQueue<Action> _pendingActions = new();
  private readonly WndProcDelegate _wndProc;
  private readonly uint _taskbarCreatedMessage;
  private readonly nint _hInstance;
  private readonly int _uiThreadId;

  private nint _hwnd;
  private nint _currentIcon;
  private string _tooltip = "MiniAEC Neon";
  private bool _menuOpen;
  private bool _disposed;

  public NativeTrayHost(Func<IReadOnlyList<TrayMenuItem>> buildMenu, Action onDebounceElapsed)
  {
    _buildMenu = buildMenu;
    _onDebounceElapsed = onDebounceElapsed;
    _wndProc = WndProc;
    _hInstance = GetModuleHandleW(null);
    _uiThreadId = Environment.CurrentManagedThreadId;
    _taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");

    EnableNativeMenuTheme();
    CreateHostWindow();
    AddOrResetTrayIcon();
  }

  public void RunMessageLoop()
  {
    while (GetMessageW(out var msg, 0, 0, 0) > 0)
    {
      TranslateMessage(in msg);
      DispatchMessageW(in msg);
    }
  }

  public void BeginInvoke(Action action)
  {
    if (_disposed || _hwnd == 0)
    {
      return;
    }

    _pendingActions.Enqueue(action);
    PostMessageW(_hwnd, WmAppInvoke, 0, 0);
  }

  public void ScheduleDebounce(int delayMs)
  {
    if (_disposed || _hwnd == 0)
    {
      return;
    }

    SetTimer(_hwnd, TimerDebounceId, (uint)Math.Max(1, delayMs), 0);
  }

  public void UpdateTooltip(string tooltip)
  {
    _tooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
    if (_disposed || _hwnd == 0)
    {
      return;
    }

    ModifyTrayIcon(includeIcon: false, includeTip: true);
  }

  public void RequestExit()
  {
    if (Environment.CurrentManagedThreadId == _uiThreadId)
    {
      PostQuitMessage(0);
    }
    else
    {
      BeginInvoke(() => PostQuitMessage(0));
    }
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    if (_hwnd != 0)
    {
      KillTimer(_hwnd, TimerDebounceId);
      DeleteTrayIcon();
      DestroyWindow(_hwnd);
      _hwnd = 0;
    }

    if (_currentIcon != 0)
    {
      IcoFrameLoader.DestroyIcon(_currentIcon);
      _currentIcon = 0;
    }

    UnregisterClassW(WindowClassName, _hInstance);
  }

  private unsafe void CreateHostWindow()
  {
    fixed (char* classNamePtr = WindowClassName)
    {
      var wndClass = new WndClassExW
      {
        cbSize = (uint)sizeof(WndClassExW),
        lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
        hInstance = _hInstance,
        lpszClassName = (nint)classNamePtr
      };

      if (RegisterClassExW(in wndClass) == 0)
      {
        throw new Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassExW failed.");
      }
    }

    _hwnd = CreateWindowExW(
      0,
      WindowClassName,
      "MiniAEC Neon",
      0,
      0,
      0,
      0,
      0,
      0,
      0,
      _hInstance,
      0);
    if (_hwnd == 0)
    {
      UnregisterClassW(WindowClassName, _hInstance);
      throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW failed.");
    }
  }

  private void AddOrResetTrayIcon()
  {
    ReloadTrayIconHandle();
    var data = CreateNotifyIconData(NifMessage | NifIcon | NifTip | NifShowTip, _currentIcon, _tooltip);
    if (!ShellNotifyIconW(NimAdd, in data))
    {
      throw new Win32Exception(Marshal.GetLastWin32Error(), "Shell_NotifyIconW(NIM_ADD) failed.");
    }

    data.uTimeoutOrVersion = NotifyIconVersion4;
    ShellNotifyIconW(NimSetVersion, in data);
  }

  private void ModifyTrayIcon(bool includeIcon, bool includeTip)
  {
    uint flags = NifShowTip;
    if (includeIcon) flags |= NifIcon;
    if (includeTip) flags |= NifTip;

    var data = CreateNotifyIconData(flags, includeIcon ? _currentIcon : 0, includeTip ? _tooltip : null);
    ShellNotifyIconW(NimModify, in data);
  }

  private void DeleteTrayIcon()
  {
    var data = CreateNotifyIconData(0, 0, null);
    ShellNotifyIconW(NimDelete, in data);
  }

  private unsafe NotifyIconDataW CreateNotifyIconData(uint flags, nint iconHandle, string? tip)
  {
    var data = new NotifyIconDataW
    {
      cbSize = (uint)sizeof(NotifyIconDataW),
      hWnd = _hwnd,
      uID = TrayIconId,
      uFlags = flags,
      uCallbackMessage = WmAppTray,
      hIcon = iconHandle
    };

    if (!string.IsNullOrEmpty(tip))
    {
      var count = Math.Min(tip.Length, 127);
      for (var i = 0; i < count; i++)
      {
        data.szTip[i] = tip[i];
      }
      data.szTip[count] = '\0';
    }

    return data;
  }

  private void ReloadTrayIconHandle()
  {
    var dpi = _hwnd != 0 ? GetDpiForWindow(_hwnd) : 0u;
    if (dpi == 0)
    {
      dpi = GetDpiForSystem();
    }
    if (dpi == 0)
    {
      dpi = 96;
    }

    var pixelSize = GetSystemMetricsForDpi(SmCxSmIcon, dpi);
    if (pixelSize <= 0)
    {
      pixelSize = (int)Math.Round(16.0 * dpi / 96.0);
    }

    var resourceName = IsTaskbarLightTheme() ? LightIconResource : DarkIconResource;
    var nextIcon = IcoFrameLoader.LoadEmbeddedIcon(resourceName, pixelSize);
    var oldIcon = _currentIcon;
    _currentIcon = nextIcon;
    if (oldIcon != 0)
    {
      IcoFrameLoader.DestroyIcon(oldIcon);
    }
  }

  private static bool IsTaskbarLightTheme()
  {
    try
    {
      using var key = Registry.CurrentUser.OpenSubKey(
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        writable: false);
      return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
    }
    catch
    {
      return false;
    }
  }

  private static unsafe void EnableNativeMenuTheme()
  {
    if (!NativeLibrary.TryLoad("uxtheme.dll", out var uxtheme))
    {
      return;
    }

    var setPreferredAppModePtr = GetProcAddressByOrdinal(uxtheme, 135);
    if (setPreferredAppModePtr != 0)
    {
      var setPreferredAppMode = (delegate* unmanaged[Stdcall]<int, int>)setPreferredAppModePtr;
      setPreferredAppMode(1); // AllowDark: automatically follows Windows light/dark theme
    }

    FlushUxThemeMenus(uxtheme);
  }

  private static unsafe void RefreshNativeMenuTheme()
  {
    if (NativeLibrary.TryLoad("uxtheme.dll", out var uxtheme))
    {
      FlushUxThemeMenus(uxtheme);
    }
  }

  private static unsafe void FlushUxThemeMenus(nint uxtheme)
  {
    var flushMenuThemesPtr = GetProcAddressByOrdinal(uxtheme, 136);
    if (flushMenuThemesPtr != 0)
    {
      var flushMenuThemes = (delegate* unmanaged[Stdcall]<void>)flushMenuThemesPtr;
      flushMenuThemes();
    }
  }

  private nint WndProc(nint hWnd, uint msg, nuint wParam, nint lParam)
  {
    if (_taskbarCreatedMessage != 0 && msg == _taskbarCreatedMessage)
    {
      AddOrResetTrayIcon();
      return 0;
    }

    switch (msg)
    {
      case WmAppTray:
        var trayEvent = (uint)(lParam.ToInt64() & 0xFFFF);
        if (trayEvent == WmContextMenu && !_menuOpen)
        {
          _menuOpen = true;
          try
          {
            GetCursorPos(out var pt);
            var items = _buildMenu();
            NativeMenu.ShowContextMenu(hWnd, pt.X, pt.Y, items);
          }
          finally
          {
            _menuOpen = false;
          }
        }
        return 0;

      case WmAppInvoke:
        while (_pendingActions.TryDequeue(out var action))
        {
          action();
        }
        return 0;

      case WmTimer:
        if (wParam == TimerDebounceId)
        {
          KillTimer(hWnd, TimerDebounceId);
          _onDebounceElapsed();
        }
        return 0;

      case WmSettingChange:
      case WmDpiChanged:
        RefreshNativeMenuTheme();
        ReloadTrayIconHandle();
        ModifyTrayIcon(includeIcon: true, includeTip: false);
        return 0;

      default:
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct Point
  {
    public int X;
    public int Y;
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct Msg
  {
    public nint hwnd;
    public uint message;
    public nuint wParam;
    public nint lParam;
    public uint time;
    public Point pt;
    public uint lPrivate;
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct WndClassExW
  {
    public uint cbSize;
    public uint style;
    public nint lpfnWndProc;
    public int cbClsExtra;
    public int cbWndExtra;
    public nint hInstance;
    public nint hIcon;
    public nint hCursor;
    public nint hbrBackground;
    public nint lpszMenuName;
    public nint lpszClassName;
    public nint hIconSm;
  }

  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  private unsafe struct NotifyIconDataW
  {
    public uint cbSize;
    public nint hWnd;
    public uint uID;
    public uint uFlags;
    public uint uCallbackMessage;
    public nint hIcon;
    public fixed char szTip[128];
    public uint dwState;
    public uint dwStateMask;
    public fixed char szInfo[256];
    public uint uTimeoutOrVersion;
    public fixed char szInfoTitle[64];
    public uint dwInfoFlags;
    public Guid guidItem;
    public nint hBalloonIcon;
  }

  [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
  private static partial nint GetModuleHandleW(string? lpModuleName);

  [LibraryImport("kernel32.dll", EntryPoint = "GetProcAddress")]
  private static partial nint GetProcAddressByOrdinal(nint hModule, nint ordinal);

  [LibraryImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true)]
  private static partial ushort RegisterClassExW(in WndClassExW lpwcx);

  [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool UnregisterClassW(string lpClassName, nint hInstance);

  [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
  private static partial nint CreateWindowExW(
    uint dwExStyle,
    string lpClassName,
    string lpWindowName,
    uint dwStyle,
    int x,
    int y,
    int nWidth,
    int nHeight,
    nint hWndParent,
    nint hMenu,
    nint hInstance,
    nint lpParam);

  [LibraryImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool DestroyWindow(nint hWnd);

  [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
  private static partial nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

  [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
  private static partial uint RegisterWindowMessageW(string lpString);

  [LibraryImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
  private static partial int GetMessageW(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool TranslateMessage(in Msg lpMsg);

  [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
  private static partial nint DispatchMessageW(in Msg lpMsg);

  [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

  [LibraryImport("user32.dll")]
  private static partial void PostQuitMessage(int nExitCode);

  [LibraryImport("user32.dll", SetLastError = true)]
  private static partial nuint SetTimer(nint hWnd, nuint nIDEvent, uint uElapse, nint lpTimerFunc);

  [LibraryImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool KillTimer(nint hWnd, nuint uIDEvent);

  [LibraryImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool GetCursorPos(out Point lpPoint);

  [LibraryImport("user32.dll")]
  private static partial uint GetDpiForWindow(nint hwnd);

  [LibraryImport("user32.dll")]
  private static partial uint GetDpiForSystem();

  [LibraryImport("user32.dll")]
  private static partial int GetSystemMetricsForDpi(uint nIndex, uint dpi);

  [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool ShellNotifyIconW(uint dwMessage, in NotifyIconDataW lpData);
}
