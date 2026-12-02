using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class FrameAlignerTests
{
  [Fact]
  public void PairsWithinFiveMsAndDiscardsStaleRenderFrames()
  {
    var queue = new FrameRingQueue(8);
    var frame = new float[AudioConstants.FrameSamples];

    Array.Fill(frame, 0.1f);
    queue.Push(frame, 900_000L, 0, false); // -100_000 -> stale (-10 ms)
    Array.Fill(frame, 0.2f);
    queue.Push(frame, 960_000L, 480, false); // -40_000 -> within -5 ms tolerance

    var aligner = new FrameAligner();
    var renderOut = new float[AudioConstants.FrameSamples];
    var result = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);

    Assert.True(result.Paired);
    Assert.False(result.Degraded);
    Assert.False(result.SkewExceeded);
    Assert.Equal(1, result.StaleFramesDiscarded);
    Assert.Equal(-40_000L, result.Delta100Ns);
    Assert.Equal(0.2f, renderOut[0]);
  }

  [Fact]
  public void IdleLoopbackSilenceKeepsHealthyAndDoesNotDegrade()
  {
    var queue = new FrameRingQueue(8);
    var aligner = new FrameAligner();
    var renderOut = new float[AudioConstants.FrameSamples];
    Array.Fill(renderOut, 0.9f);

    var result = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);

    Assert.False(result.Paired);
    Assert.False(result.Degraded);
    Assert.False(result.SkewExceeded);
    Assert.Null(result.Delta100Ns);
    Assert.All(renderOut, s => Assert.Equal(0.0f, s));
  }

  [Fact]
  public void SustainedSkewDegradesFailsAtLimitAndRecoversWhenHealthy()
  {
    var queue = new FrameRingQueue(8);
    var frame = new float[AudioConstants.FrameSamples];
    Array.Fill(frame, 0.3f);
    const long targetQpc = 20_000_000L;
    queue.Push(frame, targetQpc, 0, false); // far ahead of mic

    var aligner = new FrameAligner();
    var renderOut = new float[AudioConstants.FrameSamples];

    for (var i = 0; i < AudioConstants.MaxConsecutiveSkewMisses - 1; i++)
    {
      var miss = aligner.SelectRenderFrame(1_000_000L + i * 100_000L, false, renderOut, queue.TryPop);
      Assert.False(miss.Paired);
      Assert.True(miss.Degraded);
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
    var failQueue = new FrameRingQueue(8);
    failQueue.Push(frame, 50_000_000L, 0, false);
    var failAligner = new FrameAligner();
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
  public void EpochResetTriggersAecReset()
  {
    var queue = new FrameRingQueue(8);
    var frame = new float[AudioConstants.FrameSamples];
    queue.Push(frame, 1_000_000L, 0, resetEpoch: true);

    var aligner = new FrameAligner();
    var renderOut = new float[AudioConstants.FrameSamples];

    var fromRender = aligner.SelectRenderFrame(1_000_000L, micResetEpoch: false, renderOut, queue.TryPop);
    Assert.True(fromRender.ResetAec);

    var fromMic = aligner.SelectRenderFrame(1_100_000L, micResetEpoch: true, renderOut, queue.TryPop);
    Assert.True(fromMic.ResetAec);
  }
}
