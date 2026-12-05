using System.IO;
using MiniAec.Diagnostics;
using Xunit;

namespace MiniAec.Tests;

public sealed class DiagnosticLoggerTests : IDisposable
{
  private readonly string _tempRoot = Path.Combine(
    Path.GetTempPath(),
    "mini-aec-neon-log-tests",
    Guid.NewGuid().ToString("N"));

  [Fact]
  public void DisabledLoggerCreatesNoFilesAndIgnoresEvents()
  {
    var metrics = new PipelineMetrics();
    using var logger = new DiagnosticLogger(
      metrics.Snapshot,
      () => "Bypass",
      _tempRoot,
      sampleIntervalMs: 50);

    logger.LogEvent("TEST", "ignored");
    logger.WriteSampleNow();

    Assert.False(logger.IsEnabled);
    Assert.Null(logger.CurrentLogFilePath);
    Assert.False(Directory.Exists(_tempRoot));
  }

  [Fact]
  public void EnabledLoggerWritesLifecycleEventsSamplesAndStopsCleanly()
  {
    var metrics = new PipelineMetrics();
    metrics.SetState(EngineState.RunningAec);
    metrics.RecordMicFrame();
    metrics.RecordRenderFrame();
    metrics.RecordAecProcessed(320);
    metrics.RecordDenoiseProcessed(1450);
    metrics.RecordOutputFrame(underrun: false);

    using var logger = new DiagnosticLogger(
      metrics.Snapshot,
      () => "AEC3 + DPDFNet2",
      _tempRoot,
      sampleIntervalMs: 60_000);

    logger.SetEnabled(true, "mode=\"AEC3 + DPDFNet2\"");
    Assert.True(logger.IsEnabled);
    Assert.NotNull(logger.CurrentLogFilePath);
    Assert.True(File.Exists(logger.CurrentLogFilePath));

    // Verify concurrent read works while writer is open.
    using (var readStream = new FileStream(
      logger.CurrentLogFilePath!,
      FileMode.Open,
      FileAccess.Read,
      FileShare.ReadWrite))
    using (var reader = new StreamReader(readStream))
    {
      var initialContent = reader.ReadToEnd();
      Assert.Contains("[EVENT] SESSION_START", initialContent);
      Assert.Contains("[SAMPLE]", initialContent);
      Assert.Contains("cpuTotal=", initialContent);
      Assert.Contains("cpuCore=", initialContent);
      Assert.Contains("wsMB=", initialContent);
      Assert.Contains("privMB=", initialContent);
      Assert.Contains("gcMB=", initialContent);
      Assert.Contains("gc=", initialContent);
      Assert.Contains("threads=", initialContent);
      Assert.Contains("handles=", initialContent);
      Assert.Contains("state=RunningAec", initialContent);
      Assert.Contains("aecUs=320/320", initialContent);
      Assert.Contains("nsUs=1450/1450", initialContent);
    }

    // Advance metrics and log an explicit event + sample.
    metrics.RecordMicFrame();
    metrics.RecordMicFrame();
    metrics.RecordOutputFrame(underrun: true);
    logger.LogEvent("PIPELINE_STATE", "state=Degraded error=\"test skew\"");
    logger.WriteSampleNow();

    logger.SetEnabled(false, "user_disabled");
    Assert.False(logger.IsEnabled);

    var linesAfterStop = File.ReadAllLines(logger.CurrentLogFilePath!);
    Assert.Contains(linesAfterStop, l => l.Contains("[EVENT] PIPELINE_STATE") && l.Contains("test skew"));
    Assert.Contains(linesAfterStop, l => l.Contains("micFrames=3(+2)") && l.Contains("underruns=1(+1)"));
    Assert.Contains(linesAfterStop, l => l.Contains("[EVENT] SESSION_STOP") && l.Contains("reason=user_disabled"));

    // Further events after disabling must not append.
    logger.LogEvent("TEST", "should_not_appear");
    Assert.Equal(linesAfterStop.Length, File.ReadAllLines(logger.CurrentLogFilePath!).Length);
  }

  [Fact]
  public void PeriodicTimerEmitsMultipleSamples()
  {
    var metrics = new PipelineMetrics();
    metrics.SetState(EngineState.RunningBypass);

    using var logger = new DiagnosticLogger(
      metrics.Snapshot,
      () => "Bypass",
      _tempRoot,
      sampleIntervalMs: 50);

    logger.SetEnabled(true);
    var path = logger.CurrentLogFilePath!;

    var reached = SpinWait.SpinUntil(() =>
    {
      metrics.RecordMicFrame();
      metrics.RecordOutputFrame(underrun: false);
      using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
      using var sr = new StreamReader(fs);
      var count = 0;
      while (sr.ReadLine() is { } line)
      {
        if (line.Contains("[SAMPLE]"))
        {
          count++;
        }
      }

      return count >= 3;
    }, 2_000);

    logger.SetEnabled(false);
    Assert.True(reached);
  }

  [Theory]
  [InlineData(0.0, 5.0, 8, 0.0, 0.0)]
  [InlineData(1.0, 0.0, 8, 0.0, 0.0)]
  [InlineData(1.0, 5.0, 8, 2.5, 20.0)]
  [InlineData(-0.5, 5.0, 4, 0.0, 0.0)]
  public void ComputeCpuPercentCalculatesTotalAndCoreUsage(
    double cpuSeconds,
    double elapsedSeconds,
    int processors,
    double expectedTotal,
    double expectedCore)
  {
    var (total, core) = DiagnosticLogger.ComputeCpuPercent(
      TimeSpan.FromSeconds(cpuSeconds),
      elapsedSeconds,
      processors);

    Assert.Equal(expectedTotal, total, precision: 3);
    Assert.Equal(expectedCore, core, precision: 3);
  }

  public void Dispose()
  {
    if (Directory.Exists(_tempRoot))
    {
      Directory.Delete(_tempRoot, recursive: true);
    }
  }
}
