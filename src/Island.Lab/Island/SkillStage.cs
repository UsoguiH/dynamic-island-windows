using System.Numerics;
using Island.Lab.Auto;
using Island.Lab.Mascot;
using Island.Lab.Motion;
using Island.Lab.Render;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Island.Lab.Island;

/// <summary>
/// A run, acted out from start to end the way the Grok Bot launch film moves its ball (grokbot_movment.mp4, measured
/// frame by frame: animations.md 2.10; he is drawn by <see cref="FlatBloub"/>).
///
/// He is flat: one colour, two capsule eyes of the other, black on a light page and white on a dark one. He is never
/// squashed, never bobs and has no hands. Speed alone draws him out into a pill along his path. He leaves the island
/// with the film's own entrance, replayed key for key (<see cref="GrokTrack"/>): in fast from above, along the floor,
/// up off it, his eyes over his top, a drop, a little past his place and back. After that he goes from thing to thing
/// in the same language: he looks first, sets off quickly, and arrives slowing all the way. The thing he is going to
/// press has a dot of the step's colour on it from the moment he looks at it; a press is a peck toward it, and the
/// dot bursts into six short capsules that fly out and are gone (no ring: nothing here has an outline). Where he
/// stands, his body is still and his eyes are alive: on the work, from side to side when he is
/// looking for it, a little shut and away when he waits, along the box as he types.
///
/// The step's circle flies from its place in the island (its piece of the run pill's bar) to his shoulder: a bead of
/// the step's colour in a notch. It takes a tick and flies home. Something he was never shown: he goes back and for a
/// moment is an exclamation mark, goes up onto it, reads along it, thinks as three dots, says what he makes of it.
/// When something needs you he turns to you with the question in a bubble you can answer right there. When the job
/// is done his face goes once right round, he goes home with the rainbow behind him, and confetti falls from the
/// island.
///
/// In a lesson he stays in the island, and this stage only carries what you click across the screen to him: the
/// same burst where you clicked, and the moon that rises from it and falls into his orbit.
///
/// The stage is click-through (only his question's buttons take a click) and is left out of every picture of the
/// screen, so he never sees himself when he looks for the next thing to press.
/// </summary>
public sealed class SkillStage : StageScene
{
    readonly AutoHost _h;
    readonly SkillsUi _ui;
    readonly bool _teach;
    readonly int _monLeft, _monTop;
    /// <summary>The island window's corner on this stage: a place of the island's, plus this, is the same place here.</summary>
    public Func<Vector2> Origin = () => default;
    /// <summary>The island's body on this stage: left, top, width, height.</summary>
    public Func<(float L, float T, float W, float H)> IslandBox = () => default;
    /// <summary>The island gives a little when he leaves it and when he lands in it.</summary>
    public Action<float>? Bump;

    /// <summary>His radius out on the screen; the circle on his shoulder (in his radii); how much bigger his "!" and his three dots are drawn.</summary>
    const float WR = 44, BR = 0.28f, PS = 1.45f;
    /// <summary>The gap cut round the circle on his shoulder (in his radii).</summary>
    const float Notch = 0.07f;
    static readonly uint[] Party = [0x3B82F6, 0xE23D96, 0x22B558, 0xF2801C, 0xF1EFE9];
    static readonly Color4 Paper = new(0.97f, 0.97f, 0.98f, 1), Coal = new(0.045f, 0.045f, 0.055f, 1);
    /// <summary>Dev: ISLAND_STAGE_INK="black" or "white" makes him that, whatever is under him (to film either look).</summary>
    static readonly string? ForceInk = Environment.GetEnvironmentVariable("ISLAND_STAGE_INK");

    /// <summary>
    /// A way from one place to the next, as the film goes: off the mark within <see cref="Ta"/> seconds, then slowing
    /// all the way in (each moment's speed a fixed part of the one before: <see cref="Tau"/>), on a line bowed by <see cref="Arc"/>.
    /// </summary>
    sealed class Fl { public Vector2 From; public Func<Vector2> To = () => default; public float T, Ta, Tau, Arc; public bool Told; public bool? Light; public Action? Done; public float Dur => Ta + 5.5f * Tau; }

    // him
    readonly FlatBloub _b = new();
    Vector2 _p, _prev, _v;
    float _r = 11, _axis, _stretch, _dark, _dots, _bang;
    bool _lightUnder, _started;
    float _homeS;
    double _probeAt, _bangAt;
    int _badgeId;
    readonly RainbowTail _tail = new();
    Fl? _fl;
    Func<Vector2>? _stand, _look;
    bool _left, _goHome, _homing, _reading, _thinking, _exclaim;
    double _busyUntil, _handedAt = -1, _confAt = -1;
    int _tok;
    readonly FilmTweens _tw = new();
    TaskCompletionSource<bool>? _landed;
    // the film's entrance, on his way out of the island
    bool _entering, _arrived;
    double _enterAt;
    Vector2 _enterFrom;
    float _enterR0 = 11, _mx = 1, _et, _diveK = 1;
    Func<Vector2> _enterStand = () => default;
    Action? _enterDone;
    // a press: a peck toward the thing
    double _dipAt = -10;
    Vector2 _dipBy;
    // what his eyes are doing where he stands
    double _aimAt, _dartAt, _typeUntil = -1;
    Vector2 _gazeOff;
    int _dart = 1;
    bool _typing;
    // the step's circle on his shoulder
    float _bk, _bgk;
    bool _bTick;
    Color4 _bc = Canvas.Rgba(0x3B82F6);
    SkillMoons.Moon? _held, _feed;
    int _bStep = -1;
    // what he leaves behind him and what he lands on
    readonly List<(Func<Vector2> At, Color4 C, double T, float Dur)> _aims = new();
    readonly List<(Vector2 P, Color4 C, double T)> _rings = new();
    readonly List<(Vector2 P, Vector2 V, float A, float Va, Color4 C, float S, bool Cap, double T, float Life)> _conf = new();
    readonly Random _rng = new();
    // his words, and his question
    readonly Spring _bubble = new(0, new SpringSpec(0.32f, 0.62f), 0.001f);
    readonly Spring _card = new(0, new SpringSpec(0.38f, 0.7f), 0.001f);
    string _say = "";
    double _sayAt = -10; float _sayType;
    bool _sayHold;
    AskCard? _ask;
    readonly List<(float X, float Y, float W, float H, string Option)> _buttons = new();
    Vector2 _cursor;
    bool _moving = true;
    double _stirAt;

