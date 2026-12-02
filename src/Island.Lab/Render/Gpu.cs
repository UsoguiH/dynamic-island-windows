using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice;
using Vortice.Mathematics;

namespace Island.Lab.Render;

/// <summary>
/// D3D11 + D2D on a premultiplied-alpha flip-model swap chain, presented through
/// DirectComposition so the window has true per-pixel transparency at the monitor's refresh rate.
/// </summary>
public sealed class Gpu : IDisposable
{
    public readonly ID3D11Device Device;
    public readonly ID3D11DeviceContext Context;
    public readonly IDXGISwapChain1 SwapChain;
    public readonly ID2D1Factory1 D2DFactory;
    public readonly ID2D1DeviceContext D2D;
    public readonly IDWriteFactory DWrite;

    readonly GpuDevice _dev;
    readonly bool _ownsDevice;

    readonly IDCompositionDevice _dcomp;
    readonly IDCompositionTarget _target;
    readonly IDCompositionVisual _visual;
    // D2D draws the whole frame into an offscreen texture; Present copies the finished frame into the
    // swap chain's back buffer in one GPU copy. Drawing D2D straight into buffer 0 occasionally let a
    // half-drawn frame reach the screen (the body without content, or only the glow).
    readonly ID3D11Texture2D _frameTex;
    readonly ID3D11Texture2D _backTex;
    readonly ID2D1Bitmap1 _frame;
    public ID2D1Bitmap1 BackBuffer => _frame;
    /// <summary>The texture the frame is drawn into (what gets presented).</summary>
    public ID3D11Texture2D FrameTexture => _frameTex;

    /// <summary>Binds the frame target. Call before BeginDraw every frame.</summary>
    public void BeginFrame() => D2D.Target = _frame;

    /// <summary>How long the last Present took, ms (ISLAND_PERF).</summary>
    public static double LastPresentMs;

    public readonly int Width, Height;
    public readonly float Scale;

    /// <summary>A window's surface on a graphics device of its own (the island).</summary>
    public Gpu(nint hwnd, int width, int height, float scale) : this(new GpuDevice(), hwnd, width, height, scale, true) { }

    /// <summary>A window's surface on a device that outlives it (the stage scenes: see <see cref="GpuDevice"/>).</summary>
    public Gpu(GpuDevice device, nint hwnd, int width, int height, float scale) : this(device, hwnd, width, height, scale, false) { }

    Gpu(GpuDevice device, nint hwnd, int width, int height, float scale, bool ownsDevice)
    {
        Width = width; Height = height; Scale = scale;
        _dev = device; _ownsDevice = ownsDevice; device.Surfaces++;
        Device = device.Device; Context = device.Context; D2DFactory = device.D2DFactory; DWrite = device.DWrite;

        using var dxgiDevice = Device.QueryInterface<IDXGIDevice>();
        using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);

        SwapChain = factory.CreateSwapChainForComposition(Device, new SwapChainDescription1
        {
            Width = (uint)width,
            Height = (uint)height,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = Buffers,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
            Scaling = Scaling.Stretch,
        });

        _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
        _dcomp.CreateTargetForHwnd(hwnd, true, out _target).CheckError();
        _visual = _dcomp.CreateVisual();
        _visual.SetContent(SwapChain);
        _target.SetRoot(_visual);
        _dcomp.Commit();

