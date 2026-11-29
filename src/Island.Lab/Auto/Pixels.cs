using System.IO.Compression;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>A picture in memory: BGRA, 4 bytes a pixel, top row first. <see cref="X"/>,<see cref="Y"/>: where its top-left was on the screen.</summary>
public sealed class Frame
{
    public readonly int W, H;
    public readonly byte[] Px;
    public int X, Y;

    public Frame(int w, int h, byte[]? px = null) { W = w; H = h; Px = px ?? new byte[w * h * 4]; }

    public bool Empty => W <= 0 || H <= 0;

    /// <summary>A part of it (clamped to its edges), as its own picture.</summary>
    public Frame Crop(int x, int y, int w, int h)
    {
        int x0 = Math.Clamp(x, 0, W), y0 = Math.Clamp(y, 0, H), x1 = Math.Clamp(x + w, 0, W), y1 = Math.Clamp(y + h, 0, H);
        var f = new Frame(Math.Max(0, x1 - x0), Math.Max(0, y1 - y0)) { X = X + x0, Y = Y + y0 };
        for (int r = 0; r < f.H; r++) Buffer.BlockCopy(Px, ((y0 + r) * W + x0) * 4, f.Px, r * f.W * 4, f.W * 4);
        return f;
    }

    /// <summary>Scaled to w x h (area average going down, bilinear going up).</summary>
    public Frame Resize(int w, int h)
    {
        w = Math.Max(1, w); h = Math.Max(1, h);
        var f = new Frame(w, h) { X = X, Y = Y };
        if (W == 0 || H == 0) return f;
        double sx = (double)W / w, sy = (double)H / h;
        if (sx >= 1 && sy >= 1)
        {
            for (int y = 0; y < h; y++)
            {
                int ya = (int)(y * sy), yb = Math.Max(ya + 1, Math.Min(H, (int)Math.Ceiling((y + 1) * sy)));
                for (int x = 0; x < w; x++)
                {
                    int xa = (int)(x * sx), xb = Math.Max(xa + 1, Math.Min(W, (int)Math.Ceiling((x + 1) * sx)));
                    int b = 0, g = 0, r = 0, n = 0;
                    for (int yy = ya; yy < yb; yy++)
                    {
                        int o = (yy * W + xa) * 4;
                        for (int xx = xa; xx < xb; xx++, o += 4) { b += Px[o]; g += Px[o + 1]; r += Px[o + 2]; n++; }
                    }
                    int d = (y * w + x) * 4;
                    f.Px[d] = (byte)(b / n); f.Px[d + 1] = (byte)(g / n); f.Px[d + 2] = (byte)(r / n); f.Px[d + 3] = 255;
                }
            }
            return f;
        }
        for (int y = 0; y < h; y++)
        {
            double fy = Math.Clamp((y + 0.5) * sy - 0.5, 0, H - 1);
            int y0 = (int)fy, y1 = Math.Min(H - 1, y0 + 1); double wy = fy - y0;
            for (int x = 0; x < w; x++)
            {
                double fx = Math.Clamp((x + 0.5) * sx - 0.5, 0, W - 1);
                int x0 = (int)fx, x1 = Math.Min(W - 1, x0 + 1); double wx = fx - x0;
                int a = (y0 * W + x0) * 4, b = (y0 * W + x1) * 4, c = (y1 * W + x0) * 4, e = (y1 * W + x1) * 4, d = (y * w + x) * 4;
                for (int k = 0; k < 3; k++)
                    f.Px[d + k] = (byte)(Px[a + k] * (1 - wx) * (1 - wy) + Px[b + k] * wx * (1 - wy) + Px[c + k] * (1 - wx) * wy + Px[e + k] * wx * wy + 0.5);
                f.Px[d + 3] = 255;
            }
        }
        return f;
    }

    /// <summary>No bigger than <paramref name="max"/> on its long side (the same picture when it already fits). Returns the scale used.</summary>
    public Frame Fit(int max, out double scale)
    {
        scale = Math.Min(1.0, (double)max / Math.Max(1, Math.Max(W, H)));
        return scale >= 1 ? this : Resize((int)Math.Round(W * scale), (int)Math.Round(H * scale));
    }

    /// <summary>All one colour, or nearly (a capture that failed gives black).</summary>
    public bool Blank()
    {
        if (Empty) return true;
        int step = Math.Max(1, W * H / 4096), lo = 255, hi = 0;
        for (int i = 0; i < W * H; i += step) { int v = Px[i * 4] + Px[i * 4 + 1] + Px[i * 4 + 2]; v /= 3; if (v < lo) lo = v; if (v > hi) hi = v; }
        return hi - lo < 6;
    }