    public SkillStage(Gpu gpu, AutoHost host, SkillsUi ui, OrbFilm film, int monLeft, int monTop, bool teach) : base(gpu)
    {
        _h = host; _ui = ui; _teach = teach; _monLeft = monLeft; _monTop = monTop;
    }

    float Rand(float a, float b) => a + (float)_rng.NextDouble() * (b - a);
    static float Smooth(float u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }

    Vector2 OnStage(int sx, int sy) => new((sx - _monLeft) / Gpu.Scale, (sy - _monTop) / Gpu.Scale);
    Vector2 Keep(Vector2 p) => new(Math.Clamp(p.X, WR + 4, W - WR - 4), Math.Clamp(p.Y, WR + 4, H - WR - 4));

    // ---------------------------------------------------------------- how he moves

    /// <summary>
    /// From where he is to <paramref name="to"/>, as the film's ball goes anywhere: up to speed in a tenth of a second or
    /// so, then slowing all the way in. Nothing else is done to him: his speed alone draws him out along the way.
    /// <paramref name="done"/> is told when he is all but there (the last of the slowing is too small to wait for).
    /// </summary>
    void Dash(Func<Vector2> to, float arc = 0, Action? done = null, float quick = 1)
    {
        float d = Vector2.Distance(_p, to());
        if (_entering) { _entering = false; _r = WR; _b.Release(); }
        _fl = new Fl { From = _p, To = to, Arc = arc, Done = done, Ta = (0.09f + MathF.Min(0.09f, d / 5000)) * quick, Tau = (0.075f + MathF.Min(0.045f, d / 9000)) * quick };
    }

    /// <summary>How far along a way he is, <paramref name="t"/> seconds into it (0 to 1).</summary>
    static float Along(Fl f, float t)
    {
        float v = 1 / (f.Ta / 2 + f.Tau);
        return t < f.Ta ? v * t * t / (2 * f.Ta) : MathF.Min(1, v * f.Ta / 2 + v * f.Tau * (1 - MathF.Exp(-(t - f.Ta) / f.Tau)));
    }

    /// <summary>The film's entrance, from the island to where he will stand (see <see cref="GrokTrack"/>).</summary>
    void Enter(Vector2 island, float r0, Func<Vector2> stand, Action arrived)
    {
        _entering = true; _arrived = false; _enterAt = T; _enterFrom = island; _enterR0 = r0; _enterStand = stand; _enterDone = arrived;
        // (the film comes in from the right and goes up off the floor to the right; from the other side of the island, its mirror)
        _mx = island.X >= stand().X ? 1 : -1;
        // (the floor is two of his diameters to the far side of his place: where that is off the screen, the mirror again)
        float fx = stand().X - 2.07f * WR * 2 * _mx;
        if (fx < WR || fx > W - WR) _mx = -_mx;
        // the film's dive is eight of his diameters long: from further off it takes that much longer, so he is never
        // faster than the film's ball (and never slower than it from near by)
        var floor = stand() + new Vector2(-2.07f * _mx, 0.25f) * (WR * 2);
        _diveK = Math.Clamp(Vector2.Distance(island, floor) / (WR * 2) / 8f, 1, 2.4f);
        _et = 0;
    }

    void StepEnter(float dt)
    {
        // (the dive's clock runs slower by how much longer the way is, and is the film's own again by the floor)
        _et += dt * (1 / _diveK + (1 - 1 / _diveK) * Smooth((_et - GrokTrack.Floor * 0.55f) / (GrokTrack.Floor * 0.45f)));
        float t = _et, d = WR * 2;
        var po = GrokTrack.At(t);
        Vector2 M(Vector2 v) => new(v.X * _mx, v.Y);
        var rest = _enterStand();
        // the film starts off the top of its picture; he starts in the island: the way between the two is given up
        // smoothly by the time he meets the floor, and from there on it is the film's own path
        float w = 1 - Smooth(t / GrokTrack.Floor);
        _p = rest + M(po.At) * d + w * (_enterFrom - (rest + M(GrokTrack.Start) * d)) + (_arrived ? Dip() : default);
        // (in the island he is small: he is the film's size within the first eighth of a second)
        float small = _enterR0 / WR;
        _r = WR * (small + (po.Scale - small) * Smooth(t / 0.125f));
        _b.Pose(M(po.Face), po.Roll * _mx, po.Gap, po.EyeH);
        if (!_arrived && t >= GrokTrack.Arrives) { _arrived = true; _enterDone?.Invoke(); }
        if (t >= GrokTrack.Length) { _entering = false; _r = WR; _stand = _enterStand; _b.Release(); }
    }

    /// <summary>A press: a peck toward the thing and back, and a ring where it is.</summary>
    void Peck(Vector2 at, Color4 col)
    {
        var d = at - _p; float len = d.Length();
        _tw.Later(0.08f, () => { _aims.Clear(); _rings.Add((at, col, T)); });
        // (still coming in: the film's own drop a little past his place is the press, and nothing is added to it)
        if (_entering) return;
        bool reach = _left && len < _r * 3.4f && len > 1;
        _dipBy = reach ? d / len * MathF.Min(0.2f * WR * 2, MathF.Max(6, len - _r * 0.7f)) : new Vector2(0, 0.1f * WR * 2);
        _dipAt = T;
    }

    /// <summary>The peck itself: out in 0.08 s, gathering speed, and back slowing all the way.</summary>
    Vector2 Dip()
    {
        float t = (float)(T - _dipAt);
        if (t < 0 || t > 0.6f) return default;
        return _dipBy * (t < 0.08f ? t / 0.08f * (t / 0.08f) : MathF.Exp(-(t - 0.08f) / 0.07f));
    }

    void Speak(string text, bool typed = false, bool hold = false)
    {
        _say = text; _sayAt = T; _sayHold = hold;
        _sayType = typed ? MathF.Min(0.8f, text.Length * 0.026f) : 0;
        _bubble.To(1);
    }

    void Hush() => _bubble.To(0, new SpringSpec(0.2f, 1f));

