using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class FrameAlignerTests
{
  [Fact]
  public void PairsWithinToleranceAndDiscardsStaleRenderFrames()
  {
    var queue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    var frame = new float[AudioConstants.RenderFrameSamples];

    Array.Fill(frame, 0.1f);
    queue.Push(frame, 900_000L, 0, false); // -100_000 -> stale (-10 ms)
    Array.Fill(frame, 0.2f);
    queue.Push(frame, 930_000L, 480, false); // -70_000 -> within ±8 ms tolerance
    Array.Fill(frame, 0.3f);
    queue.Push(frame, 1_160_000L, 960, false); // +60_000 relative to 1_100_000 -> pairs without degrading

    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    var renderOut = new float[AudioConstants.RenderFrameSamples];
    var result = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);

    Assert.True(result.Paired);
    Assert.False(result.Degraded);
    Assert.False(result.SkewExceeded);
    Assert.Equal(1, result.StaleFramesDiscarded);
    Assert.Equal(-70_000L, result.Delta100Ns);
    Assert.Equal(0.2f, renderOut[0]);

    var aheadWithinTol = aligner.SelectRenderFrame(1_100_000L, micResetEpoch: false, renderOut, queue.TryPop);
    Assert.True(aheadWithinTol.Paired);
    Assert.False(aheadWithinTol.Degraded);
    Assert.Equal(60_000L, aheadWithinTol.Delta100Ns);
    Assert.Equal(0.3f, renderOut[0]);
  }

  [Fact]
  public void IdleLoopbackSilenceKeepsHealthyAndDoesNotDegrade()
  {
    var queue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    var renderOut = new float[AudioConstants.RenderFrameSamples];
    Array.Fill(renderOut, 0.9f);

    var result = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);

    Assert.False(result.Paired);
    Assert.False(result.Degraded);
    Assert.False(result.SkewExceeded);
    Assert.Null(result.Delta100Ns);
    Assert.All(renderOut, s => Assert.Equal(0.0f, s));
  }

  [Fact]
  public void SingleFrameClockDriftSlipDoesNotDegradeAndSnapsToCenter()
  {
    var queue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    var frame = new float[AudioConstants.RenderFrameSamples];
    Array.Fill(frame, 0.4f);
    queue.Push(frame, 1_085_000L, 0, false);
    Array.Fill(frame, 0.5f);
    queue.Push(frame, 1_185_000L, 480, false);

    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    var renderOut = new float[AudioConstants.RenderFrameSamples];

    // +8.5 ms is beyond +8 ms tolerance: hold frame and emit silence, staying healthy on 1st miss
    var slip = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);
    Assert.False(slip.Paired);
    Assert.False(slip.Degraded);
    Assert.Equal(85_000L, slip.Delta100Ns);
    Assert.All(renderOut, s => Assert.Equal(0.0f, s));

    // Next mic frame is +10 ms -> delta becomes -1.5 ms, snapping back to center cleanly
    var snapped = aligner.SelectRenderFrame(1_100_000L, micResetEpoch: false, renderOut, queue.TryPop);
    Assert.True(snapped.Paired);
    Assert.False(snapped.Degraded);
    Assert.Equal(-15_000L, snapped.Delta100Ns);
    Assert.Equal(0.4f, renderOut[0]);
  }

  [Fact]
  public void SustainedSkewDegradesFailsAtLimitAndRecoversWhenHealthy()
  {
    var queue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    var frame = new float[AudioConstants.RenderFrameSamples];
    Array.Fill(frame, 0.3f);
    const long targetQpc = 20_000_000L;
    queue.Push(frame, targetQpc, 0, false); // far ahead of mic

    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    var renderOut = new float[AudioConstants.RenderFrameSamples];

    for (var i = 0; i < AudioConstants.MaxConsecutiveSkewMisses - 1; i++)
    {
      var miss = aligner.SelectRenderFrame(1_000_000L + i * 100_000L, false, renderOut, queue.TryPop);
      Assert.False(miss.Paired);
      Assert.Equal(i >= AudioConstants.DegradedSkewMisses - 1, miss.Degraded);
      Assert.False(miss.SkewExceeded);
    }

    // Supply healthy paired frames one by one before reaching 50 misses
    for (var k = 0; k < AudioConstants.HealthyRecoveryFrames - 1; k++)
    {
      var qpc = targetQpc + k * 100_000L;
      queue.Push(frame, qpc + 100_000L, (k + 1) * 480L, false);
      var ok = aligner.SelectRenderFrame(qpc, false, renderOut, queue.TryPop);
      Assert.True(ok.Paired);
      Assert.True(ok.Degraded);
      Assert.False(ok.Recovered);
    }

    // 10th consecutive paired frame recovers
    var tenthQpc = targetQpc + (AudioConstants.HealthyRecoveryFrames - 1) * 100_000L;
    var tenth = aligner.SelectRenderFrame(tenthQpc, false, renderOut, queue.TryPop);
    Assert.True(tenth.Paired);
    Assert.False(tenth.Degraded);
    Assert.True(tenth.Recovered);

    // Separate test for hitting SkewExceeded at MaxConsecutiveSkewMisses
    var failQueue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    failQueue.Push(frame, 50_000_000L, 0, false);
    var failAligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    for (var i = 0; i < AudioConstants.MaxConsecutiveSkewMisses - 1; i++)
    {
      var res = failAligner.SelectRenderFrame(1_000_000L + i * 100_000L, false, renderOut, failQueue.TryPop);
      Assert.False(res.SkewExceeded);
    }

    var finalMiss = failAligner.SelectRenderFrame(
      1_000_000L + (AudioConstants.MaxConsecutiveSkewMisses - 1) * 100_000L,
      false,
      renderOut,
      failQueue.TryPop);
    Assert.True(finalMiss.SkewExceeded);
  }

  [Fact]
  public void IdleSilenceClearsDegradedState()
  {
    var queue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    var frame = new float[AudioConstants.RenderFrameSamples];
    Array.Fill(frame, 0.25f);
    queue.Push(frame, 1_500_000L, 0, false);

    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    var renderOut = new float[AudioConstants.RenderFrameSamples];

    for (var i = 0; i < AudioConstants.DegradedSkewMisses; i++)
    {
      var miss = aligner.SelectRenderFrame(1_000_000L + i * 100_000L, false, renderOut, queue.TryPop);
      Assert.Equal(i >= AudioConstants.DegradedSkewMisses - 1, miss.Degraded);
    }

    // Move mic timeline past the queued frame while loopback goes silent/empty
    var idle = aligner.SelectRenderFrame(2_000_000L, false, renderOut, queue.TryPop);
    Assert.False(idle.Paired);
    Assert.False(idle.Degraded);
    Assert.True(idle.Recovered);
    Assert.Equal(1, idle.StaleFramesDiscarded);
    Assert.Null(idle.Delta100Ns);
  }

  [Fact]
  public void EpochResetTriggersAecReset()
  {
    var queue = new FrameRingQueue(8, AudioConstants.RenderFrameSamples);
    var frame = new float[AudioConstants.RenderFrameSamples];
    queue.Push(frame, 1_000_000L, 0, resetEpoch: true);

    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);
    var renderOut = new float[AudioConstants.RenderFrameSamples];

    var fromRender = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);
    Assert.True(fromRender.ResetAec);

    var fromMic = aligner.SelectRenderFrame(1_100_000L, micResetEpoch: true, renderOut, queue.TryPop);
    Assert.True(fromMic.ResetAec);
  }

  [Theory]
  [InlineData(20)]
  [InlineData(50)]
  public void RenderQueueCapacityPreventsSkewLimitCycleAfterProcessingStall(int stallFrames)
  {
    var micQueue = new FrameRingQueue(AudioConstants.RingQueueCapacity, AudioConstants.FrameSamples);
    var renderQueue = new FrameRingQueue(AudioConstants.RenderRingQueueCapacity, AudioConstants.RenderFrameSamples);
    var micFrame = new float[AudioConstants.FrameSamples];
    var renderFrame = new float[AudioConstants.RenderFrameSamples];
    var poppedMic = new float[AudioConstants.FrameSamples];
    var renderOut = new float[AudioConstants.RenderFrameSamples];
    var aligner = new FrameAligner(AudioConstants.RenderFrameSamples);

    Assert.True(AudioConstants.RenderRingQueueCapacity > AudioConstants.RingQueueCapacity);

    // Simulate a processing thread stall where both capture streams keep pushing synchronized 10 ms frames.
    for (var i = 0; i < stallFrames; i++)
    {
      var qpc = 1_000_000L + i * AudioConstants.FrameDuration100Ns;
      Array.Fill(micFrame, 0.2f);
      Array.Fill(renderFrame, (i + 1) * 0.001f);
      micQueue.Push(micFrame, qpc, i * AudioConstants.FrameSamples, false);
      renderQueue.Push(renderFrame, qpc, i * AudioConstants.FrameSamples, false);
    }

    // Drain stall backlog first; every retained mic frame must pair immediately without degrading.
    while (micQueue.TryPop(poppedMic, out var micQpc, out _, out var micReset))
    {
      var aligned = aligner.SelectRenderFrame(micQpc, micReset, renderOut, renderQueue.TryPop);
      Assert.True(aligned.Paired);
      Assert.False(aligned.Degraded);
      Assert.False(aligned.SkewExceeded);
    }

    var overflowsAfterRecovery = renderQueue.Overflows;
    if (stallFrames <= AudioConstants.RenderRingQueueCapacity)
    {
      Assert.Equal(0, overflowsAfterRecovery);
    }

    // Process 100 subsequent live frames; every frame must pair cleanly with zero further overflows.
    for (var step = 0; step < 100; step++)
    {
      var i = stallFrames + step;
      var qpc = 1_000_000L + i * AudioConstants.FrameDuration100Ns;
      Array.Fill(renderFrame, (i + 1) * 0.001f);
      micQueue.Push(micFrame, qpc, i * AudioConstants.FrameSamples, false);
      renderQueue.Push(renderFrame, qpc, i * AudioConstants.FrameSamples, false);

      while (micQueue.TryPop(poppedMic, out var micQpc, out _, out var micReset))
      {
        var aligned = aligner.SelectRenderFrame(micQpc, micReset, renderOut, renderQueue.TryPop);
        Assert.True(aligned.Paired);
        Assert.False(aligned.Degraded);
        Assert.False(aligned.SkewExceeded);
      }
    }

    Assert.Equal(overflowsAfterRecovery, renderQueue.Overflows);
  }
}
