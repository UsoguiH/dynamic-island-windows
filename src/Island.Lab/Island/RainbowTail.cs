using System.Numerics;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace Island.Lab.Island;

/// <summary>
/// The rainbow he leaves behind him when he streaks across the screen as a dot (ORB's comet), drawn the way the
/// Done flight draws Grok Bot's ribbons (animations.md 5.2): four ribbons side by side along the way he has come,
/// thrown out one after another from under him, each full width at its head and half at its tail, round at both
/// ends, smooth along his curve, its own stretch of the colour wheel running along it. It comes out while he is
/// fast and is drawn back in, shorter and thinner, as he slows; each new flight throws a new one. Only ever
/// behind him, never on him.
///
/// A job's moves are short (a third to two thirds of a second), so it comes out quicker here than at the Done.
/// </summary>
public sealed class RainbowTail
{
    const int Bundle = 4;
    /// <summary>Seconds of his way behind him; how long it takes to come out, and to be drawn back in.</summary>
    const float Span = 0.24f, Out = 0.16f, In = 0.34f;

    readonly List<(double T, Vector2 P)> _hist = new();
    readonly Random _rng = new();
    readonly float[] _hueK = new float[Bundle], _span = new float[Bundle], _drift = new float[Bundle], _lag = new float[Bundle], _len = new float[Bundle], _wid = new float[Bundle];
    readonly double[] _born = new double[Bundle];
    float _hue0 = -1, _ret = 1, _r = 1;

    /// <summary>There is something of it to draw.</summary>
    public bool Alive => _ret < 1;

