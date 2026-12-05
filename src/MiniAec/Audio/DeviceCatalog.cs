using NAudio.CoreAudioApi;

namespace MiniAec.Audio;

public sealed record AudioEndpointInfo(
  string Id,
  string FriendlyName,
  string DeviceFriendlyName,
  bool IsActive);

public sealed record VbCablePair(
  AudioEndpointInfo Playback,
  AudioEndpointInfo Recording,
  string FamilyName);

public sealed record DeviceInventory(
  AudioEndpointInfo? DefaultMicrophone,
  AudioEndpointInfo? DefaultRender,
  IReadOnlyList<AudioEndpointInfo> Microphones,
  IReadOnlyList<AudioEndpointInfo> Renders,
  IReadOnlyList<VbCablePair> CablePairs);

public static class DeviceCatalog
{
  public static bool IsVbAudioFamily(string? deviceFriendlyName) =>
    !string.IsNullOrWhiteSpace(deviceFriendlyName) &&
    deviceFriendlyName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);

  private static bool IsMultiChannelEndpoint(string? friendlyName) =>
    !string.IsNullOrWhiteSpace(friendlyName) &&
    friendlyName.Contains("16ch", StringComparison.OrdinalIgnoreCase);

  public static IReadOnlyList<VbCablePair> PairVbCableEndpoints(
    IEnumerable<AudioEndpointInfo> renderEndpoints,
    IEnumerable<AudioEndpointInfo> captureEndpoints)
  {
    var activeVbRenders = renderEndpoints
      .Where(ep => ep.IsActive && IsVbAudioFamily(ep.DeviceFriendlyName))
      .ToList();
    var activeVbCaptures = captureEndpoints
      .Where(ep => ep.IsActive && IsVbAudioFamily(ep.DeviceFriendlyName))
      .ToList();

    var pairs = new List<VbCablePair>();
    foreach (var render in activeVbRenders)
    {
      foreach (var capture in activeVbCaptures)
      {
        if (string.Equals(render.DeviceFriendlyName, capture.DeviceFriendlyName, StringComparison.OrdinalIgnoreCase))
        {
          pairs.Add(new VbCablePair(render, capture, render.DeviceFriendlyName));
        }
      }
    }

    return pairs
      .OrderBy(p => IsMultiChannelEndpoint(p.Playback.FriendlyName) || IsMultiChannelEndpoint(p.Recording.FriendlyName) ? 1 : 0)
      .ThenBy(p => p.FamilyName, StringComparer.OrdinalIgnoreCase)
      .ThenBy(p => p.Playback.FriendlyName, StringComparer.OrdinalIgnoreCase)
      .ThenBy(p => p.Playback.Id, StringComparer.Ordinal)
      .ThenBy(p => p.Recording.Id, StringComparer.Ordinal)
      .ToList();
  }

  public static DeviceInventory BuildInventory(
    IEnumerable<AudioEndpointInfo> captureEndpoints,
    IEnumerable<AudioEndpointInfo> renderEndpoints,
    AudioEndpointInfo? defaultCapture,
    AudioEndpointInfo? defaultRender)
  {
    var captures = captureEndpoints.ToList();
    var renders = renderEndpoints.ToList();

    var physicalMicrophones = captures
      .Where(ep => ep.IsActive && !IsVbAudioFamily(ep.DeviceFriendlyName))
      .OrderBy(ep => ep.FriendlyName, StringComparer.OrdinalIgnoreCase)
      .ThenBy(ep => ep.Id, StringComparer.Ordinal)
      .ToList();

    var physicalRenders = renders
      .Where(ep => ep.IsActive && !IsVbAudioFamily(ep.DeviceFriendlyName))
      .OrderBy(ep => ep.FriendlyName, StringComparer.OrdinalIgnoreCase)
      .ThenBy(ep => ep.Id, StringComparer.Ordinal)
      .ToList();

    var validDefaultMic = defaultCapture is { IsActive: true } && !IsVbAudioFamily(defaultCapture.DeviceFriendlyName)
      ? defaultCapture
      : null;

    var validDefaultRender = defaultRender is { IsActive: true } && !IsVbAudioFamily(defaultRender.DeviceFriendlyName)
      ? defaultRender
      : null;

    var cablePairs = PairVbCableEndpoints(renders, captures);
    return new DeviceInventory(validDefaultMic, validDefaultRender, physicalMicrophones, physicalRenders, cablePairs);
  }

  public static string? ValidateSelection(
    DeviceInventory inventory,
    ProcessingMode mode,
    string? microphoneId,
    string? renderId,
    string? cableInputId,
    string? cableOutputId)
  {
    if (string.IsNullOrWhiteSpace(cableInputId) || string.IsNullOrWhiteSpace(cableOutputId))
    {
      return "A valid VB-CABLE Input and Output pair is required.";
    }

    var matchingPair = inventory.CablePairs.FirstOrDefault(p =>
      string.Equals(p.Playback.Id, cableInputId, StringComparison.Ordinal) &&
      string.Equals(p.Recording.Id, cableOutputId, StringComparison.Ordinal));
    if (matchingPair is null)
    {
      return "Selected VB-CABLE pair is unavailable or mismatched.";
    }

    if (string.IsNullOrWhiteSpace(microphoneId))
    {
      return "A physical microphone endpoint is required.";
    }

    if (string.Equals(microphoneId, cableOutputId, StringComparison.Ordinal))
    {
      return "CABLE Output cannot be selected as the physical microphone.";
    }

    var mic = inventory.Microphones.FirstOrDefault(m => string.Equals(m.Id, microphoneId, StringComparison.Ordinal));
    if (mic is null || !mic.IsActive || IsVbAudioFamily(mic.DeviceFriendlyName))
    {
      return "Selected physical microphone is unavailable or invalid.";
    }

    if (mode == ProcessingMode.Aec)
    {
      if (string.IsNullOrWhiteSpace(renderId))
      {
        return "AEC mode requires a physical output reference endpoint.";
      }

      if (string.Equals(renderId, cableInputId, StringComparison.Ordinal))
      {
        return "CABLE Input cannot be selected as the physical output reference.";
      }

      var render = inventory.Renders.FirstOrDefault(r => string.Equals(r.Id, renderId, StringComparison.Ordinal));
      if (render is null || !render.IsActive || IsVbAudioFamily(render.DeviceFriendlyName))
      {
        return "Selected physical output reference is unavailable or invalid.";
      }
    }

    return null;
  }

  public static DeviceInventory Discover()
  {
    using var enumerator = new MMDeviceEnumerator();

    var captures = EnumerateDevices(enumerator, DataFlow.Capture);
    var renders = EnumerateDevices(enumerator, DataFlow.Render);
    var defaultCapture = TryGetDefault(enumerator, DataFlow.Capture);
    var defaultRender = TryGetDefault(enumerator, DataFlow.Render);

    return BuildInventory(captures, renders, defaultCapture, defaultRender);
  }

  private static List<AudioEndpointInfo> EnumerateDevices(MMDeviceEnumerator enumerator, DataFlow flow)
  {
    var list = new List<AudioEndpointInfo>();
    foreach (var dev in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
    {
      using (dev)
      {
        list.Add(ToInfo(dev));
      }
    }

    return list;
  }

  private static AudioEndpointInfo? TryGetDefault(MMDeviceEnumerator enumerator, DataFlow flow)
  {
    if (!enumerator.TryGetDefaultAudioEndpoint(flow, Role.Console, out var device) || device is null)
    {
      return null;
    }

    using (device)
    {
      return ToInfo(device);
    }
  }

  private static AudioEndpointInfo ToInfo(MMDevice device) => new(
    device.ID,
    SafeRead(() => device.FriendlyName, device.ID),
    SafeRead(() => device.DeviceFriendlyName, string.Empty),
    device.State == DeviceState.Active);

  private static string SafeRead(Func<string> getter, string fallback)
  {
    try
    {
      return getter() ?? fallback;
    }
    catch
    {
      return fallback;
    }
  }
}

