using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace UsbSaverForBeyond;

/// <summary>The overlay picture: one B8G8R8A8 texture on the adapter SteamVR uses, updated per frame.</summary>
internal sealed class D3D11OverlayRenderer : IOverlayRenderer
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private ID3D11Texture2D? _texture;
    private int _width;
    private int _height;

    internal D3D11OverlayRenderer(ID3D11Device device, ID3D11DeviceContext context)
    {
        _device = device;
        _context = context;
    }

    /// <summary>For the read-back test.</summary>
    internal ID3D11Texture2D? Texture => _texture;

    /// <summary>Create the device on the DXGI adapter OpenVR reports, or the default adapter.</summary>
    public static D3D11OverlayRenderer Create(int adapterIndex)
    {
        using IDXGIAdapter1? adapter = adapterIndex >= 0 ? FindAdapter((uint)adapterIndex) : null;
        var result = D3D11.D3D11CreateDevice(
            adapter?.NativePointer ?? IntPtr.Zero,
            adapter is null ? DriverType.Hardware : DriverType.Unknown, // D3D11 refuses Hardware with an adapter
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_0], out var device, out var context);
        if (result.Failure) throw new InvalidOperationException($"D3D11CreateDevice failed: {result.Description}");
        return new D3D11OverlayRenderer(device, context);
    }

    public IntPtr Upload(int width, int height, ReadOnlySpan<byte> pixels)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "frame size must be positive");
        if (pixels.Length != (long)width * height * 4)
            throw new ArgumentException("frame size does not match width and height", nameof(pixels));
        if (_texture is null || _width != width || _height != height)
        {
            _texture?.Dispose();
            _texture = null;
            var description = new Texture2DDescription(
                Format.B8G8R8A8_UNorm, (uint)width, (uint)height, arraySize: 1, mipLevels: 1,
                bindFlags: BindFlags.ShaderResource, usage: ResourceUsage.Default, cpuAccessFlags: CpuAccessFlags.None);
            var texture = _device.CreateTexture2D(description);
            _texture = texture;
            _width = width;
            _height = height;
        }
        // Rows are top first in both the frame and the texture, so they are copied without a flip.
        _context.UpdateSubresource(pixels, _texture, 0, (uint)(width * 4), (uint)(width * 4 * height), null);
        return _texture.NativePointer;
    }

    public void Flush() => _context.Flush();

    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;
        _context.Dispose();
        _device.Dispose();
    }

    private static IDXGIAdapter1? FindAdapter(uint index)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        if (factory.EnumAdapters1(index, out var adapter).Success) return adapter;
        Trace.TraceWarning("DXGI adapter {0} is unavailable; using the default adapter", index);
        return null;
    }
}
