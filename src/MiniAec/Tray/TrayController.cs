using System.Diagnostics;
using System.IO;
using MiniAec.Audio;
using MiniAec.Diagnostics;

namespace MiniAec.Tray;

internal sealed class TrayController : IDisposable
{
  private const int DeviceDebounceMs = 300;

  private readonly AppConfigStore _configStore;
  private readonly AudioPipeline _pipeline;
  private readonly DiagnosticLogger _logger;
  private readonly DeviceChangeWatcher _watcher;
  private readonly NativeTrayHost _host;

  private DeviceInventory _inventory = new(null, null, [], [], []);
  private ProcessingMode _mode = ProcessingMode.Bypass;
  private NoiseSuppressionMode _noiseSuppression = NoiseSuppressionMode.Off;
  private bool _diagnosticLogging;
  private string? _microphoneId;
  private bool _microphoneFollowsDefault = true;
  private string? _renderId;
  private bool _renderFollowsDefault = true;
  private string? _cableInputId;
  private string? _cableOutputId;
  private string? _selectionError;
  private PipelineConfig? _activeConfig;
  private bool _disposed;

  public TrayController()
  {
    _configStore = new AppConfigStore();
    _pipeline = new AudioPipeline();
    _pipeline.StateChanged += OnPipelineStateChanged;
    _logger = new DiagnosticLogger(
      () => _pipeline.Metrics.Snapshot(),
      () => FormatModeTag(_mode, _noiseSuppression));

    _watcher = new DeviceChangeWatcher();
    _watcher.DevicesChanged += OnDevicesChanged;

    _host = new NativeTrayHost(BuildMenu, OnDebounceElapsed);
  }

  public void Run()
  {
    LoadInitialConfiguration();
    try { StartupManager.RefreshPath(); }
    catch (Exception error)
    {
      _logger.LogEvent("STARTUP", $"path_update_failed error=\"{error.Message}\"");
    }
    RefreshInventoryAndApply();
    _host.RunMessageLoop();
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _watcher.DevicesChanged -= OnDevicesChanged;
    _watcher.Dispose();
    _pipeline.StateChanged -= OnPipelineStateChanged;
    _logger.LogEvent("LIFECYCLE", "app_exit");
    _logger.Dispose();
    _pipeline.Dispose();
    _host.Dispose();
  }

  private void LoadInitialConfiguration()
  {
    try
    {
      var loaded = _configStore.Load();
      if (loaded is null)
      {
        return;
      }

      _mode = loaded.Mode;
      _noiseSuppression = loaded.NoiseSuppression;
      _diagnosticLogging = loaded.DiagnosticLogging;
      _microphoneId = loaded.MicrophoneEndpointId;
      _microphoneFollowsDefault = loaded.MicrophoneFollowsDefault;
      _renderId = loaded.RenderEndpointId;
      _renderFollowsDefault = loaded.RenderFollowsDefault;
      _cableInputId = loaded.CableInputEndpointId;
      _cableOutputId = loaded.CableOutputEndpointId;

      if (_diagnosticLogging)
      {
        _logger.SetEnabled(true, BuildSessionContext());
      }
    }
    catch (Exception ex)
    {
      _selectionError = $"Configuration error: {ex.Message}";
    }
  }

  private void RefreshInventoryAndApply()
  {
    try
    {
      _inventory = DeviceCatalog.Discover();
      _selectionError = null;
    }
    catch (Exception ex)
    {
      _inventory = new DeviceInventory(null, null, [], [], []);
      _selectionError = ex.Message;
      _logger.LogEvent("DEVICES", $"discover_failed error=\"{ex.Message}\"");
      _pipeline.Stop();
      _activeConfig = null;
      UpdateTooltip();
      return;
    }

    var migrated = ResolveDefaultsAndFallbacks();
    ApplyCurrentSelection(persistIfValid: migrated, forceRestart: false);
    UpdateTooltip();
  }