    /// <summary>He is himself, the three dots, or the exclamation mark: whoever sets the next one ends the last.</summary>
    void Pose(BloubState s)
    {
        _thinking = s == BloubState.Thinking;
        if (s == BloubState.Exclaim && !_exclaim) _bangAt = T + 0.3;
        _exclaim = s == BloubState.Exclaim;
    }

    // ---------------------------------------------------------------- the circle of colour on his shoulder

    /// <summary>On his rim, upper left (half of it is outside him).</summary>
    static readonly Vector2 BadgeOff = new(-0.788f, -0.616f);

    /// <summary>Where the circle sits on him: on the rim of whichever end of him it is nearer to, when he is drawn out.</summary>
    Vector2 BadgePos()
    {
        var g = BadgeOff * _r; var along = new Vector2(MathF.Cos(_axis), MathF.Sin(_axis));
        return _p + g + along * (MathF.Sign(Vector2.Dot(g, along)) * _stretch * _r);
    }

    /// <summary>
    /// It lands on his shoulder 14% past its size and back in under half a second (the one thing of his that may pop,
    /// as Grok Bot's badge does). <paramref name="grown"/>: it flew in at its size; else it grows on him out of nothing.
    /// </summary>
    void BadgeOn(Color4 c, bool grown = true)
    {
        _bc = c; _bgk = 0; _bTick = false;
        int id = ++_badgeId;
        if (grown) _tw.Run(u => { if (id == _badgeId) _bk = 1 + 0.14f * MathF.Sin(u * MathF.PI) * (1 - u * 0.35f); }, 0.45f);
        else _tw.Run(u => { if (id == _badgeId) _bk = FilmEase.Back2(u); }, 0.34f);
    }

    /// <summary>The island sends him the step: its circle flies from its place there to him and docks on his shoulder. He watches it come.</summary>
    void Feed(int k, Color4 col)
    {
        if (_held != null) Home(_bStep, false);
        _bStep = k;
        var mo = _ui.TakeBullet(k);
        if (mo == null || mo.Dead) { _tw.Later(0.3f, () => BadgeOn(col, grown: false)); return; }
        mo.Away = true; mo.Home = null; mo.RTo = BR * WR;
        _feed = mo;
        Func<Vector2> watch = () => mo.P + Origin();
        _look = watch;
        _ui.Moons.Tw.Go(v => mo.Check = v, mo.Check, 0, 0.15f);
        _ui.Moons.Fly(mo, () => BadgePos() - Origin(), 0.5f, 0.2f, () =>
        {
            mo.Held = true; _held = mo; _feed = null;
            BadgeOn(col); _b.Blink(T);
            if (_look == watch) _look = null;
        });
    }

    /// <summary>The step is over: the circle comes off him and goes home to its place in the island, as a tick when it went well.</summary>
    void Home(int k, bool ok)
    {
        var mo = _held; _held = null;
        float chk = _bTick ? _bgk : 0, big = MathF.Max(1, _bk);
        _badgeId++; _bk = 0; _bTick = false; _bgk = 0;
        if (mo == null || mo.Dead) { _ui.StepHome(k, ok); return; }
        var o = Origin();
        mo.Held = false; mo.P = mo.Prev = BadgePos() - o; mo.V = default; mo.Trail.Clear();
        mo.R = BR * big * _r; mo.RTo = _ui.BulletR; mo.Check = ok ? chk : 0;
        if (ok) _ui.Moons.Tw.Go(v => mo.Check = v, mo.Check, 1, 0.3f, FilmEase.O2);
        _ui.Moons.Fly(mo, () => _ui.Bullet(k), 0.52f, -0.2f, () => _ui.BulletHome(mo, k, ok));
    }

    // ---------------------------------------------------------------- the script

    /// <summary>
    /// He stands still most of a long job (and for hours, when he waits for your answer overnight): then he is drawn a few
    /// times a second. The moment anything moves (him, his eyes, a bubble, your pointer) every frame is drawn again.
    /// </summary>
    protected override float RestRate => _moving ? 0 : _teach ? 4 : _ask != null && Win32.IdleSeconds() > 45 ? 2 : 8;

