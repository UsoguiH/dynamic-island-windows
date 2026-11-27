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
/// A run, acted out as the motion study plays it (design/show-bloub-once.html). The step's circle flies from its
/// line on the card to his shoulder; he looks at the thing, leaves the island as a comet (the first time) or hops
/// (after that), lands on it (his weight is the click: a ring spreads in the step's colour), the circle takes a
/// tick and flies home to its line. Something he was never shown: he jumps back and for a moment is an exclamation
/// mark, climbs onto it, reads along it, thinks as three dots, says what he makes of it and hops onto the answer.
/// When something needs you he turns to you with the question in a bubble you can answer right there. When the
/// job is done the film's Finished plays on him (the green light), he streaks home, and confetti falls from the
/// island.
///
/// In a lesson he stays in the island, and this stage only carries what you click across the screen to him: a ring
/// where you clicked, and the moon that rises from it and falls into his orbit.
///
/// The stage is click-through (only his question's buttons take a click) and is left out of every picture of the
/// screen, so he never sees himself when he looks for the next thing to press.
/// </summary>
public sealed class SkillStage : StageScene
{
    readonly AutoHost _h;
    readonly SkillsUi _ui;
    readonly OrbFilm _film;
    readonly bool _teach;
    readonly int _monLeft, _monTop;
    /// <summary>The island window's corner on this stage: a place of the island's, plus this, is the same place here.</summary>
    public Func<Vector2> Origin = () => default;
    /// <summary>The island's body on this stage: left, top, width, height.</summary>
    public Func<(float L, float T, float W, float H)> IslandBox = () => default;
    /// <summary>The island gives a little when he leaves it and when he lands in it.</summary>
    public Action<float>? Bump;

    /// <summary>His radius out on the screen; the circle on his shoulder (in his radii); how much bigger his "!" and his three dots are drawn (he is small out here).</summary>
    const float WR = 26, BR = 0.42f, PS = 1.9f, Big = 54;
    static readonly Color4 Ink7 = Canvas.Rgba(0x07070A), Wake = Canvas.Rgba(0x6FE39A);
    static readonly uint[] Party = [0x3B82F6, 0xE23D96, 0x22B558, 0xF2801C, 0xF1EFE9];

    sealed class Fl { public Vector2 From; public Func<Vector2> To = () => default; public float U, Dur, H, Arc; public bool Hop; public Func<float, float> Ease = FilmEase.Io3; public Action? Done; }