    // ------------------------------------------------------------ PNG (what he keeps of each target, and the run log's pictures)

    public void SavePng(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllBytes(file, Png());
    }

    public byte[] Png(CompressionLevel level = CompressionLevel.Fastest)
    {
        var raw = new byte[H * (1 + W * 3)];
        for (int y = 0; y < H; y++)
        {
            int o = y * (1 + W * 3), s = y * W * 4;
            raw[o++] = 0;
            for (int x = 0; x < W; x++, o += 3, s += 4) { raw[o] = Px[s + 2]; raw[o + 1] = Px[s + 1]; raw[o + 2] = Px[s]; }
        }
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BE(ihdr, 0, (uint)W); BE(ihdr, 4, (uint)H); ihdr[8] = 8; ihdr[9] = 2;
        Chunk(ms, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, level, true)) zs.Write(raw);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    /// <summary>Reads a PNG (8 bits a channel, RGB or RGBA or grey, not interlaced: what this class and most tools write). Null when it is not one.</summary>
    public static Frame? LoadPng(string file)
    {
        try { return File.Exists(file) ? FromPng(File.ReadAllBytes(file)) : null; } catch { return null; }
    }

    public static Frame? FromPng(byte[] d)
    {
        if (d.Length < 33 || d[0] != 0x89 || d[1] != 0x50) return null;
        int w = 0, h = 0, ct = 0, bpp = 0; byte[]? palette = null;
        using var idat = new MemoryStream();
        for (int p = 8; p + 8 <= d.Length;)
        {
            int len = (int)RBE(d, p); string type = System.Text.Encoding.ASCII.GetString(d, p + 4, 4); int body = p + 8;
            if (body + len > d.Length) return null;
            if (type == "IHDR")
            {
                w = (int)RBE(d, body); h = (int)RBE(d, body + 4); ct = d[body + 9];
                if (d[body + 8] != 8 || d[body + 12] != 0) return null;
                bpp = ct switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
                if (bpp == 0 || w <= 0 || h <= 0 || (long)w * h > 64_000_000) return null;
            }
            else if (type == "PLTE") palette = d.AsSpan(body, len).ToArray();
            else if (type == "IDAT") idat.Write(d, body, len);
            else if (type == "IEND") break;
            p = body + len + 4;
        }
        if (w == 0) return null;
        idat.Position = 0;
        int stride = w * bpp;
        var raw = new byte[h * (stride + 1)];
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.ReadExactly(raw);
        var f = new Frame(w, h);
        var prev = new byte[stride]; var cur = new byte[stride];
        for (int y = 0; y < h; y++)
        {
            int o = y * (stride + 1); byte filter = raw[o++];
            for (int i = 0; i < stride; i++)
            {
                int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0, x = raw[o + i];
                cur[i] = (byte)(filter switch
                {
                    1 => x + a, 2 => x + b, 3 => x + ((a + b) >> 1),
                    4 => x + Paeth(a, b, c),
                    _ => x,
                });
            }
            for (int x = 0; x < w; x++)
            {
                int s = x * bpp, t = (y * w + x) * 4;
                switch (ct)
                {
                    case 0: case 4: f.Px[t] = f.Px[t + 1] = f.Px[t + 2] = cur[s]; break;
                    case 3: if (palette != null && cur[s] * 3 + 2 < palette.Length) { f.Px[t] = palette[cur[s] * 3 + 2]; f.Px[t + 1] = palette[cur[s] * 3 + 1]; f.Px[t + 2] = palette[cur[s] * 3]; } break;
                    default: f.Px[t] = cur[s + 2]; f.Px[t + 1] = cur[s + 1]; f.Px[t + 2] = cur[s]; break;
                }
                f.Px[t + 3] = 255;
            }
            (prev, cur) = (cur, prev);
        }
        return f;
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    static void BE(byte[] b, int at, uint v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }
    static uint RBE(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);

    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, (uint)data.Length); s.Write(len);
        var body = new byte[4 + data.Length];
        for (int i = 0; i < 4; i++) body[i] = (byte)type[i];
        data.CopyTo(body, 4);
        s.Write(body);
        var crc = new byte[4]; BE(crc, 0, Crc(body)); s.Write(crc);
    }

    static readonly uint[] CrcTable = MakeCrc();
    static uint[] MakeCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[n] = c; }
        return t;
    }
    static uint Crc(byte[] data) { uint c = 0xFFFFFFFF; foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8); return ~c; }
}

