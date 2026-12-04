using MiniAec.Audio;
using Xunit;

namespace MiniAec.Tests;

public sealed class FrameAccumulatorTests
{
  [Fact]
  public void FrameTimestampsFollowPacketOffsetsAcrossBoundaries()
  {
    var accumulator = new FrameAccumulator();
    var emitted = new List<(float FirstSample, long Qpc, long Pos, bool Reset)>();

    var pkt1 = Enumerable.Repeat(0.25f, 200).ToArray();
    var pkt2 = Enumerable.Repeat(0.5f, 760).ToArray();

    accumulator.PushPacket(
      pkt1,
      new PacketMetadata(200, false, false, false, 1_000, 5_000_000),
      (samples, qpc, pos, reset) => emitted.Add((samples[0], qpc, pos, reset)));

    Assert.Empty(emitted);

    accumulator.PushPacket(
      pkt2,
      new PacketMetadata(760, false, false, false, 1_200, 5_000_000 + FrameAccumulator.SampleOffset100Ns(200)),
      (samples, qpc, pos, reset) => emitted.Add((samples[0], qpc, pos, reset)));

    Assert.Equal(2, emitted.Count);
    Assert.Equal(0.25f, emitted[0].FirstSample);
    Assert.Equal(5_000_000L, emitted[0].Qpc);
    Assert.Equal(1_000L, emitted[0].Pos);
    Assert.False(emitted[0].Reset);

    Assert.Equal(0.5f, emitted[1].FirstSample);
    Assert.Equal(5_000_000L + AudioConstants.FrameDuration100Ns, emitted[1].Qpc);
    Assert.Equal(1_480L, emitted[1].Pos);
    Assert.False(emitted[1].Reset);
  }

  [Fact]
  public void DataDiscontinuityClearsPartialFrameWithoutResettingAecEpoch()
  {
    var accumulator = new FrameAccumulator();
    var emitted = new List<(float[] Samples, bool Reset)>();

    var partial = Enumerable.Repeat(0.75f, 100).ToArray();
    accumulator.PushPacket(
      partial,
      new PacketMetadata(100, false, false, false, 0, 100_000),
      (_, _, _, _) => Assert.Fail("Partial packet must not emit a frame."));

    var next = Enumerable.Repeat(0.5f, 960).ToArray();
    accumulator.PushPacket(
      next,
      new PacketMetadata(960, false, DataDiscontinuity: true, TimestampError: false, 100, 200_000),
      (samples, _, _, reset) => emitted.Add((samples.ToArray(), reset)));

    Assert.Equal(2, emitted.Count);
    Assert.False(emitted[0].Reset);
    Assert.False(emitted[1].Reset);
    Assert.All(emitted[0].Samples, s => Assert.Equal(0.5f, s));
  }

  [Fact]
  public void TimestampErrorClearsPartialFrameAndMarksFirstNewFrameOnly()
  {
    var accumulator = new FrameAccumulator();
    var emitted = new List<(float[] Samples, bool Reset)>();

    var partial = Enumerable.Repeat(0.75f, 100).ToArray();
    accumulator.PushPacket(
      partial,
      new PacketMetadata(100, false, false, false, 0, 100_000),
      (_, _, _, _) => Assert.Fail("Partial packet must not emit a frame."));

    var next = Enumerable.Repeat(0.5f, 960).ToArray();
    accumulator.PushPacket(
      next,
      new PacketMetadata(960, false, DataDiscontinuity: false, TimestampError: true, 100, 200_000),
      (samples, _, _, reset) => emitted.Add((samples.ToArray(), reset)));

    Assert.Equal(2, emitted.Count);
    Assert.True(emitted[0].Reset);
    Assert.False(emitted[1].Reset);
    Assert.All(emitted[0].Samples, s => Assert.Equal(0.5f, s));
  }

