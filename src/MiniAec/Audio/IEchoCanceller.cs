namespace MiniAec.Audio;

public interface IEchoCanceller : IDisposable
{
  void Process(ReadOnlySpan<float> render, ReadOnlySpan<float> capture, Span<float> output);

  void Reset();
}
