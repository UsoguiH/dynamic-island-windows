using System.Numerics;
using Island.Lab.Render;
using Vortice.Mathematics;

namespace Island.Lab.Island;

/// <summary>The curves of the motion study (design/show-bloub-once.html), by the names it gives them.</summary>
public static class FilmEase
{
    public static float X1(float v) => Math.Clamp(v, 0, 1);
    public static float Lin(float t) => t;
    public static float O2(float t) => 1 - (1 - t) * (1 - t);
    public static float O3(float t) => 1 - (1 - t) * (1 - t) * (1 - t);
    public static float I2(float t) => t * t;
    public static float Io2(float t) => t < 0.5f ? 2 * t * t : 1 - (-2 * t + 2) * (-2 * t + 2) / 2;
    public static float Io3(float t) => t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
    /// <summary>A small thing arriving: it passes its place by a little and settles.</summary>
    public static float Back(float t) => 1 + 2.6f * (t - 1) * (t - 1) * (t - 1) + 1.6f * (t - 1) * (t - 1);
    public static float Back2(float t) => 1 + 3.2f * (t - 1) * (t - 1) * (t - 1) + 2.2f * (t - 1) * (t - 1);
}

/// <summary>Values on their way somewhere, each over its own time (the study's "tw" and "later").</summary>
public sealed class FilmTweens
{
    sealed class Tw { public Action<float> Set = _ => { }; public float From, To, Dur; public double At; public Func<float, float> Ease = FilmEase.O3; public Action? Done; public bool Raw; }
    readonly List<Tw> _all = new();
    public double Now;
    public bool Busy => _all.Count > 0;

    /// <summary>From <paramref name="from"/> to <paramref name="to"/> over <paramref name="dur"/> seconds, starting after <paramref name="delay"/>.</summary>
    public void Go(Action<float> set, float from, float to, float dur, Func<float, float>? ease = null, float delay = 0, Action? done = null) =>
        _all.Add(new Tw { Set = set, From = from, To = to, Dur = MathF.Max(dur, 0.001f), At = Now + delay, Ease = ease ?? FilmEase.O3, Done = done });

    /// <summary>Calls <paramref name="f"/> with the time gone, 0 to 1, over <paramref name="dur"/> seconds.</summary>
    public void Run(Action<float> f, float dur, float delay = 0, Action? done = null) =>
        _all.Add(new Tw { Set = f, From = 0, To = 1, Dur = MathF.Max(dur, 0.001f), At = Now + delay, Ease = FilmEase.Lin, Done = done, Raw = true });

    public void Later(float seconds, Action a) => _all.Add(new Tw { Dur = 0.001f, At = Now + seconds, Done = a });

    public void Clear() => _all.Clear();

    public void Step(double now)
    {
        Now = now;
        // (what a tween starts while this runs is added at the end, and stepped next time)
        for (int i = 0; i < _all.Count; i++)
        {
            var t = _all[i];
            if (now < t.At) continue;
            float u = Math.Clamp((float)((now - t.At) / t.Dur), 0, 1);
            t.Set(t.Raw ? u : t.From + (t.To - t.From) * t.Ease(u));
            if (u >= 1) { _all.RemoveAt(i--); t.Done?.Invoke(); }
        }
    }
}

/// <summary>
/// The steps of a job as circles of colour, as the motion study draws them: while he watches, each thing you do
/// becomes a moon that falls into orbit around him; while he thinks they pull in and spin; then each one lands as
/// the bullet of a goal. In a run the bullet of the step he is on flies out to him and docks on his shoulder, and
/// comes home with a tick. When the job is done they all go back into orbit.
///
/// Places are in the island's own coordinates. A moon that is out on the screen (<see cref="Moon.Away"/>) is drawn
/// by his stage, the others by the island: far ones before him, near ones after.
/// </summary>
public sealed class SkillMoons
{
    public sealed class Moon
    {
        public Color4 C;
        public Vector2 P, Prev, V;
        /// <summary>Radius (px), the radius it is growing to, its pop (1: at rest), its tick (0 to 1).</summary>
        public float R = 7.5f, RTo = 7.5f, K = 1, Check;
        public float Ph, PhT, Z = 1;
        /// <summary>In orbit around him (else: a bullet, or on its way).</summary>
        public bool Orb;
        /// <summary>Out on the screen: his stage draws it.</summary>
        public bool Away;
        /// <summary>On his shoulder: it is part of him for now, nobody draws it.</summary>
        public bool Held;
        public bool Dead;
        public Flight? Fl;
        public Func<Vector2>? Home;
        public readonly List<(Vector2 P, double T)> Trail = new();
    }

