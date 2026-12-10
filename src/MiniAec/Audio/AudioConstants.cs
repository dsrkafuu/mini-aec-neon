namespace MiniAec.Audio;

internal static class AudioConstants
{
  public const int SampleRateHz = 48_000;
  public const int Channels = 1;
  public const int RenderChannels = 2;
  public const int FrameSamples = 480;
  public const int RenderFrameSamples = FrameSamples * RenderChannels;
  public const long QpcTicksPerSecond = 10_000_000L;
  public const long FrameDuration100Ns = 100_000L;
  public const long AlignmentTolerance100Ns = 80_000L;
  public const long MaximumSkew100Ns = 1_000_000L;
  public const int CaptureBufferPeriods = 3;
  public const int RingQueueCapacity = 8;
  public const int RenderRingQueueCapacity = 32;
  public const int DegradedSkewMisses = 3;
  public const int MaxConsecutiveSkewMisses = 50;
  public const int HealthyRecoveryFrames = 10;
  public const int MaxConsecutiveAecFailures = 3;
  public const int MaxConsecutiveDenoiseFailures = 3;
  public const int CaptureWaitMs = 50;
  public const int OutputWaitMs = 100;
  public const int StartTimeoutMs = 10_000;
}