  private bool ResolveDefaultsAndFallbacks()
  {
    var migrated = false;

    if (_microphoneFollowsDefault)
    {
      _microphoneId = _inventory.DefaultMicrophone?.Id;
    }
    else if (DeviceCatalog.TryResolveMigratedEndpoint(_inventory.Microphones, _microphoneId, out var migratedMic))
    {
      _logger.LogEvent("DEVICES", $"migrated role=mic from=\"{_microphoneId}\" to=\"{migratedMic!.Id}\"");
      _microphoneId = migratedMic.Id;
      migrated = true;
    }

    if (_renderFollowsDefault)
    {
      _renderId = _inventory.DefaultRender?.Id;
    }
    else if (DeviceCatalog.TryResolveMigratedEndpoint(_inventory.Renders, _renderId, out var migratedRender))
    {
      _logger.LogEvent("DEVICES", $"migrated role=render from=\"{_renderId}\" to=\"{migratedRender!.Id}\"");
      _renderId = migratedRender.Id;
      migrated = true;
    }

    if (string.IsNullOrWhiteSpace(_cableInputId) || string.IsNullOrWhiteSpace(_cableOutputId))
    {
      var firstPair = _inventory.CablePairs.FirstOrDefault();
      if (firstPair is not null)
      {
        _cableInputId = firstPair.Playback.Id;
        _cableOutputId = firstPair.Recording.Id;
      }
    }
    else if (DeviceCatalog.TryResolveMigratedCablePair(
      _inventory.CablePairs,
      _cableInputId,
      _cableOutputId,
      out var migratedPair))
    {
      _logger.LogEvent(
        "DEVICES",
        $"migrated role=cable inFrom=\"{_cableInputId}\" inTo=\"{migratedPair!.Playback.Id}\" outFrom=\"{_cableOutputId}\" outTo=\"{migratedPair.Recording.Id}\"");
      _cableInputId = migratedPair.Playback.Id;
      _cableOutputId = migratedPair.Recording.Id;
      migrated = true;
    }

    return migrated;
  }

  private void ApplyCurrentSelection(bool persistIfValid, bool forceRestart)
  {
    var validationError = DeviceCatalog.ValidateSelection(
      _inventory,
      _mode,
      _microphoneId,
      _renderId,
      _cableInputId,
      _cableOutputId);

    if (validationError is not null)
    {
      _pipeline.Stop();
      _activeConfig = null;
      _selectionError = HasRequiredDeviceCategories() ? validationError : null;
      _logger.LogEvent("PIPELINE", $"stopped validationError=\"{validationError}\"");
      return;
    }

    _selectionError = null;
    if (persistIfValid)
    {
      PersistSelection();
    }

    var config = new PipelineConfig(
      _mode,
      _microphoneId!,
      _renderId,
      _cableInputId!,
      _cableOutputId!,
      GetEffectiveNoiseSuppression(_mode, _noiseSuppression));
    if (!forceRestart
      && Equals(_activeConfig, config)
      && _pipeline.Metrics.State is EngineState.RunningBypass or EngineState.RunningAec or EngineState.Degraded)
    {
      return;
    }

    var started = _pipeline.Start(config);
    _activeConfig = started ? config : null;
    _logger.LogEvent(
      "PIPELINE",
      $"start mode=\"{FormatModeTag(_mode, _noiseSuppression)}\" ok={started} state={_pipeline.Metrics.State}");
  }

  private bool HasRequiredDeviceCategories() =>
    _inventory.Microphones.Count > 0
    && _inventory.CablePairs.Count > 0
    && (_mode == ProcessingMode.Bypass || _inventory.Renders.Count > 0);

