using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class FrameRingQueueTests
{
  [Fact]
  public void BoundedQueueIsLatestWinsAndTracksOverflows()
  {
    var queue = new FrameRingQueue(AudioConstants.RingQueueCapacity);
    var frame = new float[AudioConstants.FrameSamples];

    for (var i = 0; i < AudioConstants.RingQueueCapacity + 2; i++)
    {
      Array.Fill(frame, i);
      var (depth, overflows) = queue.Push(frame, i * 100_000L, i * 480L, resetEpoch: false);
      Assert.True(depth <= AudioConstants.RingQueueCapacity);
      Assert.Equal(Math.Max(0, i - AudioConstants.RingQueueCapacity + 1), overflows);
    }

    Assert.Equal(AudioConstants.RingQueueCapacity, queue.Depth);
    Assert.Equal(2, queue.Overflows);
    Assert.Equal(2, queue.Discarded);

    var output = new float[AudioConstants.FrameSamples];
    var status = queue.Pop(0, output, out var qpc, out var pos, out _);
    Assert.Equal(PopStatus.Frame, status);
    Assert.Equal(200_000L, qpc);
    Assert.Equal(960L, pos);
    Assert.Equal(2.0f, output[0]);
  }

  [Fact]
  public void CompleteAndFailBehaveCleanly()
  {
    var queue = new FrameRingQueue(4);
    var frame = new float[AudioConstants.FrameSamples];
    var output = new float[AudioConstants.FrameSamples];

    Assert.False(queue.TryPop(output, out _, out _, out _));

    queue.Push(frame, 100_000L, 0, false);
    queue.Complete();

    Assert.Equal(PopStatus.Frame, queue.Pop(0, output, out _, out _, out _));
    Assert.Equal(PopStatus.Completed, queue.Pop(0, output, out _, out _, out _));

    var failQueue = new FrameRingQueue(4);
    failQueue.Push(frame, 100_000L, 0, false);
    failQueue.Fail();
    Assert.Equal(0, failQueue.Depth);
    Assert.Equal(PopStatus.Completed, failQueue.Pop(0, output, out _, out _, out _));
  }

  [Fact]
  public void StereoFrameQueuePreservesFullInterleavedFrame()
  {
    var queue = new FrameRingQueue(4, AudioConstants.RenderFrameSamples);
    var frame = new float[AudioConstants.RenderFrameSamples];
    for (var i = 0; i < frame.Length; i++)
    {
      frame[i] = (i % 2 == 0) ? 0.25f : -0.5f;
    }

    queue.Push(frame, 100_000L, 480L, resetEpoch: false);

    var output = new float[AudioConstants.RenderFrameSamples];
    Assert.Equal(PopStatus.Frame, queue.Pop(0, output, out var qpc, out var pos, out _));
    Assert.Equal(100_000L, qpc);
    Assert.Equal(480L, pos);
    Assert.Equal(0.25f, output[0]);
    Assert.Equal(-0.5f, output[1]);
    Assert.Equal(0.25f, output[AudioConstants.RenderFrameSamples - 2]);
    Assert.Equal(-0.5f, output[AudioConstants.RenderFrameSamples - 1]);
  }
}