    public sealed class Flight { public Vector2 From; public Func<Vector2> To = () => default; public float U, Dur = 0.5f, Arc; public Func<float, float> Ease = FilmEase.Io3; public Action? Done; }

    public readonly List<Moon> All = new();
    public readonly FilmTweens Tw = new();

    // the ring they turn on, in his radii (it sits low, so a moon in front passes under his eyes)
    public float A, W = 2.4f, Rx = 1.7f, Ry = 0.5f, Tilt = -0.12f, Cy = 0.3f;
    public Vector2 Face;
    public float FaceR = 29;
    public double Now;

    public bool Moving { get; private set; }

    public void Clear() { All.Clear(); Tw.Clear(); Ring(2.4f, 1.7f, 0.5f, -0.12f, 0.3f, 0); }

    /// <summary>The ring changes its turn and its shape over <paramref name="seconds"/>.</summary>
    public void Ring(float w, float rx, float ry, float tilt, float cy, float seconds, Func<float, float>? ease = null)
    {
        if (seconds <= 0) { W = w; Rx = rx; Ry = ry; Tilt = tilt; Cy = cy; return; }
        float w0 = W, rx0 = Rx, ry0 = Ry, t0 = Tilt, c0 = Cy;
        var e = ease ?? FilmEase.Io2;
        Tw.Run(u => { float k = e(u); W = w0 + (w - w0) * k; Rx = rx0 + (rx - rx0) * k; Ry = ry0 + (ry - ry0) * k; Tilt = t0 + (tilt - t0) * k; Cy = c0 + (cy - c0) * k; }, seconds);
    }

    public Vector2 OrbitPos(Moon m, out float z)
    {
        float a = A + m.Ph, ex = MathF.Cos(a) * Rx * FaceR, ey = MathF.Sin(a) * Ry * FaceR, c = MathF.Cos(Tilt), s = MathF.Sin(Tilt);
        z = MathF.Sin(a);
        return new Vector2(Face.X + ex * c - ey * s, Face.Y + Cy * FaceR + ex * s + ey * c);
    }

    /// <summary>How big a moon is on the ring: a quarter of him, smaller when there are many.</summary>
    public float OrbitR => MathF.Max(2.4f, FaceR * 0.26f * (All.Count > 8 ? 0.8f : 1));

    public Moon Add(Color4 c, Vector2 at)
    {
        var m = new Moon { C = c, P = at, Prev = at, R = OrbitR, RTo = OrbitR };
        All.Add(m);
        return m;
    }

    public void Fly(Moon m, Func<Vector2> to, float dur, float arc = 0, Action? done = null, Func<float, float>? ease = null)
    {
        m.Fl = new Flight { From = m.P, To = to, Dur = dur, Arc = arc, Done = done, Ease = ease ?? FilmEase.Io3 };
    }

    /// <summary>
    /// It falls into orbit. Its place on the ring is on the near side when it arrives, so it never pops up behind
    /// him; the others make room.
    /// </summary>
    public void Join(Moon m, float dur, float arc = -0.2f, Action? done = null)
    {
        var ring = All.Where(x => x.Orb && x != m).ToList();
        ring.Add(m);
        int n = ring.Count;
        float ph = -(A + W * dur);
        for (int i = 0; i < n; i++) ring[i].PhT = ph + (i - (n - 1)) * MathF.Tau / n;
        m.Ph = m.PhT; m.Orb = true; m.RTo = OrbitR;
        Fly(m, () => OrbitPos(m, out _), dur, arc, done);
    }

    /// <summary>A little bounce of its size (a landing, a tick).</summary>
    public void Pop(Moon m, float amp = 0.38f) => Tw.Run(u => m.K = 1 + amp * MathF.Sin(MathF.PI * u) * (1 - u), 0.34f);

    static float AngDiff(float a, float b)
    {
        float d = (a - b) % MathF.Tau;
        if (d > MathF.PI) d -= MathF.Tau;
        if (d < -MathF.PI) d += MathF.Tau;
        return d;
    }

