using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>
/// Teaching. Watches what you do and writes it down as steps: each click with the name, the look and the place of
/// what was clicked; typing joined into one step (never a password); shortcuts; scrolling; drags; and, where there is
/// no text box to type in (a game), your keys with their exact timing.
///
/// What is under the pointer is looked up while the pointer rests, and the picture is taken from a moment before the
/// click, so both describe the screen as it was when you decided to click, not what the click turned it into.
/// Nothing you do on the island itself is recorded.
/// </summary>
public sealed class Recorder : IDisposable
{
    readonly InputIn _in;
    readonly Skill _skill;
    readonly BlockingCollection<InEvent> _q = new();
    readonly Thread _work, _eyes;
    readonly long _t0 = Stopwatch.GetTimestamp();
    volatile bool _stop;
    int _busy;

    /// <summary>A step was written down (drawn as a new moon: where on the screen, which colour).</summary>
    public event Action<Step, int, int>? StepAdded;
    public Skill Skill => _skill;
    public int StepCount => _skill.Steps.Count;
    /// <summary>The shortcut that ends teaching: left out of the recording when it is the last thing pressed.</summary>
    public string[] StopChord = ["Ctrl", "Alt", "T"];
    /// <summary>Tests: no screen pictures, no window polling (events are fed by hand).</summary>
    public bool Blind;
    /// <summary>
    /// A game has the pointer (hidden, or held inside its window). The tests put their own answer in: what they teach must
    /// not depend on what the person at the PC happens to have in front (a film in full screen hides the pointer too).
    /// </summary>
    public Func<bool> Captured = InputIn.PointerCaptured;
    /// <summary>The window that has the keyboard, and the control in it (tests put their own in).</summary>
    public Func<WinInfo?> Front = Wins.Foreground;
    public Func<UiaNode?> Focus = () => Uia.Focused(700);
    /// <summary>The window, and the thing, under a point of the screen (tests put their own in: a window that is behind yours).</summary>
    public Func<int, int, WinInfo?> WinAt = Wins.At;
    public Func<int, int, int, UiaNode?> NodeAt = (x, y, ms) => Uia.At(x, y, ms);
    /// <summary>Tests: the keyboard layout keys are read with (0: that of the window being typed in).</summary>
    public nint Layout;

    public Recorder(InputIn input, Skill skill)
    {
        _in = input; _skill = skill;
        if (skill.Id.Length == 0) skill.Id = SkillStore.NewId();
        if (skill.Folder.Length == 0) skill.Folder = Path.Combine(SkillStore.Root, skill.Id);
        Directory.CreateDirectory(skill.ImgFolder);
        _work = new Thread(Work) { IsBackground = true, Name = "auto-recorder" };
        _eyes = new Thread(Eyes) { IsBackground = true, Name = "auto-recorder-eyes", Priority = ThreadPriority.BelowNormal };
    }

    public void Start()
    {
        _wins = Snapshot();
        _lastStepT = Now;
        _in.Event += OnEvent;
        _work.Start();
        if (!Blind) _eyes.Start();
    }

    void OnEvent(InEvent e)
    {
        if (_stop || e.Ours) return;
        if (e.Kind is InKind.MouseMove or InKind.MouseDown or InKind.MouseUp or InKind.Wheel)
        {
            // (his eyes follow the pointer as it is now, not as far as the queue has been read)
            _ptrX = e.X; _ptrY = e.Y; _ptrKnown = true;
            if (e.Kind == InKind.MouseMove) { Volatile.Write(ref _ptrMoved, e.T); return; }
        }
        try { _q.Add(e); } catch (InvalidOperationException) { }
    }

    volatile int _ptrX, _ptrY;
    volatile bool _ptrKnown;
    long _ptrMoved;

    /// <summary>Tests: an event, as if from the hooks.</summary>
    public void Feed(InEvent e) => OnEvent(e);

