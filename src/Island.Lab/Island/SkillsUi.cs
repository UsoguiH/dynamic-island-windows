using System.Numerics;
using Island.Lab.Auto;
using Island.Lab.Mascot;
using Island.Lab.Motion;
using Island.Lab.Render;
using Vortice.Mathematics;

namespace Island.Lab.Island;

public enum SkillView { None, Teach, Think, Recipe, Run, Ask, Done, Due, Fill }

/// <summary>What his stage is wanted for.</summary>
public enum StageWish { None, Run, Teach }

/// <summary>
/// "Show Bloub once", as the island shows it, following the motion study (design/show-bloub-once.html): the lesson
/// (he watches, each thing you do becomes a moon in orbit around him), the card of what he understood (the moons land
/// as the bullets of its goals) with its Do it button, the run (he is out on the screen doing it; the card follows the
/// step he is on, and each step's circle goes out to him and comes home with a tick), the question when something
/// needs you, and Done (the circles go back into orbit, he spins, confetti). What actually happens is in
/// <see cref="AutoHost"/>; this decides which of those faces the island wears, and what a click on it means.
/// </summary>
public sealed class SkillsUi
{
    public static AutoHost Host => AutoHost.I;

    /// <summary>The Automations tab past its list: one automation's dashboard.</summary>
    public readonly Automations Au = new();
    /// <summary>
    /// Done, after a job in a game: he never left the island, so the film's Finished plays here, in his seat (the
    /// green light on his shoulder), as it does when a session of yours is done. No flip, no spin.
    /// </summary>
    public bool FilmDone { get; private set; }

    public SkillView View { get; private set; }
    /// <summary>When the view last changed (the island's clock).</summary>
    public double ViewAt;
    /// <summary>Bloub is out on the screen doing the job (the stage is up).</summary>
    public bool Out { get; private set; }
    /// <summary>His stage is up for a lesson (he stays in the island; what you click flies in to him across the screen).</summary>
    public bool TeachStage { get; private set; }
    StageWish _wish;
    AutoPhase _seen = AutoPhase.Idle;
    double _closeAt = double.MaxValue, _runAt, _bigUntil, _doneAt = -1, _doneViewAt;
    float _hover, _top;
    int _seenSteps, _hlStep = -1;
    bool _doneBegun, _confetti, _looking;
    double _thinkAt, _teachAt;

    // ---- before a run: the texts that are different each time ("the file name", today's question)
    /// <summary>Where you type it.</summary>
    public readonly TextField Field = new("");
    Skill? _fill;
    List<(string Name, string Last)> _wants = [];
    int _fillAt, _round;
    bool _fillFocus, _writing;
    /// <summary>What he is asking for now: its name, what was used last time, which one of how many, and for which skill.</summary>
    public (string Name, string Last, int At, int Of, string Skill, bool Writes)? Filling =>
        _fill != null && _fillAt < _wants.Count ? (_wants[_fillAt].Name, _wants[_fillAt].Last, _fillAt, _wants.Count, _fill.Name, WritesIt(_fill, _wants[_fillAt].Name)) : null;

    /// <summary>
    /// You have said what you want, and he is writing it the right way before he sets off (Claude is asked: a few
    /// seconds): what you asked for, and for which skill.
    /// </summary>
    public (string Asked, string Skill)? WritingCard =>
        _writing && _fill != null ? (AutoHost.ToWrite(_fill) is { Count: > 0 } todo ? todo[0].Asked : "", _fill.Name) : null;

    readonly Spring _listen = new(0, new SpringSpec(0.6f, 1f), 0.002f);

    /// <summary>
    /// On the question's card he listens: his head a little to one side, toward what you type, and held there (the
    /// Grok Bot film tilts its ball's head and holds it; nothing of his bobs or nods). Writing it he is three dots:
    /// upright again.
    /// </summary>
    public Matrix3x2 BloubXf(IslandModel m, Vector2 face, float r)
    {
        float k = _listen.Value;
        if (k < 0.004f) return Matrix3x2.Identity;
        return Matrix3x2.CreateRotation(8 * k * MathF.PI / 180, face);
    }

    /// <summary>What he looks at instead of your pointer on the question's card: the words, as you type them.</summary>
    public Vector2? FillGaze(IslandModel m, Vector2 center) =>
        m.Mode == Mode.Skill && View == SkillView.Fill && _fill != null && !_writing && m.Focused == Field && Field.Text.Length > 0 && m.Clock - Field.ChangedAt < 1.2
            ? center + new Vector2(70 + MathF.Min(Field.Text.Length * 7.6f, 300), 26) : null;

    /// <summary>He writes the text of this name himself from what you ask for (else it is typed as you give it).</summary>
    static bool WritesIt(Skill skill, string name) =>
        skill.Steps.Any(st => string.Equals(st.Param, name, StringComparison.OrdinalIgnoreCase) && AutoHost.Writes(st));

    /// <summary>
    /// The lesson's card is open (its first seconds, when he has just seen something, and while the mouse is on it).
    /// The rest of the lesson it is a small pill, and folds into the line like the island at rest: you are working
    /// up there, he keeps out of the way.
    /// </summary>
    public bool TeachBig { get; private set; } = true;
    /// <summary>0: the small pill, 1: the card (what is drawn crosses over with the shape).</summary>
    public readonly Spring Grow = new(1, SpringSpec.Content, 0.01f);
    /// <summary>The island may fold into its line (the lesson's small pill only).</summary>
    public bool Tucks => View == SkillView.Teach && !TeachBig;
    /// <summary>
    /// The island shows even over a full-screen app or a game: you started a lesson there and must see that he is
    /// watching, he is working and you must see where he is, or he is asking and it cannot wait for you to look.
    /// </summary>
    public bool MustShow => View != SkillView.None;

    /// <summary>The skill whose row asked "Forget?" (a second click forgets it), and until when.</summary>
    public (string Id, double Until) Forgetting;

    /// <summary>The first goal's line (its middle, from the island's top), and the step between lines.</summary>
    public const float RowC0 = 126, RowH = 34;
    public const int MaxRows = 7;
    const float CardW = 500;