    public void Step(float dt, double now)
    {
        Now = now;
        Tw.Step(now);
        A += W * dt;
        if (A > 1000) A -= MathF.Tau * 100;
        bool moving = Tw.Busy;
        for (int n = 0; n < All.Count; n++)
        {
            var m = All[n];
            if (m.Dead) { All.RemoveAt(n--); continue; }
            m.Ph += AngDiff(m.PhT, m.Ph) * (1 - MathF.Exp(-dt * 5));
            // (on the ring it is as big as he is now, not as he was when it joined: in the small pill he is small)
            if (m.Orb && !m.Away) m.RTo = OrbitR;
            m.R += (m.RTo - m.R) * (1 - MathF.Exp(-dt * 9));
            Vector2 p; float z = 1;
            if (m.Fl is { } f)
            {
                moving = true;
                f.U = MathF.Min(1, f.U + dt / f.Dur);
                float e = f.Ease(f.U), v = 1 - e;
                var q = f.To(); var d = q - f.From;
                var c = (f.From + q) / 2 + new Vector2(-d.Y, d.X) * f.Arc;
                p = v * v * f.From + 2 * v * e * c + e * e * q;
                if (f.U >= 1) { m.Fl = null; f.Done?.Invoke(); }
            }
            else if (m.Orb) { p = OrbitPos(m, out z); moving = true; }
            else if (m.Home != null) p = m.Home();
            else p = m.P;
            m.P = p; m.Z = z;
            if (dt > 0) m.V += ((m.P - m.Prev) / dt - m.V) * 0.6f;
            m.Prev = m.P;
            m.Trail.Add((m.P, now));
            while (m.Trail.Count > 0 && now - m.Trail[0].T > 0.16) m.Trail.RemoveAt(0);
        }
        Moving = moving;
    }

    // ---------------------------------------------------------------- drawing (the island and his stage draw them the same)

    /// <summary>A tick that draws itself on (<paramref name="f"/>: 0 to 1).</summary>
    public static void Tick(Canvas c, float x, float y, float r, float f, Color4 col)
    {
        if (f <= 0.01f || r < 1.5f) return;
        Vector2 a = new(x - 0.42f * r, y + 0.04f * r), b = new(x - 0.1f * r, y + 0.36f * r), d = new(x + 0.46f * r, y - 0.3f * r);
        float l1 = Vector2.Distance(a, b), l2 = Vector2.Distance(b, d), len = f * (l1 + l2), w = r * 0.27f;
        // (round ends and a round corner: a dot at each)
        c.Circle(a.X, a.Y, w / 2, col);
        if (len <= l1)
        {
            var e = Vector2.Lerp(a, b, len / l1);
            c.Line(a.X, a.Y, e.X, e.Y, w, col); c.Circle(e.X, e.Y, w / 2, col);
        }
        else
        {
            var e = Vector2.Lerp(b, d, (len - l1) / l2);
            c.Line(a.X, a.Y, b.X, b.Y, w, col); c.Circle(b.X, b.Y, w / 2, col);
            c.Line(b.X, b.Y, e.X, e.Y, w, col); c.Circle(e.X, e.Y, w / 2, col);
        }
    }

    /// <summary>One moon, at <paramref name="off"/> from its place (his stage draws in the screen's coordinates).</summary>
    public static void Draw(Canvas c, Moon m, Vector2 off, float alpha = 1)
    {
        float r = m.R * m.K * (m.Orb && m.Fl == null ? 0.86f + 0.14f * m.Z : 1);
        if (r < 0.3f || alpha < 0.01f) return;
        // a streak along where it has just been, when it is fast
        float sp = m.V.Length(), tail = Math.Clamp((sp - 170) / 520, 0, 0.5f);
        if (tail > 0.02f && m.Trail.Count > 2)
            for (int i = 0; i < m.Trail.Count - 1; i++)
            {
                // (pieces of a line that widens and brightens toward it, so it is one streak however far a frame carries it)
                float u = (i + 1f) / m.Trail.Count;
                Vector2 p = m.Trail[i].P + off, q = m.Trail[i + 1].P + off;
                c.Line(p.X, p.Y, q.X, q.Y, r * 1.84f * u, Canvas.WithA(m.C, tail * u * u * alpha));
            }
        var at = m.P + off;
        c.Circle(at.X, at.Y, r, Canvas.WithA(m.C, alpha));
        Tick(c, at.X, at.Y, r, m.Check, Canvas.WhiteA(alpha));
    }
}
