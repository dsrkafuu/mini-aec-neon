using System.Buffers.Binary;
using MiniAec.Tray;
using Xunit;

namespace MiniAec.Tests;

public sealed class IcoFrameLoaderTests
{
  [Theory]
  [InlineData("MiniAec.Assets.icon.ico")]
  [InlineData("MiniAec.Assets.tray-dark.ico")]
  public void EmbeddedIconsContainExactPngFramesAcrossTaskbarDpiSizes(string resourceName)
  {
    using var stream = typeof(IcoFrameLoader).Assembly.GetManifestResourceStream(resourceName);
    Assert.NotNull(stream);

    var bytes = new byte[stream.Length];
    stream.ReadExactly(bytes);

    int[] expectedSizes = [16, 20, 24, 32, 48];
    foreach (var size in expectedSizes)
    {
      var frame = IcoFrameLoader.SelectBestFrame(bytes, size);
      Assert.True(frame.Length >= 24);

      // PNG signature: 89 50 4E 47 0D 0A 1A 0A
      Assert.Equal(0x89, frame[0]);
      Assert.Equal((byte)'P', frame[1]);
      Assert.Equal((byte)'N', frame[2]);
      Assert.Equal((byte)'G', frame[3]);

      // IHDR width and height (big-endian uint32 at offsets 16 and 20)
      var width = BinaryPrimitives.ReadInt32BigEndian(frame.Slice(16, 4));
      var height = BinaryPrimitives.ReadInt32BigEndian(frame.Slice(20, 4));
      Assert.Equal(size, width);
      Assert.Equal(size, height);
    }

    var handle = IcoFrameLoader.LoadEmbeddedIcon(resourceName, 32);
    Assert.NotEqual(0, handle);
    Assert.True(IcoFrameLoader.DestroyIcon(handle));
  }
}
