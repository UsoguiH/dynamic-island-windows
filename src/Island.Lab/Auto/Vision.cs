namespace Island.Lab.Auto;

/// <summary>A picture in shades of grey, one byte a pixel.</summary>
public sealed class Gray
{
    public readonly int W, H;
    public readonly byte[] V;
    public Gray(int w, int h, byte[]? v = null) { W = w; H = h; V = v ?? new byte[w * h]; }

    public static Gray From(Frame f)
    {
        var g = new Gray(f.W, f.H);
        var px = f.Px; var v = g.V;
        for (int i = 0, s = 0; i < v.Length; i++, s += 4) v[i] = (byte)((px[s] * 29 + px[s + 1] * 150 + px[s + 2] * 77 + 128) >> 8);
        return g;
    }

    /// <summary>Each k x k block averaged into one pixel.</summary>
    public Gray Shrink(int k)
    {
        if (k <= 1) return this;
        int w = W / k, h = H / k;
        var g = new Gray(Math.Max(1, w), Math.Max(1, h));
        if (w == 0 || h == 0) return g;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int yy = 0; yy < k; yy++) { int o = (y * k + yy) * W + x * k; for (int xx = 0; xx < k; xx++) sum += V[o + xx]; }
                g.V[y * w + x] = (byte)(sum / (k * k));
            }
        return g;
    }

    public (double Mean, double Std) Stats()
    {
        if (V.Length == 0) return (0, 0);
        long s = 0, s2 = 0;
        foreach (byte b in V) { s += b; s2 += b * b; }
        double m = (double)s / V.Length;
        return (m, Math.Sqrt(Math.Max(0, (double)s2 / V.Length - m * m)));
    }
}

/// <summary>Where a picture was found: its rectangle in the scene, how alike (1 = identical), at what size, and how good the next-best place was.</summary>
public readonly record struct Match(int X, int Y, int W, int H, double Score, double Scale, double Runner)
{
    public int Cx => X + W / 2;
    public int Cy => Y + H / 2;
    /// <summary>Another place looks almost as much like it: the look alone cannot tell them apart.</summary>
    public bool Ambiguous => Runner > 0 && Score - Runner < 0.04;
}

/// <summary>
/// Finding a remembered picture on the screen, and telling whether the screen changed. Plain arithmetic on the CPU,
/// fast enough to run many times a second on a full-HD screen.
/// </summary>
public static unsafe class Vision
{
    /// <summary>Sizes tried, the taught size first (a browser zoomed, a game at another resolution, a different display scale).</summary>
    public static readonly double[] Scales = [1.0, 0.9, 1.1, 0.8, 1.25, 0.75, 1.5, 0.67, 2.0];

    /// <summary>Too plain to recognise (a blank area, a flat colour): looking for it would match anywhere.</summary>
    public static bool Featureless(Frame f) => f.W < 6 || f.H < 6 || Gray.From(f).Stats().Std < 7;

    /// <summary>
    /// The best place in <paramref name="scene"/> that looks like <paramref name="templ"/>, or null when nothing reaches
    /// <paramref name="minScore"/>. <paramref name="near"/> (a point in the scene) breaks ties between places that look the same.
    /// </summary>
    public static Match? Find(Frame scene, Frame templ, double minScore = 0.8, (int X, int Y)? near = null, bool allScales = true)
    {
        var all = FindAll(scene, templ, minScore, allScales);
        if (all.Count == 0) return null;
        var best = all[0];
        if (near is { } n && all.Count > 1)
        {
            // among places that look nearly as good as the best, the one closest to where it was taught
            double diag = Math.Sqrt((double)scene.W * scene.W + (double)scene.H * scene.H);
            double Rank(Match m) => m.Score - 0.25 * Math.Sqrt(Math.Pow(m.Cx - n.X, 2) + Math.Pow(m.Cy - n.Y, 2)) / diag;
            foreach (var m in all) if (all[0].Score - m.Score < 0.05 && Rank(m) > Rank(best)) best = m;
        }
        double runner = 0;
        foreach (var m in all) if (!Overlaps(m, best) && m.Score > runner) runner = m.Score;
        return best with { Runner = runner };
    }

    static bool Overlaps(Match a, Match b) => Math.Abs(a.Cx - b.Cx) < (a.W + b.W) / 4 && Math.Abs(a.Cy - b.Cy) < (a.H + b.H) / 4;

