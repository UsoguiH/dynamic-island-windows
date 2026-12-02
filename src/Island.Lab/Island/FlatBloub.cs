using System.Numerics;
using Island.Lab.Motion;
using Island.Lab.Render;
using Vortice.Direct2D1;
using Vortice.Mathematics;

namespace Island.Lab.Island;

/// <summary>
/// Bloub drawn and moved the way the Grok Bot launch film draws and moves its ball (grokbot_movment.mp4, measured
/// frame by frame: animations.md 2.10). What that film does, and so what this does:
///
/// - He is flat. One colour, no shading, no light on him, no outline. His eyes are two capsules of the other colour.
/// - He is never squashed. Speed draws him out into a pill along his path: his width stays his diameter, and his
///   length grows by 2% for every diameter a second he travels above three, up to 1.65 of it, at once: the film has
///   no easing on it at all (fitted to its frames: 5.7 a second 1.04, 10.8 1.14, 21 1.37, 45 and over 1.64). Under
///   three diameters a second, and standing still, he is a circle.
/// - His face is one thing that slides over him: the pair of eyes moves together, turns together, and is cut off by
///   his edge when it goes over it. Looking far to a side, the eyes are a little shorter.
/// - A blink is his eyes going flat: their height falls to a dash of their own width, is gone for a frame, and comes
///   back, 0.28 s in all. They never close from the sides.
///
/// Nothing here knows about a run or a stage: give it where he is, how big, and how fast he is going, and tell his
/// face where to look. Anything that moves him gets the film's look for free.
/// </summary>
public sealed class FlatBloub
{
    /// <summary>His eyes at rest, in his radii: each one's width and height, how far each is from his middle, and how far above it.</summary>
    public const float EyeW = 0.244f, EyeH = 0.512f, EyeGap = 0.312f, EyeY = -0.04f;
    /// <summary>How much longer he gets for each diameter a second of speed, the speed under which he is round, and the most.</summary>
    public const float StretchPer = 0.02f, StretchFrom = 3f, StretchMax = 0.65f;

    public Color4 Ink = new(0.97f, 0.97f, 0.98f, 1), EyeInk = new(0.04f, 0.04f, 0.05f, 1);
    /// <summary>
    /// 0: flat, one colour (<see cref="Ink"/>). 1: lit from the upper left with <see cref="Skin"/> (at the light, a third
    /// of the way out, at his far rim): the island Bloub's own white, so that a white him reads on a white page. He has
    /// no outline to do it with. Only a session's Done uses it; a job's ball stays flat.
    /// </summary>
    public float Lit;
    public Color4[]? Skin;

    // his face: where the pair of eyes is from his middle (in his radii), its turn, how open, how far the tops lean in
    readonly Spring _fx = new(0, new SpringSpec(0.34f, 0.58f), 0.0005f), _fy = new(0, new SpringSpec(0.34f, 0.58f), 0.0005f);
    readonly Spring _roll = new(0, new SpringSpec(0.42f, 0.8f), 0.01f), _open = new(1, new SpringSpec(0.16f, 1f), 0.001f);
    readonly Spring _splay = new(0, new SpringSpec(0.3f, 0.9f), 0.01f), _gap = new(EyeGap, new SpringSpec(0.3f, 1f), 0.0005f);
    float _eh = EyeH;
    double _blinkAt = -10, _nextBlink = 1.5, _again = -1;
    readonly Random _rng = new();

    /// <summary>How often he blinks, in seconds (busier, more often: working 2.8 to 5.5, waiting 4 to 8).</summary>
    public (float Lo, float Hi) BlinkEvery = (2.8f, 5.5f);

    /// <summary>Where his eyes go: from his middle, in his radii (0, 0: straight ahead). Past about 0.7 they are over his edge.</summary>
    public void Look(Vector2 at) { _fx.To(at.X); _fy.To(at.Y); }
    /// <summary>His face turned, in degrees.</summary>
    public void Turn(float degrees) => _roll.To(degrees);
    /// <summary>His lids: 1 open, 0.5 half down.</summary>
    public void Lids(float open) => _open.To(open);
    /// <summary>The tops of his eyes lean in toward each other (attentive), in degrees.</summary>
    public void Splay(float degrees) => _splay.To(degrees);
    public void Blink(double now) { if (now - _blinkAt > 0.3) _blinkAt = now; }

    /// <summary>No blinks of his own before <paramref name="until"/> (a move that ends in a blink of its own keeps them off).</summary>
    public void HoldBlinks(double until) { _nextBlink = Math.Max(_nextBlink, until); _again = -1; }