    // ---- the card, as the study moves it
    public readonly SkillMoons Moons = new();
    /// <summary>The goals' bullets, by step (those that have a line on the card).</summary>
    SkillMoons.Moon?[] _bullets = [];
    readonly List<(SkillMoons.Moon Moon, double At)> _taught = new();
    /// <summary>Each line's coming in (0 to 1), how bright it is, each step's piece of the bar at the bottom.</summary>
    public readonly float[] Rw = new float[MaxRows], Tone = new float[MaxRows];
    public float[] Seg = [];
    bool[] _home = [];
    /// <summary>The bar that slides to the step he is on: where, how much of it, its colour.</summary>
    public readonly Spring HlY = new(RowC0, new SpringSpec(0.34f, 0.86f), 0.05f);
    public float HlK;
    public Color4 HlC = Canvas.Rgba(0x3B82F6);
    /// <summary>Do it, the two chips of Done, the green circle on his shoulder and its tick: each 0 to 1.</summary>
    public float DoBtn = 1, Chip1 = 1, Chip2 = 1;
    /// <summary>From when the card says the skill's name (until then: that he is working it out).</summary>
    public double NameAt;
    /// <summary>Where you clicked, in the island's coordinates; null: there is no stage to fly across (set by the host).</summary>
    public Func<int, int, Vector2?>? ScreenToIsland;
    /// <summary>Where your pointer is, in the island's coordinates (set by the host; null: not known).</summary>
    public Func<Vector2?>? Pointer;
    /// <summary>The lesson's card opened by itself (he saw something), not because you rested on it: it gets out of your way when you come near.</summary>
    bool _autoBig;
    /// <summary>What you just clicked, for his stage to ring: where (the island's coordinates), which colour.</summary>
    public readonly Queue<(Vector2 P, Color4 C)> Clicks = new();