    /// <summary>Every place that looks like the picture, best first (places on top of each other count once).</summary>
    public static List<Match> FindAll(Frame scene, Frame templ, double minScore = 0.8, bool allScales = true)
    {
        var found = new List<Match>();
        if (scene.Empty || templ.Empty || templ.W < 4 || templ.H < 4) return found;
        var sg = Gray.From(scene);
        var cache = new Dictionary<int, (Gray G, long[] S, long[] S2)>();
        foreach (double scale in Scales)
        {
            int tw = (int)Math.Round(templ.W * scale), th = (int)Math.Round(templ.H * scale);
            if (tw < 6 || th < 6 || tw > scene.W || th > scene.H) { if (!allScales) break; continue; }
            var t = scale == 1.0 ? templ : templ.Resize(tw, th);
            var tg = Gray.From(t);
            if (tg.Stats().Std < 4) { if (!allScales) break; continue; }
            foreach (var m in AtScale(scene, sg, t, tg, scale, minScore, cache))
                if (!found.Any(f => Overlaps(f, m) && f.Score >= m.Score))
                {
                    found.RemoveAll(f => Overlaps(f, m));
                    found.Add(m);
                }
            // the taught size fits very well: other sizes can only do worse
            if (!allScales || found.Count > 0 && found.Max(f => f.Score) >= 0.93) break;
        }
        found.Sort((a, b) => b.Score.CompareTo(a.Score));
        return found;
    }