  private void PersistSelection()
  {
    if (string.IsNullOrWhiteSpace(_microphoneId)
      || string.IsNullOrWhiteSpace(_cableInputId)
      || string.IsNullOrWhiteSpace(_cableOutputId))
    {
      return;
    }

    if (_mode == ProcessingMode.Aec && string.IsNullOrWhiteSpace(_renderId))
    {
      return;
    }

    var config = new AppConfig(
      AppConfig.CurrentVersion,
      _mode,
      _microphoneId,
      _microphoneFollowsDefault,
      _renderId,
      _renderFollowsDefault,
      _cableInputId,
      _cableOutputId,
      _noiseSuppression,
      _diagnosticLogging);
    try
    {
      _configStore.Save(config);
    }
    catch (Exception ex)
    {
      _selectionError = $"Failed to save config: {ex.Message}";
    }
  }

  private void ApplyAndRefreshUi()
  {
    ApplyCurrentSelection(persistIfValid: true, forceRestart: true);
    UpdateTooltip();
  }

  private IReadOnlyList<TrayMenuItem> BuildMenu()
  {
    var statusLabel = GetStatusLabel();
    var canEnableAec = _mode == ProcessingMode.Aec
      || (_inventory.Microphones.Count > 0 && _inventory.Renders.Count > 0 && _inventory.CablePairs.Count > 0);

    return
    [
      new TrayMenuItem($"Status: {statusLabel}", Enabled: false),
      new TrayMenuItem(
        "Enable AEC3",
        Enabled: canEnableAec,
        Checked: _mode == ProcessingMode.Aec,
        OnClick: () =>
        {
          _mode = _mode == ProcessingMode.Aec ? ProcessingMode.Bypass : ProcessingMode.Aec;
          _logger.LogEvent("CONFIG", $"aec={_mode == ProcessingMode.Aec} mode=\"{FormatModeTag(_mode, _noiseSuppression)}\"");
          ApplyAndRefreshUi();
        }),
      BuildNoiseSuppressionMenuItem(_mode, _noiseSuppression, SetNoiseSuppression),
      TrayMenuItem.Separator(),
      new TrayMenuItem(
        "Input Microphone",
        Enabled: _inventory.Microphones.Count > 0,
        SubItems: BuildMicrophoneSubItems()),
      new TrayMenuItem(
        "Output Reference",
        Enabled: _inventory.Renders.Count > 0,
        SubItems: BuildRenderSubItems()),
      new TrayMenuItem(
        "VB-CABLE Pairs",
        Enabled: _inventory.CablePairs.Count > 0,
        SubItems: BuildCableSubItems()),
      TrayMenuItem.Separator(),
      new TrayMenuItem(
        "Diagnostic Logging",
        Enabled: true,
        Checked: _diagnosticLogging,
        OnClick: ToggleDiagnosticLogging),
      new TrayMenuItem(
        "Open Log Folder",
        Enabled: true,
        OnClick: OpenLogFolder),
      new TrayMenuItem(
        "Start with Windows",
        Enabled: true,
        Checked: StartupManager.IsEnabled(),
        OnClick: ToggleStartup),
      new TrayMenuItem(
        "Quit MiniAEC",
        Enabled: true,
        OnClick: () => _host.RequestExit())
    ];
  }

  internal static NoiseSuppressionMode GetEffectiveNoiseSuppression(
    ProcessingMode mode,
    NoiseSuppressionMode configured) =>
    mode == ProcessingMode.Aec ? configured : NoiseSuppressionMode.Off;