    // him
    Vector2 _p, _prev, _v;
    float _r = 11, _sq, _ps = 1, _tilt, _light = 1;
    readonly Spring _sc = new(1, new SpringSpec(0.3f, 0.58f), 0.0005f);
    Fl? _fl;
    Func<Vector2>? _stand, _look;
    bool _left, _goHome, _homing, _isFilm, _reading, _thinking;
    double _busyUntil, _filmAt = -1, _handedAt = -1, _confAt = -1, _poseAt = -10;
    int _tok;
    readonly FilmTweens _tw = new();
    TaskCompletionSource<bool>? _landed;
    // the step's circle on his shoulder
    float _bk, _bgk;
    bool _bTick;
    Color4 _bc = Canvas.Rgba(0x3B82F6);
    SkillMoons.Moon? _held, _feed;
    int _bStep = -1;
    // what he leaves behind him and what he lands on
    readonly List<(Vector2 P, double T)> _tr = new();
    readonly List<(Vector2 P, Vector2 V, float R, double T, Color4 C)> _beads = new();
    readonly List<(Func<Vector2> At, Color4 C, double T, float Dur)> _aims = new();
    readonly List<(Vector2 P, Color4 C, double T)> _rings = new();
    readonly List<(Vector2 P, Vector2 V, float A, float Va, Color4 C, float S, bool Cap, double T, float Life)> _conf = new();
    float _beadD; int _beadN;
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
        _h = host; _ui = ui; _film = film; _teach = teach; _monLeft = monLeft; _monTop = monTop;
        E.SetExpression(BloubExpressionId.Attentif, 0);
    }

    float Rand(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    Vector2 OnStage(int sx, int sy) => new((sx - _monLeft) / Gpu.Scale, (sy - _monTop) / Gpu.Scale);
    Vector2 Keep(Vector2 p) => new(Math.Clamp(p.X, WR + 4, W - WR - 4), Math.Clamp(p.Y, WR + 4, H - WR - 4));

    // ---------------------------------------------------------------- the study's small moves

    void Pulse(float v = 1.6f) => _sc.Velocity += v;

    /// <summary>He lands with his weight: flat for a moment, then back.</summary>
    void Stomp(float amt = 0.18f) =>
        _tw.Run(u => _sq = u < 0.16f ? -amt * FilmEase.O2(u / 0.16f) : -amt * (1 - FilmEase.O3((u - 0.16f) / 0.84f)), 0.44f);

    void Fly(Func<Vector2> to, float dur, bool hop, float h = 0, float arc = 0, Func<float, float>? ease = null, Action? done = null) =>
        _fl = new Fl { From = _p, To = to, Dur = dur, Hop = hop, H = h, Arc = arc, Ease = ease ?? FilmEase.Io3, Done = done };

    void Speak(string text, bool typed = false, bool hold = false)
    {
        _say = text; _sayAt = T; _sayHold = hold;
        _sayType = typed ? MathF.Min(0.8f, text.Length * 0.026f) : 0;
        _bubble.To(1);
    }

    void Hush() => _bubble.To(0, new SpringSpec(0.2f, 1f));

    /// <summary>His pose. The "!" and the three dots are drawn bigger; whoever sets the next pose ends that, so nothing is left over.</summary>
    void Pose(BloubState s)
    {
        E.SetState(s, T); _poseAt = T;
        _thinking = s == BloubState.Thinking; _exclaim = s == BloubState.Exclaim;
    }

    /// <summary>His expression, set only when it changes (each change hides behind a blink: set again and again, he would blink all the time).</summary>
    void Face(BloubExpressionId id) { if (id != _face) { _face = id; E.SetExpression(id, T); } }
    BloubExpressionId _face = BloubExpressionId.Attentif;

    static Look LookAt(Vector2 d)
    {
        float nx = Math.Clamp(d.X / 70f, -1, 1), ny = Math.Clamp(d.Y / 60f, -1, 1);
        return new Look(nx * BloubGaze.YawMax, BloubGaze.Pitch - ny * BloubGaze.PitchMax, 1, 0, 0);
    }

    // ---------------------------------------------------------------- the circle of colour on his shoulder

    Vector2 BadgeOff => new Vector2(-0.825f, -0.565f) * (1.11f - (BR - 0.27f) * 0.4f);

    /// <summary>Where the circle sits on him (it rides his squash, but stays round).</summary>
    Vector2 BadgePos()
    {
        float q = Math.Clamp(_sq, -0.3f, 0.3f), s = _sc.Value, sx = s / (1 + q), sy = s * (1 + q), an = _left ? _r : 0;
        var g = BadgeOff * _r;
        return new Vector2(_p.X + g.X * sx, _p.Y + an + (g.Y - an) * sy);
    }

    /// <summary>It pops on the way the film's does: 0.75, 1.1, 1 in a fifth of a second.</summary>
    void BadgeOn(Color4 c)
    {
        _bc = c; _bgk = 0; _bTick = false;
        _tw.Run(u => _bk = u < 0.3f ? 0.75f * u / 0.3f : u < 0.62f ? 0.75f + 0.35f * FilmEase.O2((u - 0.3f) / 0.32f) : 1.1f - 0.1f * FilmEase.Io2((u - 0.62f) / 0.38f), 0.22f);
    }

    /// <summary>The island sends him the step: its circle flies from its line to him and docks on his shoulder.</summary>
    void Feed(int k, Color4 col)
    {
        if (_held != null) Home(_bStep, false);
        _bStep = k;
        var mo = _ui.BulletOf(k);
        if (mo == null || mo.Dead) { _tw.Later(0.3f, () => { BadgeOn(col); Pulse(); _dockAt = T; }); return; }
        mo.Away = true; mo.Home = null; mo.RTo = BR * _r;
        _feed = mo;
        _ui.Moons.Tw.Go(v => mo.Check = v, mo.Check, 0, 0.15f);
        _ui.Moons.Fly(mo, () => BadgePos() - Origin(), 0.5f, 0.2f, () =>
        {
            mo.Held = true; _held = mo; _feed = null;
            BadgeOn(col); Pulse(); E.Blink(T);
            _dockAt = T;
        });
    }

    /// <summary>The step is over: the circle comes off him and goes home to its line, as a tick when it went well.</summary>
    void Home(int k, bool ok)
    {
        var mo = _held; _held = null;
        float chk = _bTick ? _bgk : 0;
        _bk = 0; _bTick = false; _bgk = 0;
        if (mo == null || mo.Dead) { _ui.StepHome(k, ok); return; }
        var o = Origin();
        mo.Held = false; mo.P = mo.Prev = BadgePos() - o; mo.V = default; mo.Trail.Clear();
        mo.R = BR * _r; mo.RTo = 8.5f; mo.Check = ok ? chk : 0;
        if (ok) _ui.Moons.Tw.Go(v => mo.Check = v, mo.Check, 1, 0.3f, FilmEase.O2);
        _ui.Moons.Fly(mo, () => _ui.Bullet(k), 0.52f, -0.2f, () =>
        {
            mo.Away = false; mo.Home = () => _ui.Bullet(k);
            _ui.StepHome(k, ok);
            if (ok) _ui.Moons.Pop(mo, 0.3f);
        });
    }

    // ---------------------------------------------------------------- the script

    /// <summary>
    /// He stands still most of a long job (and for hours, when he waits for your answer overnight): then he is drawn a few
    /// times a second, enough for a blink. The moment anything moves (him, a bubble, your pointer) every frame is drawn again.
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

        while (!_goHome && _h.Events.TryPeek(out var e))
        {
            bool free = _fl == null && T >= _busyUntil;
            // (one thing at a time: what needs him waits until he has landed and said his piece)
            if (!free && e.Kind is "aim" or "was" or "press" or "surprise" or "say" or "home") break;
            if ((_feed != null || _ticking) && e.Kind is "aim" or "done" or "home" or "step") break;
            _h.Events.TryDequeue(out _);
            switch (e.Kind)
            {
                case "step": Feed(e.Step, SkillsUi.Hex(e.Color)); _look = null; break;
                case "aim": Aim(e, home); break;
                case "was":
                    // where it was in the lesson: he looks there, holds it, and only then where it is now
                    _was = OnStage(e.X, e.Y); _wasC = SkillsUi.Hex(e.Color);
                    _tw.Go(v => _wasK = v, _wasK, 1, 0.25f);
                    _look = () => _was;
                    _busyUntil = T + 0.65;
                    break;
                case "press":
                    Stomp();
                    _rings.Add((OnStage(e.X, e.Y), SkillsUi.Hex(e.Color), T));
                    break;
                case "done":
                    if (_bStep != e.Step || _held == null) { if (_bStep == e.Step) { _bk = 0; } _ui.StepHome(e.Step, e.Ok); break; }
                    int k = e.Step; bool ok = e.Ok;
                    if (ok) { _bTick = true; _tw.Go(v => _bgk = v, 0, 1, 0.2f, FilmEase.O2); }
                    _ticking = true;
                    _tw.Later(ok ? 0.24f : 0.1f, () => { _ticking = false; if (_bStep == k && _held != null) Home(k, ok); });
                    break;
                case "surprise": Surprise(e); break;
                case "say":
                    _tok++; _reading = false; _thinking = false;
                    Pose(BloubState.Idle); Face(BloubExpressionId.Attentif);
                    Speak(e.Text, typed: true);
                    _busyUntil = T + _sayType + 0.75;
                    break;
                case "status":
                    if (e.Text.Contains("Waiting", StringComparison.OrdinalIgnoreCase))
                    {
                        // it is slow: he waits, head to one side
                        Speak("Waiting…");
                        _tw.Go(v => _tilt = v, 0, 11, 0.3f); _tw.Go(v => _tilt = v, 11, 0, 0.35f, null, 0.5f);
                    }
                    else if (e.Text.StartsWith("Thinking", StringComparison.Ordinal) && !_thinking && _fl == null) Think();
                    break;
                case "pause": _tok++; _reading = false; Pose(BloubState.Idle); Face(BloubExpressionId.Curieux); Speak("Your turn. I'll wait.", hold: true); break;
                case "resume": Face(BloubExpressionId.Attentif); Hush(); break;
                case "home": _goHome = true; break;
            }
        }
        // the run is over (however it ended): he goes home
        if (!_goHome && _h.Phase != AutoPhase.Running && _h.Events.IsEmpty && _fl == null) _goHome = true;
        if (_goHome && !_homing && _fl == null && _feed == null && !_ticking && T >= _busyUntil) GoHome(home, r0);
        // Finished has played (its eyes are back in, and he has had his moment): home
        if (_isFilm && !_streaking)
        {
            if (_eyesAt < 0 && _film.EyesIn) _eyesAt = T;
            if (_eyesAt >= 0 && T > _eyesAt + 0.9 || T > _filmAt + 3.6) { _streaking = true; Streak(home, r0); }
        }

        StepFlight(dt, home, r0);

        // his question
        var ask = _h.Asking;
        if (ask != _ask)
        {
            _ask = ask;
            _card.To(ask != null ? 1 : 0, ask != null ? new SpringSpec(0.38f, 0.7f) : new SpringSpec(0.2f, 1f));
            if (ask != null) { _tok++; _reading = false; Hush(); Pose(BloubState.Idle); Face(BloubExpressionId.Curieux); Pulse(1.2f); _look = null; }
            else Face(BloubExpressionId.Attentif);
        }
        if (_bubble.Target > 0 && !_sayHold && !_h.Paused && T - _sayAt > _sayType + 2.6 && !_reading) Hush();

        // where he looks: at what he is going to, else at your pointer
        if (!_isFilm && _left && !_homing)
        {
            if (_look != null && _ask == null) E.SetLook(LookAt(_look() - _p), T, 0.22);
            else if (_fl == null) Tracker.Update(E, T, cursor - _p, new Vector2(W * 0.3f, H * 0.3f));
        }

        // his poses out here are drawn bigger (he is small on a whole screen)
        bool pose = _thinking || _exclaim;
        _ps += ((pose ? PS : 1) - _ps) * (1 - MathF.Exp(-dt * 17));

        _sc.Step(dt); _bubble.Step(dt); _card.Step(dt);
        if (dt > 0) _v = Vector2.Lerp(_v, (_p - _prev) / dt, 1 - MathF.Exp(-dt / 0.03f));
        // a dash sheds beads of his colour, to one side and the other
        if (_fl is { Hop: false } && _left)
        {
            _beadD += Vector2.Distance(_p, _prev);
            while (_beadD > 26)
            {
                _beadD -= 26; _beadN++;
                float a = MathF.Atan2(_v.Y, _v.X) + MathF.PI / 2, s = (_beadN % 2 == 1 ? 1 : -1) * _r * Rand(0.2f, 0.7f);
                _beads.Add((_p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * s, _v * 0.06f, _r * Rand(0.14f, 0.34f), T, TrailColor));
            }
        }
        _prev = _p;
        _tr.Add((_p, T));
        while (_tr.Count > 0 && T - _tr[0].T > 0.3) _tr.RemoveAt(0);

        // back in the island: the stage stays for the confetti, then goes
        if (Handed)
        {
            bool ok = _h.Result?.Ok != false;
            if (_ui.TakeConfetti()) Throw();
            bool over = !ok || _h.Phase != AutoPhase.Done || _ui.View != SkillView.Done && T > _handedAt + 1.2
                        || _confAt >= 0 && _conf.Count == 0 && T > _confAt + 0.4 || T > _handedAt + 6;
            if (over) Landed = true;
        }

        bool settled = _sc.Settled && _bubble.Settled && _card.Settled;
        _moving = !_left || _homing || _fl != null || _tw.Busy || !settled || pointer || _isFilm || _feed != null
                  || _bk > 0.01f && Bob > 0 || _wasK > 0.01f || _rings.Count > 0 || _beads.Count > 0 || _aims.Count > 0 || _conf.Count > 0 || !_h.Events.IsEmpty
                  || _ui.Moons.All.Any(x => x.Away && !x.Held) || T - _sayAt < _sayType + 0.1 || T - _poseAt < 0.7 || _thinking || T - _stirAt < 0.6;
        if (_moving && !(settled && !pointer)) _stirAt = T;
    }
    bool _exclaim, _ticking, _streaking;
    Vector2 _was; float _wasK; Color4 _wasC;
    ID2D1StrokeStyle? _dashes;
    double _eyesAt = -1;

    void Tidy()
    {
        _rings.RemoveAll(r => T - r.T > 0.6);
        _aims.RemoveAll(a => T - a.T > a.Dur);
        _beads.RemoveAll(b => T - b.T > 0.6);
        _conf.RemoveAll(c => T - c.T > c.Life);
    }

    void StepFlight(float dt, Vector2 home, float r0)
    {
        if (_fl is { } f)
        {
            f.U = MathF.Min(1, f.U + dt / f.Dur);
            var q = f.To(); float u = f.U;
            if (f.Hop)
            {
                // a thrown ball: steady across, a parabola up and down
                _p = new Vector2(f.From.X + (q.X - f.From.X) * (0.7f * u + 0.3f * FilmEase.Io2(u)), f.From.Y + (q.Y - f.From.Y) * u - 4 * f.H * u * (1 - u));
            }
            else
            {
                float e = f.Ease(u), v = 1 - e; var d = q - f.From;
                var c = (f.From + q) / 2 + new Vector2(-d.Y, d.X) * f.Arc;
                _p = v * v * f.From + 2 * v * e * c + e * e * q;
            }
            if (u >= 1) { _stand = f.To; _fl = null; f.Done?.Invoke(); }
        }
        else if (_left && !_homing && _stand != null) _p = _stand();
    }

    /// <summary>He goes to the thing: out of the island as a comet the first time, a hop after that (a dash when it is far).</summary>
    void Aim(StageEvent e, Vector2 home)
    {
        _landed?.TrySetResult(true);
        _landed = e.Landed;
        _tok++; _reading = false; _thinking = false; _exclaim = false;
        Pose(BloubState.Idle); Face(BloubExpressionId.Attentif);
        var col = SkillsUi.Hex(e.Color);
        var p = OnStage(e.X, e.Y);
        if (_wasK > 0.01f) { E.Blink(T); _tw.Go(v => _wasK = v, _wasK, 0, 0.35f); }
        // he stands on the top edge of the thing, so what it says stays readable under him
        float hh = e.H > 0 ? Math.Clamp(e.H / Gpu.Scale / 2, 8, 30) : 16;
        var stand = Keep(new Vector2(p.X, p.Y - hh - WR + 8));
        _look = () => p;
        void Arrived() { Stomp(0.1f); _landed?.TrySetResult(true); _landed = null; }
        if (!_left)
        {
            // he gathers himself, and streaks out of the island as a comet; where he will land closes in as he comes
            var above = Keep(stand - new Vector2(0, 46));
            _busyUntil = T + 0.14 + 0.64 + 0.2 + 0.15;
            _tw.Go(v => _sq = v, 0, -0.16f, 0.14f, FilmEase.O2);
            _tw.Later(0.14f, () =>
            {
                _left = true;
                _rings.Add((_p, col, T));
                Bump?.Invoke(90);
                _aims.Add((() => p, col, T, 0.64f));
                float from = _r;
                _tw.Go(v => _r = v, from, WR, 0.5f);
                _tw.Go(v => _sq = v, 0.12f, 0, 0.3f);
                Fly(() => above, 0.64f, hop: false, arc: -0.24f, done: () =>
                {
                    Pulse(1.4f); E.Blink(T);
                    _tw.Later(0.19f, () => Fly(() => stand, 0.15f, hop: false, ease: FilmEase.I2, done: Arrived));
                });
            });
            return;
        }
        float dist = Vector2.Distance(_p, stand);
        if (dist < 10) { _tw.Later(0.12f, Arrived); _busyUntil = T + 0.12; return; }
        // he looks first, then goes
        const float hold = 0.3f;
        _tw.Go(v => _sq = v, 0, -0.15f, 0.12f, FilmEase.O2, hold - 0.12f);
        if (dist > 620)
        {
            float dur = Math.Clamp(0.42f + dist / 3200, 0.5f, 0.78f);
            _busyUntil = T + hold + dur;
            _tw.Later(hold, () =>
            {
                _aims.Add((() => p, col, T, dur));
                _tw.Go(v => _sq = v, 0.1f, 0, 0.25f);
                Fly(() => stand, dur, hop: false, arc: -0.2f, done: Arrived);
            });
        }
        else
        {
            float dur = Math.Clamp(0.3f + dist / 1500, 0.34f, 0.62f), h = Math.Clamp(dist * 0.28f, 34, 120);
            _busyUntil = T + hold + dur;
            _tw.Later(hold, () =>
            {
                _tw.Go(v => _sq = v, 0.1f, 0, 0.23f);
                Fly(() => stand, dur, hop: true, h: h, done: Arrived);
            });
        }
    }

    /// <summary>Something he was never shown: he jumps back, and for a moment he is an exclamation mark.</summary>
    void Surprise(StageEvent e)
    {
        int tok = ++_tok;
        if (!_left) { Speak("Something new."); return; }
        bool has = e.W > 0 && e.H > 0;
        var box = has ? (L: (e.X - _monLeft) / Gpu.Scale, T: (e.Y - _monTop) / Gpu.Scale, W: e.W / Gpu.Scale, H: e.H / Gpu.Scale) : default;
        var centre = has ? new Vector2(box.L + box.W / 2, box.T + box.H / 2) : _p;
        float side = has && centre.X > _p.X ? -1 : _p.X > W - 220 ? -1 : 1;
        var back = Keep(_p + new Vector2(side * 84, -80));
        _look = null; _exclaim = true;
        Pose(BloubState.Exclaim);
        Fly(() => back, 0.34f, hop: true, h: 44, done: () => Pulse(2.6f));
        Speak("Something new.", hold: true);
        _busyUntil = T + 1.0;
        // the look is held; then he is himself again, eyes wide
        _tw.Later(1.0f, () =>
        {
            if (tok != _tok) return;
            _exclaim = false; _sayHold = false;
            Pose(BloubState.Idle); Face(BloubExpressionId.Surpris);
            if (has) _look = () => centre;
        });
        _tw.Later(1.5f, () =>
        {
            if (tok != _tok || _fl != null) return;
            if (!has || box.T < WR * 2 + 12) { Face(BloubExpressionId.Attentif); Speak("Reading it…", hold: true); _reading = true; _tw.Later(1.7f, () => { if (tok == _tok) Think(); }); return; }
            // up onto it: he walks along its top edge as he reads it, line by line
            float x0 = Math.Clamp(box.L + MathF.Min(64, box.W * 0.25f), WR + 4, W - WR - 4), walk = MathF.Min(196, box.W * 0.5f), read = 0;
            Vector2 Edge() => new(MathF.Min(W - WR - 4, x0 + walk * FilmEase.Io2(read)), box.T - WR + 3);
            Fly(Edge, 0.6f, hop: true, h: 118, done: () =>
            {
                if (tok != _tok) return;
                Stomp(0.14f);
                Face(BloubExpressionId.Attentif);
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

    // ---------------------------------------------------------------- home

    void GoHome(Vector2 home, float r0)
    {
        _homing = true; _tok++;
        _landed?.TrySetResult(true); _landed = null;
        Hush(); _card.To(0, new SpringSpec(0.2f, 1f));
        _thinking = _reading = _exclaim = false; _look = null;
        Pose(BloubState.Idle);
        if (_held != null) Home(_bStep, false);
        _bk = 0;
        bool ok = _h.Result?.Ok != false;
        if (!_left) { Handed = true; _handedAt = T; return; }
        if (!ok)
        {
            // it did not go the whole way: he just comes back
            Face(BloubExpressionId.Bof);
            _tw.Later(0.25f, () => Streak(home, r0));
            return;
        }
        // Finished, as the film plays it: he grows, his eyes shut and go down, the blue fills him, the green light comes on,
        // his eyes come up from under him. Then he streaks home with it.
        E.SetLook(null, T, 0.2); Face(BloubExpressionId.Neutre);
        var from = _p; var up = Keep(new Vector2(_p.X, MathF.Max(_p.Y - 34, Big + 8)));
        up = new Vector2(Math.Clamp(up.X, Big + 8, W - Big - 8), Math.Clamp(up.Y, Big + 8, H - Big - 8));
        float rr = _r;
        _tw.Go(v => _sq = v, 0, -0.15f, 0.12f, FilmEase.O2);
        _tw.Later(0.12f, () =>
        {
            _tw.Go(v => _sq = v, 0.1f, 0, 0.25f);
            _tw.Go(v => _r = v, rr, Big, 0.56f, FilmEase.Io2);
            Fly(() => up, 0.56f, hop: true, h: 70, done: () => { Stomp(0.12f); _tw.Later(0.18f, () => E.Blink(T)); });
        });
        _tw.Later(0.12f + 0.56f + 0.28f, () =>
        {
            _isFilm = true; _filmAt = T;
            _film.Toward = new Vector2(0.7f, -0.7f);
            _film.Turn = false;
            _film.Play(OrbFilm.Clip.Done, 0, stay: true);
            _film.Out = true;
        });
    }

    /// <summary>He streaks home on a curve, smaller as he comes, and the island catches him.</summary>
    void Streak(Vector2 home, float r0)
    {
        float from = _r;
        var (h0, _) = Target();
        float trip = Math.Clamp(0.48f + Vector2.Distance(_p, h0) / 3200f, 0.52f, 0.76f);
        _tw.Go(v => _sq = v, 0, -0.15f, 0.14f, FilmEase.O2);
        _tw.Later(0.14f, () =>
        {
            _tw.Go(v => _sq = v, 0.1f, 0, 0.3f);
            _streak = true;
            var start = _p;
            _tw.Run(u =>
            {
                float s = u * u * u * (u * (u * 6 - 15) + 10);
                var (to, rTo) = Target();
                var d = to - start;
                var c = (start + to) / 2 + new Vector2(-d.Y, d.X) * 0.22f * (d.X < 0 ? -1 : 1);
                _p = (1 - s) * (1 - s) * start + 2 * (1 - s) * s * c + s * s * to;
                _r = from + (rTo - from) * MathF.Pow(s, 0.85f);
                float k = Math.Clamp((s - 0.45f) / 0.47f, 0, 1);
                _light = 1 - k * k * (3 - 2 * k);
                if (_isFilm) _film.Homing = 1 - _light;
            }, trip, 0, () =>
            {
                var (to, rTo) = Target();
                _p = to; _r = rTo; _streak = false;
                if (_isFilm) { _film.Homing = 1; _film.Turn = true; }
                Handed = true; _handedAt = T;
            });
        });
    }
    bool _streak;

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

    /// <summary>How much the dots on his shoulder bob: fully for a few seconds after the circle docks, then they settle (a long wait is not redrawn for them).</summary>
    float Bob => _ask != null || _h.Paused ? 0 : Math.Clamp((float)(_dockAt + 6 - T), 0, 1);
    double _dockAt = -10;

    Color4 TrailColor => _isFilm ? Wake : _bk > 0.3f ? _bc : new Color4(1, 1, 1, 1);

    /// <summary>A tapered streak along where he has just been.</summary>
    void Ribbon(float hw, Color4 c, float a)
    {
        int n = _tr.Count;
        if (n < 3 || a < 0.02f) return;
        var left = new Vector2[n]; var right = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            var p0 = _tr[Math.Max(0, i - 1)].P; var p1 = _tr[Math.Min(n - 1, i + 1)].P;
            var d = p1 - p0; float len = d.Length();
            var nrm = len > 0.01f ? new Vector2(-d.Y, d.X) / len : default;
            float w = hw * i / (n - 1);
            left[i] = _tr[i].P + nrm * w; right[i] = _tr[i].P - nrm * w;
        }
        using var geo = Gpu.D2DFactory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.BeginFigure(left[0], FigureBegin.Filled);
            for (int i = 1; i < n; i++) sink.AddLine(left[i]);
            for (int i = n - 1; i >= 0; i--) sink.AddLine(right[i]);
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        using var stops = Ctx.CreateGradientStopCollection([new GradientStop(0, new Color4(c.R, c.G, c.B, 0)), new GradientStop(1, new Color4(c.R, c.G, c.B, a))]);
        using var brush = Ctx.CreateLinearGradientBrush(new LinearGradientBrushProperties { StartPoint = _tr[0].P, EndPoint = _tr[n - 1].P }, stops);
        Ctx.FillGeometry(geo, brush);
    }

    protected override void Draw()
    {
        var o = Origin();
        // where something was pressed (or, in a lesson, clicked): a ring spreads in its colour
        foreach (var (p, c, t) in _rings)
        {
            float u = (float)((T - t) / 0.6), e = FilmEase.O3(u);
            C.Circle(p.X, p.Y, 10 + 30 * e, Canvas.WithA(c, (1 - u) * 0.22f));
            Ctx.DrawEllipse(new Ellipse(p, 8 + 34 * e, 8 + 34 * e), C.Brush(Canvas.WithA(c, (1 - u) * 0.8f)), 3 * (1 - u) + 0.6f);
        }
        if (_teach)
        {
            foreach (var mo in _ui.Moons.All) if (mo.Away && !mo.Held && !mo.Dead) SkillMoons.Draw(C, mo, o);
            return;
        }
        // where it was in the lesson: a dashed ring, turning
        if (_wasK > 0.01f)
        {
            _dashes ??= Gpu.D2DFactory.CreateStrokeStyle(new StrokeStyleProperties { DashStyle = DashStyle.Custom, DashCap = CapStyle.Round, StartCap = CapStyle.Round, EndCap = CapStyle.Round }, [2.8f, 3.6f]);
            float r = 22 + 6 * (1 - _wasK);
            Ctx.Transform = Matrix3x2.CreateRotation((float)T * 0.9f, _was);
            Ctx.DrawEllipse(new Ellipse(_was, r, r), C.Brush(Canvas.WithA(_wasC, 0.75f * MathF.Min(1, _wasK))), 2.5f, _dashes);
            Ctx.Transform = Matrix3x2.Identity;
        }
        // where he is about to land closes in as he comes
        foreach (var (at, c, t, dur) in _aims)
        {
            var p = at(); float u = FilmEase.X1((float)((T - t) / dur)), e = FilmEase.O3(u), a = 0.8f * MathF.Min(1, u * 4) * (1 - FilmEase.X1((u - 0.86f) / 0.14f)), r = 58 + (22 - 58) * e;
            C.Circle(p.X, p.Y, r, Canvas.WithA(c, a * 0.14f));
            Ctx.DrawEllipse(new Ellipse(p, r, r), C.Brush(Canvas.WithA(c, a)), 2.5f);
        }
        foreach (var (p, v, r, t, c) in _beads)
        {
            float u = (float)((T - t) / 0.6), k = 1 - MathF.Exp(-(float)(T - t) * 6);
            var at = p + v * k / 6;
            C.Circle(at.X, at.Y, r * (1 - u * u), Canvas.WithA(c, 0.9f * MathF.Pow(1 - u, 0.6f)));
        }

        float rad = MathF.Max(0, _r);
        float speed = _v.Length();
        if (_left && _fl is { Hop: false } || _streak)
        {
            // a dash: a soft ribbon of his colour with a light core
            float a = Math.Clamp((speed - 300) / 700, 0, 1);
            Ribbon(rad * 0.95f, TrailColor, a * 0.5f);
            Ribbon(rad * 0.42f, new Color4(1, 1, 1, 1), a * 0.7f);
        }

        if (rad > 0.5f && !(Handed))
        {
            float q = Math.Clamp(_sq, -0.3f, 0.3f), s = _sc.Value, an = _left ? rad : 0;
            var xf = Matrix3x2.CreateTranslation(-_p - new Vector2(0, an)) * Matrix3x2.CreateScale(s / (1 + q), s * (1 + q)) * Matrix3x2.CreateTranslation(_p + new Vector2(0, an));
            float st = _left ? MathF.Min(speed / 4200, 0.13f) : 0;
            if (st > 0.01f)
            {
                float ang = MathF.Atan2(_v.Y, _v.X);
                xf *= Matrix3x2.CreateTranslation(-_p) * Matrix3x2.CreateRotation(-ang) * Matrix3x2.CreateScale(1 + st, 1 / (1 + st)) * Matrix3x2.CreateRotation(ang) * Matrix3x2.CreateTranslation(_p);
            }
            if (MathF.Abs(_tilt) > 0.1f) xf = Matrix3x2.CreateRotation(_tilt * MathF.PI / 180, _p) * xf;
            Ctx.Transform = xf;
            if (_isFilm)
            {
                var (_, _, _, _, body) = OrbFilm.OutLight(_film.Toward);
                _film.DrawOut(Ctx, C.Factory, C.Brush(new Color4(0, 0, 0, 1)), _p, rad / body, 1, wash: true);
            }
            else
            {
                // (his "!" and his three dots are drawn bigger, and the "!" stands where he stood)
                Body.Draw(Ctx, Gpu.D2DFactory, E.Sample(T), _p, rad * _ps, Ink, 1);
            }
            Ctx.Transform = Matrix3x2.Identity;

            // the step he is on, as its circle on his shoulder, in a notch cut out of him
            float br = BR * _bk * rad * (_ps > 1.05f ? 0 : 1);
            if (br > 0.4f && !_isFilm)
            {
                var b = BadgePos();
                Ctx.PrimitiveBlend = PrimitiveBlend.Copy;
                float gap = br + 0.05f * rad * MathF.Min(1, br / (0.1f * rad));
                Ctx.FillEllipse(new Ellipse(b, gap, gap), C.Brush(new Color4(0, 0, 0, 0)));
                Ctx.PrimitiveBlend = PrimitiveBlend.SourceOver;
                C.Circle(b.X, b.Y, br, _bc);
                float k = _bTick ? 1 - _bgk : 1;
                if (k > 0.02f)
                    for (int i = -1; i <= 1; i++)
                    {
                        // three dots, each bobbing in its turn: he is on it
                        float p = (0.5f + 0.5f * MathF.Sin((float)T * 7 - i * 1.15f)) * Bob;
                        C.Circle(b.X + i * br * 0.5f * k, b.Y - br * 0.12f * p * k, br * 0.25f * k * (1 + 0.1f * p), Ink7);
                    }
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
            float lift = rad * (_ps > 1.05f ? 1.5f : 0.8f);
            if (text.Length > 0) Bubble(_p + new Vector2(right ? rad * 0.5f : -rad * 0.5f, -lift), text, null, _bubble, right);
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
        var fill = new Color4(0.97f, 0.97f, 0.98f, a);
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
        C.Wrapped(card.Title, bx + Pad, by + Pad - 2, TextW, 16.5f, new Color4(0.08f, 0.08f, 0.1f, a), FontWeight.SemiBold);
        if (card.Why.Length > 0) C.Wrapped(card.Why, bx + Pad, by + Pad + th + 4, TextW, 13, new Color4(0.36f, 0.36f, 0.42f, a));
        _buttons.Clear();
        float x = bx + Pad, y = by + bh - Pad - 32;
        for (int i = 0; i < card.Options.Length; i++)
        {
            string o = card.Options[i];
            float w = C.Measure(o, 13, FontWeight.SemiBold) + 28;
            bool hover = _cursor.X >= x && _cursor.X <= x + w && _cursor.Y >= y && _cursor.Y <= y + 34;
            bool first = i == 0, stop = o == "Stop";
            var col = first ? new Color4(0.09f, 0.09f, 0.11f, a * (hover ? 0.86f : 1f)) : new Color4(0, 0, 0, a * (hover ? 0.13f : 0.07f));
            C.Round(x, y, w, 34, 17, col);
            C.Text(o, x + w / 2, y + 8, 13, first ? new Color4(1, 1, 1, a) : stop ? Canvas.Rgba(0xD92D20, a) : new Color4(0.1f, 0.1f, 0.12f, a), FontWeight.SemiBold, 0.5f);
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
        if (_isFilm) { _film.Homing = 1; _film.Turn = true; }
        _dashes?.Dispose();
        base.Dispose();
    }
}