        D2D = device.D2DDevice.CreateDeviceContext(DeviceContextOptions.None);
        _frameTex = Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });
        _backTex = SwapChain.GetBuffer<ID3D11Texture2D>(0);
        using (var surface = _frameTex.QueryInterface<IDXGISurface>())
            _frame = D2D.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
                new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
                96f * scale, 96f * scale, BitmapOptions.Target | BitmapOptions.CannotDraw));
        D2D.Target = _frame;
        D2D.SetDpi(96f * scale, 96f * scale);
        D2D.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
    }

    /// <summary>Presents the whole frame. Sync 1 waits for vsync; 0 presents immediately.</summary>
    public void Present(uint sync)
    {
        Context.CopyResource(_backTex, _frameTex);
        SwapChain.Present(sync, PresentFlags.None);
    }

    /// <summary>The device this surface draws on (a stage takes the island's: see <see cref="GpuDevice"/>).</summary>
    public GpuDevice Dev => _dev;

    // Three buffers: the one we fill next is never the one DWM is still showing, so copying into it
    // doesn't wait. It still holds the frame presented three presents ago: refresh it with what changed
    // in the last three frames (each buffer gets the whole frame on its first use), then tell DWM which
    // pixels moved.
    const int Buffers = 3;
    readonly Queue<RawRect[]> _recent = new();
    int _presents;

    /// <summary>Presents the frame, of which only the <paramref name="dirty"/> rectangles (device pixels) changed.</summary>
    public void Present(List<RawRect> dirty)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var rects = dirty.ToArray();
        bool first = _presents++ < Buffers;
        if (first) Context.CopyResource(_backTex, _frameTex);
        else
        {
            foreach (var r in rects) Copy(r);
            foreach (var old in _recent) foreach (var r in old) Copy(r);
        }
        BeforePresent?.Invoke(_backTex, _frameTex);
        // sync 0: the main loop already paces itself to the display (a blocking present would make it miss vblanks)
        if (first) SwapChain.Present(0, PresentFlags.None);
        else SwapChain.Present1(0, PresentFlags.None, new PresentParameters { DirtyRectangles = rects });
        _recent.Enqueue(rects);
        if (_recent.Count > Buffers - 1) _recent.Dequeue();
        LastPresentMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    /// <summary>ISLAND_VERIFY: sees the back buffer (and the frame) just before each present.</summary>
    public Action<ID3D11Texture2D, ID3D11Texture2D>? BeforePresent;

    void Copy(RawRect r) => Context.CopySubresourceRegion(_backTex, 0, (uint)r.Left, (uint)r.Top, 0, _frameTex, 0, new Box(r.Left, r.Top, 0, r.Right, r.Bottom, 1));

    public void Dispose()
    {
        D2D.Target = null;
        _frame.Dispose(); _frameTex.Dispose(); _backTex.Dispose(); D2D.Dispose();
        _visual.Dispose(); _target.Dispose(); _dcomp.Dispose();
        SwapChain.Dispose();
        _dev.Surfaces--;
        if (_ownsDevice) _dev.Dispose(); else _dev.Trim();
    }
}

/// <summary>
/// A graphics device and the factories that go with it. The island has one, and the stage scenes (the intro, a
/// session's Done, a job) draw on it too. They must: with a device of their own, whenever the island and the stage
/// both presented in the same refresh, each present waited some 16 ms for the other's, and for as long as the island
/// was animating under him he ran at 24 frames a second on a 144 Hz display (measured 2026-12-02 in the real island;
/// a longer frame queue and DXGI_PRESENT_DO_NOT_WAIT did not help, one device did: 143 a second). Before that the
/// stages had a second device, made once and kept, and before that one each: that left two system handles behind
/// each time (the driver's own), started and stopped ten driver threads, and one object forgotten by a scene kept
/// the whole device, with its full-screen frames, alive for good.
/// </summary>
public sealed class GpuDevice : IDisposable
{
    public readonly ID3D11Device Device;
    public readonly ID3D11DeviceContext Context;
    public readonly ID2D1Factory1 D2DFactory;
    public readonly ID2D1Device D2DDevice;
    public readonly IDWriteFactory DWrite;
    /// <summary>How many windows' surfaces draw on it now.</summary>
    public int Surfaces;

    public GpuDevice()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.PreventInternalThreadingOptimizations,
            [Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0], out Device!, out Context!).CheckError();
        using var dxgiDevice = Device.QueryInterface<IDXGIDevice>();
        using (var d1 = dxgiDevice.QueryInterface<IDXGIDevice1>()) d1.MaximumFrameLatency = 1;
        D2DFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        D2DDevice = D2DFactory.CreateDevice(dxgiDevice);
        DWrite = Vortice.DirectWrite.DWrite.DWriteCreateFactory<IDWriteFactory>();
    }

    /// <summary>The driver was reset or updated: this device can't draw any more and must be replaced.</summary>
    public bool Lost => Device.DeviceRemovedReason.Failure;

    /// <summary>
    /// Gives back what a closed surface held. D3D frees a released texture only at the next flush, and nothing
    /// flushes a device that has no surface left: without this a full-screen frame would stay in video memory.
    /// (What D2D keeps ready, glyphs above all, goes only when no surface is left: the island's are in use.)
    /// </summary>
    public void Trim()
    {
        Context.ClearState();
        Context.Flush();
        if (Surfaces <= 0) D2DDevice.ClearResources(0);
    }

    public void Dispose() { DWrite.Dispose(); D2DDevice.Dispose(); D2DFactory.Dispose(); Context.Dispose(); Device.Dispose(); }
}
