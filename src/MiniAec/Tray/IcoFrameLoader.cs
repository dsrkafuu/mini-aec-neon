using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace MiniAec.Tray;

internal static partial class IcoFrameLoader
{
  private const uint IconVersion = 0x0003_0000;

  public static ReadOnlySpan<byte> SelectBestFrame(ReadOnlySpan<byte> icoBytes, int desiredPixelSize)
  {
    if (icoBytes.Length < 6)
    {
      throw new InvalidDataException("ICO data is too small.");
    }

    var reserved = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes[..2]);
    var type = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(2, 2));
    var count = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.Slice(4, 2));
    if (reserved != 0 || type != 1 || count == 0 || icoBytes.Length < 6 + count * 16)
    {
      throw new InvalidDataException("Invalid ICO header.");
    }

    var exactOffset = -1;
    var exactSize = 0;

    var smallestLargerWidth = int.MaxValue;
    var smallestLargerOffset = -1;
    var smallestLargerSize = 0;

    var largestWidth = -1;
    var largestOffset = -1;
    var largestSize = 0;

    for (var i = 0; i < count; i++)
    {
      var entryOffset = 6 + i * 16;
      var width = icoBytes[entryOffset] == 0 ? 256 : icoBytes[entryOffset];
      var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(entryOffset + 8, 4));
      var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(icoBytes.Slice(entryOffset + 12, 4));

      if ((ulong)dataOffset + dataSize > (ulong)icoBytes.Length || dataSize > int.MaxValue || dataOffset > int.MaxValue)
      {
        throw new InvalidDataException($"ICO entry {i} points outside the image buffer.");
      }

      if (width == desiredPixelSize)
      {
        exactOffset = (int)dataOffset;
        exactSize = (int)dataSize;
        break;
      }

      if (width > desiredPixelSize && width < smallestLargerWidth)
      {
        smallestLargerWidth = width;
        smallestLargerOffset = (int)dataOffset;
        smallestLargerSize = (int)dataSize;
      }

      if (width > largestWidth)
      {
        largestWidth = width;
        largestOffset = (int)dataOffset;
        largestSize = (int)dataSize;
      }
    }

    if (exactOffset >= 0)
    {
      return icoBytes.Slice(exactOffset, exactSize);
    }

    if (smallestLargerOffset >= 0)
    {
      return icoBytes.Slice(smallestLargerOffset, smallestLargerSize);
    }

    if (largestOffset >= 0)
    {
      return icoBytes.Slice(largestOffset, largestSize);
    }

    throw new InvalidDataException("ICO contains no valid image entries.");
  }

  public static unsafe nint CreateIconHandle(ReadOnlySpan<byte> icoBytes, int desiredPixelSize)
  {
    var frame = SelectBestFrame(icoBytes, desiredPixelSize);
    fixed (byte* ptr = frame)
    {
      var handle = CreateIconFromResourceEx(
        ptr,
        (uint)frame.Length,
        fIcon: true,
        IconVersion,
        desiredPixelSize,
        desiredPixelSize,
        0);
      if (handle == 0)
      {
        throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateIconFromResourceEx failed.");
      }

      return handle;
    }
  }

  public static nint LoadEmbeddedIcon(string resourceName, int desiredPixelSize)
  {
    using var stream = typeof(IcoFrameLoader).Assembly.GetManifestResourceStream(resourceName)
      ?? throw new FileNotFoundException($"Embedded icon resource '{resourceName}' was not found.");
    var bytes = new byte[stream.Length];
    stream.ReadExactly(bytes);
    return CreateIconHandle(bytes, desiredPixelSize);
  }

  [LibraryImport("user32.dll", SetLastError = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool DestroyIcon(nint hIcon);

  [LibraryImport("user32.dll", SetLastError = true)]
  private static unsafe partial nint CreateIconFromResourceEx(
    byte* presbits,
    uint dwResSize,
    [MarshalAs(UnmanagedType.Bool)] bool fIcon,
    uint dwVer,
    int cxDesired,
    int cyDesired,
    uint flags);
}
