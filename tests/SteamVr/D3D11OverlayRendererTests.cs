using System.Runtime.InteropServices;
using UsbSaverForBeyond;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace UsbSaverForBeyond.Tests;

public sealed class D3D11OverlayRendererTests
{
    private static byte[] Row(byte b0, byte b1, byte b2, byte b3, int width)
    {
        var row = new byte[width * 4];
        for (var x = 0; x < width; x++)
        {
            row[x * 4] = b0;
            row[x * 4 + 1] = b1;
            row[x * 4 + 2] = b2;
            row[x * 4 + 3] = b3;
        }
        return row;
    }

    [Fact]
    public void Texture_is_reused_and_rows_stay_top_first()
    {
        // A real D3D11 device on the WARP driver; OpenVR is not involved.
        var result = D3D11.D3D11CreateDevice(
            IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport, [FeatureLevel.Level_11_0],
            out var device, out var context);
        Assert.True(result.Success, result.Description);
        using var renderer = new D3D11OverlayRenderer(device, context);

        const int width = 4, height = 3;
        var top = Row(1, 2, 3, 255, width);
        var middle = Row(4, 5, 6, 255, width);
        var bottom = Row(7, 8, 9, 255, width);
        var frame = top.Concat(middle).Concat(bottom).ToArray();

        var first = renderer.Upload(width, height, frame);
        var again = renderer.Upload(width, height, frame);
        Assert.Equal(first, again);  // the texture is reused between frames
        var texture = renderer.Texture;
        Assert.NotNull(texture);
        var description = texture!.Description;
        Assert.Equal(Format.B8G8R8A8_UNorm, description.Format);
        Assert.Equal((uint)width, description.Width);
        Assert.Equal((uint)height, description.Height);
        Assert.Equal(BindFlags.ShaderResource, description.BindFlags);
        Assert.Equal(ResourceUsage.Default, description.Usage);
        renderer.Flush();

        using var staging = device.CreateTexture2D(new Texture2DDescription(
            Format.B8G8R8A8_UNorm, width, height, arraySize: 1, mipLevels: 1, bindFlags: BindFlags.None,
            usage: ResourceUsage.Staging, cpuAccessFlags: CpuAccessFlags.Read));
        context.CopyResource(staging, texture);
        var mapped = context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var pitch = (int)mapped.RowPitch;
            var rows = new byte[height][];
            for (var y = 0; y < height; y++)
            {
                rows[y] = new byte[pitch];
                Marshal.Copy(IntPtr.Add(mapped.DataPointer, y * pitch), rows[y], 0, pitch);
            }
            // Row 0 of the texture holds the first frame row: no flip.
            Assert.Equal(top, rows[0][..(width * 4)]);
            Assert.Equal(middle, rows[1][..(width * 4)]);
            Assert.Equal(bottom, rows[2][..(width * 4)]);
        }
        finally
        {
            context.Unmap(staging, 0);
        }

        var small = Row(10, 11, 12, 255, 2).Concat(Row(13, 14, 15, 255, 2)).ToArray();
        renderer.Upload(2, 2, small);
        Assert.Equal((uint)2, renderer.Texture!.Description.Width);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Creates_a_device_on_a_real_adapter(int adapter)
    {
        using var renderer = D3D11OverlayRenderer.Create(adapter);
        Assert.NotEqual(IntPtr.Zero, renderer.Upload(2, 2, new byte[16]));
        renderer.Flush();
    }
}
