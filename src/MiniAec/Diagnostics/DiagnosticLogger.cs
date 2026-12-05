using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace MiniAec.Diagnostics;

internal sealed class DiagnosticLogger : IDisposable
{
  public const int DefaultSampleIntervalMs = 5_000;

  private readonly Func<PipelineMetricsSnapshot> _metricsProvider;
  private readonly Func<string> _modeProvider;
  private readonly int _sampleIntervalMs;
  private readonly object _gate = new();
  private readonly Process _process = Process.GetCurrentProcess();

  private StreamWriter? _writer;
  private Timer? _timer;
  private long _sessionStartTimestamp;
  private long _lastSampleTimestamp;
  private TimeSpan _lastCpuTime;
  private PipelineMetricsSnapshot? _prevSnapshot;
  private volatile bool _enabled;
  private bool _disposed;

  public static string DefaultDirectory => Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "MiniAec",
    "logs");

  public string LogDirectory { get; }

  public bool IsEnabled => _enabled;

  public string? CurrentLogFilePath { get; private set; }

  public DiagnosticLogger(
    Func<PipelineMetricsSnapshot> metricsProvider,
    Func<string> modeProvider,
    string? logDirectory = null,
    int sampleIntervalMs = DefaultSampleIntervalMs)
  {
    _metricsProvider = metricsProvider ?? throw new ArgumentNullException(nameof(metricsProvider));
    _modeProvider = modeProvider ?? throw new ArgumentNullException(nameof(modeProvider));
    LogDirectory = string.IsNullOrWhiteSpace(logDirectory) ? DefaultDirectory : logDirectory;
    _sampleIntervalMs = Math.Max(50, sampleIntervalMs);
  }

  public void SetEnabled(bool enabled, string? context = null)
  {
    lock (_gate)
    {
      if (_disposed || _enabled == enabled)
      {
        return;
      }

      if (enabled)
      {
        StartSessionLocked(context);
      }
      else
      {
        StopSessionLocked(context);
      }
    }
  }

  public void LogEvent(string category, string message)
  {
    if (!_enabled)
    {
      return;
    }

    lock (_gate)
    {
      if (!_enabled || _writer is null)
      {
        return;
      }

      WriteLineSafeLocked($"[EVENT] {category} {SanitizeSingleLine(message)}");
    }
  }

  public void WriteSampleNow()
  {
    if (!_enabled)
    {
      return;
    }

    lock (_gate)
    {
      if (!_enabled || _writer is null)
      {
        return;
      }

      WriteSampleLocked();
    }
  }

  public void Dispose()
  {
    lock (_gate)
    {
      if (_disposed)
      {
        return;
      }

      if (_enabled)
      {
        StopSessionLocked("dispose");
      }

      _disposed = true;
      _process.Dispose();
    }
  }

  internal static (double TotalPercent, double CorePercent) ComputeCpuPercent(
    TimeSpan cpuDelta,
    double elapsedSeconds,
    int processorCount)
  {
    if (elapsedSeconds <= 0.0)
    {
      return (0.0, 0.0);
    }

    var corePercent = Math.Max(0.0, (cpuDelta.TotalSeconds / elapsedSeconds) * 100.0);
    var totalPercent = corePercent / Math.Max(1, processorCount);
    return (totalPercent, corePercent);
  }

  private void StartSessionLocked(string? context)
  {
    try
    {
      Directory.CreateDirectory(LogDirectory);
      var logPath = CreateUniqueLogPath(DateTimeOffset.Now);
      var stream = new FileStream(
        logPath,
        FileMode.Append,
        FileAccess.Write,
        FileShare.ReadWrite);
      _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
      {
        AutoFlush = true
      };
      CurrentLogFilePath = logPath;

      _process.Refresh();
      _sessionStartTimestamp = Stopwatch.GetTimestamp();
      _lastSampleTimestamp = _sessionStartTimestamp;
      _lastCpuTime = _process.TotalProcessorTime;
      _prevSnapshot = null;
      _enabled = true;

      var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
      var contextPart = string.IsNullOrWhiteSpace(context) ? string.Empty : $" {SanitizeSingleLine(context)}";
      WriteLineSafeLocked(
        $"[EVENT] SESSION_START version={version} pid={_process.Id} cpus={Environment.ProcessorCount} intervalMs={_sampleIntervalMs} os=\"{Environment.OSVersion}\"{contextPart}");
      WriteSampleLocked();

      _timer = new Timer(OnSampleTimer, null, _sampleIntervalMs, _sampleIntervalMs);
    }
    catch
    {
      CleanupSessionLocked();
    }
  }

  private void StopSessionLocked(string? context)
  {
    _timer?.Dispose();
    _timer = null;

    if (_writer is not null)
    {
      WriteSampleLocked();
      var elapsed = TimeSpan.FromSeconds(
        Math.Max(0.0, (double)(Stopwatch.GetTimestamp() - _sessionStartTimestamp) / Stopwatch.Frequency));
      var reasonPart = string.IsNullOrWhiteSpace(context) ? string.Empty : $" reason={SanitizeSingleLine(context)}";
      WriteLineSafeLocked($"[EVENT] SESSION_STOP duration={FormatDuration(elapsed)}{reasonPart}");
    }

    CleanupSessionLocked();
  }

  private void CleanupSessionLocked()
  {
    _enabled = false;
    _timer?.Dispose();
    _timer = null;

    try
    {
      _writer?.Dispose();
    }
    catch
    {
      // Ignore close/flush errors on best-effort teardown.
    }

    _writer = null;
    _prevSnapshot = null;
  }

  private void OnSampleTimer(object? state)
  {
    if (!_enabled || !Monitor.TryEnter(_gate))
    {
      return;
    }

    try
    {
      if (!_enabled || _writer is null)
      {
        return;
      }

      WriteSampleLocked();
    }
    finally
    {
      Monitor.Exit(_gate);
    }
  }

  private void WriteSampleLocked()
  {
    try
    {
      _process.Refresh();

      var nowTimestamp = Stopwatch.GetTimestamp();
      var nowCpu = _process.TotalProcessorTime;
      var elapsedSeconds = (double)(nowTimestamp - _lastSampleTimestamp) / Stopwatch.Frequency;
      var (cpuTotal, cpuCore) = ComputeCpuPercent(nowCpu - _lastCpuTime, elapsedSeconds, Environment.ProcessorCount);

      var uptime = TimeSpan.FromSeconds(
        Math.Max(0.0, (double)(nowTimestamp - _sessionStartTimestamp) / Stopwatch.Frequency));

      var wsMb = _process.WorkingSet64 / (1024.0 * 1024.0);
      var privMb = _process.PrivateMemorySize64 / (1024.0 * 1024.0);
      var gcMb = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);
      var gc0 = GC.CollectionCount(0);
      var gc1 = GC.CollectionCount(1);
      var gc2 = GC.CollectionCount(2);
      var handles = _process.HandleCount;
      var threads = _process.Threads.Count;

      var s = _metricsProvider();
      var mode = _modeProvider();
      var prev = _prevSnapshot;

      var dMic = ComputeCounterDelta(s.MicFrames, prev?.MicFrames);
      var dRender = ComputeCounterDelta(s.RenderFrames, prev?.RenderFrames);
      var dOut = ComputeCounterDelta(s.OutputFrames, prev?.OutputFrames);
      var dUnderruns = ComputeCounterDelta(s.OutputUnderruns, prev?.OutputUnderruns);

      var line = string.Create(
        CultureInfo.InvariantCulture,
        $"[SAMPLE] uptime={FormatDuration(uptime)} state={s.State} mode=\"{SanitizeSingleLine(mode)}\" " +
        $"cpuTotal={cpuTotal:F2}% cpuCore={cpuCore:F2}% " +
        $"wsMB={wsMb:F2} privMB={privMb:F2} gcMB={gcMb:F2} gc={gc0}/{gc1}/{gc2} threads={threads} handles={handles} " +
        $"micFrames={s.MicFrames}(+{dMic}) renderFrames={s.RenderFrames}(+{dRender}) outFrames={s.OutputFrames}(+{dOut}) " +
        $"paired={s.PairedFrames} silentRef={s.SilentRenderFrames} staleRef={s.StaleRenderFrames} " +
        $"underruns={s.OutputUnderruns}(+{dUnderruns}) micOvfl={s.MicQueueOverflows} renderOvfl={s.RenderQueueOverflows} " +
        $"discont={s.Discontinuities} tsErr={s.TimestampErrors} sanitized={s.SanitizedSamples} " +
        $"aecRebuilds={s.AecRebuilds} aecNaN={s.AecNonFiniteOutputs} nsRebuilds={s.DenoiseRebuilds} nsNaN={s.DenoiseNonFiniteOutputs} " +
        $"aecUs={s.LastProcessingUs}/{s.MaxProcessingUs} nsUs={s.LastDenoiseUs}/{s.MaxDenoiseUs}");

      if (!string.IsNullOrWhiteSpace(s.LastError))
      {
        line += $" err=\"{SanitizeSingleLine(s.LastError)}\"";
      }

      WriteLineSafeLocked(line);

      _lastSampleTimestamp = nowTimestamp;
      _lastCpuTime = nowCpu;
      _prevSnapshot = s;
    }
    catch
    {
      // Never let diagnostics sampling disrupt the application.
    }
  }

  private void WriteLineSafeLocked(string body)
  {
    if (_writer is null)
    {
      return;
    }

    try
    {
      var ts = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
      _writer.Write(ts);
      _writer.Write(' ');
      _writer.WriteLine(body);
    }
    catch
    {
      // Ignore write failures (e.g. disk full or external lock).
    }
  }

  private string CreateUniqueLogPath(DateTimeOffset now)
  {
    var baseName = $"miniaec-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
    var candidate = Path.Combine(LogDirectory, baseName + ".log");
    if (!File.Exists(candidate))
    {
      return candidate;
    }

    for (var i = 1; i < 1000; i++)
    {
      var numbered = Path.Combine(LogDirectory, $"{baseName}-{i}.log");
      if (!File.Exists(numbered))
      {
        return numbered;
      }
    }

    return Path.Combine(LogDirectory, $"{baseName}-{Guid.NewGuid():N}.log");
  }

  private static long ComputeCounterDelta(long current, long? previous)
  {
    if (previous is null)
    {
      return 0;
    }

    return current >= previous.Value ? current - previous.Value : current;
  }

  private static string FormatDuration(TimeSpan span)
  {
    var totalHours = (int)span.TotalHours;
    return string.Create(CultureInfo.InvariantCulture, $"{totalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}");
  }

  private static string SanitizeSingleLine(string value) =>
    value.Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'');
}
