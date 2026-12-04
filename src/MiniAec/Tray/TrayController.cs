using MiniAec.Audio;
using MiniAec.Diagnostics;

namespace MiniAec.Tray;

internal sealed class TrayController : IDisposable
{
  private const int DeviceDebounceMs = 300;

  private readonly AppConfigStore _configStore;
  private readonly AudioPipeline _pipeline;
  private readonly DeviceChangeWatcher _watcher;
  private readonly NativeTrayHost _host;

  private DeviceInventory _inventory = new(null, null, [], [], []);
  private ProcessingMode _mode = ProcessingMode.Bypass;
  private NoiseSuppressionMode _noiseSuppression = NoiseSuppressionMode.Off;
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

    _watcher = new DeviceChangeWatcher();
    _watcher.DevicesChanged += OnDevicesChanged;

    _host = new NativeTrayHost(BuildMenu, OnDebounceElapsed);
  }

  public void Run()
  {
    LoadInitialConfiguration();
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
      _microphoneId = loaded.MicrophoneEndpointId;
      _microphoneFollowsDefault = loaded.MicrophoneFollowsDefault;
      _renderId = loaded.RenderEndpointId;
      _renderFollowsDefault = loaded.RenderFollowsDefault;
      _cableInputId = loaded.CableInputEndpointId;
      _cableOutputId = loaded.CableOutputEndpointId;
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
      _pipeline.Stop();
      _activeConfig = null;
      UpdateTooltip();
      return;
    }

    ResolveDefaultsAndFallbacks();
    ApplyCurrentSelection(persistIfValid: false, forceRestart: false);
    UpdateTooltip();
  }

  private void ResolveDefaultsAndFallbacks()
  {
    if (_microphoneFollowsDefault)
    {
      _microphoneId = _inventory.DefaultMicrophone?.Id;
    }

    if (_renderFollowsDefault)
    {
      _renderId = _inventory.DefaultRender?.Id;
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
      _noiseSuppression);
    if (!forceRestart
      && Equals(_activeConfig, config)
      && _pipeline.Metrics.State is EngineState.RunningBypass or EngineState.RunningAec or EngineState.Degraded)
    {
      return;
    }

    _activeConfig = _pipeline.Start(config) ? config : null;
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
      _noiseSuppression);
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
          ApplyAndRefreshUi();
        }),
      new TrayMenuItem(
        "Noise Suppression",
        Enabled: true,
        SubItems: BuildNoiseSuppressionSubItems()),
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

  private List<TrayMenuItem> BuildNoiseSuppressionSubItems() =>
  [
    new TrayMenuItem(
      "Off",
      Enabled: true,
      Checked: _noiseSuppression == NoiseSuppressionMode.Off,
      OnClick: () => SetNoiseSuppression(NoiseSuppressionMode.Off)),
    new TrayMenuItem(
      "DPDFNet2 (48k, Balanced)",
      Enabled: true,
      Checked: _noiseSuppression == NoiseSuppressionMode.Dpdfnet2,
      OnClick: () => SetNoiseSuppression(NoiseSuppressionMode.Dpdfnet2)),
    new TrayMenuItem(
      "DPDFNet8 (48k, High Quality)",
      Enabled: true,
      Checked: _noiseSuppression == NoiseSuppressionMode.Dpdfnet8,
      OnClick: () => SetNoiseSuppression(NoiseSuppressionMode.Dpdfnet8))
  ];

  private void SetNoiseSuppression(NoiseSuppressionMode mode)
  {
    if (_noiseSuppression == mode)
    {
      return;
    }

    _noiseSuppression = mode;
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
    var modeTag = FormatModeTag();
    var detail = _pipeline.Metrics.LastError ?? _selectionError;
    var tooltip = string.IsNullOrWhiteSpace(detail)
      ? $"MiniAEC Neon - {label} ({modeTag})"
      : $"MiniAEC Neon - {label}: {detail}";
    _host.UpdateTooltip(tooltip);
  }

  private string FormatModeTag()
  {
    var baseMode = _mode == ProcessingMode.Aec ? "AEC3" : "Bypass";
    var nsTag = _noiseSuppression switch
    {
      NoiseSuppressionMode.Dpdfnet2 => "DPDFNet2",
      NoiseSuppressionMode.Dpdfnet8 => "DPDFNet8",
      _ => null
    };

    return nsTag is null ? baseMode : $"{baseMode} + {nsTag}";
  }

  private void OnDevicesChanged() =>
    _host.BeginInvoke(() => _host.ScheduleDebounce(DeviceDebounceMs));

  private void OnDebounceElapsed()
  {
    if (!_disposed)
    {
      RefreshInventoryAndApply();
    }
  }

  private void OnPipelineStateChanged(EngineState state, string? error) =>
    _host.BeginInvoke(UpdateTooltip);
}