    protected override void Update(float dt, Vector2 cursor)
    {
        bool pointer = Vector2.DistanceSquared(cursor, _cursor) > 0.25f;
        _cursor = cursor;
        _tw.Step(T);
        var o = Origin();
        // what you clicked in a lesson: a ring there
        while (_ui.Clicks.Count > 0) { var (p, c) = _ui.Clicks.Dequeue(); _rings.Add((p + o, c, T)); }
        Tidy();
        if (_teach)
        {
            bool busy = _rings.Count > 0 || _ui.Moons.All.Any(x => x.Away);
            if (_h.Phase != AutoPhase.Teaching && !busy) Landed = true;
            _moving = busy;
            return;
        }

        var (home, r0) = Target();
        if (!_left && !_homing) { _p = home; _r = r0; }
        if (!_started) { _started = true; _prev = _p; }

        while (!_goHome && _h.Events.TryPeek(out var e))
        {
            // (one thing at a time: what needs him waits until he is there and has said his piece. Once the entrance
            // has brought him to his place he can press, while it is still settling)
            bool free = _fl == null && (!_entering || _arrived) && T >= _busyUntil;
            if (!free && e.Kind is "aim" or "was" or "press" or "surprise" or "say" or "home") break;
            if ((_feed != null || _ticking) && e.Kind is "aim" or "done" or "home" or "step") break;
            // (typing is shown for a moment even when the text went in at once)
            if (_typing && T < _typeUntil && e.Kind is "aim" or "done" or "home" or "step") break;
            _h.Events.TryDequeue(out _);
            switch (e.Kind)
            {
                case "step": _look = null; _typing = false; Feed(e.Step, SkillsUi.Hex(e.Color)); break;
                case "aim": Aim(e); break;
                case "was":
                    // where it was in the lesson: he looks there, holds it, and only then where it is now
                    _was = OnStage(e.X, e.Y); _wasC = SkillsUi.Hex(e.Color);
                    _tw.Go(v => _wasK = v, _wasK, 1, 0.25f);
                    _look = () => _was;
                    _busyUntil = T + 0.65;
                    break;
                case "press":
                {
                    Peck(OnStage(e.X, e.Y), SkillsUi.Hex(e.Color));
                    // (text to type: his eyes go along the box while it goes in)
                    _typing = _h.Skill is { } sk && e.Step >= 0 && e.Step < sk.Steps.Count && sk.Steps[e.Step].Kind == StepKind.Type;
                    _typeUntil = T + 0.9;
                    _busyUntil = Math.Max(_busyUntil, T + 0.3);
                    break;
                }
                case "done":
                    _typing = false;
                    if (_bStep != e.Step || _held == null) { if (_bStep == e.Step) { _badgeId++; _bk = 0; } _ui.StepHome(e.Step, e.Ok); break; }
                    int k = e.Step; bool ok = e.Ok;
                    if (ok)
                    {
                        // it takes its tick, and swells a little for it (so the tick can be read on him)
                        _bTick = true; _tw.Go(v => _bgk = v, 0, 1, 0.2f, FilmEase.O2);
                        int id = ++_badgeId; float was = MathF.Max(_bk, 0.6f);
                        _tw.Go(v => { if (id == _badgeId) _bk = v; }, was, 1.3f, 0.2f, FilmEase.O2);
                    }
                    _ticking = true;
                    _tw.Later(ok ? 0.3f : 0.1f, () => { _ticking = false; if (_bStep == k && _held != null) Home(k, ok); });
                    break;
                case "surprise": Surprise(e); break;
                case "say":
                    _tok++; _reading = false;
                    Pose(BloubState.Idle);
                    Speak(e.Text, typed: true);
                    _busyUntil = T + _sayType + 0.75;
                    break;
                case "status":
                    if (e.Text.Contains("Waiting", StringComparison.OrdinalIgnoreCase)) Speak("Waiting…");
                    else if (e.Text.StartsWith("Thinking", StringComparison.Ordinal) && !_thinking && _fl == null && !_entering) Think();
                    break;
                case "pause": _tok++; _reading = false; Pose(BloubState.Idle); Speak("Your turn. I'll wait.", hold: true); break;
                case "resume": Hush(); break;
                case "home": _goHome = true; break;
            }
        }
        // the run is over (however it ended): he goes home
        if (!_goHome && _h.Phase != AutoPhase.Running && _h.Events.IsEmpty && _fl == null && !_entering) _goHome = true;
        if (_goHome && !_homing && _fl == null && !_entering && _feed == null && !_ticking && T >= _busyUntil) GoHome();

        StepFlight(dt);

        // his question
        var ask = _h.Asking;
        if (ask != _ask)
        {
            _ask = ask;
            _card.To(ask != null ? 1 : 0, ask != null ? new SpringSpec(0.38f, 0.7f) : new SpringSpec(0.2f, 1f));
            if (ask != null) { _tok++; _reading = false; Hush(); Pose(BloubState.Idle); _look = null; _b.Blink(T); }
        }
        if (_bubble.Target > 0 && !_sayHold && !_h.Paused && T - _sayAt > _sayType + 2.6 && !_reading) Hush();

        Eyes(cursor);

        // his speed, and with it how far he is drawn out and which way: at once, as in the film (the few milliseconds are
        // only so that one odd frame cannot flash him long). The way is kept when he stops: he rounds off where he is.
        if (dt > 0) _v = Vector2.Lerp(_v, (_p - _prev) / dt, 1 - MathF.Exp(-dt / 0.006f));
        _prev = _p;
        float speed = _left ? _v.Length() : 0;
        if (speed > 30) _axis = MathF.Atan2(_v.Y, _v.X);
        _stretch += (FlatBloub.Stretch(speed, _r) - _stretch) * (1 - MathF.Exp(-dt / 0.006f));
        if (_stretch < 0.002f) _stretch = 0;

        // Black on a light page, white on a dark one. In the island he is white: he turns as he leaves it, and turns
        // back over the last of his way home.
        if (_left && !_homing && T >= _probeAt && !_entering && _fl == null && _h.Skill is not { Game: true }) { _probeAt = T + 0.5; _lightUnder = Light(_p); }
        bool onLight = _left && _lightUnder && _homeS < 0.9f;
        _dark += ((onLight ? 1 : 0) - _dark) * (1 - MathF.Exp(-dt / 0.06f));
        _b.Ink = Mix(Paper, Coal, _dark); _b.EyeInk = Mix(Coal, Paper, _dark);

        // the dots and the mark: in and out in a third of a second
        _dots += ((_thinking ? 1 : 0) - _dots) * (1 - MathF.Exp(-dt * 12));
        _bang += ((_exclaim ? 1 : 0) - _bang) * (1 - MathF.Exp(-dt * 12));
        if (_dots < 0.003f && !_thinking) _dots = 0;
        if (_bang < 0.003f && !_exclaim) _bang = 0;

        _b.Step(dt, T);
        _bubble.Step(dt); _card.Step(dt);
        // the rainbow behind him: only on his way home
        _tail.Step(T, dt, _p, MathF.Max(_r, WR * 0.6f), _left && _streak);

        // back in the island: the stage stays for the confetti, then goes
        if (Handed)
        {
            bool ok = _h.Result?.Ok != false;
            if (_ui.TakeConfetti()) Throw();
            bool over = !ok || _h.Phase != AutoPhase.Done || _ui.View != SkillView.Done && T > _handedAt + 1.2
                        || _confAt >= 0 && _conf.Count == 0 && T > _confAt + 0.4 || T > _handedAt + 6;
            if (over) Landed = true;
        }

        bool settled = _bubble.Settled && _card.Settled && _b.Settled && _stretch == 0;
        _moving = !_left || _homing || _fl != null || _entering || _tw.Busy || !settled || pointer || _feed != null || _b.Blinking(T) || T - _dipAt < 0.6
                  || _dots is > 0 and < 0.997f || _bang is > 0 and < 0.997f || T - _bangAt < 0.6 || MathF.Abs(_dark - (onLight ? 1 : 0)) > 0.01f
                  || _wasK > 0.01f || _rings.Count > 0 || _tail.Alive || _aims.Count > 0 || _conf.Count > 0 || !_h.Events.IsEmpty
                  || _ui.Moons.All.Any(x => x.Away && !x.Held) || T - _sayAt < _sayType + 0.1 || _thinking || _typing || T - _stirAt < 0.6;
        if (_moving && !(settled && !pointer)) _stirAt = T;
    }
    bool _ticking, _streak;
    Vector2 _was; float _wasK; Color4 _wasC;