    public static Color4 Hex(string hex, float a = 1) =>
        hex.Length == 7 && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint v) ? Canvas.Rgba(v, a) : Canvas.Rgba(0x3B82F6, a);

    static int Rows(Skill? s) => Math.Min(s?.Steps.Count ?? 0, MaxRows);

    /// <summary>The run on the whole card of goals, as it was before the run pill (ISLAND_RUN_CARD=1 brings it back, to compare).</summary>
    static readonly bool WideRun = Environment.GetEnvironmentVariable("ISLAND_RUN_CARD") == "1";
    public bool RunCard => WideRun && Host.Skill is { Game: false, Steps.Count: > 0 };

    // ---- the run pill: a run stays the island, small, and says where he is: the step he is on in words, which one of
    // how many, and the job as a bar with a piece for each step (in a game the pill is smaller still: nothing of his over it)
    /// <summary>The run is shown as the run pill.</summary>
    public bool RunStrip => !WideRun && Host.Skill is { Game: false, Steps.Count: > 0 };
    /// <summary>The pill's size; where its bar starts and ends (from its left and right edges) and its line (from the top); his seat (from the left).</summary>
    public const float StripW = 468, StripH = 60, BarL = 64, BarR = 100, BarY = 42, StripSeat = 32;
    /// <summary>When he took up the step he is on (the island's clock).</summary>
    public double StepAt;
    /// <summary>A run or its way home is on, in the pill: the steps' circles live in the bar's pieces, not on the card's lines.</summary>
    bool StripNow => RunStrip && Host.Phase is AutoPhase.Running or AutoPhase.Done;

    /// <summary>The bar's pieces for a job of <paramref name="n"/> steps: the gap between two, and how wide each is.</summary>
    public static (float Gap, float W) Pieces(int n)
    {
        n = Math.Max(1, n);
        float gap = n > 40 ? 0 : n > 16 ? 3 : 5;
        return (gap, (StripW - BarL - BarR - gap * (n - 1)) / n);
    }

    /// <summary>The middle of a step's piece of the bar (the island's coordinates).</summary>
    Vector2 Piece(int k)
    {
        int n = Host.Skill?.Steps.Count ?? 1;
        var (gap, w) = Pieces(n);
        return new(IslandModel.CX - StripW / 2 + BarL + Math.Clamp(k, 0, n - 1) * (w + gap) + w / 2, _top + BarY);
    }

    /// <summary>How big a step's circle is at home: a bullet on the card, a bead on the bar.</summary>
    public float BulletR => StripNow ? 3.5f : 8.5f;

    /// <summary>The circle of a step, for his stage to take out to him: its bullet on the card, or (the run pill) a bead that rises out of its piece of the bar.</summary>
    public SkillMoons.Moon? TakeBullet(int k)
    {
        if (!StripNow) return BulletOf(k);
        if (Host.Skill is not { } s || k < 0 || k >= s.Steps.Count) return null;
        var mo = Moons.Add(Hex(s.Steps[k].Color), Piece(k));
        mo.R = mo.RTo = BulletR;
        return mo;
    }

    /// <summary>His stage brought a step's circle home: on the card it stays as the line's bullet, in the pill it sinks into its piece of the bar, which fills.</summary>
    public void BulletHome(SkillMoons.Moon mo, int k, bool ok)
    {
        mo.Away = false; mo.Home = () => Bullet(k);
        StepHome(k, ok);
        if (StripNow) Moons.Tw.Go(v => mo.K = v, 1, 0, 0.2f, FilmEase.I2, 0.06f, () => mo.Dead = true);
        else if (ok) Moons.Pop(mo, 0.3f);
    }

    (float W, float H, float R) Card
    {
        get
        {
            int n = Math.Max(1, Rows(Host.Skill));
            bool more = (Host.Skill?.Steps.Count ?? 0) > MaxRows;
            return (CardW, RowC0 + (n - 1) * RowH + 84 + (more ? 22 : 0), 42);
        }
    }

    /// <summary>The island's shape for the view (sizes from the motion study).</summary>
    public (float W, float H, float R) Size => View switch
    {
        SkillView.Teach => TeachBig ? (480, 88, 44) : (236, 36, 18),
        SkillView.Think => (500, 116, 42),
        SkillView.Recipe => Card,
        SkillView.Run => RunCard ? Card : RunStrip ? (StripW, StripH, StripH / 2) : (440, 52, 26),
        // (he asks in his own bubble, out there: the card only says that he is waiting for you)
        SkillView.Ask => Out ? RunCard ? Card : RunStrip ? (StripW, StripH, StripH / 2) : (360, 52, 26) : (560, 22 + AskTextH + 16 + 34 + 20, 38),
        SkillView.Done => (570, 96, 48),
        SkillView.Due => (620, 88, 44),
        SkillView.Fill => (540, 126, 42),
        _ => (232, 36, 18),
    };

    /// <summary>How tall the question's words are (set while drawing: the island grows to fit them).</summary>
    public float AskTextH = 44;

    /// <summary>Where he sits in the island for this view (from its left and top), and how big; null: he is not in it.</summary>
    public (float X, float Y, float Size)? Seat => View switch
    {
        SkillView.Teach => TeachBig ? (66, 44, 29 / 11f) : (21, 18, 1f),
        SkillView.Think or SkillView.Recipe => (58, 58, 32 / 11f),
        SkillView.Run => RunCard ? (58, 58, 32 / 11f) : RunStrip ? (StripSeat, StripH / 2, 19 / 11f) : Out ? null : (30, 26, 14 / 11f),
        SkillView.Ask => Out ? RunCard ? (58, 58, 32 / 11f) : RunStrip ? (StripSeat, StripH / 2, 19 / 11f) : null : (46, 42, 24 / 11f),
        SkillView.Done => (70, 48, 30 / 11f),
        SkillView.Due => (60, 44, 26 / 11f),
        SkillView.Fill => (58, 63, 30 / 11f),
        _ => null,
    };

    /// <summary>The island stays as it is by itself (it is put away from here, not by the mouse leaving).</summary>
    public bool KeepsOpen => View != SkillView.None;

    /// <summary>The host should bring up his stage (asked once).</summary>
    public StageWish TakeStageWish() { var w = _wish; _wish = StageWish.None; return w; }

    /// <summary>Where a goal's bullet sits (the island's coordinates). Steps past the last line share the "and more" line.</summary>
    public Vector2 Bullet(int k) => StripNow ? Piece(k) : new(IslandModel.CX - CardW / 2 + 42, _top + RowC0 + Math.Min(k, MaxRows) * RowH);

    /// <summary>The bullet of a step, if it has one.</summary>
    public SkillMoons.Moon? BulletOf(int k) => k >= 0 && k < _bullets.Length ? _bullets[k] : null;

    /// <summary>The step's circle is back on its line (or it has none): its line dims, its piece of the bar fills.</summary>
    public bool RowDone(int k) => k >= 0 && k < _home.Length && _home[k];

    /// <summary>His stage brought the step's circle home (or the step has no line).</summary>
    public void StepHome(int k, bool ok)
    {
        if (k < 0 || k >= _home.Length || _home[k]) return;
        // (a circle of the round before, home late: this round has not done that step yet)
        if (Host.Phase == AutoPhase.Running && Host.Round > 0 && k < Host.StepState.Length && Host.StepState[k] < 2) return;
        _home[k] = true;
        if (ok) Moons.Tw.Go(v => Seg[k] = v, Seg[k], 1, 0.45f);
    }

    /// <summary>The confetti is due (asked once; his stage throws it).</summary>
    public bool TakeConfetti() { bool c = _confetti; _confetti = false; return c; }

    void Show(IslandModel m, SkillView v)
    {
        if (v != View) { View = v; ViewAt = m.Clock; }
        if (m.Hidden && MustShow) { m.Hidden = false; m.Visibility.To(1); }
        // (a notice that is up plays out first: what he shows is still true a few seconds later)
        if (m.Mode != Mode.Skill && m.Mode != Mode.Alert) m.SetMode(Mode.Skill);
    }

    // ---------------------------------------------------------------- before a run: what to type this time

    /// <summary>
    /// Starts a run by your hand. When the skill types something that is different each time, he asks for it first
    /// (one question at a time; Enter with nothing typed keeps what was used the last time). A run by the clock never
    /// asks: nobody is there, it uses the last answers.
    /// </summary>
    internal void StartRun(IslandModel m, Skill? skill, bool show = false)
    {
        var h = Host;
        skill ??= h.Skill;
        if (skill == null) { h.Run(); return; }
        var wants = AutoHost.Wants(skill);
        // (on show nothing is typed anywhere: the question is only asked when it is what is being shown)
        if (wants.Count == 0 || h.Busy || AutoHost.Pretend && !show) { h.Run(skill); return; }
        _fill = skill; _wants = wants; _fillAt = 0;
        Field.Clear(); Field.Placeholder = wants[0].Last;
        _fillFocus = true;
        // (the card of goals goes: its circles would hang in the air over this smaller one)
        Moons.Clear(); _bullets = []; _taught.Clear(); HlK = 0;
        Show(m, SkillView.Fill);
    }

    /// <summary>Enter, or "Go": this answer is taken (nothing typed: the same as last time), then the next question, or the run.</summary>
    public void FillGo(IslandModel m)
    {
        if (_fill is not { } skill || _fillAt >= _wants.Count) return;
        var (name, last) = _wants[_fillAt];
        Host.Give(skill, name, Field.Text.Trim().Length > 0 ? Field.Text : last);
        m.Bloub.Squish.Snap(1.06f); m.Bloub.Squish.To(1, SpringSpec.Bounce);
        if (++_fillAt < _wants.Count)
        {
            Field.Clear(); Field.Placeholder = _wants[_fillAt].Last;
            m.FocusField(Field);
            ViewAt = m.Clock;
            return;
        }
        if (m.Focused == Field) m.FocusField(null);
        // what is his to write, he writes first (the card stays up and says so); then he sets off
        if (Host.Write(skill)) { _writing = true; ViewAt = m.Clock; return; }
        _fill = null;
        if (AutoHost.Pretend) Host.Demo("run"); else Host.Run(skill);
    }

    /// <summary>The switch on the question's card: he writes this text himself from what you ask for, or types it exactly as you give it.</summary>
    void ToggleWrites()
    {
        if (_fill is not { } skill || _fillAt >= _wants.Count || _writing) return;
        string name = _wants[_fillAt].Name;
        bool to = !WritesIt(skill, name);
        foreach (var st in skill.Steps) if (string.Equals(st.Param, name, StringComparison.OrdinalIgnoreCase)) st.Writes = to;
        Host.Keep(skill);
    }

    /// <summary>Esc, or "Cancel": no run. The skill stays as it was.</summary>
    public void FillCancel(IslandModel m)
    {
        if (_fill == null) return;
        if (_writing) { _writing = false; Host.StopWriting(); }
        _fill = null;
        if (m.Focused == Field) m.FocusField(null);
        Host.Close();
        PutAway(m);
    }

    void PutAway(IslandModel m)
    {
        View = SkillView.None;
        // (a question that was up goes with the card: nothing is left holding the keyboard)
        if (_writing) { _writing = false; Host.StopWriting(); }
        _fill = null;
        if (m.Focused == Field) m.FocusField(null);
        Moons.Clear(); _bullets = []; _taught.Clear();
        EndFilmDone(m);
        if (m.Mode == Mode.Skill) m.SetMode(m.Base);
    }

    /// <summary>Finished hands back to the island's own Bloub (his eyes shut, the island's Bloub opens his).</summary>
    void EndFilmDone(IslandModel m)
    {
        if (!FilmDone) return;
        FilmDone = false;
        if (m.Film.Now == OrbFilm.Clip.Done && !m.Film.Out) m.Film.Stop();
    }

    /// <summary>The stage has come up.</summary>
    public void StageStarted(StageWish kind)
    {
        if (kind == StageWish.Teach) { TeachStage = true; return; }
        Out = true; Host.StageOn = true;
    }

    /// <summary>He is back in the island: it catches him with a squish. (After a lesson: the stage has just gone.)</summary>
    public void StageLanded(IslandModel m)
    {
        if (TeachStage) { TeachStage = false; foreach (var x in Moons.All) x.Away = false; return; }
        Out = false; Host.StageOn = false;
        m.Welcoming = false;
        m.Film.Out = false;
        if (m.Film.Now == OrbFilm.Clip.Done) m.Film.Stop();
        m.Face.Opacity.Snap(1);
        m.Press.Snap(0.88f); m.Press.To(1, SpringSpec.Bounce);
        m.Bloub.Squish.Snap(0.72f); m.Bloub.Squish.To(1, SpringSpec.Bounce);
        foreach (var x in Moons.All) { x.Away = false; x.Held = false; }
    }

    /// <summary>He noticed: a little swell, and a blink.</summary>
    internal static void React(IslandModel m, float amount = 1.08f)
    {
        m.Bloub.Squish.Snap(amount); m.Bloub.Squish.To(1, SpringSpec.Bounce);
        m.Bloub.Engine.Blink(m.Clock);
    }

    // ---------------------------------------------------------------- the lesson: what you do becomes moons

    void SyncTaught(IslandModel m, AutoHost h)
    {
        TaughtDot[] dots;
        lock (h.Dots) dots = h.Dots.ToArray();
        // (two things you did became one step: the moons from there on go, and the step's own comes)
        int same = 0;
        while (same < _taught.Count && same < dots.Length && _taught[same].At == dots[same].At) same++;
        for (int i = _taught.Count - 1; i >= same; i--) { _taught[i].Moon.Dead = true; _taught.RemoveAt(i); }
        for (int i = same; i < dots.Length; i++)
        {
            var d = dots[i];
            var col = Hex(d.Color);
            SkillMoons.Moon moon;
            // (only what you did just now flies in; what was there before the island looked is simply there)
            if (TeachStage && h.Now - d.At < 1.5 && ScreenToIsland?.Invoke(d.X, d.Y) is { } from)
            {
                // the click leaves a seed, which rises and falls into his orbit
                moon = Moons.Add(col, from);
                moon.Away = true; moon.K = 0; moon.R = 8.5f;
                Clicks.Enqueue((from, col));
                var mo = moon; bool odd = i % 2 == 1;
                Moons.Tw.Go(v => mo.K = v, 0, 1, 0.34f, FilmEase.Back2);
                Moons.Tw.Later(0.2f, () => { if (!mo.Dead) Moons.Join(mo, 0.74f, odd ? 0.2f : -0.2f, () => { mo.Away = false; React(m); }); });
                // he saw that: the card opens for it, unless you are working right under it
                if (MathF.Abs(from.X - IslandModel.CX) > 300 || from.Y - _top > 190) { if (m.Clock >= _bigUntil) _autoBig = true; _bigUntil = Math.Max(_bigUntil, m.Clock + 2.6); }
            }
            else
            {
                moon = Moons.Add(col, Moons.Face);
                Moons.Join(moon, 0.01f);
                var mo = moon;
                Moons.Tw.Go(v => mo.K = v, 0, 1, 0.34f, FilmEase.Back2);
                if (h.Now - d.At < 1.5) React(m);
            }
            _taught.Add((moon, d.At));
        }
    }

    // ---------------------------------------------------------------- what he understood: the moons land as goals

    void ResetCard(Skill? skill)
    {
        int n = skill?.Steps.Count ?? 0;
        Array.Clear(Rw); Array.Clear(Tone);
        Seg = new float[n]; _home = new bool[n];
        HlK = 0; _hlStep = -1; Chip1 = Chip2 = 1;
    }

    /// <summary>The goals' bullets, there at once (a skill opened from the list, a run started from anywhere).</summary>
    void PlaceBullets(Skill skill, bool pop)
    {
        Moons.Clear(); _taught.Clear();
        int rows = Rows(skill);
        _bullets = new SkillMoons.Moon?[rows];
        for (int k = 0; k < rows; k++)
        {
            int kk = k;
            var b = Moons.Add(Hex(skill.Steps[k].Color), Bullet(k));
            b.Home = () => Bullet(kk); b.R = b.RTo = 8.5f;
            _bullets[k] = b;
            if (pop)
            {
                b.K = 0;
                Moons.Tw.Go(v => b.K = v, 0, 1, 0.34f, FilmEase.Back2, 0.12f + k * 0.07f);
                Moons.Tw.Go(v => Rw[kk] = v, 0, 1, 0.42f, null, 0.12f + k * 0.07f);
            }
            else Rw[k] = 1;
        }
    }

    void LandMoons(IslandModel m, Skill skill)
    {
        ResetCard(skill);
        var orbit = Moons.All.Where(x => x.Orb && !x.Dead).ToList();
        int rows = Rows(skill);
        if (orbit.Count == 0)
        {
            PlaceBullets(skill, pop: true);
            DoBtn = 0; Moons.Tw.Go(v => DoBtn = v, 0, 1, 0.4f, FilmEase.Back, 0.3f);
            NameAt = m.Clock;
            return;
        }
        _taught.Clear();
        foreach (var x in orbit) x.Away = false;
        Moons.Ring(3.2f, 1.6f, 0.6f, -0.12f, 0.3f, 0.6f, FilmEase.O3);
        _bullets = new SkillMoons.Moon?[rows];
        for (int k = 0; k < rows; k++)
        {
            int kk = k;
            float at = 0.4f + k * 0.25f;
            var col = Hex(skill.Steps[k].Color);
            if (k < orbit.Count)
            {
                var mo = orbit[k];
                _bullets[k] = mo;
                Moons.Tw.Later(at, () =>
                {
                    mo.Orb = false; mo.RTo = 8.5f; mo.C = col;
                    Moons.Fly(mo, () => Bullet(kk), 0.58f, 0.28f, () =>
                    {
                        mo.Home = () => Bullet(kk);
                        Moons.Tw.Go(v => Rw[kk] = v, 0, 1, 0.42f);
                        Moons.Pop(mo);
                    });
                });
            }
            else
            {
                // (he made more of it than you clicked: a goal of his own)
                var b = Moons.Add(col, Bullet(k));
                b.Home = () => Bullet(kk); b.R = b.RTo = 8.5f; b.K = 0;
                _bullets[k] = b;
                Moons.Tw.Go(v => b.K = v, 0, 1, 0.34f, FilmEase.Back2, at + 0.3f);
                Moons.Tw.Go(v => Rw[kk] = v, 0, 1, 0.42f, null, at + 0.3f);
            }
        }
        // (more moons than goals: they go)
        for (int k = rows; k < orbit.Count; k++)
        {
            var x = orbit[k];
            Moons.Tw.Go(v => x.K = v, 1, 0, 0.25f, FilmEase.I2, 0.3f, () => x.Dead = true);
        }
        float after = 0.4f + rows * 0.25f + 0.4f;
        NameAt = m.Clock + after;
        DoBtn = 0; Moons.Tw.Go(v => DoBtn = v, 0, 1, 0.4f, FilmEase.Back, after);
        Moons.Tw.Later(after, () => React(m, 1.06f));
    }

    /// <summary>A skill's steps as moons already in orbit (a screen shown without what leads up to it).</summary>
    void Orbit(Skill skill)
    {
        int k = 0;
        foreach (var st in skill.Steps.Take(8))
        {
            var mo = Moons.Add(Hex(st.Color), Moons.Face);
            Moons.Join(mo, 0.01f);
            mo.K = 0;
            Moons.Tw.Go(v => mo.K = v, 0, 1, 0.34f, FilmEase.Back2, 0.05f * k++);
        }
    }

    // ---------------------------------------------------------------- done: the circles come home to him, he spins

    void BeginDone(IslandModel m, AutoHost h)
    {
        _doneBegun = true; _doneAt = m.Clock;
        bool ok = h.Result?.Ok != false;
        // (a run that ended before his stage could show every step: the card is brought up to date)
        for (int k = 0; k < _home.Length; k++)
        {
            if (_home[k] || k >= h.StepState.Length || h.StepState[k] < 2) continue;
            _home[k] = true;
            if (h.StepState[k] == 2) { Seg[k] = 1; if (BulletOf(k) is { } b) b.Check = 1; }
        }
        Chip1 = Chip2 = 0;
        var back = _bullets.Where(b => b != null && !b.Dead).Cast<SkillMoons.Moon>().ToList();
        if (!ok)
        {
            // it did not go the whole way: no party
            foreach (var x in Moons.All) { var mo = x; Moons.Tw.Go(v => mo.K = v, mo.K, 0, 0.25f, FilmEase.I2, 0, () => mo.Dead = true); }
            _bullets = [];
            _doneViewAt = m.Clock;
            Chip1 = Chip2 = 1;
            return;
        }
        if (!RunCard && !RunStrip)
        {
            // A job in a game: he stayed in the island. The film's Finished plays in his seat, exactly as it is (its
            // own paint, its eyes coming up, the green light on his shoulder), taking over from him in a blink.
            Moons.Clear(); _bullets = [];
            _doneViewAt = m.Clock;
            FilmDone = true;
            m.Bloub.Engine.Blink(m.Clock);
            Moons.Tw.Later(0.1f, () =>
            {
                if (!FilmDone || Host.Phase != AutoPhase.Done) return;
                m.Film.Toward = default; m.Film.Turn = false;
                m.Film.Play(OrbFilm.Clip.Done, 0, stay: true);
            });
            Moons.Tw.Go(v => Chip1 = v, 0, 1, 0.36f, FilmEase.Back, 1.3f);
            Moons.Tw.Go(v => Chip2 = v, 0, 1, 0.36f, FilmEase.Back, 1.42f);
            return;
        }
        float j = 0.5f;
        if (RunStrip && h.Skill is { } bar && View is SkillView.Run or SkillView.Ask)
        {
            // the run pill: the bar's pieces rise out of it as circles and fall into orbit around him (eight at most, spread over the job)
            Moons.Clear();
            int n = bar.Steps.Count, some = Math.Min(n, 8);
            for (int k = 0; k < some; k++)
            {
                int at = some == n ? k : (int)MathF.Round(k * (n - 1) / (float)(some - 1));
                var mo = Moons.Add(Hex(bar.Steps[at].Color), Piece(at));
                mo.R = mo.RTo = BulletR;
                bool odd = k % 2 == 1;
                Moons.Tw.Later(0.12f + k * 0.08f, () => Moons.Join(mo, 0.66f, odd ? -0.24f : 0.24f));
            }
            _doneViewAt = m.Clock + 0.3;
            j = 1.2f;
        }
        else if (back.Count > 0 && View is SkillView.Run or SkillView.Ask or SkillView.Recipe)
        {
            Moons.Ring(2.4f, 1.7f, 0.5f, -0.12f, 0.3f, 0);
            for (int k = 0; k < back.Count; k++)
            {
                var mo = back[k]; bool odd = k % 2 == 1;
                Moons.Tw.Later(0.2f + k * 0.1f, () =>
                {
                    mo.Home = null;
                    Moons.Tw.Go(v => mo.Check = v, mo.Check, 0, 0.18f);
                    Moons.Join(mo, 0.66f, odd ? -0.24f : 0.24f);
                });
            }
            for (int k = 0; k < Rw.Length; k++) { int kk = k; Moons.Tw.Go(v => Rw[kk] = v, Rw[kk], 0, 0.22f, FilmEase.I2, 0.15f + k * 0.07f); }
            Moons.Tw.Go(v => HlK = v, HlK, 0, 0.3f);
            _doneViewAt = m.Clock + 0.4;
            j = 1.25f;
        }
        else
        {
            _doneViewAt = m.Clock;
            // (shown without the run before it: his moons are simply there)
            if (back.Count == 0 && (RunCard || RunStrip) && h.Skill is { } done) { Moons.Clear(); Orbit(done); }
        }
        _bullets = [];
        // He gathers himself, spins once (his eyes go right round), the moons swing wide; then the confetti, and the
        // ORB film's Finished takes over from him in a blink, exactly as it is: its green light on his shoulder is the
        // tick. (There used to be a badge of our own drawn over him, a large green disc with a tick in it: "make it like
        // the orb UI ... i mean the check mark", 2026-11-30.)
        Moons.Tw.Later(j, () => m.Bloub.Squish.To(0.86f, new SpringSpec(0.16f, 1f)));
        Moons.Tw.Later(j + 0.16f, () =>
        {
            m.Bloub.Squish.To(1.07f, new SpringSpec(0.2f, 0.9f));
            Moons.Ring(13.5f, 2.0f, Moons.Ry, Moons.Tilt, Moons.Cy, 0.4f, FilmEase.O2);
            Moons.Tw.Later(0.4f, () => Moons.Ring(2.4f, 1.7f, 0.5f, -0.12f, 0.3f, 0.55f));
            // (a whole turn brings his eyes back where they were: the look is let go a moment later, from there)
            Moons.Tw.Run(u => m.Bloub.Engine.SetLook(new Look(360 * FilmEase.Io3(u), BloubGaze.Pitch, 1, 0, 0), m.Clock, 1 / 240.0), 0.8f, 0,
                () => { m.Bloub.Engine.SetLook(new Look(0, BloubGaze.Pitch, 1, 0, 0), m.Clock, 1 / 240.0); Moons.Tw.Later(0.06f, () => m.Bloub.Engine.SetLook(null, m.Clock, 0.3)); });
        });
        Moons.Tw.Later(j + 0.97f, () =>
        {
            _confetti = true;
            m.Press.Snap(0.94f); m.Press.To(1, SpringSpec.Bounce);
            FilmDone = true;
            m.Bloub.Engine.Blink(m.Clock);
            Moons.Tw.Later(0.1f, () =>
            {
                if (!FilmDone || Host.Phase != AutoPhase.Done) return;
                m.Film.Toward = default; m.Film.Turn = false;
                m.Film.Play(OrbFilm.Clip.Done, 0, stay: true);
            });
        });
        Moons.Tw.Go(v => Chip1 = v, 0, 1, 0.36f, FilmEase.Back, j + 1.2f);
        Moons.Tw.Go(v => Chip2 = v, 0, 1, 0.36f, FilmEase.Back, j + 1.32f);
    }

    public void Update(IslandModel m, float dt)
    {
        var h = Host;
        _top = m.Top;
        h.StageLikely = !m.Hidden;
        h.Tick();
        _hover = m.Hovered ? _hover + dt : 0;
        Grow.Step(dt);
        HlY.Step(dt);
        if (Forgetting.Id != null && m.Clock > Forgetting.Until) Forgetting = default;
        Moons.Face = new Vector2(m.Face.X, m.Face.Y + m.BloubLift);
        Moons.FaceR = 11f * m.Face.Size.Value;
        Moons.Tw.Now = m.Clock;

        var phase = h.Phase;
        bool changed = phase != _seen;
        var was = _seen;
        _seen = phase;
        if (changed) _doneBegun = false;
        if (FilmDone && phase != AutoPhase.Done) EndFilmDone(m);
        Au.Update(m, dt);
        if (h.Notice is { } notice && phase == AutoPhase.Idle && !m.Welcoming && m.Mode is Mode.Dormant or Mode.Media or Mode.Focus or Mode.Split or Mode.Skill)
        {
            h.Notice = null;
            PutAway(m);
            m.ShowInfo("Show me once", notice);
        }
        if (h.DemoFill && phase == AutoPhase.Ready) { h.DemoFill = false; StartRun(m, h.Skill, show: true); }
        // he has written it (or could not: then it is typed as you gave it, and he says so): off he goes
        if (_writing && !h.Writing)
        {
            _writing = false;
            var job = _fill; _fill = null;
            if (job != null && !h.Busy) { h.Wrote(job); if (AutoHost.Pretend) h.Demo("run"); else h.Run(job); }
            phase = h.Phase; changed = phase != was; _seen = phase;
        }
        // (something began by itself while he was asking, a job by the clock: the question is dropped)
        if (_fill != null && phase is AutoPhase.Teaching or AutoPhase.Thinking or AutoPhase.Running)
        {
            if (_writing) { _writing = false; h.StopWriting(); }
            _fill = null;
            if (m.Focused == Field) m.FocusField(null);
        }
        // (you walked away from the question: it does not stay up for ever, holding the jobs by the clock back)
        if (_fill != null && !m.Hovered && m.Clock - Math.Max(ViewAt, Field.ChangedAt) > 120) FillCancel(m);
        if (_fill != null)
        {
            Show(m, SkillView.Fill);
            if (_fillFocus) { _fillFocus = false; m.FocusField(Field); }
        }
        else switch (phase)
        {
            case AutoPhase.Teaching:
                if (changed)
                {
                    _bigUntil = m.Clock + 2.8; _seenSteps = 0; _autoBig = true; _teachAt = m.Clock;
                    Moons.Clear(); _taught.Clear(); _bullets = []; ResetCard(null);
                    // (what you click flies in to him across the screen)
                    if (!m.Hidden) _wish = StageWish.Teach;
                }
                {
                    // The card that opened by itself must never be where you are about to click (a tab, a menu under it):
                    // the moment your pointer comes near it, it is the small pill again. Resting on the pill opens the card
                    // (to reach its stop button), and then it stays for as long as you are on it.
                    var pt = Pointer?.Invoke();
                    bool onPill = pt is { } q && MathF.Abs(q.X - IslandModel.CX) <= 118 && q.Y - _top is >= -2 and <= 38;
                    bool near = pt is { } n && MathF.Abs(n.X - IslandModel.CX) <= 240 + 26 && n.Y - _top is >= -2 and <= 88 + 26;
                    if (pt == null) { if (_hover > 0.15f) _bigUntil = Math.Max(_bigUntil, m.Clock + 0.5); }
                    else if (_autoBig && m.Clock < _bigUntil && near && !onPill && m.Clock > _teachAt + 1.2) { _bigUntil = m.Clock; _hover = 0; }   // (not in its first moment: you have just started it, from up here)
                    else if (_hover > 0.15f && (onPill || m.Clock < _bigUntil && !_autoBig)) { _bigUntil = Math.Max(_bigUntil, m.Clock + 0.5); _autoBig = false; }
                }
                SyncTaught(m, h);
                // (he cannot see into the app in front: the card comes up to say so, and stays while that is so)
                h.LookForBlind();
                if (h.TeachBlind.Length > 0) { _bigUntil = Math.Max(_bigUntil, m.Clock + 1.5); _autoBig = false; }
                if (m.Clock >= _bigUntil) _autoBig = false;
                TeachBig = m.Clock < _bigUntil;
                // he saw that: from the folded line he looks out for a moment
                if (h.Taught != _seenSteps) { _seenSteps = h.Taught; m.PeekNow(1.4f); }
                Show(m, SkillView.Teach);
                break;
            case AutoPhase.Thinking:
                if (changed)
                {
                    // (shown without a lesson before it: the moons of what he is thinking over)
                    if (Moons.All.Count == 0) SyncTaught(m, h);
                    if (Moons.All.Count == 0 && h.Skill is { } shown) Orbit(shown);
                    // he thinks: the moons pull in and speed up, like a skater pulling in their arms
                    Moons.Ring(8.5f, 1.2f, 0.98f, 0.45f, 0, 0.75f);
                    NameAt = double.MaxValue;
                    _thinkAt = m.Clock;
                }
                // (his eyes go up and away, and drift slowly across as he turns it over)
                m.Bloub.Engine.SetLook(new Look(-6 + 9 * Math.Sin((m.Clock - _thinkAt) * 1.1), BloubGaze.Pitch + 10, 1, 0, 0), m.Clock, 0.35);
                _looking = true;
                Show(m, SkillView.Think);
                break;
            case AutoPhase.Ready:
                if (changed)
                {
                    m.Tabs.Pin("skills"); _closeAt = m.Clock + (h.Skill?.Runs == 0 ? 14 : 6);
                    if (h.Skill is { } learned)
                    {
                        if (was != AutoPhase.Thinking) { Moons.Clear(); _taught.Clear(); }
                        LandMoons(m, learned);
                    }
                }
                Show(m, SkillView.Recipe);
                Linger(m, h);
                break;
            case AutoPhase.Running:
                if (changed)
                {
                    _runAt = m.Clock; _doneBegun = false; _confetti = false; _round = 0;
                    // (in a game he stays in: nothing of his goes over it)
                    if (!m.Hidden && h.Skill?.Game != true) _wish = StageWish.Run; else h.StageOn = false;
                    if (RunStrip && h.Skill is { } piecework)
                    {
                        // the card folds into the run pill: each goal's circle drops into its piece of the bar and is gone
                        var old = was == AutoPhase.Ready ? _bullets : [];
                        foreach (var x in Moons.All) if (Array.IndexOf(old, x) < 0) x.Dead = true;
                        Moons.Ring(2.4f, 1.7f, 0.5f, -0.12f, 0.3f, 0);
                        ResetCard(piecework);
                        for (int k = 0; k < old.Length; k++)
                        {
                            if (old[k] is not { Dead: false } mo) continue;
                            int kk = k;
                            mo.Home = null; mo.Orb = false; mo.Check = 0; mo.RTo = BulletR;
                            Moons.Fly(mo, () => Bullet(kk), 0.4f + k * 0.03f, 0.16f, () => Moons.Tw.Go(v => mo.K = v, 1, 0, 0.16f, FilmEase.I2, 0, () => mo.Dead = true));
                        }
                        _bullets = []; _taught.Clear();
                        StepAt = m.Clock;
                    }
                    else if (!RunCard) { Moons.Clear(); _taught.Clear(); _bullets = []; ResetCard(h.Skill); }
                    else if (h.Skill is { } job)
                    {
                        bool there = was == AutoPhase.Ready && _bullets.Length == Rows(job) && _bullets.All(b => b is { Dead: false, Orb: false });
                        float btn = DoBtn;
                        ResetCard(job);
                        if (there) { for (int k = 0; k < _bullets.Length; k++) { Rw[k] = 1; _bullets[k]!.Check = 0; } }
                        else PlaceBullets(job, pop: false);
                        NameAt = 0;
                        Moons.Tw.Go(v => DoBtn = v, there ? btn : 0, 0, 0.25f, FilmEase.I2);
                    }
                }
                // (the job goes round again, for the next thing you asked for: its bar starts empty)
                if (h.Round != _round)
                {
                    _round = h.Round;
                    if (h.Skill is { } again) { Seg = new float[again.Steps.Count]; _home = new bool[again.Steps.Count]; _hlStep = -1; }
                }
                // no stage came up (something else is on it): the run does not wait for him
                if (!Out && h.StageOn && m.Clock - _runAt > 0.6) h.StageOn = false;
                Follow(h);
                Show(m, h.Asking != null ? SkillView.Ask : SkillView.Run);
                break;
            case AutoPhase.Done:
                // (while he is still on his way home, the island goes on saying what he was doing)
                if (Out) { Show(m, SkillView.Run); break; }
                if (!_doneBegun) BeginDone(m, h);
                if (m.Clock < _doneViewAt) { Show(m, SkillView.Run); break; }
                // a job that went wrong stays until you have seen it
                if (View != SkillView.Done) _closeAt = h.Result?.Ok == false ? double.MaxValue : m.Clock + 10;
                Show(m, SkillView.Done);
                // (nobody is there: it waits for you)
                if (Win32.IdleSeconds() > 20 && _closeAt != double.MaxValue) _closeAt = Math.Max(_closeAt, m.Clock + 9);
                Linger(m, h);
                break;
            case AutoPhase.Idle:
                if (h.Due != null) Show(m, SkillView.Due);
                else if (View != SkillView.None) PutAway(m);
                break;
        }
        if (phase != AutoPhase.Thinking && _looking) { _looking = false; m.Bloub.Engine.SetLook(null, m.Clock, 0.3); }
        _listen.To(m.Mode == Mode.Skill && View == SkillView.Fill && _fill != null && !_writing ? 1 : 0);
        _listen.Step(dt);
        if (phase != AutoPhase.Teaching) TeachBig = true;
        // (the job, or the lesson, was over before his stage could come up, something else being on it)
        if (_wish == StageWish.Run && phase != AutoPhase.Running || _wish == StageWish.Teach && phase != AutoPhase.Teaching) _wish = StageWish.None;
        Grow.To(TeachBig ? 1 : 0);
        Moons.Step(dt, m.Clock);
        // each line: bright while he is on it, dim when it is done
        for (int k = 0; k < Tone.Length; k++)
        {
            bool running = View is SkillView.Run or SkillView.Ask;
            float to = !running ? 0.74f : RowDone(k) ? 0.42f : k == _hlStep ? 1 : 0.74f;
            Tone[k] += (to - Tone[k]) * (1 - MathF.Exp(-dt * 12));
        }
        if (m.Mode == Mode.Skill && View == SkillView.None) m.SetMode(m.Base);
    }

    /// <summary>The card follows the step he is on; without his stage, a step that is done ticks where it is.</summary>
    void Follow(AutoHost h)
    {
        if (h.Skill is not { } skill) return;
        int i = h.StepIndex;
        if (i != _hlStep && i >= 0 && i < skill.Steps.Count)
        {
            _hlStep = i; StepAt = Moons.Tw.Now;
            float y = RowC0 + Math.Min(i, MaxRows) * RowH;
            if (HlK < 0.05f) HlY.Snap(y);
            HlY.To(y);
            HlC = Hex(skill.Steps[i].Color);
            Moons.Tw.Go(v => HlK = v, HlK, 1, 0.25f);
        }
        if (Out) return;
        for (int k = 0; k < _home.Length && k < h.StepState.Length; k++)
        {
            int st = h.StepState[k];
            if (st < 2 || _home[k]) continue;
            if (st == 2 && BulletOf(k) is { } b)
            {
                Moons.Tw.Go(v => b.Check = v, b.Check, 1, 0.3f, FilmEase.O2);
                Moons.Pop(b, 0.3f);
            }
            StepHome(k, st == 2);
        }
    }

    /// <summary>A card that is put away by itself: a moment after the mouse leaves it, or when its time is up.</summary>
    void Linger(IslandModel m, AutoHost h)
    {
        if (m.Mode != Mode.Skill) return;
        if (m.Hovered) _closeAt = m.Clock + 1.2;
        else if (m.Clock > _closeAt) { h.Close(); PutAway(m); }
    }

    /// <summary>A click on something of his ("sk:…"). False: not his.</summary>
    public bool Act(IslandModel m, string[] p)
    {
        if (p[0] != "sk" || p.Length < 2) return false;
        var h = Host;
        int N(int i) => p.Length > i && int.TryParse(p[i], out int n) ? n : -1;
        Skill? ById() => p.Length > 2 ? h.All.FirstOrDefault(s => s.Id == string.Join(":", p.Skip(2))) : null;
        switch (p[1])
        {
            case "teach": Teach(m); break;
            case "stop": h.Stop(); break;
            case "skipstep": h.SkipStep(); break;
            case "au": Au.Act(m, this, p); break;
            case "cancel": h.CancelTeaching(); break;
            case "skip": h.SkipThinking(); break;
            case "do" or "again": StartRun(m, h.Skill); break;
            // "Modify": its dashboard (when, rules, steps, history) opens in the Automations tab
            case "modify" when h.Skill is { } s && h.Phase == AutoPhase.Ready:
                h.Close(); PutAway(m);
                m.Tabs.Pin("skills"); m.SetMode(Mode.Full); m.Act("tab:skills");
                Au.Act(m, this, ["sk", "au", "open", s.Id]);
                break;
            // "No": not now. Nothing is thrown away: it is in Automations, where it can be done later, or forgotten
            case "no" when h.Phase == AutoPhase.Ready:
                h.Close(); PutAway(m);
                m.ShowInfo("Kept for later", "It is in Automations");
                break;
            case "fill" when p.Length > 2:
                if (p[2] == "go") FillGo(m); else if (p[2] == "cancel") FillCancel(m); else if (p[2] == "write") ToggleWrites(); else if (_fill != null && !_writing) m.FocusField(Field);
                break;
            // a text step: "the same every time", or "different each time" (then he asks for it before each run)
            case "param" when h.Skill is { } s && h.Phase == AutoPhase.Ready && N(2) is >= 0 and var pi && pi < s.Steps.Count && s.Steps[pi] is { Kind: StepKind.Type, Secret: false } ps:
                NextKind(ps);
                h.Keep(s);
                break;
            case "close": h.Close(); break;
            case "daily" when h.Skill is { } s:
                if (s.Schedule.Kind == "daily") h.SetSchedule(s, "off");
                else h.SetSchedule(s, "daily", DateTime.Now.ToString("HH:mm"));
                _closeAt = m.Clock + 6;
                break;
            case "risk" when h.Skill is { } s && N(2) is >= 0 and var i && i < s.Steps.Count && s.Steps[i].Risk == RiskLevel.Approve:
                s.Steps[i].Allowed = !s.Steps[i].Allowed;
                h.Keep(s);
                break;
            case "ask" when h.Asking is { } card && N(2) is >= 0 and var k && k < card.Options.Length:
                h.Answer(card.Options[k]);
                break;
            case "due" when p.Length > 2: h.DueAnswer(p[2]); break;
            case "open" when ById() is { } s: h.Show(s); break;
            case "run" when ById() is { } s: StartRun(m, s); break;
            // (forgetting takes two clicks: the first one asks)
            case "del" when ById() is { } s:
                if (Forgetting.Id == s.Id) { Forgetting = default; h.Delete(s); m.ShowToast("Forgotten"); }
                else Forgetting = (s.Id, m.Clock + 3.5);
                break;
        }
        return true;
    }

    /// <summary>Starts a lesson, or ends the one going on (the tray, the shortcut, the button in the Skills tab).</summary>
    public void Teach(IslandModel m)
    {
        if (Host.Phase == AutoPhase.Teaching) { Host.StopTeaching(); return; }
        if (Host.Busy) return;
        if (m.Hidden) { m.Hidden = false; m.Visibility.To(1); }
        Host.StartTeaching();
    }

    /// <summary>
    /// A click on a text step's small word goes round its three kinds: "text" (the same every time), "different each
    /// time" (he asks for it and types it as you give it), "Bloub writes it" (he asks what you want and writes it himself).
    /// </summary>
    public static void NextKind(Step st)
    {
        if (st.Param.Length == 0) { st.Param = st.ParamWas.Length > 0 ? st.ParamWas : st.Target is { Name.Length: > 0 } t ? t.Name : "text"; st.Writes = false; }
        else if (!AutoHost.Writes(st)) st.Writes = true;
        else { st.ParamWas = st.Param; st.Param = ""; st.Writes = null; }
    }

    /// <summary>The words for a step's kind, small and grey beside it ("button", "choice", "text").</summary>
    public static string KindWord(Step s) => s.Kind switch
    {
        StepKind.Type => s.Secret ? "you type it" : s.Param.Length == 0 ? "text" : AutoHost.Writes(s) ? "Bloub writes it" : "different each time",
        StepKind.Keys => "keys",
        StepKind.Macro => "your timing",
        StepKind.Scroll => "scroll",
        StepKind.Drag => "drag",
        StepKind.Wait => "wait",
        StepKind.Goal => "by thinking",
        _ => s.Target?.Type switch
        {
            "RadioButton" or "ListItem" or "MenuItem" or "TreeItem" or "ComboBox" => "choice",
            "CheckBox" => "tick",
            "Edit" or "Document" => "box",
            "TabItem" => "tab",
            "Hyperlink" => "link",
            "Button" or "SplitButton" => "button",
            _ => s.Target is { HasName: false, HasLook: true } ? "by its look" : "click",
        },
    };
}
