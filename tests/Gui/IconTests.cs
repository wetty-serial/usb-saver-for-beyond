using System.IO;
using System.Windows.Media.Imaging;

namespace UsbSaverForBeyond.Tests;

public sealed class IconTests
{
    [StaFact]
    public void Icon_is_written_as_png_and_ico()
    {
        var folder = Path.Combine(Path.GetTempPath(), "bc-cs-icon-" + Guid.NewGuid().ToString("N"));
        try
        {
            var pngPath = Path.Combine(folder, "sub", "icon.png");
            AppIcon.SavePng(pngPath);
            var png = File.ReadAllBytes(pngPath);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
            var frame = BitmapFrame.Create(new MemoryStream(png));
            Assert.Equal((256, 256), (frame.PixelWidth, frame.PixelHeight));
            var source = Assert.IsAssignableFrom<BitmapSource>(AppIcon.ImageSource);
            Assert.Equal((256, 256), (source.PixelWidth, source.PixelHeight));

            var ico = AppIcon.IcoBytes();
            Assert.Equal((0, 0, 1, 0, 5, 0), ((int)ico[0], (int)ico[1], (int)ico[2], (int)ico[3], (int)ico[4], (int)ico[5]));
            int[] sizes = [16, 24, 32, 48, 256];
            var total = 6 + 16 * sizes.Length;
            for (var i = 0; i < sizes.Length; i++)
            {
                var at = 6 + 16 * i;
                var expected = sizes[i] >= 256 ? 0 : sizes[i];
                Assert.Equal((expected, expected), ((int)ico[at], (int)ico[at + 1]));
                Assert.Equal(0, ico[at + 2]); // no palette
                Assert.Equal(0, ico[at + 3]); // reserved
                Assert.Equal((1, 32), (BitConverter.ToInt16(ico, at + 4), BitConverter.ToInt16(ico, at + 6)));
                var length = BitConverter.ToInt32(ico, at + 8);
                var offset = BitConverter.ToInt32(ico, at + 12);
                total += length;
                Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, ico[offset..(offset + 8)]);
                var entry = BitmapFrame.Create(new MemoryStream(ico, offset, length));
                Assert.Equal((sizes[i], sizes[i]), (entry.PixelWidth, entry.PixelHeight));
            }
            Assert.Equal(total, ico.Length);

            var icoPath = Path.Combine(folder, "UsbSaverForBeyond.ico");
            AppIcon.SaveIco(icoPath);
            Assert.Equal(ico, File.ReadAllBytes(icoPath));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