    static Color4 Mix(Color4 a, Color4 b, float t) => new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, 1);

    void Tidy()
    {
        _rings.RemoveAll(r => T - r.T > 0.5);
        _aims.RemoveAll(a => T - a.T > a.Dur);
        _conf.RemoveAll(c => T - c.T > c.Life);
    }

    /// <summary>
    /// What is under him: a small picture of the screen round where he is (or is going), its edge only. Light, and he
    /// is black with light eyes, as the film's ball on its white page; dark, and he is white with dark eyes. (In
    /// between, he stays as he is.)
    /// </summary>
    bool Light(Vector2 at)
    {
        if (ForceInk != null) return ForceInk == "black";
        try
        {
            float s = Gpu.Scale; int half = (int)(WR * 1.9f * s), cx = (int)(at.X * s) + _monLeft, cy = (int)(at.Y * s) + _monTop;
            var f = Capture.Small(new Win32.RECT { Left = cx - half, Top = cy - half, Right = cx + half, Bottom = cy + half }, 12);
            if (f == null || f.Empty) return _lightUnder;
            double sum = 0; int n = 0;
            for (int y = 0; y < f.H; y++)
                for (int x = 0; x < f.W; x++)
                {
                    // (in the middle of it is he himself, when the stage is not kept out of pictures)
                    if (x > 1 && x < f.W - 2 && y > 1 && y < f.H - 2) continue;
                    int i = (y * f.W + x) * 4;
                    sum += (0.114 * f.Px[i] + 0.587 * f.Px[i + 1] + 0.299 * f.Px[i + 2]) / 255; n++;
                }
            if (n == 0) return _lightUnder;
            double lum = sum / n;
            return lum > 0.6 || lum >= 0.45 && _lightUnder;
        }
        catch (Exception ex) { Diag.Log("stage: probe: " + ex.Message); return _lightUnder; }
    }

    void StepFlight(float dt)
    {
        if (_entering) { StepEnter(dt); return; }
        if (_fl is { } f)
        {
            f.T += dt;
            var q = f.To(); float e = Along(f, f.T), v = 1 - e; var d = q - f.From;
            var c = (f.From + q) / 2 + new Vector2(-d.Y, d.X) * f.Arc;
            _p = v * v * f.From + 2 * v * e * c + e * e * q;
            if (f.Light is { } light && e >= 0.5f) { _lightUnder = light; f.Light = null; }
            if (!f.Told && e >= 0.95f) { f.Told = true; f.Done?.Invoke(); }
            if (f.T >= f.Dur) { _p = q; _stand = f.To; if (_fl == f) _fl = null; }
        }
        else if (_left && !_homing && _stand != null) _p = _stand() + Dip();
    }

    /// <summary>He goes to the thing: out of the island with the film's entrance the first time; after that he looks, and goes.</summary>
    void Aim(StageEvent e)
    {
        _landed?.TrySetResult(true);
        _landed = e.Landed;
        _tok++; _reading = false; _typing = false;
        Pose(BloubState.Idle);
        _aims.Clear();
        var col = SkillsUi.Hex(e.Color);
        var p = OnStage(e.X, e.Y);
        if (_wasK > 0.01f) { _b.Blink(T); _tw.Go(v => _wasK = v, _wasK, 0, 0.35f); }
        // he stands on the top edge of the thing, so what it says stays readable under him
        float hh = e.H > 0 ? Math.Clamp(e.H / Gpu.Scale / 2, 8, 30) : 16;
        var stand = Keep(new Vector2(p.X, p.Y - hh - WR + 6));
        _look = () => p;
        void Arrived() { _landed?.TrySetResult(true); _landed = null; }
        // (what is under the place he is going to: he is that page's colour from half way there; out of the island, at once)
        bool light = Light(stand); _probeAt = T + 1.5;
        if (!_left)
        {
            _lightUnder = light;
            // work has come: he looks at it from the island, and holds the look; then the film's entrance
            const float wait = 0.3f;
            _busyUntil = T + wait + 0.1;
            _aims.Add((() => p, col, T, wait + GrokTrack.Arrives + GrokTrack.Floor * 1.4f + 1.6f));
            _tw.Later(wait, () =>
            {
                _left = true;
                Bump?.Invoke(90);
                Enter(_p, _r, () => stand, Arrived);
            });
            return;
        }
        float dist = Vector2.Distance(_p, stand);
        _aims.Add((() => p, col, T, 2.6f));
        if (dist < 10) { _tw.Later(0.12f, Arrived); _busyUntil = T + 0.12; return; }
        // he looks first, and holds it (the film's own note to itself: "hold the look longer"); then he goes
        const float hold = 0.28f;
        float bow = dist < 160 ? 0 : stand.X >= _p.X ? -0.16f : 0.16f;
        _busyUntil = T + hold + 0.1;
        _tw.Later(hold, () =>
        {
            Dash(() => stand, bow, Arrived);
            _fl!.Light = light;
        });
    }

    /// <summary>Something he was never shown: he goes back from it, and for a moment he is an exclamation mark.</summary>
    void Surprise(StageEvent e)
    {
        int tok = ++_tok;
        if (!_left) { Speak("Something new."); return; }
        bool has = e.W > 0 && e.H > 0;
        var box = has ? (L: (e.X - _monLeft) / Gpu.Scale, T: (e.Y - _monTop) / Gpu.Scale, W: e.W / Gpu.Scale, H: e.H / Gpu.Scale) : default;
        var centre = has ? new Vector2(box.L + box.W / 2, box.T + box.H / 2) : _p;
        float side = has && centre.X > _p.X ? -1 : _p.X > W - 220 ? -1 : 1;
        var back = Keep(_p + new Vector2(side * 84, -80));
        _look = null; _typing = false;
        Dash(() => back, 0.2f * side, quick: 0.8f);
        Pose(BloubState.Exclaim);
        Speak("Something new.", hold: true);
        _busyUntil = T + 1.0;
        // the look is held; then he is himself again
        _tw.Later(1.0f, () =>
        {
            if (tok != _tok) return;
            _sayHold = false;
            Pose(BloubState.Idle); _b.Blink(T);
            if (has) _look = () => centre;
        });
        _tw.Later(1.5f, () =>
        {
            if (tok != _tok || _fl != null) return;
            if (!has || box.T < WR * 2 + 12) { Speak("Reading it…", hold: true); _reading = true; _tw.Later(1.7f, () => { if (tok == _tok) Think(); }); return; }
            // up onto it: he goes along its top edge as he reads it, line by line
            float x0 = Math.Clamp(box.L + MathF.Min(64, box.W * 0.25f), WR + 4, W - WR - 4), walk = MathF.Min(196, box.W * 0.5f), read = 0;
            Vector2 Edge() => new(MathF.Min(W - WR - 4, x0 + walk * FilmEase.Io2(read)), box.T - WR + 3);
            Dash(Edge, -0.18f * side, () =>
            {
                if (tok != _tok) return;
                Speak("Reading it…", hold: true); _reading = true;
                _look = () => new Vector2(x0 + walk * read + 30, box.T + MathF.Min(box.H * 0.5f, 90));
                _tw.Go(v => read = v, 0, 1, 1.25f, FilmEase.Lin, 0.25f, () => { if (tok == _tok) Think(); });
            });
        });
    }

    /// <summary>He thinks: three dots (one of Grok's states).</summary>
    void Think()
    {
        if (_thinking || _ask != null || _goHome) return;
        _reading = false; _look = null;
        Hush();
        Pose(BloubState.Thinking);
    }

    // ---------------------------------------------------------------- his eyes

    /// <summary>Where a place on the screen is on his face: toward it, further the further off it is, never over his edge.</summary>
    Vector2 Toward(Vector2 at, float reach = 0.44f)
    {
        var d = at - _p; float len = d.Length();
        return len < 1 ? default : d / len * (reach * MathF.Min(1, len / (_r * 3)));
    }

    Vector2 Heading() { float s = _v.Length(); return s < 20 ? default : _v / s; }

    /// <summary>
    /// His eyes. On his way they lead: ahead of him, turned a little into the way he goes. Standing, his body is still
    /// and they are what lives: on the thing he works at, a little somewhere else every second or two; along the box
    /// as he types; quickly from side to side when he is looking for it; a little shut and away to one side when he
    /// waits; on your pointer, attentive, when he has a question for you.
    /// </summary>
    void Eyes(Vector2 cursor)
    {
        if (_entering) return;
        string status = _h.Status ?? "";
        bool waits = status.Contains("Waiting", StringComparison.OrdinalIgnoreCase) && _ask == null && !_h.Paused;
        bool seeks = status.StartsWith("Looking for", StringComparison.Ordinal) || status.StartsWith("Searching", StringComparison.Ordinal);
        _b.BlinkEvery = waits ? (4, 8) : seeks ? (1.6f, 4) : (2.8f, 5.5f);
        if (_homing) { if (_streak) _b.Look(Heading() * 0.4f); return; }
        _b.Lids(waits && _fl == null && _left ? 0.8f : 1);
        if (!_left)
        {
            // in the island: at what he is about to go to
            _b.Splay(0); _b.Turn(0);
            _b.Look(_look != null ? Toward(_look(), 0.5f) : default);
            return;
        }
        if (_fl != null)
        {
            var h = Heading();
            _b.Splay(0); _b.Look(h * 0.42f); _b.Turn(Math.Clamp(h.X * 16, -16, 16));
            return;
        }
        if (_ask != null || _h.Paused)
        {
            _b.Turn(0); _b.Splay(11); _b.Look(Toward(cursor, 0.4f));
            return;
        }
        _b.Splay(0);
        if (seeks)
        {
            if (T >= _dartAt) { _dartAt = T + Rand(0.55f, 1.15f); _dart = -_dart; _gazeOff = new Vector2(_dart * 0.5f, Rand(-0.12f, 0.1f)); }
            _b.Look(_gazeOff); _b.Turn(_dart * 7);
            return;
        }
        _b.Turn(0);
        if (waits)
        {
            if (T >= _dartAt) { _dartAt = T + Rand(3, 6); _dart = -_dart; _gazeOff = new Vector2(_dart * 0.46f, 0.26f); }
            _b.Look(_gazeOff);
        }
        else if (_typing && _look != null)
        {
            // along the box, again and again, as the text goes in
            float u = (float)(T * 1.5 % 1);
            _b.Look(Toward(_look(), 0.4f) + new Vector2(-0.3f + 0.6f * u, 0));
        }
        else if (_look != null)
        {
            if (T >= _aimAt) { _aimAt = T + Rand(1.2f, 2.4f); _gazeOff = _h.Phase == AutoPhase.Running && _feed == null ? new Vector2(Rand(-0.14f, 0.14f), Rand(-0.08f, 0.06f)) : default; }
            _b.Look(Toward(_look()) + _gazeOff);
        }
        else _b.Look(Toward(cursor, 0.3f));
    }

    // ---------------------------------------------------------------- home

    void GoHome()
    {
        _homing = true; _tok++;
        _landed?.TrySetResult(true); _landed = null;
        Hush(); _card.To(0, new SpringSpec(0.2f, 1f));
        _reading = _typing = false; _look = null;
        _aims.Clear();
        Pose(BloubState.Idle);
        if (_held != null) Home(_bStep, false);
        _badgeId++; _bk = 0;
        bool ok = _h.Result?.Ok != false;
        if (!_left) { Handed = true; _handedAt = T; return; }
        _b.Look(default); _b.Lids(1);
        if (!ok)
        {
            // it did not go the whole way: he just comes back, his lids a little down
            _b.Lids(0.6f);
            _tw.Later(0.3f, Streak);
            return;
        }
        // done: his face goes once right round (Grok Bot's Done is a spin), and he is off home with the rainbow behind him
        _b.Splay(8);
        _tw.Later(0.12f, () => _b.Turn(360));
        _tw.Later(0.8f, () => { _b.Release(); _b.Splay(0); Streak(); });
    }

    /// <summary>He goes home on a curve, smaller as he comes, and the island catches him.</summary>
    void Streak()
    {
        float from = _r;
        var (h0, _) = Target();
        float trip = Math.Clamp(0.46f + Vector2.Distance(_p, h0) / 3400f, 0.5f, 0.74f);
        _streak = true;
        var start = _p;
        _tw.Run(u =>
        {
            // (off the mark within a fifth of the way, then slowing all the way in, as everything of his does)
            float s = (1 - MathF.Pow(1 - u, 3)) * Smooth(u / 0.2f);
            _homeS = s;
            var (to, rTo) = Target();
            var d = to - start;
            var c = (start + to) / 2 + new Vector2(-d.Y, d.X) * 0.2f * (d.X < 0 ? -1 : 1);
            _p = (1 - s) * (1 - s) * start + 2 * (1 - s) * s * c + s * s * to;
            _r = from + (rTo - from) * MathF.Pow(s, 0.85f);
        }, trip, 0, () =>
        {
            var (to, rTo) = Target();
            _p = to; _r = rTo; _streak = false;
            Handed = true; _handedAt = T;
        });
    }

    /// <summary>Confetti from the island's lower edge.</summary>
    void Throw()
    {
        _confAt = T;
        var (l, t, w, h) = IslandBox();
        for (int i = 0; i < 34; i++)
            _conf.Add((new Vector2(l + Rand(50, MathF.Max(60, w - 50)), t + h - 6), new Vector2(Rand(-230, 230), Rand(-330, -90)), Rand(0, MathF.Tau), Rand(-9, 9),
                Canvas.Rgba(Party[i % Party.Length]), Rand(4, 7.5f), _rng.NextDouble() < 0.5, T, Rand(1.3f, 1.9f)));
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>
    /// A press (or, in a lesson, your click). Nothing with an outline: the dot on the thing swells and is gone, a soft
    /// disc of the step's colour spreads from it and fades, and six short capsules, the shape of his eyes, fly out
    /// of it, fast at first and slowing all the way, shorter as they go. Under half a second. (He is drawn over it:
    /// what flies up goes behind him, and it reads as a splash under him.)
    /// </summary>
    void Burst(Vector2 p, Color4 c, float t)
    {
        const float Life = 0.5f;
        if (t < 0 || t >= Life) return;
        float u = t / Life;
        C.Circle(p.X, p.Y, 8 + 30 * (1 - MathF.Exp(-t / 0.07f)), Canvas.WithA(c, 0.32f * (1 - Smooth(t / 0.32f))));
        float dot = t < 0.05f ? 7 + 6 * (t / 0.05f) : 13 * (1 - Smooth((t - 0.05f) / 0.16f));
        if (dot > 0.3f) C.Circle(p.X, p.Y, dot, c);
        float far = 1 - MathF.Exp(-t / 0.085f), fade = 1 - Smooth((u - 0.5f) / 0.5f);
        float len = 19 * (1 - Smooth((u - 0.25f) / 0.75f)), w = 5.6f;
        if (len < 0.5f) return;
        var world = Ctx.Transform;
        for (int i = 0; i < 6; i++)
        {
            float a = (30 + i * 60) * MathF.PI / 180;
            var mid = p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * (16 + 36 * far + len / 2);
            float l = MathF.Max(len, w);
            Ctx.Transform = Matrix3x2.CreateRotation(a, mid) * world;
            Ctx.FillRoundedRectangle(new RoundedRectangle(new System.Drawing.RectangleF(mid.X - l / 2, mid.Y - w / 2, l, w), w / 2, w / 2), C.Brush(Canvas.WithA(c, fade)));
        }
        Ctx.Transform = world;
    }

    protected override void Draw()
    {
        var o = Origin();
        // where something was pressed (or, in a lesson, clicked)
        foreach (var (p, c, t) in _rings) Burst(p, c, (float)(T - t));
        if (_teach)
        {
            foreach (var mo in _ui.Moons.All) if (mo.Away && !mo.Held && !mo.Dead) SkillMoons.Draw(C, mo, o);
            return;
        }
        // where it was in the lesson: a faint dot of the step's colour, there while he looks at it
        if (_wasK > 0.01f) C.Circle(_was.X, _was.Y, 7 * MathF.Min(1, _wasK), Canvas.WithA(_wasC, 0.4f * MathF.Min(1, _wasK)));
        // the thing he is about to press: a dot of the step's colour on it, from the moment he looks at it. His press
        // bursts it (below); with no press it fades.
        foreach (var (at, c, t, dur) in _aims)
        {
            var p = at(); float age = (float)(T - t);
            C.Circle(p.X, p.Y, 7 * (1 - MathF.Exp(-age / 0.06f)), Canvas.WithA(c, 0.94f * (1 - Smooth((age - (dur - 0.3f)) / 0.3f))));
        }

        float rad = MathF.Max(0, _r);
        // the rainbow behind him
        if (!Handed) _tail.Draw(Ctx, Gpu.D2DFactory, T);

        if (rad > 0.5f && !Handed)
        {
            float pose = MathF.Max(_dots, _bang), big = rad * (1 + (PS - 1) * pose);
            if (_bang > 0.01f)
            {
                // (the mark stands where he stood: its dot is under where his middle was)
                _b.DrawBang(Ctx, C, _p, big, _bang, T - _bangAt);
                if (_bang < 0.5f) _b.Draw(Ctx, Gpu.D2DFactory, C, _p + new Vector2(0, 0.78f * big * _bang), big * (1 + (0.3f - 1) * _bang), 0, 0, T, 1 - 2 * _bang);
            }
            else if (_dots > 0.01f)
            {
                _b.DrawDots(Ctx, C, _p, big, _dots, T);
                if (_dots < 0.5f) _b.Draw(Ctx, Gpu.D2DFactory, C, _p, big * (1 + (0.25f - 1) * _dots), 0, 0, T, 1 - 2 * _dots);
            }
            else _b.Draw(Ctx, Gpu.D2DFactory, C, _p, rad, _axis, _stretch, T);

            // The step he is on: a clean bead of its colour on his shoulder, in a notch cut out of him. Nothing inside
            // it but, when the step is done, its tick.
            float br = BR * _bk * rad * (1 - Smooth(pose * 2));
            if (br > 0.4f)
            {
                var b = BadgePos();
                Ctx.PrimitiveBlend = PrimitiveBlend.Copy;
                float gap = br + Notch * rad * MathF.Min(1, br / (0.1f * rad));
                Ctx.FillEllipse(new Ellipse(b, gap, gap), C.Brush(new Color4(0, 0, 0, 0)));
                Ctx.PrimitiveBlend = PrimitiveBlend.SourceOver;
                C.Circle(b.X, b.Y, br, _bc);
                if (_bTick) SkillMoons.Tick(C, b.X, b.Y, br, _bgk, new Color4(1, 1, 1, 1));
            }
        }

        // the circles on their way between the card and him
        foreach (var mo in _ui.Moons.All) if (mo.Away && !mo.Held && !mo.Dead) SkillMoons.Draw(C, mo, o);

        foreach (var (p0, v0, a0, va, c, sz, cap, t, life) in _conf)
        {
            float age = (float)(T - t), drag = (1 - MathF.Exp(-1.2f * age)) / 1.2f;
            var p = p0 + new Vector2(v0.X * drag, v0.Y * age + 0.5f * 1050 * age * age);
            float al = Math.Clamp((life - age) / 0.35f, 0, 1);
            Ctx.Transform = Matrix3x2.CreateRotation(a0 + va * age) * Matrix3x2.CreateTranslation(p);
            if (cap) C.Round(-sz, -sz * 0.42f, sz * 2, sz * 0.84f, sz * 0.42f, Canvas.WithA(c, al));
            else C.Circle(0, 0, sz * 0.62f, Canvas.WithA(c, al));
            Ctx.Transform = Matrix3x2.Identity;
        }

        if (Handed) return;
        if (_bubble.Value > 0.02f && _ask == null && _say.Length > 0)
        {
            bool right = _p.X < W - 340;
            string text = _sayType > 0 ? _say[..Math.Clamp((int)MathF.Ceiling((float)((T - _sayAt) / _sayType) * _say.Length), 0, _say.Length)] : _say;
            float lift = rad * (MathF.Max(_dots, _bang) > 0.3f ? 1.5f : 0.8f);
            if (text.Length > 0) Bubble(_p + new Vector2(right ? rad * 0.5f : -rad * 0.5f, -lift), text, null, _bubble, right, _b.Ink, _b.EyeInk);
        }
        if (_card.Value > 0.02f && _ask != null) Question(_p, rad, _ask, MathF.Max(0, _card));
    }

    /// <summary>The question in a bubble beside him, with its answers as buttons.</summary>
    void Question(Vector2 c, float r, AskCard card, float k)
    {
        const float Pad = 20, TextW = 340;
        float th = C.WrappedHeight(card.Title, 16.5f, TextW, FontWeight.SemiBold), wh = card.Why.Length > 0 ? C.WrappedHeight(card.Why, 13, TextW) + 6 : 0;
        float bw = TextW + Pad * 2, bh = Pad + th + wh + 14 + 36 + Pad - 4;
        // beside him where there is room: right, else left; above when he is low on the screen
        bool right = c.X + r + 18 + bw < W - 8;
        float bx = right ? c.X + r + 18 : c.X - r - 18 - bw;
        bx = Math.Clamp(bx, 8, W - bw - 8);
        float by = Math.Clamp(c.Y - bh * 0.5f, 8, H - bh - 8);
        var pivot = new Vector2(right ? bx : bx + bw, Math.Clamp(c.Y, by + 24, by + bh - 24));
        Ctx.Transform = Matrix3x2.CreateTranslation(-pivot) * Matrix3x2.CreateScale(0.6f + 0.4f * MathF.Min(1.06f, k)) * Matrix3x2.CreateTranslation(pivot);
        float a = Math.Clamp(k * 1.5f, 0, 1);
        // (the card is his colour and its words his eyes': black on a light page, white on a dark one)
        Color4 paper = _b.Ink, ink = _b.EyeInk;
        var fill = Canvas.WithA(paper, a);
        // a soft shade behind the card so it reads on any window
        C.Round(bx - 2, by + 3, bw + 4, bh + 4, 26, new Color4(0, 0, 0, 0.16f * a));
        C.Round(bx, by, bw, bh, 24, fill);
        using (var geo = Gpu.D2DFactory.CreatePathGeometry())
        {
            using (var sink = geo.Open())
            {
                sink.BeginFigure(new Vector2(pivot.X + (right ? 2 : -2), pivot.Y - 9), FigureBegin.Filled);
                sink.AddLine(new Vector2(pivot.X + (right ? 2 : -2), pivot.Y + 9));
                sink.AddLine(new Vector2(pivot.X + (right ? -12 : 12), pivot.Y));
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            Ctx.FillGeometry(geo, C.Brush(fill));
        }
        C.Wrapped(card.Title, bx + Pad, by + Pad - 2, TextW, 16.5f, Canvas.WithA(ink, a), FontWeight.SemiBold);
        if (card.Why.Length > 0) C.Wrapped(card.Why, bx + Pad, by + Pad + th + 4, TextW, 13, Canvas.WithA(ink, a * 0.66f));
        _buttons.Clear();
        float x = bx + Pad, y = by + bh - Pad - 32;
        for (int i = 0; i < card.Options.Length; i++)
        {
            string o = card.Options[i];
            float w = C.Measure(o, 13, FontWeight.SemiBold) + 28;
            bool hover = _cursor.X >= x && _cursor.X <= x + w && _cursor.Y >= y && _cursor.Y <= y + 34;
            bool first = i == 0, stop = o == "Stop";
            var col = first ? Canvas.WithA(ink, a * (hover ? 0.86f : 1f)) : Canvas.WithA(ink, a * (hover ? 0.16f : 0.09f));
            C.Round(x, y, w, 34, 17, col);
            C.Text(o, x + w / 2, y + 8, 13, first ? Canvas.WithA(paper, a) : stop ? Canvas.Rgba(_dark > 0.5f ? 0xFF7A6B : 0xD92D20u, a) : Canvas.WithA(ink, a), FontWeight.SemiBold, 0.5f);
            _buttons.Add((x, y, w, 34, o));
            x += w + 8;
        }
        Ctx.Transform = Matrix3x2.Identity;
    }

    /// <summary>The pointer is on one of his question's answers (the stage takes the click; everywhere else it lets it through).</summary>
    public bool HitTest(Vector2 p)
    {
        if (_ask == null || _card.Value < 0.6f) return false;
        foreach (var b in _buttons) if (p.X >= b.X && p.X <= b.X + b.W && p.Y >= b.Y && p.Y <= b.Y + b.H) return true;
        return false;
    }

    public void Click(Vector2 p)
    {
        if (_ask == null) return;
        foreach (var b in _buttons)
            if (p.X >= b.X && p.X <= b.X + b.W && p.Y >= b.Y && p.Y <= b.Y + b.H) { _h.Answer(b.Option); return; }
    }

    public override void Dispose()
    {
        _landed?.TrySetResult(true);
        base.Dispose();
    }
}