  [Fact]
  public void StereoAccumulatorPreservesInterleavedChannelsAndFrameTimestamps()
  {
    var accumulator = new FrameAccumulator(AudioConstants.RenderChannels);
    var emitted = new List<(float[] Samples, long Qpc, long Pos, bool Reset)>();

    var pkt1 = new float[200 * AudioConstants.RenderChannels];
    for (var i = 0; i < 200; i++)
    {
      pkt1[i * 2] = 0.25f;
      pkt1[i * 2 + 1] = -0.25f;
    }

    var pkt2 = new float[760 * AudioConstants.RenderChannels];
    for (var i = 0; i < 760; i++)
    {
      pkt2[i * 2] = 0.5f;
      pkt2[i * 2 + 1] = -0.5f;
    }

    accumulator.PushPacket(
      pkt1,
      new PacketMetadata(200, false, false, false, 1_000, 5_000_000),
      (_, _, _, _) => Assert.Fail("Partial stereo packet must not emit a frame."));

    accumulator.PushPacket(
      pkt2,
      new PacketMetadata(760, false, false, false, 1_200, 5_000_000 + FrameAccumulator.SampleOffset100Ns(200)),
      (samples, qpc, pos, reset) => emitted.Add((samples.ToArray(), qpc, pos, reset)));

    Assert.Equal(2, emitted.Count);
    Assert.Equal(AudioConstants.RenderFrameSamples, emitted[0].Samples.Length);
    Assert.Equal(0.25f, emitted[0].Samples[0]);
    Assert.Equal(-0.25f, emitted[0].Samples[1]);
    Assert.Equal(0.5f, emitted[0].Samples[200 * 2]);
    Assert.Equal(-0.5f, emitted[0].Samples[200 * 2 + 1]);
    Assert.Equal(5_000_000L, emitted[0].Qpc);
    Assert.Equal(1_000L, emitted[0].Pos);
    Assert.False(emitted[0].Reset);

    Assert.Equal(AudioConstants.RenderFrameSamples, emitted[1].Samples.Length);
    Assert.Equal(0.5f, emitted[1].Samples[0]);
    Assert.Equal(-0.5f, emitted[1].Samples[1]);
    Assert.Equal(5_000_000L + AudioConstants.FrameDuration100Ns, emitted[1].Qpc);
    Assert.Equal(1_480L, emitted[1].Pos);
    Assert.False(emitted[1].Reset);
  }

  [Fact]
  public void SilentAndSanitizationAreHandledDeterministically()
  {
    var accumulator = new FrameAccumulator();
    var emitted = new List<float[]>();

    var bogus = Enumerable.Repeat(0.9f, AudioConstants.FrameSamples).ToArray();
    var silentSanitized = accumulator.PushPacket(
      bogus,
      new PacketMetadata(AudioConstants.FrameSamples, Silent: true, false, false, 0, 0),
      (samples, _, _, _) => emitted.Add(samples.ToArray()));

    Assert.Equal(0, silentSanitized);
    Assert.Single(emitted);
    Assert.All(emitted[0], s => Assert.Equal(0.0f, s));

    var dirty = new float[AudioConstants.FrameSamples];
    dirty[0] = float.NaN;
    dirty[1] = float.PositiveInfinity;
    dirty[2] = float.NegativeInfinity;
    dirty[3] = 2.5f;
    dirty[4] = -3.0f;

    var sanitized = accumulator.PushPacket(
      dirty,
      new PacketMetadata(AudioConstants.FrameSamples, Silent: false, false, false, 480, 100_000),
      (samples, _, _, _) => emitted.Add(samples.ToArray()));

    Assert.Equal(5, sanitized);
    Assert.Equal(2, emitted.Count);
    Assert.Equal(0.0f, emitted[1][0]);
    Assert.Equal(0.0f, emitted[1][1]);
    Assert.Equal(0.0f, emitted[1][2]);
    Assert.Equal(1.0f, emitted[1][3]);
    Assert.Equal(-1.0f, emitted[1][4]);
  }
}