    /// <summary>Waits until everything fed so far has been turned into steps.</summary>
    public void Settle(int ms = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms && (_q.Count > 0 || Volatile.Read(ref _busy) != 0)) Thread.Sleep(10);
    }

    /// <summary>Ends teaching and returns the skill (saved, with its pictures).</summary>
    public Skill Stop()
    {
        if (_stop) return _skill;
        _in.Event -= OnEvent;
        Settle(4000);
        _stop = true;
        _q.CompleteAdding();
        _work.Join(6000);
        FlushKeys(final: true);
        FinishExpect();
        DropStopChord();
        for (int i = 0; i < _skill.Steps.Count; i++) _skill.Steps[i].Color = Skill.Colors[i % Skill.Colors.Length];
        _skill.Game = _skill.Steps.Any(s => s.Hardware || Wins.GameClass(s.Window.Class));
        if (_skill.Created == default) _skill.Created = DateTime.Now;
        if (_skill.Name.Length == 0) _skill.Name = Learner.NameFor(_skill);
        SkillStore.Save(_skill);
        return _skill;
    }

    public void Dispose() { if (!_stop) { _in.Event -= OnEvent; _stop = true; _q.CompleteAdding(); } }

    double Now => (double)(Stopwatch.GetTimestamp() - _t0) / Stopwatch.Frequency;
    /// <summary>When an event happened (not when it was got round to: looking things up takes time, keys keep coming).</summary>
    double TimeOf(InEvent e) => e.T == 0 ? Now : (double)(e.T - _t0) / Stopwatch.Frequency;

    // ------------------------------------------------------------ his eyes: recent pictures of the screen, what is under the pointer

    sealed record Shot(double T, Frame F, int Cx, int Cy);
    readonly List<Shot> _shots = new();
    (int X, int Y, UiaNode? Node, double T)? _hover;
    int _probeX = int.MinValue, _probeY;
    int _curX => _ptrX;
    int _curY => _ptrY;

    void Eyes()
    {
        double nextShot = 0, nextWins = 0, nextSmall = 0;
        while (!_stop)
        {
            double now = Now;
            try
            {
                POINT at;
                if (_ptrKnown) at = new POINT(_ptrX, _ptrY); else GetCursorPos(out at);
                // (while you play in a game: the game's window, small, a few times a second; the newest few are kept,
                // so that the moment before each key you press there can be looked at afterwards)
                if (!Blind && _macro != null && _macroWin is { } playing && now >= nextSmall)
                {
                    nextSmall = now + 0.15;
                    if (Capture.SmallWindow(playing.Hwnd, 640) is { } small)
                        lock (_small) { _small.Add((now, small)); while (_small.Count > 5) _small.RemoveAt(0); }
                }
                if (now >= nextShot)
                {
                    nextShot = now + 0.2;
                    if (Capture.Screen(MonitorAt(at.X, at.Y)) is { } f)
                    {
                        TakeScene(now, f);
                        lock (_shots)
                        {
                            // (while the pointer rests, only the two newest pictures of that rest are kept: the ones from
                            // before it arrived, which show the thing without its hover colour, stay in memory longer)
                            int n = _shots.Count;
                            bool Same(Shot s) => Math.Abs(s.Cx - at.X) <= 4 && Math.Abs(s.Cy - at.Y) <= 4;
                            if (n >= 2 && Same(_shots[n - 1]) && Same(_shots[n - 2])) _shots.RemoveAt(n - 1);
                            _shots.Add(new Shot(now, f, at.X, at.Y));
                            while (_shots.Count > 6) _shots.RemoveAt(0);
                        }
                    }
                }
                // the pointer rests (or crawls): what is it on?
                bool rested = (double)(Stopwatch.GetTimestamp() - Volatile.Read(ref _ptrMoved)) / Stopwatch.Frequency > 0.07;
                if (rested && (Math.Abs(at.X - _probeX) > 3 || Math.Abs(at.Y - _probeY) > 3) && Volatile.Read(ref _busy) == 0)
                {
                    _probeX = at.X; _probeY = at.Y;
                    var node = NodeAt(at.X, at.Y, 900);
                    _hover = (at.X, at.Y, node, Now);
                }
                if (now >= nextWins && Volatile.Read(ref _busy) == 0) { nextWins = now + 0.3; _winsLive = Snapshot(); }
            }
            catch (Exception ex) { Diag.Log("auto: recorder eyes: " + ex.Message); }
            Thread.Sleep(25);
        }
    }

    /// <summary>
    /// The picture of the screen to cut the target from: the latest one from before the click, and if possible one where
    /// the pointer was not yet on the thing (so it is remembered without its hover tint).
    /// </summary>
    (Frame? Pick, Frame? Latest) Before(double t, RECT avoid, double notBefore)
    {
        lock (_shots)
        {
            Shot? latest = null, clean = null;
            foreach (var s in _shots)
            {
                if (s.T > t - 0.03) continue;
                latest = s;
                if (s.T >= notBefore && !avoid.Contains(s.Cx, s.Cy)) clean = s;
            }
            return ((clean ?? latest)?.F, latest?.F);
        }
    }

    // ------------------------------------------------------------ windows: what was open before a step, what is open after it

    HashSet<nint> _wins = new(), _winsLive = new();
    static HashSet<nint> Snapshot() => Wins.All().Select(w => w.Hwnd).ToHashSet();

    // ------------------------------------------------------------ the work thread: events, in order, become steps

    void Work()
    {
        foreach (var e in _q.GetConsumingEnumerable())
        {
            Interlocked.Exchange(ref _busy, 1);
            try { Handle(e); }
            catch (Exception ex) { Diag.Log("auto: recorder: " + ex); }
            finally { if (_q.Count == 0) Interlocked.Exchange(ref _busy, 0); }
        }
        Interlocked.Exchange(ref _busy, 0);
    }

    sealed class Pending
    {
        public InEvent Down; public WinInfo Win = null!; public UiaNode? Node; public bool NodeLate; public Frame? Shot, Late; public double T;
    }

    Pending? _pending;
    bool _ignoreUp;
    double _lastStepT;
    (double T, int X, int Y, MouseButton B, nint Win)? _lastClick;
    readonly HashSet<int> _mods = new();
    bool _copied;

    void Handle(InEvent e)
    {
        double t = TimeOf(e);
        switch (e.Kind)
        {
            case InKind.RawMove:
                if (_macro != null && _macroCaptured) AddMacro(t, "mv", e.X, e.Y);
                break;
            case InKind.MouseDown:
                MouseDown(e, t);
                break;
            case InKind.MouseUp:
                MouseUp(e, t);
                break;
            case InKind.Wheel:
                Wheel(e, t);
                break;
            case InKind.KeyDown:
                KeyDown(e, t);
                break;
            case InKind.KeyUp:
                KeyUp(e, t);
                break;
        }
    }

    static bool OnIsland(int x, int y) => Wins.Ours(Root(WindowFromPoint(new POINT(x, y))));

    void MouseDown(InEvent e, double t)
    {
        if (OnIsland(e.X, e.Y)) { _ignoreUp = true; return; }
        _ignoreUp = false;
        // a game holding the pointer: a button is a trigger, not a click on something
        if (Captured() && !Blind) { StartMacro(t, captured: true); AddMacro(t, "md", (int)e.Button, 0); KeepBeatShot(t, (int)e.Button switch { 0 => 1, 1 => 2, _ => 4 }); return; }
        FlushKeys();
        var win = WinAt(e.X, e.Y);
        if (win == null) { _ignoreUp = true; return; }
        var p = new Pending { Down = e, Win = win, T = t };
        if (_hover is { } h && Math.Abs(h.X - e.X) <= 4 && Math.Abs(h.Y - e.Y) <= 4 && t - h.T < 4) p.Node = h.Node;
        else { p.Node = NodeAt(e.X, e.Y, 1200); p.NodeLate = true; }
        // his own icon by the clock (you are ending the lesson from its menu): not part of the job
        if (win.Class is "Shell_TrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland"
            && p.Node?.Name.StartsWith("Dynamic Island", StringComparison.OrdinalIgnoreCase) == true) { _ignoreUp = true; return; }
        var avoid = p.Node is { } n && Tight(n.Rect, e.X, e.Y) ? n.Rect : Around(e.X, e.Y, 88, 52);
        if (!Blind)
        {
            (p.Shot, p.Late) = Before(t, avoid, _lastStepT);
            p.Shot ??= Capture.Screen(MonitorAt(e.X, e.Y));
        }
        _pending = p;
    }

    void MouseUp(InEvent e, double t)
    {
        if (_macro != null && _macroCaptured) { AddMacro(t, "mu", (int)e.Button, 0); return; }
        if (_ignoreUp) { _ignoreUp = false; return; }
        if (_pending is not { } p) return;
        _pending = null;
        FinishExpect();
        int dx = e.X - p.Down.X, dy = e.Y - p.Down.Y;
        var step = new Step { Window = Sig(p.Win), WaitBefore = Math.Round(Math.Max(0, p.T - _lastStepT), 2) };
        step.Target = MakeTarget(p.Node, p.NodeLate, p.Win, p.Down.X, p.Down.Y, p.Shot, StepIndexForImage(), p.Late);
        if (dx * dx + dy * dy > 144)
        {
            // pressed in one place, let go in another
            step.Kind = StepKind.Drag;
            var endWin = WinAt(e.X, e.Y) ?? p.Win;
            var endShot = Blind ? null : Before(t, Around(e.X, e.Y, 88, 52), p.T).Pick ?? p.Shot;
            step.DragTo = MakeTarget(NodeAt(e.X, e.Y, 900), true, endWin, e.X, e.Y, endShot, StepIndexForImage() + "d");
        }
        else
        {
            step.Kind = p.Down.Button switch { MouseButton.Right => StepKind.RightClick, MouseButton.Middle => StepKind.MiddleClick, _ => StepKind.Click };
            // a second click at the same spot, quickly: that was a double click
            if (step.Kind == StepKind.Click && _lastClick is { } lc && lc.B == MouseButton.Left && lc.Win == p.Win.Hwnd
                && p.T - lc.T <= GetDoubleClickTime() / 1000.0 + 0.05 && Math.Abs(lc.X - p.Down.X) <= 5 && Math.Abs(lc.Y - p.Down.Y) <= 5
                && _skill.Steps.Count > 0 && _skill.Steps[^1].Kind == StepKind.Click)
            {
                _skill.Steps[^1].Kind = StepKind.DoubleClick;
                _skill.Steps[^1].Goal = Learner.Describe(_skill.Steps[^1]);
                _lastClick = null; _lastStepT = t;
                return;
            }
            _lastClick = (p.T, p.Down.X, p.Down.Y, p.Down.Button, p.Win.Hwnd);
        }
        Add(step, p.Down.X, p.Down.Y, t, p.Win, p.Shot);
    }

    void Wheel(InEvent e, double t)
    {
        if (_macro != null && _macroCaptured) { AddMacro(t, "wh", e.Delta, 0); return; }
        if (OnIsland(e.X, e.Y)) return;
        FlushKeys();
        bool side = e.Button == MouseButton.Right;
        var win = WinAt(e.X, e.Y);
        if (win == null) return;
        if (_skill.Steps.Count > 0 && _skill.Steps[^1] is { Kind: StepKind.Scroll } last && last.ScrollSideways == side && t - _lastStepT < 0.9 && last.Window.ExeName == win.ExeName)
        {
            last.Scroll += e.Delta / 120.0;
            last.Goal = Learner.Describe(last);
            _lastStepT = t;
            return;
        }
        FinishExpect();
        var step = new Step { Kind = StepKind.Scroll, Window = Sig(win), Scroll = e.Delta / 120.0, ScrollSideways = side, WaitBefore = Math.Round(Math.Max(0, t - _lastStepT), 2) };
        step.Target = MakeTarget(null, false, win, e.X, e.Y, null, "");
        Add(step, e.X, e.Y, t, win);
    }

    // ------------------------------------------------------------ keys: text, shortcuts, or (with no text box) a macro

    readonly StringBuilder _text = new();
    bool _textOpen, _secret;
    UiaNode? _field; WinInfo? _fieldWin; string _fieldStart = "";
    double _textStart, _lastKey;
    int _secretChars;
    readonly HashSet<int> _down = new();

    List<MacroEvent>? _macro;
    bool _macroCaptured;
    double _macroT0, _macroLast;
    WinInfo? _macroWin;

    /// <summary>What has the keyboard: a place to write (and is it a password box?), or not.</summary>
    (bool Text, UiaNode? Node) FocusKind(WinInfo? fg)
    {
        var f = Focus();
        bool text = f != null && (f.Type is 50004 /* Edit */ or 50030 /* Document */ or 50003 /* ComboBox */ || f.CanSetValue && f.Type is 50025 or 50026 or 50033
                    || f.Class.Contains("Edit", StringComparison.OrdinalIgnoreCase) || f.Class.Contains("Scintilla", StringComparison.OrdinalIgnoreCase));
        if (text) return (true, f);
        if (!Blind && Captured()) return (false, null);
        // nothing to ask: an ordinary window is assumed to take text, a full-screen one to be a game
        if (f == null) return (fg != null && !Fullscreen(fg.Hwnd), null);
        return (false, f);
    }

    void KeyDown(InEvent e, double t)
    {
        int vk = e.Vk;
        bool repeat = !_down.Add(vk);
        if (InputOut.IsModifier(vk))
        {
            _mods.Add(InputOut.Plain(vk));
            if (_macro != null && !repeat) AddMacro(t, "kd", e.Scan, e.Extended ? 1 : 0, vk);
            return;
        }
        var fg = Front();
        if (fg != null && Wins.Ours(fg.Hwnd)) return;            // typing into the island
        // ---- a macro is running, or should start
        if (_macro != null && t - _macroLast > 1.5 && _down.All(k => k == vk)) FlushKeys();   // (the keyboard was quiet: that performance is over)
        if (_macro != null)
        {
            if (!repeat) { AddMacro(t, "kd", e.Scan, e.Extended ? 1 : 0, vk); KeepBeatShot(t, vk); }
            return;
        }
        bool ctrl = _mods.Contains(InputOut.VK_CONTROL), alt = _mods.Contains(InputOut.VK_MENU), win = _mods.Contains(InputOut.VK_LWIN);
        if (!_textOpen)
        {
            var (isText, node) = FocusKind(fg);
            if (!isText && !(ctrl || alt || win))
            {
                // no text box has the keyboard: these are keys for the app itself (a game, a viewer, a list)
                FlushKeys(); FinishExpect();
                StartMacro(t, captured: !Blind && Captured());
                _macroWin = fg;
                foreach (int m in _mods) AddMacro(t, "kd", (int)MapVirtualKeyW((uint)m, 0), 0, m);
                AddMacro(t, "kd", e.Scan, e.Extended ? 1 : 0, vk);
                return;
            }
            _field = node; _fieldWin = fg; _secret = node?.Password == true; _fieldStart = node is { Password: false } ? node.Value : "";
        }
        // ---- a shortcut
        if ((ctrl || alt || win) && !(ctrl && alt && Printable(e, out _)))
        {
            if (repeat) return;
            // paste: what was on the clipboard is what gets typed (unless it was copied during this very lesson)
            if (ctrl && !alt && !win && vk == 'V' && !_copied && !_secret && ClipboardText() is { Length: > 0 and < 20000 } clip)
            {
                OpenText(t);
                _text.Append(clip.Replace("\r\n", "\n"));
                _lastKey = t;
                return;
            }
            if (ctrl && vk is 'C' or 'X') _copied = true;
            FlushKeys(); FinishExpect();
            var keys = new List<string>();
            if (ctrl) keys.Add("Ctrl"); if (alt) keys.Add("Alt"); if (_mods.Contains(InputOut.VK_SHIFT)) keys.Add("Shift"); if (win) keys.Add("Win");
            keys.Add(InputOut.KeyName(vk));
            AddKeys(keys, fg, t);
            return;
        }
        // ---- a character
        if (Printable(e, out string chars))
        {
            OpenText(t);
            if (_secret) _secretChars++; else _text.Append(chars);
            _lastKey = t;
            return;
        }
        // ---- an editing key
        if (vk == InputOut.VK_BACK && _textOpen && !_secret && _text.Length > 0) { _text.Length--; _lastKey = t; return; }
        if (vk == InputOut.VK_BACK && _textOpen && _secret) { _secretChars = Math.Max(0, _secretChars - 1); _lastKey = t; return; }
        FlushKeys(); FinishExpect();
        var single = new List<string>();
        if (_mods.Contains(InputOut.VK_SHIFT)) single.Add("Shift");
        single.Add(InputOut.KeyName(vk));
        AddKeys(single, fg, t);
    }

    void KeyUp(InEvent e, double t)
    {
        _down.Remove(e.Vk);
        if (InputOut.IsModifier(e.Vk)) _mods.Remove(InputOut.Plain(e.Vk));
        if (_macro != null) { AddMacro(t, "ku", e.Scan, e.Extended ? 1 : 0, e.Vk); _macroLast = t; }
    }

    void OpenText(double t)
    {
        if (_textOpen) return;
        _textOpen = true; _textStart = t; _text.Clear(); _secretChars = 0;
    }

    /// <summary>The character(s) a key press types, with the keyboard layout of the window being typed in ("" for none).</summary>
    unsafe bool Printable(InEvent e, out string chars)
    {
        chars = "";
        if (e.Vk is InputOut.VK_RETURN or InputOut.VK_TAB or InputOut.VK_ESCAPE or InputOut.VK_BACK) return false;
        byte* state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        if (_mods.Contains(InputOut.VK_SHIFT)) state[InputOut.VK_SHIFT] = 0x80;
        if (_mods.Contains(InputOut.VK_CONTROL)) state[InputOut.VK_CONTROL] = 0x80;
        if (_mods.Contains(InputOut.VK_MENU)) state[InputOut.VK_MENU] = 0x80;
        if ((GetKeyState(0x14) & 1) != 0) state[0x14] = 1;
        char* buf = stackalloc char[8];
        nint layout = Layout != 0 ? Layout : GetKeyboardLayout(GetWindowThreadProcessId(Front()?.Hwnd ?? GetForegroundWindow(), out _));
        int n = ToUnicodeEx((uint)e.Vk, (uint)e.Scan, state, buf, 8, 4 /* leave the keyboard's own state alone */, layout);
        if (n <= 0) return false;
        var s = new string(buf, 0, n);
        if (s.Any(char.IsControl)) return false;
        chars = s;
        return true;
    }

    void AddKeys(List<string> keys, WinInfo? fg, double t)
    {
        var step = new Step { Kind = StepKind.Keys, Keys = keys, Window = fg != null ? Sig(fg) : new WindowSig(), WaitBefore = Math.Round(Math.Max(0, t - _lastStepT), 2) };
        Add(step, _curX, _curY, t, fg);
    }

    void StartMacro(double t, bool captured)
    {
        if (_macro != null) { _macroCaptured |= captured; return; }
        FlushKeys(); FinishExpect();
        _macro = new List<MacroEvent>(); _macroCaptured = captured; _macroT0 = t; _macroLast = t;
        DropBeats();
        _macroWin ??= Front();
        // (the game as it was just before your first key: where the performance begins)
        lock (_seen)
        {
            _seen.Clear(); _seenGap = SceneGap; _seenNext = 0;
            if (!Blind && _macroWin is { } w && ScreenAt(t, w.Rect) is { } before)
            {
                _seen.Add(new Seen(0, before.Fit(SceneSize, out _), InputIn.PointerShown()));
                _seenNext = SceneGap;
            }
        }
    }

    // ------------------------------------------------------------ a performance in a game: what the game looked like while you played

    sealed record Seen(double T, Frame F, bool Pointer);
    readonly List<Seen> _seen = new();
    double _seenNext, _seenGap = SceneGap;
    const double SceneGap = 2.5;
    const int MaxScenes = 12, SceneSize = 640;

    /// <summary>
    /// The window as it was at a moment: the picture taken nearest to it, when there is one within half a second.
    /// (Not "the newest one from before it": while the pointer rests, as it does in a game, only the first and the newest
    /// picture of that rest are kept, and by the time a key is written down the newest is from after it. What is left
    /// from before can be seconds old: the menu you had already closed.)
    /// </summary>
    Frame? ScreenAt(double t, RECT win)
    {
        lock (_shots)
        {
            Shot? best = null;
            foreach (var s in _shots) if (best == null || Math.Abs(s.T - t) < Math.Abs(best.T - t)) best = s;
            return best == null || Math.Abs(best.T - t) > 0.5 ? null : Cut(best.F, win);
        }
    }

    static Frame? Cut(Frame screen, RECT win)
    {
        var pic = screen.Crop(win.Left - screen.X, win.Top - screen.Y, win.W, win.H);
        return pic.W < 40 || pic.H < 40 ? null : pic;
    }

    /// <summary>
    /// While you play in a game (raw keys and mouse are being written down), a small picture of the game every few
    /// seconds. Your keys alone say nothing about what they were for; the pictures do: Claude reads the aim from them,
    /// and a run can look whether it got there.
    /// </summary>
    void TakeScene(double now, Frame screen)
    {
        if (Blind) return;
        lock (_seen)
        {
            if (_macro == null || _macroWin is not { } win) return;
            double t = now - _macroT0;
            if (t < _seenNext) return;
            if (Cut(screen, win.Rect) is not { } pic) return;
            _seen.Add(new Seen(Math.Max(0, t), pic.Fit(SceneSize, out _), InputIn.PointerShown()));
            // (a long performance: every other picture goes, and they are taken half as often)
            if (_seen.Count > MaxScenes) { for (int k = _seen.Count - 2; k > 0; k -= 2) _seen.RemoveAt(k); _seenGap *= 2; }
            _seenNext = t + _seenGap;
        }
    }

    /// <summary>The performance is over: its pictures go with the step, and the last one is the game as it is now.</summary>
    void KeepScenes(Step step, WinInfo win)
    {
        List<Seen> all;
        lock (_seen) { all = _seen.ToList(); _seen.Clear(); }
        Shot? last;
        lock (_shots) last = _shots.Count > 0 ? _shots[^1] : null;
        if (last != null && last.T - _macroT0 > (all.Count > 0 ? all[^1].T : -1) + 0.25 && Cut(last.F, win.Rect) is { } after)
            all.Add(new Seen(Math.Round(last.T - _macroT0, 2), after.Fit(SceneSize, out _), InputIn.PointerShown()));
        if (all.Count < 2) return;
        try
        {
            for (int k = 0; k < all.Count; k++)
            {
                string file = $"{_skill.Steps.Count}m{k}.png";
                all[k].F.SavePng(Path.Combine(_skill.ImgFolder, file));
                step.Scenes.Add(new GameScene { T = Math.Round(all[k].T, 2), File = file, Pointer = all[k].Pointer });
            }
        }
        catch (Exception ex) { Diag.Log("auto: recorder scenes: " + ex.Message); step.Scenes.Clear(); }
    }

    readonly List<(double T, Frame F)> _small = new();
    readonly List<(double T, int Vk, Frame F)> _beatShots = new();
    readonly HashSet<int> _beatSkip = new();

    /// <summary>A key went down while you play in a game: the game as it was a moment before is kept with it.</summary>
    void KeepBeatShot(double t, int vk)
    {
        if (Blind || _macro == null) return;
        Frame? pic = null;
        lock (_small)
            for (int k = _small.Count - 1; k >= 0 && pic == null; k--)
                if (_small[k].T <= t + 0.02 && t - _small[k].T <= 0.8) pic = _small[k].F;
        if (pic == null) return;
        lock (_beatShots)
        {
            if (_beatSkip.Contains(vk)) return;
            _beatShots.Add((t, vk, pic));
            if (_beatShots.Count > 40)
            {
                // (a key pressed that often is a walking or a fighting key, not something done at a place)
                int most = _beatShots.GroupBy(b => b.Vk).OrderByDescending(g => g.Count()).First().Key;
                _beatShots.RemoveAll(b => b.Vk == most);
                _beatSkip.Add(most);
            }
        }
    }

    void DropBeats()
    {
        lock (_beatShots) { _beatShots.Clear(); _beatSkip.Clear(); }
        lock (_small) _small.Clear();
    }

    /// <summary>
    /// The performance is over: the presses that were not walking (the key you held longest is the walking key, and
    /// the keys that go with it on a keyboard step aside and back) go with the step, each with its picture. Nobody
    /// walked, or there were more such presses than a walk to a few things has (a fight): none are kept, and the
    /// performance is replayed as your hands played it.
    /// </summary>
    void KeepBeats(Step step, List<MacroEvent> m)
    {
        List<(double T, int Vk, Frame F)> all;
        lock (_beatShots) { all = _beatShots.ToList(); _beatShots.Clear(); _beatSkip.Clear(); }
        lock (_small) _small.Clear();
        if (all.Count == 0) return;
        var legs = Legs.From(m, []);
        if (legs.Walk.Count == 0) return;
        var walking = legs.Walk.Concat(legs.Side).Concat(legs.Back).ToHashSet();
        var beats = all.Where(b => !walking.Contains(b.Vk) && b.T >= _macroT0).ToList();
        if (beats.Count is 0 or > 12) return;
        try
        {
            for (int k = 0; k < beats.Count; k++)
            {
                double at = Math.Round(beats[k].T - _macroT0, 3);
                int vk = beats[k].Vk, button = vk == 1 ? 0 : vk == 2 ? 1 : 2;
                bool mouse = vk is 1 or 2 or 4;
                var up = m.FirstOrDefault(e => e.T > at - 0.005 && (mouse ? e.K == "mu" && e.A == button : e.K == "ku" && e.Vk == vk));
                string file = $"{_skill.Steps.Count}b{k}.png";
                beats[k].F.SavePng(Path.Combine(_skill.ImgFolder, file));
                step.Beats.Add(new GameBeat { T = at, Vk = vk, Held = up != null ? Math.Round(Math.Max(0, up.T - at), 3) : 0, File = file });
            }
        }
        catch (Exception ex) { Diag.Log("auto: recorder beats: " + ex.Message); step.Beats.Clear(); }
    }

    void AddMacro(double t, string kind, int a, int b, int vk = 0)
    {
        if (_macro == null) return;
        // (thousands of tiny mouse moves say no more than their sum)
        if (kind == "mv" && _macro.Count > 0 && _macro[^1] is { K: "mv" } last && t - _macroT0 - last.T < 0.008) { last.A += a; last.B += b; return; }
        _macro.Add(new MacroEvent { T = Math.Round(t - _macroT0, 4), K = kind, A = a, B = b, Vk = vk });
        _macroLast = t;
    }

    /// <summary>Ends whatever the keyboard was doing (a run of text, a macro) and writes it down as a step.</summary>
    void FlushKeys(bool final = false)
    {
        if (_textOpen)
        {
            _textOpen = false;
            var step = new Step { Kind = StepKind.Type, Window = _fieldWin != null ? Sig(_fieldWin) : new WindowSig(), WaitBefore = Math.Round(Math.Max(0, _textStart - _lastStepT), 2) };
            if (_secret) { step.Secret = true; step.Text = ""; }
            else
            {
                step.Text = _text.ToString();
                // what the box holds now is the truth (accents, another alphabet, the app's own completion), when it agrees with the keys
                if (_field != null && _fieldStart.Length == 0 && Uia.GetValue(_field, 700) is { Length: > 0 and < 20000 } now
                    && (step.Text.Length == 0 || now.Contains(step.Text, StringComparison.OrdinalIgnoreCase) || Uia.NameFit(now, step.Text) > 0.6))
                { step.Text = now; step.Whole = true; }
            }
            if (_field != null && _fieldWin != null && !_field.Rect.Empty)
                step.Target = MakeTarget(_field, false, _fieldWin, _field.Rect.Left + _field.Rect.W / 2, _field.Rect.Top + _field.Rect.H / 2, null, "");
            _text.Clear();
            // A click into a one-line box and then typing in it is one thing ("Type … in File name"): the typing step finds
            // the box and goes into it by itself. (In a page of text the click stays: where it landed is where the words go.)
            if ((step.Secret || step.Text.Length > 0) && step.Target is { } box && _field is { Type: 50004 } f && f.Rect.H <= 80
                && _skill.Steps.Count > 0 && _skill.Steps[^1] is { Kind: StepKind.Click, Target: { } clicked } click
                && _lastClick is { } lc && f.Rect.Contains(lc.X, lc.Y) && lc.Win == (_fieldWin?.Hwnd ?? 0)
                && clicked.Type == box.Type && clicked.Name == box.Name && clicked.Id == box.Id)
            {
                step.WaitBefore = Math.Round(click.WaitBefore + step.WaitBefore, 2);
                _skill.Steps.RemoveAt(_skill.Steps.Count - 1);
                _lastClick = null;
            }
            if (step.Secret || step.Text.Length > 0) Add(step, _field?.Rect.Left + 12 ?? _curX, _field?.Rect.Top + 12 ?? _curY, _lastKey, _fieldWin);
            _field = null; _fieldWin = null; _secret = false;
        }
        if (_macro != null)
        {
            var m = _macro; _macro = null;
            var win = _macroWin; _macroWin = null;
            // keys still held when the lesson ends are let go at the end of the macro
            foreach (int vk in _down.ToArray()) if (final) m.Add(new MacroEvent { T = Math.Round(_macroLast - _macroT0 + 0.02, 4), K = "ku", A = (int)MapVirtualKeyW((uint)vk, 0), B = InputOut.IsExtended(vk) ? 1 : 0, Vk = vk });
            if (m.Count == 0) return;
            var step = new Step { Window = win != null ? Sig(win) : new WindowSig(), WaitBefore = Math.Round(Math.Max(0, _macroT0 - _lastStepT), 2), Hardware = true };
            var downs = m.Where(x => x.K == "kd").ToList();
            bool onlyKeys = m.All(x => x.K is "kd" or "ku");
            double longest = Holds(m);
            if (onlyKeys && !_macroCaptured && longest < 0.35 && downs.Count(x => !InputOut.IsModifier(x.Vk)) == 1)
            {
                // one tap (with or without Shift): a key press, not a performance
                step.Kind = StepKind.Keys; step.Hardware = win != null && Fullscreen(win.Hwnd);
                step.Keys = downs.Where(x => InputOut.IsModifier(x.Vk)).Select(x => InputOut.KeyName(InputOut.Plain(x.Vk))).Distinct().Append(InputOut.KeyName(downs.First(x => !InputOut.IsModifier(x.Vk)).Vk)).ToList();
            }
            else { step.Kind = StepKind.Macro; step.Macro = m; step.Seconds = Math.Round(m[^1].T, 2); }
            if (step.Kind == StepKind.Macro && !Blind && win != null) KeepScenes(step, win);
            if (step.Kind == StepKind.Macro && !Blind && win != null && step.Scenes.Count >= 2) KeepBeats(step, m); else DropBeats();
            Add(step, _curX, _curY, _macroLast, win, null, _macroT0);
        }
    }

    /// <summary>The longest any key was held in a macro, in seconds.</summary>
    static double Holds(List<MacroEvent> m)
    {
        var at = new Dictionary<int, double>(); double longest = 0;
        foreach (var e in m)
        {
            if (e.K == "kd") at.TryAdd(e.A * 2 + e.B, e.T);
            else if (e.K == "ku" && at.Remove(e.A * 2 + e.B, out double t0)) longest = Math.Max(longest, e.T - t0);
        }
        return longest;
    }

    // ------------------------------------------------------------ writing a step down

    string StepIndexForImage() => _skill.Steps.Count.ToString();

    /// <summary>
    /// Writes a step down. <paramref name="win"/>: the window it happened in; <paramref name="shot"/>: the screen just
    /// before it; <paramref name="began"/>: when it began (a macro's first key), for the picture of the screen it started on.
    /// </summary>
    void Add(Step step, int x, int y, double t, WinInfo? win = null, Frame? shot = null, double began = -1)
    {
        step.Goal = Learner.Describe(step);
        step.Color = Skill.Colors[_skill.Steps.Count % Skill.Colors.Length];
        var verdict = Risk.Judge(Learner.RiskOf(step, taught: true));
        step.Risk = verdict.Level; step.RiskWhy = verdict.Why;
        // keys with nothing to aim at (a game): the screen they were pressed on is how he knows it is time
        if (!Blind && win != null && step.Kind is StepKind.Macro or StepKind.Keys && step.Target == null)
        {
            var (before, still) = ScreenBefore(began >= 0 ? began : t, win.Rect);
            if (before != null)
            {
                step.Screen = _skill.Steps.Count + "s.png"; step.ScreenStill = still;
                before.Fit(240, out _).SavePng(Path.Combine(_skill.ImgFolder, step.Screen));
            }
        }
        _skill.Steps.Add(step);
        _lastStepT = t;
        _wins = _winsLive.Count > 0 && !Blind ? new HashSet<nint>(_winsLive) : Snapshot();
        _stepHwnd = win?.Hwnd ?? 0;
        _stepTitle = _stepHwnd != 0 ? Title(_stepHwnd) : "";
        _stepShot = shot != null && win != null ? shot.Crop(win.Rect.Left - shot.X, win.Rect.Top - shot.Y, win.Rect.W, win.Rect.H) : null;
        _expectFor = step;
        try { StepAdded?.Invoke(step, x, y); } catch { }
    }

    /// <summary>The window as it was just before a moment, and whether the screen was standing still then.</summary>
    (Frame? Pic, bool Still) ScreenBefore(double t, RECT win)
    {
        lock (_shots)
        {
            Shot? a = null, b = null;
            foreach (var s in _shots) if (s.T <= t - 0.03) { b = a; a = s; }
            if (a == null) return (null, false);
            Frame Cut(Shot s) => s.F.Crop(win.Left - s.F.X, win.Top - s.F.Y, win.W, win.H);
            var pic = Cut(a);
            if (pic.W < 40 || pic.H < 40) return (null, false);
            return (pic, b != null && Vision.Changed(Cut(b), pic) < 0.01);
        }
    }

    Step? _expectFor;
    nint _stepHwnd;
    string _stepTitle = "";
    Frame? _stepShot;

    /// <summary>
    /// Just before the next thing happens (you waited for the app, then moved on): what did the last step bring about?
    /// A new window, its window gone, a new title, or a changed screen. That is the sign it worked, next time.
    /// </summary>
    void FinishExpect()
    {
        if (_expectFor is not { } step) return;
        _expectFor = null;
        if (step.Kind is StepKind.Scroll or StepKind.Macro) { step.Expect.Kind = "none"; return; }
        try
        {
            var now = Wins.All();
            var fresh = now.Where(w => !_wins.Contains(w.Hwnd) && !w.Minimized).ToList();
            var fg = Front();
            if ((fresh.FirstOrDefault(w => fg != null && w.Hwnd == fg.Hwnd) ?? fresh.FirstOrDefault()) is { } opened)
                step.Expect = new Expect { Kind = "window", Title = opened.Title, Class = opened.Class, ExeName = opened.ExeName };
            else if (_stepHwnd != 0 && !IsWindow(_stepHwnd)) step.Expect.Kind = "close";
            else if (_stepHwnd != 0 && Title(_stepHwnd) is var title && title != _stepTitle && title.Length > 0) step.Expect = new Expect { Kind = "title", Title = title };
            else if (_stepShot != null && _stepHwnd != 0 && !Blind)
            {
                GetWindowRect(_stepHwnd, out var r);
                var after = Capture.Screen(r);
                if (after != null && after.W == _stepShot.W && after.H == _stepShot.H && Vision.Changed(_stepShot, after) > 0.003) step.Expect.Kind = "change";
            }
        }
        catch { }
        _stepShot = null;
    }

    /// <summary>The shortcut that ended the lesson is not part of the job.</summary>
    static readonly string[] KillChord = ["Ctrl", "Alt", "End"];

    void DropStopChord()
    {
        if (_skill.Steps.Count == 0) return;
        var last = _skill.Steps[^1];
        // (the shortcut that ends a lesson, or the one that stops him whatever he is doing: neither is part of the job)
        if (last.Kind == StepKind.Keys && (last.Keys.SequenceEqual(StopChord, StringComparer.OrdinalIgnoreCase) || last.Keys.SequenceEqual(KillChord, StringComparer.OrdinalIgnoreCase)))
            _skill.Steps.RemoveAt(_skill.Steps.Count - 1);
    }

    public static WindowSig Sig(WinInfo w)
    {
        var s = new WindowSig { Exe = w.Exe, ExeName = w.ExeName, Class = w.Class, Title = w.Title, W = w.Rect.W, H = w.Rect.H, X = w.Rect.Left, Y = w.Rect.Top };
        try { s.AppId = Wins.AppIdOf(w); } catch { }
        if (w.IsBrowser) s.Url = Uia.BrowserUrl(w.Hwnd, 1200);
        return s;
    }

    static RECT Around(int x, int y, int w, int h) => new() { Left = x - w / 2, Top = y - h / 2, Right = x + w / 2, Bottom = y + h / 2 };

    /// <summary>The control is a thing of its own (a button, a field), not a whole pane that merely contains the point.</summary>
    static bool Tight(RECT r, int x, int y) => !r.Empty && r.Contains(x, y) && r.W is >= 8 and <= 460 && r.H is >= 8 and <= 150;

    /// <summary>Everything he remembers about the thing at (x, y): its name, its look, its place.</summary>
    Target MakeTarget(UiaNode? node, bool late, WinInfo win, int x, int y, Frame? shot, string imageName, Frame? newest = null)
    {
        var t = new Target();
        var wr = win.Rect;
        t.WinX = x - wr.Left; t.WinY = y - wr.Top;
        t.RelX = wr.W > 0 ? Math.Round((double)t.WinX / wr.W, 4) : 0.5; t.RelY = wr.H > 0 ? Math.Round((double)t.WinY / wr.H, 4) : 0.5;
        bool tight = node != null && Tight(node.Rect, x, y);
        if (node != null && (tight || node.Pressable || node.Type is 50004 or 50005 or 50007 or 50011 or 50019))
        {
            t.Name = node.Name.Length <= 120 ? node.Name : ""; t.Id = node.Id; t.Class = node.Class; t.Framework = node.Framework; t.Type = node.TypeName;
            t.Path = node.Path; t.Password = node.Password; t.W = node.Rect.W; t.H = node.Rect.H; t.NameLate = late;
            if (!node.Rect.Empty) { t.InX = Math.Round(Math.Clamp((double)(x - node.Rect.Left) / node.Rect.W, 0, 1), 3); t.InY = Math.Round(Math.Clamp((double)(y - node.Rect.Top) / node.Rect.H, 0, 1), 3); }
        }
        if (shot == null || imageName.Length == 0) return t;
        // its picture: the control itself when it is a tidy thing of its own, else a patch around the point
        var box = tight ? new RECT { Left = node!.Rect.Left - 2, Top = node.Rect.Top - 2, Right = node.Rect.Right + 2, Bottom = node.Rect.Bottom + 2 } : Around(x, y, 88, 52);
        var pic = shot.Crop(box.Left - shot.X, box.Top - shot.Y, box.W, box.H);
        // the older picture (taken before the pointer arrived) is only good if the thing was already there, looking the same but for a tint
        if (newest != null && newest != shot && pic.W >= 8 && pic.H >= 8)
        {
            var there = newest.Crop(box.Left - 6 - newest.X, box.Top - 6 - newest.Y, box.W + 12, box.H + 12);
            if (there.W < pic.W || there.H < pic.H || Vision.Find(there, pic, 0.7, null, allScales: false) == null)
            {
                shot = newest;
                pic = shot.Crop(box.Left - shot.X, box.Top - shot.Y, box.W, box.H);
            }
        }
        if (pic.W >= 8 && pic.H >= 8)
        {
            t.Image = imageName + ".png"; t.ImgDx = x - pic.X; t.ImgDy = y - pic.Y; t.Plain = Vision.Featureless(pic);
            pic.SavePng(Path.Combine(_skill.ImgFolder, t.Image));
        }
        var wide = Around(x, y, 380, 240);
        var ctx = shot.Crop(Math.Max(wide.Left, wr.Left) - shot.X, Math.Max(wide.Top, wr.Top) - shot.Y, Math.Min(wide.Right, wr.Right) - Math.Max(wide.Left, wr.Left), Math.Min(wide.Bottom, wr.Bottom) - Math.Max(wide.Top, wr.Top));
        if (ctx.W >= 40 && ctx.H >= 30) { t.Context = imageName + "c.png"; ctx.SavePng(Path.Combine(_skill.ImgFolder, t.Context)); }
        return t;
    }
}