/// <summary>
/// Looking at the screen. Two ways: the desktop as it is shown (what you see, including whatever covers a window), and a
/// window asked to draw itself (works when it is covered, and for browsers and other GPU-drawn windows).
/// </summary>
public static unsafe class Capture
{
    /// <summary>A part of the desktop as it is shown right now (screen pixels). Null when Windows gives nothing (locked, secure desktop).</summary>
    public static Frame? Screen(RECT r)
    {
        var v = VirtualScreen();
        int x0 = Math.Max(r.Left, v.Left), y0 = Math.Max(r.Top, v.Top), x1 = Math.Min(r.Right, v.Right), y1 = Math.Min(r.Bottom, v.Bottom);
        if (x1 <= x0 || y1 <= y0) return null;
        nint screen = GetDC(0);
        if (screen == 0) return null;
        try { return Grab(screen, x0, y0, x1 - x0, y1 - y0, (mem, w, h) => BitBlt(mem, 0, 0, w, h, screen, x0, y0, SRCCOPY | CAPTUREBLT), x0, y0); }
        finally { ReleaseDC(0, screen); }
    }

    /// <summary>The whole desktop, every monitor.</summary>
    public static Frame? Screen() => Screen(VirtualScreen());

    /// <summary>
    /// A window's own picture, whether or not something covers it (not while it is minimised). Its place on the screen
    /// is the window's full rectangle, so a point in the picture plus (X, Y) is a point on the screen.
    /// </summary>
    public static Frame? Window(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd) || IsIconic(hwnd)) return null;
        GetWindowRect(hwnd, out var r);
        if (r.Empty) return null;
        nint screen = GetDC(0);
        if (screen == 0) return null;
        try
        {
            var f = Grab(screen, r.Left, r.Top, r.W, r.H, (mem, w, h) => PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */), r.Left, r.Top);
            // some windows answer with nothing: what the desktop shows there is the next best thing
            if (f == null || f.Blank()) return Screen(r) ?? f;
            return f;
        }
        finally { ReleaseDC(0, screen); }
    }

    /// <summary>What you would see where the window is (the window, and anything over it).</summary>
    public static Frame? WindowAsShown(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd) || IsIconic(hwnd)) return null;
        return Screen(FrameRect(hwnd));
    }

    /// <summary>
    /// A part of the desktop as it is shown, made small while it is taken: no full-size picture is ever held. For looks
    /// taken while keys are being played to the millisecond (a big picture is a big piece of memory, and memory being
    /// tidied in the middle of a combo costs a late key).
    /// </summary>
    public static Frame? Small(RECT r, int maxW)
    {
        var v = VirtualScreen();
        int x0 = Math.Max(r.Left, v.Left), y0 = Math.Max(r.Top, v.Top), x1 = Math.Min(r.Right, v.Right), y1 = Math.Min(r.Bottom, v.Bottom);
        if (x1 <= x0 || y1 <= y0) return null;
        int sw = x1 - x0, sh = y1 - y0;
        double k = Math.Min(1, (double)maxW / sw);
        int w = Math.Max(1, (int)Math.Round(sw * k)), h = Math.Max(1, (int)Math.Round(sh * k));
        nint screen = GetDC(0);
        if (screen == 0) return null;
        try
        {
            return Grab(screen, x0, y0, w, h, (mem, dw, dh) =>
            {
                SetStretchBltMode(mem, 4 /* HALFTONE */);
                return StretchBlt(mem, 0, 0, dw, dh, screen, x0, y0, sw, sh, SRCCOPY | CAPTUREBLT);
            }, x0, y0);
        }
        finally { ReleaseDC(0, screen); }
    }

    /// <summary>What you would see where the window is, small (see <see cref="Small"/>).</summary>
    public static Frame? SmallWindow(nint hwnd, int maxW)
    {
        if (hwnd == 0 || !IsWindow(hwnd) || IsIconic(hwnd)) return null;
        return Small(FrameRect(hwnd), maxW);
    }

    static Frame? Grab(nint screen, int sx, int sy, int w, int h, Func<nint, int, int, bool> draw, int ox, int oy)
    {
        if (w <= 0 || h <= 0 || (long)w * h > 80_000_000) return null;
        nint mem = CreateCompatibleDC(screen);
        if (mem == 0) return null;
        var bmi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint dib = CreateDIBSection(screen, ref bmi, 0, out nint bits, 0, 0);
        if (dib == 0 || bits == 0) { DeleteDC(mem); return null; }
        nint old = SelectObject(mem, dib);
        try
        {
            if (!draw(mem, w, h)) return null;
            var f = new Frame(w, h) { X = ox, Y = oy };
            new ReadOnlySpan<byte>((void*)bits, w * h * 4).CopyTo(f.Px);
            for (int i = 3; i < f.Px.Length; i += 4) f.Px[i] = 255;
            return f;
        }
        finally { SelectObject(mem, old); DeleteObject(dib); DeleteDC(mem); }
    }
}