    public Vector2 Face => new(_fx.Value, _fy.Value);
    public float Roll => _roll.Value;
    public bool Settled => _fx.Settled && _fy.Settled && _roll.Settled && _open.Settled && _splay.Settled && _gap.Settled;

    /// <summary>His face put exactly where a measured track has it (no easing of our own on top).</summary>
    public void Pose(Vector2 face, float roll, float gap, float eyeH)
    {
        _fx.Snap(face.X); _fy.Snap(face.Y); _roll.Snap(roll); _gap.Snap(gap); _eh = eyeH;
    }

    /// <summary>A track has let go of his face: it is his own again, from exactly where it was (a turn of half a circle is the same face).</summary>
    public void Release()
    {
        float r = _roll.Value % 180; if (r > 90) r -= 180; if (r < -90) r += 180;
        _roll.Snap(r); _roll.To(0); _gap.To(EyeGap); _eh = EyeH;
    }

    public void Step(float dt, double now)
    {
        _fx.Step(dt); _fy.Step(dt); _roll.Step(dt); _open.Step(dt); _splay.Step(dt); _gap.Step(dt);
        if (now >= _nextBlink)
        {
            Blink(now);
            _nextBlink = now + BlinkEvery.Lo + _rng.NextDouble() * (BlinkEvery.Hi - BlinkEvery.Lo);
            // (one time in seven a second one follows, as in the avatar's own script)
            if (_rng.Next(7) == 0) _again = now + 0.37;
        }
        if (_again > 0 && now >= _again) { _again = -1; _blinkAt = now; }
    }

    /// <summary>How tall his eyes are through a blink, read off the film (60 frames a second): flat by 0.083 s, gone at 0.117, back by 0.283.</summary>
    static readonly (float T, float H)[] BlinkKeys =
        [(0, 1), (0.017f, 0.9f), (0.033f, 0.62f), (0.05f, 0.45f), (0.083f, 0.1f), (0.105f, 0), (0.128f, 0), (0.15f, 0.1f), (0.183f, 0.4f), (0.217f, 0.62f), (0.25f, 0.86f), (0.283f, 1)];

    public bool Blinking(double now) => now - _blinkAt < 0.29;

    float Lid(double now)
    {
        float t = (float)(now - _blinkAt);
        if (t < 0 || t >= 0.283f) return 1;
        for (int i = 1; i < BlinkKeys.Length; i++)
            if (t < BlinkKeys[i].T) { var (a, b) = (BlinkKeys[i - 1], BlinkKeys[i]); return a.H + (b.H - a.H) * (t - a.T) / (b.T - a.T); }
        return 1;
    }

    /// <summary>
    /// What is under him: a small picture of the screen round a place (its edge only: in the middle may be he himself).
    /// Light, and he is black with light eyes, as the film's ball on its white page; dark, and he is white with dark
    /// eyes. In between, he stays as he <paramref name="was"/>.
    /// </summary>
    public static bool LightUnder(Vector2 at, float radius, float scale, int monLeft, int monTop, bool was)
    {
        try
        {
            int half = (int)(radius * 1.9f * scale), cx = (int)(at.X * scale) + monLeft, cy = (int)(at.Y * scale) + monTop;
            var f = Auto.Capture.Small(new Auto.Win32.RECT { Left = cx - half, Top = cy - half, Right = cx + half, Bottom = cy + half }, 12);
            if (f == null || f.Empty) return was;
            double sum = 0; int n = 0;
            for (int y = 0; y < f.H; y++)
                for (int x = 0; x < f.W; x++)
                {
                    if (x > 1 && x < f.W - 2 && y > 1 && y < f.H - 2) continue;
                    int i = (y * f.W + x) * 4;
                    sum += (0.114 * f.Px[i] + 0.587 * f.Px[i + 1] + 0.299 * f.Px[i + 2]) / 255; n++;
                }
            if (n == 0) return was;
            double lum = sum / n;
            return lum > 0.6 || lum >= 0.45 && was;
        }
        catch (Exception ex) { Diag.Log("flat: screen under him: " + ex.Message); return was; }
    }

    /// <summary>How much longer than wide he is at this speed (pixels a second) and size.</summary>
    public static float Stretch(float speed, float radius) => radius < 1 ? 0 : Math.Clamp(StretchPer * (speed / (2 * radius) - StretchFrom), 0, StretchMax);