  internal static TrayMenuItem BuildNoiseSuppressionMenuItem(
    ProcessingMode mode,
    NoiseSuppressionMode configured,
    Action<NoiseSuppressionMode> onSelect)
  {
    var aecEnabled = mode == ProcessingMode.Aec;
    var effective = GetEffectiveNoiseSuppression(mode, configured);
    return new TrayMenuItem(
      "Noise Suppression",
      Enabled: aecEnabled,
      SubItems:
      [
        new TrayMenuItem(
          "Off",
          Enabled: aecEnabled,
          Checked: effective == NoiseSuppressionMode.Off,
          OnClick: () => onSelect(NoiseSuppressionMode.Off)),
        new TrayMenuItem(
          "DPDFNet2 (48k, Balanced)",
          Enabled: aecEnabled,
          Checked: effective == NoiseSuppressionMode.Dpdfnet2,
          OnClick: () => onSelect(NoiseSuppressionMode.Dpdfnet2)),
        new TrayMenuItem(
          "DPDFNet8 (48k, High Quality)",
          Enabled: aecEnabled,
          Checked: effective == NoiseSuppressionMode.Dpdfnet8,
          OnClick: () => onSelect(NoiseSuppressionMode.Dpdfnet8))
      ]);
  }

  private void SetNoiseSuppression(NoiseSuppressionMode mode)
  {
    if (_mode != ProcessingMode.Aec || _noiseSuppression == mode)
    {
      return;
    }

    _noiseSuppression = mode;
    _logger.LogEvent("CONFIG", $"noiseSuppression={_noiseSuppression} mode=\"{FormatModeTag(_mode, _noiseSuppression)}\"");
    ApplyAndRefreshUi();
  }

  private List<TrayMenuItem> BuildMicrophoneSubItems()
  {
    var items = new List<TrayMenuItem>();
    if (_inventory.DefaultMicrophone is { } defMic)
    {
      var defaultId = defMic.Id;
      items.Add(new TrayMenuItem(
        $"Default ({defMic.FriendlyName})",
        Enabled: true,
        Checked: _microphoneFollowsDefault && string.Equals(_microphoneId, defaultId, StringComparison.Ordinal),
        OnClick: () =>
        {
          _microphoneFollowsDefault = true;
          _microphoneId = defaultId;
          ApplyAndRefreshUi();
        }));
    }

    foreach (var mic in _inventory.Microphones)
    {
      var selectedId = mic.Id;
      items.Add(new TrayMenuItem(
        mic.FriendlyName,
        Enabled: true,
        Checked: !_microphoneFollowsDefault && string.Equals(_microphoneId, selectedId, StringComparison.Ordinal),
        OnClick: () =>
        {
          _microphoneFollowsDefault = false;
          _microphoneId = selectedId;
          ApplyAndRefreshUi();
        }));
    }

    if (items.Count == 0)
    {
      items.Add(new TrayMenuItem("No active physical microphones", Enabled: false));
    }

    return items;
  }

  private List<TrayMenuItem> BuildRenderSubItems()
  {
    var items = new List<TrayMenuItem>();
    if (_inventory.DefaultRender is { } defRender)
    {
      var defaultId = defRender.Id;
      items.Add(new TrayMenuItem(
        $"Default ({defRender.FriendlyName})",
        Enabled: true,
        Checked: _renderFollowsDefault && string.Equals(_renderId, defaultId, StringComparison.Ordinal),
        OnClick: () =>
        {
          _renderFollowsDefault = true;
          _renderId = defaultId;
          ApplyAndRefreshUi();
        }));
    }

    foreach (var render in _inventory.Renders)
    {
      var selectedId = render.Id;
      items.Add(new TrayMenuItem(
        render.FriendlyName,
        Enabled: true,
        Checked: !_renderFollowsDefault && string.Equals(_renderId, selectedId, StringComparison.Ordinal),
        OnClick: () =>
        {
          _renderFollowsDefault = false;
          _renderId = selectedId;
          ApplyAndRefreshUi();
        }));
    }

    if (items.Count == 0)
    {
      items.Add(new TrayMenuItem("No active physical render references", Enabled: false));
    }

    return items;
  }

