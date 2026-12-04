namespace MiniAec.Audio;

public interface INoiseSuppressor : IDisposable
{
  void Process(ReadOnlySpan<float> input, Span<float> output);

  void Reset();
}