    /// <summary>
    /// Draws him at <paramref name="c"/>: a circle of radius <paramref name="r"/>, drawn out by <paramref name="stretch"/>
    /// along <paramref name="axis"/> (radians). <paramref name="eyes"/> fades his eyes (he is becoming something else).
    /// </summary>
    public void Draw(ID2D1DeviceContext ctx, ID2D1Factory1 fac, Canvas cv, Vector2 c, float r, float axis, float stretch, double now, float eyes = 1)
    {
        if (r < 0.5f) return;
        var world = ctx.Transform;
        float a = r * (1 + MathF.Max(0, stretch));
        using var body = fac.CreateRoundedRectangleGeometry(new RoundedRectangle(new System.Drawing.RectangleF(c.X - a, c.Y - r, a * 2, r * 2), r, r));
        ctx.Transform = Matrix3x2.CreateRotation(axis, c) * world;
        ctx.FillGeometry(body, cv.Brush(Ink));
        if (Lit > 0.01f && Skin is { Length: 3 } sk)
        {
            // (the same light as the film's Bloub starts in, OrbFilm.Body; it keeps its place on the screen while he turns along his way)
            float al = MathF.Min(1, Lit) * Ink.A;
            var at = c + Vector2.Transform(new Vector2(-0.30f * r, -0.42f * r), Matrix3x2.CreateRotation(-axis));
            using var stops = ctx.CreateGradientStopCollection([new GradientStop(0, Canvas.WithA(sk[0], al)), new GradientStop(0.3f, Canvas.WithA(sk[1], al)), new GradientStop(1, Canvas.WithA(sk[2], al))]);
            using var g = ctx.CreateRadialGradientBrush(new RadialGradientBrushProperties(at, Vector2.Zero, 1.65f * a, 1.65f * a), stops);
            ctx.FillGeometry(body, g);
        }
        float lid = Lid(now) * Math.Clamp(_open.Value, 0, 1.25f);
        if (eyes > 0.02f && lid > 0.02f && r > 3)
        {
            // his eyes are cut off by his edge
            ctx.PushLayer(new LayerParameters1
            {
                ContentBounds = new Rect(-1e6f, -1e6f, 2e6f, 2e6f), GeometricMask = body, MaskAntialiasMode = AntialiasMode.PerPrimitive,
                MaskTransform = Matrix3x2.Identity, Opacity = 1, LayerOptions = LayerOptions1.None,
            }, null!);
            var f = new Vector2(_fx.Value, _fy.Value + EyeY);
            // (far from his middle they are a little shorter: 0.79 of their height at 0.68 of his radius)
            float far = MathF.Min(1, f.Length() / 0.68f), w = EyeW * r, h = MathF.Max(_eh * r * lid * (1 - 0.21f * far * far), 0);
            float roll = _roll.Value * MathF.PI / 180, gap = _gap.Value * r;
            var across = new Vector2(MathF.Cos(roll), MathF.Sin(roll));
            var ink = Canvas.WithA(EyeInk, EyeInk.A * Math.Clamp(eyes, 0, 1));
            for (int i = -1; i <= 1; i += 2)
            {
                var e = c + f * r + across * (gap * i);
                // (flat, it is a dash of its own width; never narrower than that)
                float hh = MathF.Max(h, MathF.Min(w * 0.22f, h * 4)), rad = MathF.Min(w, hh) / 2;
                ctx.Transform = Matrix3x2.CreateRotation(roll - i * _splay.Value * MathF.PI / 180, e) * world;
                ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(e.X - w / 2, e.Y - hh / 2, w, hh), rad, rad), cv.Brush(ink));
            }
            ctx.PopLayer();
        }
        ctx.Transform = world;
    }

    /// <summary>
    /// He thinks: Grok Bot's three dots (animations.md 2.6), flat. <paramref name="k"/> 0 himself, 1 the dots: he
    /// draws in to the middle one and the two others fly out to his sides, the right one a little behind the left,
    /// a little past their place and back. Then a wave runs through them, left to right, every 1.4 s.
    /// </summary>
    public void DrawDots(ID2D1DeviceContext ctx, Canvas cv, Vector2 c, float r, float k, double now)
    {
        const float Dot = 0.25f, Out = 0.66f;
        float Back(float t) { t = Math.Clamp(t, 0, 1); return 1 + 2.70158f * MathF.Pow(t - 1, 3) + 1.70158f * MathF.Pow(t - 1, 2); }
        for (int i = -1; i <= 1; i++)
        {
            float d = (float)((now / 1.4 - (i + 1) * 0.3) % 1.0); if (d > 0.5f) d -= 1;
            float up = MathF.Exp(-d * d / 0.045f) * Math.Clamp((k - 0.8f) / 0.2f, 0, 1);
            float fly = i == 0 ? 0 : Back(i < 0 ? k / 0.88f : (k - 0.12f) / 0.88f);
            float rr = i == 0 ? r * (1 + (Dot - 1) * k) : r * Dot * Math.Clamp(fly * 1.4f, 0, 1);
            rr *= 1 + (0.84f + 0.22f * up - 1) * Math.Clamp((k - 0.6f) / 0.4f, 0, 1);
            if (rr < 0.4f) continue;
            var p = c + new Vector2(i * Out * r * fly, -0.41f * Dot * r * up);
            float al = 1 + (0.5f + 0.5f * up - 1) * Math.Clamp((k - 0.6f) / 0.4f, 0, 1);
            ctx.FillEllipse(new Ellipse(p, rr, rr), cv.Brush(Canvas.WithA(Ink, Ink.A * al)));
        }
    }

    /// <summary>
    /// Something stops him: he is the dot of an exclamation mark (Grok Bot's blocked). <paramref name="k"/> 0 himself,
    /// 1 the mark: he draws in to the dot and the bar drops in from above, and rattles for half a second.
    /// </summary>
    public void DrawBang(ID2D1DeviceContext ctx, Canvas cv, Vector2 c, float r, float k, double since)
    {
        float dot = r * (1 + (0.3f - 1) * k), drop = 1 - MathF.Pow(1 - Math.Clamp((k - 0.25f) / 0.75f, 0, 1), 3);
        var world = ctx.Transform;
        var at = c + new Vector2(0, 0.78f * r * k);
        ctx.FillEllipse(new Ellipse(at, dot, dot), cv.Brush(Ink));
        if (drop <= 0.01f) return;
        float rattle = since < 0.5 ? 2.2f * MathF.Sin((float)since * MathF.Tau * 6.7f) * (1 - (float)since / 0.5f) : 0;
        float w = 0.4f * r, top = c.Y - 1.25f * r - (1 - drop) * r * 1.4f, bottom = c.Y + 0.22f * r - (1 - drop) * r * 1.4f;
        ctx.Transform = Matrix3x2.CreateRotation(rattle * MathF.PI / 180, at) * world;
        ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(c.X - w / 2, top, w, bottom - top), w / 2, w / 2), cv.Brush(Canvas.WithA(Ink, Ink.A * Math.Clamp(drop * 2, 0, 1))));
        ctx.Transform = world;
    }
}