public sealed class DeviceChangeWatcher : IDisposable
{
  private readonly MMDeviceEnumerator _enumerator;
  private readonly MMDeviceNotificationClient _client;
  private bool _disposed;

  public event Action? DevicesChanged;

  public DeviceChangeWatcher()
  {
    _enumerator = new MMDeviceEnumerator();
    _client = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
    _client.DeviceAdded += OnDeviceAddedOrRemoved;
    _client.DeviceRemoved += OnDeviceAddedOrRemoved;
    _client.DeviceStateChanged += OnDeviceStateChanged;
    _client.DefaultDeviceChanged += OnDefaultDeviceChanged;
  }

  private void OnDeviceAddedOrRemoved(object? sender, DeviceNotificationEventArgs e) =>
    DevicesChanged?.Invoke();

  private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e) =>
    DevicesChanged?.Invoke();

  private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
  {
    if (e.Role is Role.Console or Role.Multimedia)
    {
      DevicesChanged?.Invoke();
    }
  }

  public void Dispose()
  {
    if (_disposed)
    {
      return;
    }

    _disposed = true;
    _client.DeviceAdded -= OnDeviceAddedOrRemoved;
    _client.DeviceRemoved -= OnDeviceAddedOrRemoved;
    _client.DeviceStateChanged -= OnDeviceStateChanged;
    _client.DefaultDeviceChanged -= OnDefaultDeviceChanged;
    _client.Dispose();
    _enumerator.Dispose();
  }
}