    float Rnd(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    /// <summary>Where he is now, the radius the ribbons are sized by, and whether he is flying (it comes out) or not (it is drawn in).</summary>
    public void Step(double now, float dt, Vector2 p, float r, bool fast)
    {
        _r = r;
        _hist.Add((now, p));
        while (_hist.Count > 0 && now - _hist[0].T > Span + 0.05) _hist.RemoveAt(0);
        _ret = Math.Clamp(_ret + (fast ? -dt / Out : dt / In), 0, 1);
        if (_ret >= 1) _hue0 = -1;   // (all drawn in: the next flight throws a new one)
    }

    /// <summary>A colour of Grok Bot's rainbow: <paramref name="hue"/> in degrees, at the saturation and lightness it uses.</summary>
    static Color4 Hsl(float hue, float s, float l, float a = 1)
    {
        float h = ((hue % 360) + 360) % 360, c = (1 - MathF.Abs(2 * l - 1)) * s, x = c * (1 - MathF.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        var (r, g, b) = h < 60 ? (c, x, 0f) : h < 120 ? (x, c, 0f) : h < 180 ? (0f, c, x) : h < 240 ? (0f, x, c) : h < 300 ? (x, 0f, c) : (c, 0f, x);
        return new Color4(r + m, g + m, b + m, a);
    }

    static Vector2 CatmullRom(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2 + (-p0 + 3 * p1 - 3 * p2 + p3) * t3);
    }

    public void Draw(ID2D1DeviceContext ctx, ID2D1Factory1 factory, double now)
    {
        float u = _ret, shown = 1 - u * u * (3 - 2 * u);
        if (shown < 0.01f || _hist.Count < 3) return;
        if (_hue0 < 0)
        {
            _hue0 = Rnd(0, 360);
            var order = Enumerable.Range(0, Bundle).OrderBy(_ => _rng.Next()).ToArray();
            double at = now;
            foreach (int k in order) { _born[k] = at; at += Rnd(0.03f, 0.06f); }
            for (int k = 0; k < Bundle; k++)
            {
                _hueK[k] = _hue0 + 360f * k / Bundle + Rnd(-14, 14);
                _span[k] = Rnd(45, 95) * (_rng.NextDouble() < 0.5 ? 1 : -1);
                _drift[k] = Rnd(18, 42) * (_rng.NextDouble() < 0.5 ? 1 : -1);
                _lag[k] = Rnd(0, 0.45f); _len[k] = Rnd(0.72f, 1); _wid[k] = Rnd(5.6f, 7.4f) / 114f * 2;
            }
        }
        // his way behind him, newest first, made smooth (a Catmull-Rom curve through where he was, every 3 px)
        var raw = new List<(Vector2 P, double At)>();
        for (int i = _hist.Count - 1; i >= 0; i--)
        {
            var (t, p) = _hist[i];
            if (now - t > Span) break;
            if (raw.Count > 0 && Vector2.Distance(raw[^1].P, p) < 1f) continue;
            raw.Add((p, t));
        }
        if (raw.Count < 3) return;
        var path = new List<(Vector2 P, float D, double At)> { (raw[0].P, 0, raw[0].At) };
        for (int i = 0; i + 1 < raw.Count; i++)
        {
            var p0 = raw[Math.Max(i - 1, 0)].P; var p1 = raw[i].P; var p2 = raw[i + 1].P; var p3 = raw[Math.Min(i + 2, raw.Count - 1)].P;
            int n = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(p1, p2) / 3));
            for (int k = 1; k <= n; k++)
            {
                var q = CatmullRom(p0, p1, p2, p3, (float)k / n);
                path.Add((q, path[^1].D + Vector2.Distance(path[^1].P, q), raw[i].At + (raw[i + 1].At - raw[i].At) * k / n));
            }
        }
        float total = path[^1].D;
        if (total < 0.5f * _r) return;
        var nrm = new Vector2[path.Count];
        for (int i = 0; i < path.Count; i++)
        {
            var d = path[Math.Min(i + 1, path.Count - 1)].P - path[Math.Max(i - 1, 0)].P;
            float len = d.Length(); nrm[i] = len > 0.01f ? new Vector2(-d.Y, d.X) / len : Vector2.UnitY;
        }
        for (int k = 0; k < Bundle; k++)
        {
            // this ribbon: from a little behind his middle (its head) back along his way, as long as it is out
            float life = (float)(now - _born[k]);
            if (life <= 0) continue;
            float g0 = Math.Min(life / 0.2f, 1), grow = g0 * g0 * (3 - 2 * g0), alpha = Math.Min(1, life / 0.14f);
            float lane = (k - (Bundle - 1) / 2f) * 0.26f;
            float from = _lag[k] * _r, to = from + (total - from) * _len[k] * shown;
            // (it only reaches back as far as he was when it was thrown out)
            float reach = from;
            foreach (var q in path) if (q.At >= _born[k] && q.D <= to) reach = MathF.Max(reach, q.D);
            to = reach;
            var pts = new List<Vector2>(); var off = new List<Vector2>();
            float wHead = _wid[k] * 1.7f * grow * (1 - 0.72f * u * u);
            for (int i = path.Count - 1; i >= 0; i--)          // (tail first)
            {
                var (pp, pd, _) = path[i];
                if (pd < from || pd > to) continue;
                float along = (to - pd) / MathF.Max(1, to - from);                 // 0 at the tail, 1 at the head
                pts.Add(pp + nrm[i] * lane * _r);
                off.Add(nrm[i] * (wHead * _r * (0.5f + 0.5f * along) / 2));
            }
            int a = pts.Count;
            if (a < 2) continue;
            float hue = _hueK[k] + _drift[k] * life;
            var g = new GradientStop[5];
            for (int q = 0; q < 5; q++) { float f = q / 4f; g[q] = new GradientStop(f, Hsl(hue + f * _span[k], 0.56f, 0.56f + 0.11f * f, alpha)); }
            using var stops = ctx.CreateGradientStopCollection(g);
            using var brush = ctx.CreateLinearGradientBrush(new LinearGradientBrushProperties(pts[0], pts[a - 1]), stops);
            using var geo = factory.CreatePathGeometry();
            using (var sink = geo.Open())
            {
                sink.BeginFigure(pts[0] + off[0], FigureBegin.Filled);
                for (int t = 1; t < a; t++) sink.AddLine(pts[t] + off[t]);
                Cap(sink, pts[a - 1], off[a - 1]);                                  // (round at its head)
                for (int t = a - 1; t >= 0; t--) sink.AddLine(pts[t] - off[t]);
                Cap(sink, pts[0], -off[0]);                                         // (and at its tail)
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            ctx.FillGeometry(geo, brush);
        }
    }

    /// <summary>A half circle from <paramref name="p"/> + <paramref name="off"/> round to <paramref name="p"/> - <paramref name="off"/>, bulging out of the ribbon's end.</summary>
    static void Cap(ID2D1GeometrySink sink, Vector2 p, Vector2 off)
    {
        float rr = MathF.Max(off.Length(), 0.2f);
        sink.AddArc(new ArcSegment { Point = p - off, Size = new Size(rr, rr), RotationAngle = 0, SweepDirection = SweepDirection.CounterClockwise, ArcSize = ArcSize.Small });
    }
}
