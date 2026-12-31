using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UsbSaverForBeyond;

/// <summary>The app icon, drawn in code: a four-blade fan.</summary>
internal static class AppIcon
{
    private static readonly int[] Sizes = [16, 24, 32, 48, 256];

    /// <summary>256 x 256, for the window and the tray.</summary>
    public static ImageSource ImageSource { get; } = Render(256);

    /// <summary>Writes the 256 x 256 PNG. The parent folder is created when needed.</summary>
    public static void SavePng(string path)
    {
        EnsureFolder(path);
        File.WriteAllBytes(path, Png(256));
    }

    /// <summary>The tray icon file: 16, 24, 32, 48 and 256 as PNG entries.</summary>
    public static byte[] IcoBytes()
    {
        var images = Sizes.Select(Png).ToArray();
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((short)0); // reserved
            writer.Write((short)1); // an icon
            writer.Write((short)Sizes.Length);
            var offset = 6 + 16 * Sizes.Length;
            for (var i = 0; i < Sizes.Length; i++)
            {
                var size = Sizes[i];
                writer.Write((byte)(size >= 256 ? 0 : size));
                writer.Write((byte)(size >= 256 ? 0 : size));
                writer.Write((byte)0); // no palette
                writer.Write((byte)0); // reserved
                writer.Write((short)1); // one colour plane
                writer.Write((short)32); // 32 bits per pixel
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) writer.Write(image);
        }
        return stream.ToArray();
    }

    public static void SaveIco(string path)
    {
        EnsureFolder(path);
        File.WriteAllBytes(path, IcoBytes());
    }

    private static BitmapSource Render(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 100.0, size / 100.0));
            dc.DrawRoundedRectangle(Theme.Brush(Theme.Selected), null, new Rect(2, 2, 96, 96), 20, 20);
            var blade = new StreamGeometry();
            using (var c = blade.Open())
            {
                c.BeginFigure(new Point(0, -7), true, true);
                c.BezierTo(new Point(-14, -16), new Point(-12, -38), new Point(4, -38), true, true);
                c.BezierTo(new Point(20, -38), new Point(22, -18), new Point(7, 0), true, true);
            }
            blade.Freeze();
            dc.PushTransform(new TranslateTransform(50, 50));
            for (var i = 0; i < 4; i++)
            {
                dc.PushTransform(new RotateTransform(i * 90));
                dc.DrawGeometry(Theme.Brush(Theme.Text), null, blade);
                dc.Pop();
            }
            dc.DrawEllipse(Theme.Brush(Theme.Selected), null, new Point(0, 0), 8, 8);
            dc.Pop();
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze(); // the icon is shared, whatever thread asks first
        return bitmap;
    }

    private static byte[] Png(int size)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(size)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void EnsureFolder(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
    }
}