    static List<Match> AtScale(Frame scene, Gray sg, Frame t, Gray tg, double scale, double minScore, Dictionary<int, (Gray, long[], long[])> cache)
    {
        var result = new List<Match>();
        int tw = tg.W, th = tg.H;
        // look first on small copies: small enough to be quick, large enough that the picture is still itself
        int k = Math.Clamp((int)Math.Sqrt(tw * th / 280.0), 1, 8);
        while (k > 1 && Math.Min(tw, th) / k < 6) k--;
        if (!cache.TryGetValue(k, out var small))
        {
            var g = sg.Shrink(k);
            Sums(g, out var s, out var s2);
            cache[k] = small = (g, s, s2);
        }
        var (ss, sum, sum2) = small;
        var ts = tg.Shrink(k);
        if (ts.W > ss.W || ts.H > ss.H) return result;
        var coarse = Correlate(ss, sum, sum2, ts, 0, 0, ss.W - ts.W, ss.H - ts.H, out int cw);
        // the best few places on the small copy, apart from each other
        var cands = new List<(int X, int Y, float S)>();
        int ch = ss.H - ts.H + 1;
        float floor = (float)Math.Max(0.35, minScore - 0.3);
        for (int n = 0; n < 6; n++)
        {
            float best = floor; int bx = -1, by = -1;
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    float v = coarse[y * cw + x];
                    if (v > best) { best = v; bx = x; by = y; }
                }
            if (bx < 0) break;
            cands.Add((bx, by, best));
            int rx = Math.Max(2, ts.W / 2), ry = Math.Max(2, ts.H / 2);
            for (int y = Math.Max(0, by - ry); y <= Math.Min(ch - 1, by + ry); y++)
                for (int x = Math.Max(0, bx - rx); x <= Math.Min(cw - 1, bx + rx); x++) coarse[y * cw + x] = -2;
        }
        if (cands.Count == 0) return result;
        // then exactly, at full size, around each of them
        long[]? fs = null, fs2 = null;
        if (k > 1) { if (!cache.TryGetValue(1, out var full)) { Sums(sg, out var a, out var b); cache[1] = full = (sg, a, b); } (_, fs, fs2) = full; }
        else (fs, fs2) = (sum, sum2);
        foreach (var c in cands)
        {
            int x0 = Math.Max(0, c.X * k - k), y0 = Math.Max(0, c.Y * k - k);
            int x1 = Math.Min(sg.W - tw, c.X * k + k), y1 = Math.Min(sg.H - th, c.Y * k + k);
            if (x1 < x0 || y1 < y0) continue;
            float best; int bx, by;
            if (k == 1) { best = c.S; bx = c.X; by = c.Y; }
            else
            {
                var fine = Correlate(sg, fs!, fs2!, tg, x0, y0, x1, y1, out int fw);
                best = -2; bx = x0; by = y0;
                for (int i = 0; i < fine.Length; i++) if (fine[i] > best) { best = fine[i]; bx = x0 + i % fw; by = y0 + i / fw; }
            }
            // the same shape in another colour is not the same thing (a red "Delete" beside a grey "Cancel")
            double score = best - ColourPenalty(scene, t, bx, by);
            if (score >= minScore) result.Add(new Match(bx, by, tw, th, score, scale, 0));
        }
        return result;
    }

    /// <summary>Running sums of the picture and of its squares (so any rectangle's mean and spread cost four lookups).</summary>
    static void Sums(Gray g, out long[] s, out long[] s2)
    {
        int w = g.W + 1, h = g.H + 1;
        s = new long[w * h]; s2 = new long[w * h];
        for (int y = 0; y < g.H; y++)
        {
            long row = 0, row2 = 0;
            for (int x = 0; x < g.W; x++)
            {
                int v = g.V[y * g.W + x];
                row += v; row2 += v * v;
                s[(y + 1) * w + x + 1] = s[y * w + x + 1] + row;
                s2[(y + 1) * w + x + 1] = s2[y * w + x + 1] + row2;
            }
        }
    }

    /// <summary>
    /// How alike the picture and the scene are at every place between (x0, y0) and (x1, y1): 1 = the same pattern,
    /// whatever the brightness; 0 = unrelated. (Zero-mean normalised cross-correlation.)
    /// </summary>
    static float[] Correlate(Gray scene, long[] sum, long[] sum2, Gray t, int x0, int y0, int x1, int y1, out int outW)
    {
        int tw = t.W, th = t.H, n = tw * th, sw = scene.W, iw = sw + 1;
        outW = x1 - x0 + 1;
        int outH = y1 - y0 + 1;
        var res = new float[outW * outH];
        var (tm, tsd) = t.Stats();
        if (tsd < 1e-3) return res;
        long tsum = 0; foreach (byte b in t.V) tsum += b;
        double tn = tsd * n;
        fixed (byte* sp = scene.V, tp = t.V)
        fixed (long* si = sum, si2 = sum2)
        fixed (float* rp = res)
        {
            byte* sp0 = sp, tp0 = tp; long* si0 = si, si20 = si2; float* rp0 = rp;
            int tw0 = tw, th0 = th, x00 = x0, y00 = y0, ow = outW;
            Parallel.For(0, outH, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, yy =>
            {
                int y = y00 + yy;
                for (int xx = 0; xx < ow; xx++)
                {
                    int x = x00 + xx;
                    long a = si0[y * iw + x], b = si0[y * iw + x + tw0], c = si0[(y + th0) * iw + x], d = si0[(y + th0) * iw + x + tw0];
                    long ssum = d - b - c + a;
                    a = si20[y * iw + x]; b = si20[y * iw + x + tw0]; c = si20[(y + th0) * iw + x]; d = si20[(y + th0) * iw + x + tw0];
                    long ssum2 = d - b - c + a;
                    double sm = (double)ssum / n, svar = (double)ssum2 / n - sm * sm;
                    if (svar < 9) { rp0[yy * ow + xx] = 0; continue; }   // a flat patch looks like nothing
                    long cross = 0;
                    for (int r = 0; r < th0; r++)
                    {
                        byte* s = sp0 + (y + r) * sw + x, tt = tp0 + r * tw0;
                        int acc = 0;
                        for (int q = 0; q < tw0; q++) acc += s[q] * tt[q];
                        cross += acc;
                    }
                    rp0[yy * ow + xx] = (float)((cross - sm * tsum) / (Math.Sqrt(svar) * tn));
                }
            });
        }
        return res;
    }

    /// <summary>How far apart the colours are, turned into a cut of the score (nothing for small differences such as a hover tint).</summary>
    static double ColourPenalty(Frame scene, Frame t, int x, int y)
    {
        long db = 0, dg = 0, dr = 0; int n = 0;
        int step = Math.Max(1, Math.Min(t.W, t.H) / 16);
        for (int r = 0; r < t.H; r += step)
            for (int q = 0; q < t.W; q += step)
            {
                int s = ((y + r) * scene.W + x + q) * 4, o = (r * t.W + q) * 4;
                if (s + 2 >= scene.Px.Length) continue;
                db += scene.Px[s] - t.Px[o]; dg += scene.Px[s + 1] - t.Px[o + 1]; dr += scene.Px[s + 2] - t.Px[o + 2]; n++;
            }
        if (n == 0) return 0;
        // the mean shift per channel, with the common (brightness) part taken out: what is left is a change of hue
        double mb = (double)db / n, mg = (double)dg / n, mr = (double)dr / n, common = (mb + mg + mr) / 3;
        double hue = (Math.Abs(mb - common) + Math.Abs(mg - common) + Math.Abs(mr - common)) / 3;
        return Math.Clamp((hue - 10) / 60.0, 0, 0.5);
    }

    // ------------------------------------------------------------ has it changed?

    /// <summary>The share of the picture that differs between two captures of the same place (0 = identical, 1 = everything).</summary>
    public static double Changed(Frame? a, Frame? b)
    {
        if (a == null || b == null) return a == b ? 0 : 1;
        if (a.W != b.W || a.H != b.H) return 1;
        int step = Math.Max(1, (int)Math.Sqrt(a.W * (double)a.H / 40000)), diff = 0, n = 0;
        for (int y = 0; y < a.H; y += step)
            for (int x = 0; x < a.W; x += step, n++)
            {
                int i = (y * a.W + x) * 4;
                if (Math.Abs(a.Px[i] - b.Px[i]) + Math.Abs(a.Px[i + 1] - b.Px[i + 1]) + Math.Abs(a.Px[i + 2] - b.Px[i + 2]) > 36) diff++;
            }
        return n == 0 ? 0 : (double)diff / n;
    }

    /// <summary>A 64-bit fingerprint of how a picture looks: two captures of the same screen give (almost) the same bits.</summary>
    public static ulong Hash(Frame f)
    {
        if (f.Empty) return 0;
        var g = Gray.From(f.Resize(9, 8));
        ulong h = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++) if (g.V[y * 9 + x] > g.V[y * 9 + x + 1]) h |= 1UL << (y * 8 + x);
        return h;
    }

    /// <summary>How many of the 64 bits differ (0–5: the same screen; over 20: another one).</summary>
    public static int HashDistance(ulong a, ulong b) => System.Numerics.BitOperations.PopCount(a ^ b);
}