  private List<TrayMenuItem> BuildCableSubItems()
  {
    var items = new List<TrayMenuItem>();
    foreach (var pair in _inventory.CablePairs)
    {
      var inId = pair.Playback.Id;
      var outId = pair.Recording.Id;
      items.Add(new TrayMenuItem(
        $"{pair.Playback.FriendlyName} -> {pair.Recording.FriendlyName} [{pair.FamilyName}]",
        Enabled: true,
        Checked: string.Equals(_cableInputId, inId, StringComparison.Ordinal)
          && string.Equals(_cableOutputId, outId, StringComparison.Ordinal),
        OnClick: () =>
        {
          _cableInputId = inId;
          _cableOutputId = outId;
          ApplyAndRefreshUi();
        }));
    }

    if (items.Count == 0)
    {
      items.Add(new TrayMenuItem("No active VB-CABLE pair", Enabled: false));
    }

    return items;
  }

  private void ToggleDiagnosticLogging()
  {
    _diagnosticLogging = !_diagnosticLogging;
    _logger.SetEnabled(_diagnosticLogging, _diagnosticLogging ? BuildSessionContext() : "user_disabled");
    PersistSelection();
  }

  private void OpenLogFolder()
  {
    try
    {
      Directory.CreateDirectory(_logger.LogDirectory);
      Process.Start(new ProcessStartInfo("explorer.exe", _logger.LogDirectory)
      {
        UseShellExecute = true
      });
    }
    catch
    {
      // Ignore shell launch failures in restricted environments.
    }
  }

  private string BuildSessionContext() =>
    $"mode=\"{FormatModeTag(_mode, _noiseSuppression)}\" aec={_mode == ProcessingMode.Aec} ns={_noiseSuppression}";

  private void ToggleStartup()
  {
    try
    {
      StartupManager.SetEnabled(!StartupManager.IsEnabled());
    }
    catch
    {
      // Ignore registry write failures in restricted environments.
    }
  }

  private string GetStatusLabel() => _pipeline.Metrics.State switch
  {
    EngineState.Starting => "STARTING",
    EngineState.RunningBypass or EngineState.RunningAec => "ONLINE",
    EngineState.Degraded => "DEGRADED",
    EngineState.Error => "ERROR",
    _ => _selectionError is not null ? "ERROR" : "OFFLINE"
  };

  private void UpdateTooltip()
  {
    var label = GetStatusLabel();
    var modeTag = FormatModeTag(_mode, _noiseSuppression);
    var detail = _pipeline.Metrics.LastError ?? _selectionError;
    var tooltip = string.IsNullOrWhiteSpace(detail)
      ? $"MiniAEC Neon - {label} ({modeTag})"
      : $"MiniAEC Neon - {label}: {detail}";
    _host.UpdateTooltip(tooltip);
  }

  internal static string FormatModeTag(ProcessingMode mode, NoiseSuppressionMode configured)
  {
    if (mode != ProcessingMode.Aec)
    {
      return "Bypass";
    }

    var nsTag = configured switch
    {
      NoiseSuppressionMode.Dpdfnet2 => "DPDFNet2",
      NoiseSuppressionMode.Dpdfnet8 => "DPDFNet8",
      _ => null
    };

    return nsTag is null ? "AEC3" : $"AEC3 + {nsTag}";
  }

  private void OnDevicesChanged() =>
    _host.BeginInvoke(() => _host.ScheduleDebounce(DeviceDebounceMs));

  private void OnDebounceElapsed()
  {
    if (!_disposed)
    {
      _logger.LogEvent("DEVICES", "hotplug_refresh");
      RefreshInventoryAndApply();
    }
  }

  private void OnPipelineStateChanged(EngineState state, string? error) =>
    _host.BeginInvoke(() =>
    {
      if (_disposed)
      {
        return;
      }

      var errorPart = string.IsNullOrWhiteSpace(error) ? string.Empty : $" error=\"{error}\"";
      _logger.LogEvent("PIPELINE_STATE", $"state={state} mode=\"{FormatModeTag(_mode, _noiseSuppression)}\"{errorPart}");
      UpdateTooltip();
    });
}