/// <summary>
/// The film's entrance, as keys (GrokTrack.g.cs): he comes in fast and large from above, drawn out along his path,
/// meets a floor low and to the far side of where he will rest, slides along it, comes up off it slowing all the
/// way (each thirtieth of a second 0.6 of the one before), hangs there a fifth of a second with his eyes gone up
/// over his top, drops, goes a sixth of his height past his place, comes back a little above it, and is still.
/// One and a half seconds.
/// </summary>
public static partial class GrokTrack
{
    public readonly record struct Pose(Vector2 At, float Scale, Vector2 Face, float Roll, float Gap, float EyeH);

    /// <summary>How long the entrance is; when he first reaches the place where he rests (he can press from then); and when he meets the floor.</summary>
    public static float Length => Entrance[^1][0];
    public const float Arrives = 0.82f, Floor = 0.183f;

    /// <summary>Where he starts, from where he comes to rest, in his diameters.</summary>
    public static Vector2 Start => new(Entrance[0][1], Entrance[0][2]);

    /// <summary>The entrance at <paramref name="t"/> seconds: a smooth curve through the keys (the film is thirty frames a second; ours is not).</summary>
    public static Pose At(float t)
    {
        var k = Entrance;
        t = Math.Clamp(t, 0, k[^1][0]);
        int i = 0;
        while (i < k.Length - 2 && k[i + 1][0] <= t) i++;
        float t0 = k[i][0], t1 = k[i + 1][0], u = (t - t0) / (t1 - t0);
        float V(int c)
        {
            float p0 = k[i][c], p1 = k[i + 1][c];
            float m0 = i > 0 ? (p1 - k[i - 1][c]) / (t1 - k[i - 1][0]) : (p1 - p0) / (t1 - t0);
            float m1 = i < k.Length - 2 ? (k[i + 2][c] - p0) / (k[i + 2][0] - t0) : (p1 - p0) / (t1 - t0);
            float d = t1 - t0, u2 = u * u, u3 = u2 * u;
            return (2 * u3 - 3 * u2 + 1) * p0 + (u3 - 2 * u2 + u) * d * m0 + (-2 * u3 + 3 * u2) * p1 + (u3 - u2) * d * m1;
        }
        return new Pose(new Vector2(V(1), V(2)), V(3), new Vector2(V(4), V(5)), V(6), V(7), V(8));
    }
}
