using System.Runtime.InteropServices;

namespace MiniAec.Audio;

internal sealed partial class MmcssScope : IDisposable
{
  private nint _handle;

  private MmcssScope(nint handle)
  {
    _handle = handle;
  }

  public static MmcssScope Enter(string taskName = "Pro Audio")
  {
    uint taskIndex = 0;
    var handle = AvSetMmThreadCharacteristics(taskName, ref taskIndex);
    return new MmcssScope(handle);
  }

  public void Dispose()
  {
    var handle = Interlocked.Exchange(ref _handle, 0);
    if (handle != 0)
    {
      AvRevertMmThreadCharacteristics(handle);
    }
  }

  [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
  private static partial nint AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);

  [LibraryImport("avrt.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  private static partial bool AvRevertMmThreadCharacteristics(nint avrtHandle);
}
