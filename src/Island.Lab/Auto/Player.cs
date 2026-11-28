using System.Diagnostics;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

public sealed class PlayOptions
{
    /// <summary>May send real mouse and keyboard input (false: only the app's own "press", for tests and silent runs).</summary>
    public bool Real = true;
    /// <summary>Prefers the app's own "press" where it has one: nothing moves on screen, and it works behind other windows.</summary>
    public bool Quiet = true;
    /// <summary>Tests: where real input is not allowed, press by window message instead.</summary>
    public bool Messages;
    public IBrain? Brain;
    /// <summary>Listens for the user taking the mouse or keyboard back.</summary>
    public InputIn? Watch;
    /// <summary>Texts for the steps that are "different each time", by name.</summary>
    public Dictionary<string, string> Inputs = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Scales how long he waits for things (tests run with less).</summary>
    public double Patience = 1;
    /// <summary>Tests: is this program one Windows will not let us touch (it runs as administrator, we do not)?</summary>
    public Func<uint, bool> AboveUs = Win32.AboveUs;
    /// <summary>You have this window (or a box of its own) in front: a key or a click of yours is in the app he is working in.</summary>
    public Func<nint, bool> UserIn = hwnd =>
    {
        nint fg = Win32.GetForegroundWindow();
        return hwnd != 0 && fg != 0 && (fg == hwnd || Win32.Root(fg) == hwnd || Win32.GetAncestor(fg, Win32.GA_ROOTOWNER) == hwnd);
    };
    /// <summary>After you take over, he goes on once the mouse and keyboard have been still this long.</summary>
    public double ResumeAfter = 4;
    /// <summary>How many times in a row (-1: what the skill says; 0: until stopped).</summary>
    public int Rounds = -1;
    /// <summary>Whether to note the run on the skill (last run, count).</summary>
    public bool Save = true;
    /// <summary>Starts an app that is not running (the program, its Store name, a page to open). Tests put their own in.</summary>
    public Func<WindowSig, string, bool> Launch = (sig, url) => Wins.Launch(sig.Exe, sig.AppId, url);
    /// <summary>Tests: never take the keyboard away from the window that has it.</summary>
    public bool NoFocus;
}

/// <summary>
/// Doing a skill. For each step: find its window and its target (waiting as long as it takes, starting the app if
/// need be), put the action before the risk gate, act, and check that what should happen did. Whatever does not fit
/// the lesson (a window in the way, a target that is nowhere) goes to the brain, one action at a time, each through
/// the same gate. You touching the mouse or keyboard pauses him; <see cref="Stop"/> ends the run at once. When a run
/// ends, however it ends, every key and button he was holding is let go.
/// </summary>
public sealed class Player
{
    readonly Skill _skill;
    readonly RunUi _ui;
    readonly PlayOptions _o;
    readonly CancellationTokenSource _cts = new();
    readonly HashSet<string> _lesson;
    RunLog _log = null!;
    int _step, _surprises, _surprisesAt, _brainMoves;
    volatile bool _userWaited;          // he is waiting for you (a question, a password): your input is expected

    public Player(Skill skill, RunUi ui, PlayOptions options)
    {
        _skill = skill; _ui = ui; _o = options;
        _lesson = Learner.Lesson(skill);
    }

    public bool Running { get; private set; }
    public RunLog? Log => _log;
    CancellationToken Ct => _cts.Token;

    /// <summary>Ends the run now (from any thread).</summary>
    public void Stop() { try { _cts.Cancel(); } catch { } }

    sealed class StopRun(string why, bool user = false) : Exception(why) { public readonly bool User = user; }

    readonly HashSet<uint> _reach = new();

    /// <summary>
    /// An app that runs as administrator while the island does not: Windows drops everything sent to it, silently. He
    /// would press, nothing would happen, and he would not know why. So he looks first, and says it.
    /// </summary>
    void Reach(WinInfo win, string app)
    {
        _workHwnd = win.Hwnd;
        if (!_reach.Add(win.Pid)) return;
        if (!_o.AboveUs(win.Pid)) return;
        _log.Write("out of reach: runs as administrator", new { win.Exe, win.Title });
        throw new StopRun($"{app} runs as administrator, and Windows does not let me press or type in it. Start the island as administrator too (right-click it, Run as administrator), then run this again.");
    }
    /// <summary>The ground moved under a step (you took over, a surprise was cleared): start that step again.</summary>
    sealed class Redo(bool yours = false) : Exception { public readonly bool Yours = yours; }

    enum Outcome { Resume, StepDone, Skip }

    // ================================================================ the run

    /// <summary>Does the skill. Blocks until it is done, failed or stopped: call it on a thread of its own.</summary>
    public RunResult Run()
    {
        var sw = Stopwatch.StartNew();
        _log = new RunLog(_skill);
        _log.Write("run", new { skill = _skill.Name, steps = _skill.Steps.Count, real = _o.Real, quiet = _o.Quiet, brain = _o.Brain?.Available == true });
        Running = true;
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        if (_o.Watch != null) _o.Watch.Event += OnInput;
        int rounds = _o.Rounds >= 0 ? _o.Rounds : Math.Max(0, _skill.Repeat), done = 0, total = _skill.Steps.Count;
        RunResult result;
        try
        {
            if (total == 0) throw new StopRun("This skill has no steps");
            for (int round = 0; rounds == 0 || round < rounds; round++)
            {
                _ui.Started(_skill, round, rounds);
                for (int i = 0; i < total; i++)
                {
                    _step = i;
                    var step = _skill.Steps[i];
                    _ui.StepStarted(i, step);
                    _log.Write("step", new { i, step.Kind, step.Goal });
                    bool ok = false; string note = "";
                    for (int tries = 0; ; )
                    {
                        try { Check(); ok = DoStep(i, step, out note); break; }
                        // (starting again because you had your hands on it is not a failure of the step: it never runs out)
                        catch (Redo r) when (r.Yours || tries < 6) { if (!r.Yours) tries++; _log.Write("again", new { i }); }
                    }
                    _log.Write(ok ? "done" : "skipped", new { i, note });
                    _ui.StepDone(i, step, ok, note);
                    if (ok) done++;
                }
            }
            result = new RunResult(true, "Done", done, total, _surprises, sw.Elapsed.TotalSeconds);
        }
        catch (StopRun s) { result = new RunResult(false, s.Message, done, total, _surprises, sw.Elapsed.TotalSeconds, _step, s.User); }
        catch (OperationCanceledException) { result = new RunResult(false, "Stopped", done, total, _surprises, sw.Elapsed.TotalSeconds, _step, true); }
        catch (AggregateException a) when (a.InnerException is OperationCanceledException) { result = new RunResult(false, "Stopped", done, total, _surprises, sw.Elapsed.TotalSeconds, _step, true); }
        catch (Exception ex) { Diag.Log("auto: run crashed: " + ex); result = new RunResult(false, "Something broke: " + ex.Message, done, total, _surprises, sw.Elapsed.TotalSeconds, _step); }
        finally
        {
            InputOut.ReleaseAll();
            SetThreadExecutionState(ES_CONTINUOUS);
            if (_o.Watch != null) _o.Watch.Event -= OnInput;
            Running = false;
        }
        _log.Write("end", new { result.Ok, result.Text, result.StepsDone, result.Surprises, seconds = Math.Round(result.Seconds, 1), brain = _o.Brain?.Calls ?? 0 });
        if (_o.Save)
        {
            try { _skill.Runs++; _skill.LastRun = DateTime.Now; _skill.LastResult = result.Ok ? result.Line : result.Text; SkillStore.Save(_skill); } catch { }
        }
        _ui.Finished(result);
        return result;
    }

    // ================================================================ you took over / the desktop is out of reach

    double _lastUser = -100, _lastStrong = -100, _moved, _movedAt = -100;
    int _mx = int.MinValue, _my;
    volatile bool _takeover;
    /// <summary>In this step he is using the real mouse or keyboard (or is about to): your hands must be off them.</summary>
    volatile bool _hands;
    /// <summary>He is acting on Claude's word in the middle of a step: a wait for you does not start the step again.</summary>
    bool _noRedo;
    /// <summary>The window he is working in.</summary>
    nint _workHwnd;
    string _tookBy = "";
    readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>
    /// What your hands do while he works. He only needs them off the mouse and keyboard when he is using those himself.
    /// While he presses through the app (nothing moves on the screen), a hand moving the mouse is nothing to him: you
    /// may watch, or work in another window. A key or a click of yours in the very window he is working in is
    /// different: you are using it, and he waits.
    /// </summary>
    void OnInput(InEvent e)
    {
        if (e.Ours || e.Kind == InKind.RawMove) return;
        double now = _clock.Elapsed.TotalSeconds;
        // (the click or the Enter that started the run is still on its way up, and the hand is leaving the mouse:
        //  that is not taking over. A new key or button going down is.)
        if (now < 0.9 && e.Kind is InKind.KeyUp or InKind.MouseUp or InKind.MouseMove) return;
        bool strong = e.Kind != InKind.MouseMove;
        if (!strong)
        {
            // (his own pointer corrections come back as plain moves: they land exactly where he aimed)
            if (GetCursorPos(out var at) && e.Injected && Math.Abs(at.X - e.X) <= 2 && Math.Abs(at.Y - e.Y) <= 2 && InputOut.AimedAt(e.X, e.Y)) return;
            // (one movement: what stops for half a second starts from nothing again, so a shaking desk or a hand
            //  resting on the mouse never adds up to "a hand on the mouse")
            if (now - _movedAt > 0.5) _moved = 0;
            _movedAt = now;
            if (_mx != int.MinValue) _moved += Math.Abs(e.X - _mx) + Math.Abs(e.Y - _my);
            _mx = e.X; _my = e.Y;
            if (_moved < 28) return;                       // a nudge of the desk is not a hand on the mouse
        }
        _moved = 0;
        _lastUser = now;
        if (strong) _lastStrong = now;
        if (_userWaited) return;
        bool mine = false;
        if (!_hands && strong) { try { mine = _o.UserIn(_workHwnd); } catch { } }
        if (_hands || mine)
        {
            if (!_takeover) _tookBy = (e.Kind is InKind.KeyDown or InKind.KeyUp ? "a key" : e.Kind == InKind.MouseMove ? "the mouse moved" : e.Kind == InKind.Wheel ? "the wheel" : "a mouse button")
                                      + (e.Injected ? " (sent by a program)" : "") + (_hands ? ", while he was using the mouse or keyboard" : ", in the window he is working in");
            _takeover = true;
        }
    }

    /// <summary>
    /// He is about to use the real mouse or keyboard. From here to the end of the step your hands must be off them:
    /// if they were on them a moment ago he waits for you first, and if you come back he lets go and starts the step
    /// again.
    /// </summary>
    void Hands()
    {
        _hands = true;
        if (!_userWaited && !_takeover && _clock.Elapsed.TotalSeconds - _lastUser < 0.7)
        {
            _tookBy = "your hand was on the mouse or keyboard as he reached for them";
            _takeover = true;
        }
        Check(redo: !_noRedo);
    }

    /// <summary>
    /// Called all the time while he works: stops when the run was stopped, waits while the screen is locked or Windows'
    /// own permission prompt is up, and waits while you are using the mouse or keyboard. <paramref name="redo"/>: after
    /// such a wait the step starts over (the screen may no longer be what he was looking at).
    /// </summary>
    void Check(bool redo = true)
    {
        Ct.ThrowIfCancellationRequested();
        bool waited = false;
        if (_o.Real && !DesktopReachable())
        {
            InputOut.ReleaseAll();
            _ui.Paused("The screen is locked, or Windows is asking for permission. I can't work there: I'm waiting.");
            _log.Write("waiting for the desktop");
            while (!DesktopReachable()) Sleep(700, check: false);
            _ui.Resumed(); waited = true;
        }
        bool yours = false;
        if (_takeover)
        {
            InputOut.ReleaseAll();
            _ui.Paused("You took over. I'll go on when you stop.");
            _log.Write("user took over", new { by = _tookBy });
            // After a key or a click of yours he waits the full time; after the mouse only moved, a moment is enough.
            // (And when he does not need the mouse at all, its moving does not keep him waiting.)
            while (true)
            {
                double now = _clock.Elapsed.TotalSeconds;
                bool still = now - _lastStrong >= _o.ResumeAfter && (!_hands || now - _lastUser >= Math.Min(_o.ResumeAfter, 1.5));
                if (still) break;
                Sleep(150, check: false);
            }
            _takeover = false; _moved = 0;
            _ui.Resumed(); waited = true; yours = true;
            _log.Write("going on");
        }
        if (waited && redo) throw new Redo(yours);
    }

    void Sleep(double ms, bool check = true)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            double left = ms - sw.Elapsed.TotalMilliseconds;
            if (left <= 0) break;
            if (Ct.WaitHandle.WaitOne((int)Math.Min(left, 60))) Ct.ThrowIfCancellationRequested();
            if (check && _takeover) Check();
        }
    }

    // ================================================================ one step

    bool DoStep(int i, Step step, out string note)
    {
        note = "";
        _hands = false; _noRedo = false;
        switch (step.Kind)
        {
            case StepKind.Click: case StepKind.DoubleClick: case StepKind.RightClick: case StepKind.MiddleClick: return DoClick(i, step, out note);
            case StepKind.Drag: return DoDrag(i, step, out note);
            case StepKind.Type: return DoType(i, step, out note);
            case StepKind.Keys: return DoKeys(i, step, out note);
            case StepKind.Scroll: return DoScroll(i, step, out note);
            case StepKind.Macro: return DoMacro(i, step, out note);
            case StepKind.Wait: Sleep(Math.Clamp(step.Seconds, 0, 3600) * 1000); return true;
            case StepKind.Goal: return DoGoal(i, step, out note);
        }
        return false;
    }

    /// <summary>Where a search ended: the window and the spot, or "already done", or "leave it".</summary>
    sealed record Sought(WinInfo? Win, Spot? Spot, bool Done = false, bool Skip = false);

    double PatienceFor(Step step, int i) => Math.Clamp(Math.Max(8, step.WaitBefore * 3 + 6) + (i == 0 ? 4 : 0), 8, 150) * _o.Patience;

    /// <summary>
    /// Finds the step's window and, in it, its target, however long that takes within his patience: starts the app when
    /// it is not running, restores it, waits for a frozen app, deals with whatever stands in front, waits for a greyed-out
    /// button to wake up. When patience runs out the brain is asked.
    /// </summary>
    Sought Seek(int i, Step step, Target? t)
    {
        double patience = PatienceFor(step, i);
        var sw = Stopwatch.StartNew();
        bool launched = false, patient = false, toldWaiting = false;
        int lost = 0;
        double blockerSince = -1; nint blockerSeen = 0;
        string app = step.Window.AppName.Length > 0 ? step.Window.AppName : "the app";
        while (true)
        {
            Check();
            var all = Wins.All();
            var hit = step.Window.IsBrowser && step.Window.Site.Length > 0 ? BrowserWindow(step, all) : Finder.Window(step.Window, all);
            double el = sw.Elapsed.TotalSeconds;
            if (hit == null)
            {
                if (!launched && (i == 0 || el > 1.2 * _o.Patience))
                {
                    launched = true;
                    string url = step.Window.IsBrowser ? FirstUrl(step) : "";
                    if (_o.Launch(step.Window, url))
                    {
                        _ui.Status($"Opening {app}…"); _log.Write("launch", new { step.Window.ExeName, url });
                        patience += 30 * _o.Patience;
                    }
                }
                if (el > patience)
                {
                    if (step.Optional) return new Sought(null, null, Skip: true);
                    switch (Surprise(i, step, "lost", $"{app} has no window I can find.", null))
                    {
                        case Outcome.StepDone: return new Sought(null, null, Done: true);
                        case Outcome.Skip: return new Sought(null, null, Skip: true);
                    }
                    if (++lost >= 2) throw new StopRun($"I could not find {app}");
                    sw.Restart(); patience = 10 * _o.Patience;
                }
                Sleep(300);
                continue;
            }
            var win = hit.Win;
            Reach(win, app);
            if (win.Minimized) { ShowWindowAsync(win.Hwnd, SW_RESTORE); Sleep(280); continue; }
            if (!Wins.Responding(win.Hwnd))
            {
                if (!toldWaiting) { toldWaiting = true; _ui.Status($"{app} is not answering. Waiting…", true); _log.Write("app not responding"); }
                if (el > Math.Max(patience, 25 * _o.Patience))
                {
                    if (Surprise(i, step, "lost", $"{app} has stopped answering.", win) is Outcome.StepDone) return new Sought(win, null, Done: true);
                    if (++lost >= 2) throw new StopRun($"{app} stopped answering");
                    sw.Restart();
                }
                Sleep(400);
                continue;
            }
            // ---- something of the app's own stands in front that the lesson never showed
            if (Finder.Blocker(win, _skill, i, all) is { } blocker)
            {
                if (blockerSeen != blocker.Hwnd) { blockerSeen = blocker.Hwnd; blockerSince = el; }
                // (a splash or a "working…" box often goes away by itself: give it a moment before treating it as news)
                if (el - blockerSince < 0.8) { Sleep(160); continue; }
                switch (Surprise(i, step, "blocked", $"A window I was not shown is in front: “{Learner.Short(blocker.Title.Length > 0 ? blocker.Title : blocker.Class, 50)}”.", blocker))
                {
                    case Outcome.StepDone: return new Sought(win, null, Done: true);
                    case Outcome.Skip: return new Sought(win, null, Skip: true);
                }
                sw.Restart(); blockerSeen = 0;
                continue;
            }
            // the same app, but not yet the window that was taught (its dialog is still opening): wait a little for the real one
            if (!hit.Exact && el < patience * 0.35) { Sleep(180); continue; }
            if (t == null) return new Sought(win, null);

            var spot = Finder.Locate(_skill, t, win, step.Window, patient);
            if (spot is { Good: true })
            {
                if (spot.Node is { Enabled: false })
                {
                    // greyed out: it will wake up, or it will not
                    if (!toldWaiting) { toldWaiting = true; _ui.Status($"“{Learner.Short(t.Label, 28)}” is not ready yet. Waiting…"); }
                }
                else if (spot.Node != null) return new Sought(win, spot);
                else
                {
                    // found by its look: is it standing still? (an animation moves things from under the pointer)
                    Sleep(100);
                    var again = Finder.Locate(_skill, t, win, step.Window, patient);
                    if (again is { Good: true } && Math.Abs(again.X - spot.X) <= 6 && Math.Abs(again.Y - spot.Y) <= 6) return new Sought(win, again);
                    continue;
                }
            }
            if (!patient && el > Math.Min(2.5, patience * 0.3)) { patient = true; Uia.WakeChromium(win.Hwnd); }
            if (el > patience)
            {
                if (step.Optional) return new Sought(win, null, Skip: true);
                string what = t.Label.Length > 0 ? $"“{Learner.Short(t.Label, 30)}”" : "what I was shown";
                string detail = spot?.Node is { Enabled: false } ? $"{what} stays greyed out in {app}." : $"I can't find {what} in {app}.";
                switch (Surprise(i, step, "lost", detail, win, t))
                {
                    case Outcome.StepDone: return new Sought(win, null, Done: true);
                    case Outcome.Skip: return new Sought(win, null, Skip: true);
                }
                if (++lost >= 2) throw new StopRun(detail);
                sw.Restart(); patience = 10 * _o.Patience; toldWaiting = false;
            }
            Sleep(spot == null ? 260 : 170);
        }
    }

    // ---- browsers: the right site, in whichever window or tab it is

    static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "";

    /// <summary>The page the lesson starts on for this step's site (to open it when no tab shows it).</summary>
    string FirstUrl(Step step)
    {
        string site = step.Window.Site;
        var first = _skill.Steps.FirstOrDefault(s => s.Window.Site == site && s.Window.Url.Length > 0);
        return first?.Window.Url ?? step.Window.Url;
    }

    readonly Dictionary<nint, (string Url, double At)> _urls = new();

    string UrlOf(nint hwnd)
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (_urls.TryGetValue(hwnd, out var c) && now - c.At < 1.0) return c.Url;
        string url = Uia.BrowserUrl(hwnd, 1500);
        _urls[hwnd] = (url, now);
        return url;
    }

    Finder.WinHit? BrowserWindow(Step step, List<WinInfo> all)
    {
        string site = step.Window.Site;
        var browsers = all.Where(w => w.ExeName.Equals(step.Window.ExeName, StringComparison.OrdinalIgnoreCase) && w.Class == step.Window.Class).ToList();
        if (browsers.Count == 0) browsers = all.Where(w => w.IsBrowser && w.Class.StartsWith("Chrome_WidgetWin", StringComparison.Ordinal) || w.ExeName == step.Window.ExeName).ToList();
        foreach (var w in browsers)
        {
            string url = UrlOf(w.Hwnd);
            if (url.Length == 0 || HostOf(url) == site) return new Finder.WinHit(w, url.Length > 0 || Wins.TitleFit(w.Title, step.Window.Title) > 0.4, 1);
        }
        return null;        // the browser is open on something else: the site is opened in a new tab (see Seek's launch)
    }

    bool Outside(WinInfo? win, string url = "")
    {
        if (win == null) return false;
        if (win.IsBrowser)
        {
            string host = HostOf(url.Length > 0 ? url : UrlOf(win.Hwnd));
            return host.Length > 0 ? !_lesson.Contains(host) : !_lesson.Contains(win.ExeName) && !_skill.Steps.Any(s => s.Window.ExeName == win.ExeName);
        }
        return !_lesson.Contains(win.ExeName);
    }

    // ================================================================ the risk gate

    /// <summary>Puts an action before the gate. True: go. False: you said skip. Stop ends the run.</summary>
    bool Gate(int i, Step? step, RiskInput input, WinInfo? win, string? brainWhy = null)
    {
        // "OK", "Continue", Enter: the words on the screen decide what that means
        if (win != null && input.Context.Length == 0 && Risk.NeedsContext(input)) input.Context = Uia.Words(win.Hwnd, 2500, 2500);
        var verdict = Risk.Judge(input);
        if (!verdict.Ask && step is { Risk: RiskLevel.Approve } && input.Taught) verdict = new RiskVerdict(RiskLevel.Approve, "the lesson", step.RiskWhy.Length > 0 ? step.RiskWhy : "This step was marked as important");
        if (!verdict.Ask && brainWhy != null) verdict = new RiskVerdict(RiskLevel.Approve, "his own judgment", brainWhy.Length > 0 ? brainWhy : "I am not sure about this one");
        if (!verdict.Ask) return true;
        if (step is { Allowed: true } && input.Taught) { _log.Write("allowed before", new { i, verdict.Why }); return true; }
        _log.Write("asking", new { i, verdict.Area, verdict.Why, input.Label });
        string[] options = input.Taught && step != null ? ["Allow once", "Always for this skill", "Skip", "Stop"] : ["Allow once", "Skip", "Stop"];
        string answer = AskUser(new AskCard(verdict.Why, verdict.Area.Length > 0 ? $"I ask before anything about {verdict.Area}." : "", verdict.Area, options, i));
        _log.Write("answer", new { i, answer });
        switch (answer)
        {
            case "Allow once": return true;
            case "Always for this skill":
                if (step != null) { step.Allowed = true; try { SkillStore.Save(_skill); } catch { } }
                return true;
            case "Skip": return false;
            default: throw new StopRun("You stopped it", user: true);
        }
    }

    string AskUser(AskCard card)
    {
        InputOut.ReleaseAll();
        _userWaited = true;
        // (while he waits for you the PC may sleep: nothing is lost, he goes on when you answer)
        SetThreadExecutionState(ES_CONTINUOUS);
        try
        {
            var task = _ui.Ask(card, Ct);
            task.Wait(Ct);
            return task.Result ?? "Stop";
        }
        catch (AggregateException a) when (a.InnerException is OperationCanceledException) { throw new OperationCanceledException(); }
        finally
        {
            SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
            _userWaited = false; _takeover = false; _moved = 0;
        }
    }

    // ================================================================ acting

    sealed record BeforeAct(HashSet<nint> Wins, nint Hwnd, string Title, Frame? Pic);

    BeforeAct Note(WinInfo win, Step step) =>
        new(Wins.All().Select(w => w.Hwnd).ToHashSet(), win.Hwnd, Title(win.Hwnd), step.Expect.Kind == "change" ? Capture.Window(win.Hwnd) : null);

    /// <summary>Waits for what the step brought about when it was taught. False: it did not happen (which is noted, not fatal: the next step is the real judge).</summary>
    bool Effect(Step step, BeforeAct b, int i = -1, WinInfo? win = null)
    {
        double limit = step.Expect.Kind switch { "window" => 6, "close" => 5, "title" => 4, "change" => 1.6, _ => 0 } * Math.Max(0.4, _o.Patience);
        if (limit == 0) { Sleep(140, check: false); return true; }
        var sw = Stopwatch.StartNew();
        nint asker = 0; double askerAt = 0; int turn = 0;
        while (sw.Elapsed.TotalSeconds < limit)
        {
            Ct.ThrowIfCancellationRequested();
            // A box that asks something ("already exists: Cancel / Keep both / Replace") has come up instead of what the
            // lesson showed: the effect will not come while it is there, so the rest of the wait is not sat out. (A box
            // with nothing to choose, "Saving…", is waited for as before: it usually goes by itself.)
            if (win != null && step.Expect.Kind is "close" or "title" && sw.Elapsed.TotalSeconds > 0.35 && turn++ % 2 == 0)
            {
                var blk = BlockerNow(i, step, win, b);
                if (blk == null || !Asks(blk)) asker = 0;
                else if (asker != blk.Hwnd) { asker = blk.Hwnd; askerAt = sw.Elapsed.TotalSeconds; }
                else if (sw.Elapsed.TotalSeconds - askerAt > 0.5) return false;
            }
            switch (step.Expect.Kind)
            {
                case "window": if (Wins.All().Any(w => !b.Wins.Contains(w.Hwnd) && !w.Minimized)) return true; break;
                case "close": if (!IsWindow(b.Hwnd) || !IsWindowVisible(b.Hwnd)) return true; break;
                case "title": if (Title(b.Hwnd) != b.Title || !IsWindow(b.Hwnd)) return true; break;
                case "change":
                    if (!IsWindow(b.Hwnd) || Wins.All().Any(w => !b.Wins.Contains(w.Hwnd))) return true;
                    if (b.Pic == null) return true;
                    if (Capture.Window(b.Hwnd) is { } now && (now.W != b.Pic.W || now.H != b.Pic.H || Vision.Changed(b.Pic, now) > 0.002)) return true;
                    break;
            }
            Sleep(90, check: false);
        }
        return false;
    }

    /// <summary>A window the lesson never showed that is in the way of this step, if there is one now.</summary>
    WinInfo? BlockerNow(int i, Step step, WinInfo win, BeforeAct before)
    {
        var all = Wins.All();
        WinInfo? blocker = IsWindow(win.Hwnd) && Wins.Describe(win.Hwnd) is { } now ? Finder.Blocker(now, _skill, i, all, step.Expect) : null;
        // (or a new window of the same app that nothing in the lesson accounts for)
        return blocker ?? all.FirstOrDefault(w => !before.Wins.Contains(w.Hwnd) && w.Pid == win.Pid && !w.Minimized && w.Owner != 0 && !Accounted(w, i, step));
    }

    readonly Dictionary<nint, bool> _asks = new();

    /// <summary>The window offers a choice (two buttons or more of its own): it is waiting for an answer, and will not go by itself.</summary>
    bool Asks(WinInfo w)
    {
        if (_asks.TryGetValue(w.Hwnd, out bool known)) return known;
        int buttons = 0;
        try
        {
            foreach (var l in Uia.Outline(w.Hwnd, 60, 700))
                if (l.Node.Type == 50000 && l.Node.Label is { Length: > 0 } name && name is not ("Close" or "Minimize" or "Maximize" or "Restore" or "Help")) buttons++;
        }
        catch { }
        return _asks[w.Hwnd] = buttons >= 2;
    }

    /// <summary>
    /// What a step brought about, and what it should not have: waits for the taught effect, and when it does not come
    /// (or this was the last step, with nobody after it to notice) looks for a window the lesson never showed that the
    /// step brought up ("already exists", "are you sure?"). That is dealt with now, not left on the screen.
    /// </summary>
    bool After(int i, Step step, WinInfo win, BeforeAct before)
    {
        bool effect = Effect(step, before, i, win);
        if (effect && i < _skill.Steps.Count - 1) return true;
        var sw = Stopwatch.StartNew();
        double limit = (effect ? 0.7 : 1.1) * Math.Clamp(_o.Patience, 0.5, 1.5), seenAt = -1;
        nint seen = 0;
        while (true)
        {
            Ct.ThrowIfCancellationRequested();
            var blocker = BlockerNow(i, step, win, before);
            double el = sw.Elapsed.TotalSeconds;
            if (blocker == null) { if (el > limit) return effect; Sleep(110, check: false); continue; }
            if (seen != blocker.Hwnd) { seen = blocker.Hwnd; seenAt = el; }
            if (el - seenAt < 0.5) { Sleep(110, check: false); continue; }           // (a "working…" box often goes by itself)
            string title = Learner.Short(blocker.Title.Length > 0 ? blocker.Title : blocker.Class, 50);
            Surprise(i, step, "blocked", $"After “{Learner.Short(step.Goal, 40)}”, a window I was not shown came up: “{title}”.", blocker);
            return Effect(step, before) || effect;
        }
    }

    /// <summary>The lesson itself explains this window: it is what the step opens, or what the next steps work in.</summary>
    bool Accounted(WinInfo w, int i, Step step)
    {
        if (step.Expect.Kind == "window" && step.Expect.Class == w.Class && Wins.TitleFit(step.Expect.Title, w.Title) >= 0.5) return true;
        for (int k = i; k < _skill.Steps.Count && k <= i + 3; k++)
        {
            var sig = _skill.Steps[k].Window;
            if (sig.Class == w.Class && Wins.TitleFit(sig.Title, w.Title) >= 0.5) return true;
        }
        return false;
    }

    /// <summary>A real click at a screen point, in the right window. False when real input is not allowed.</summary>
    bool RealClick(WinInfo win, int x, int y, MouseButton b = MouseButton.Left, int count = 1)
    {
        if (!_o.Real) return false;
        Hands();
        BringUp(win, x, y);
        InputOut.Click(x, y, b, count, -1, Ct);
        return true;
    }

    /// <summary>Makes sure the window is the one a click at (x, y) will land in.</summary>
    void BringUp(WinInfo win, int x = int.MinValue, int y = 0)
    {
        if (_o.NoFocus) return;
        nint fg = Root(GetForegroundWindow());
        // (a menu or a drop-down belongs to its app and is already in front: taking the keyboard from it would close it)
        bool own = fg == win.Hwnd || fg != 0 && PidOf(fg) == win.Pid && (win.Class is "#32768" or "DropDown" || GetWindow(win.Hwnd, GW_OWNER) != 0 || GetWindow(fg, GW_OWNER) == win.Hwnd);
        if (!own) { Wins.Focus(win.Hwnd); Sleep(120, check: false); }
        if (x == int.MinValue) return;
        nint at = Root(WindowFromPoint(new POINT(x, y)));
        if (at != win.Hwnd && at != 0 && PidOf(at) != win.Pid && !Wins.Ours(at))
        {
            // another app covers that point
            Wins.Focus(win.Hwnd); Sleep(160, check: false);
        }
    }

    /// <summary>Tests: a click sent to the window as a message (no pointer, no focus).</summary>
    bool MessageClick(int x, int y, MouseButton b, int count)
    {
        if (!_o.Messages) return false;
        nint h = WindowFromPoint(new POINT(x, y));
        if (h == 0) return false;
        var p = new POINT(x, y); ScreenToClient(h, ref p);
        nint l = (nint)((p.Y << 16) | (p.X & 0xFFFF));
        (uint down, uint up, nint key) = b switch { MouseButton.Right => (WM_RBUTTONDOWN, WM_RBUTTONUP, (nint)2), MouseButton.Middle => (WM_MBUTTONDOWN, WM_MBUTTONUP, (nint)0x10), _ => (WM_LBUTTONDOWN, WM_LBUTTONUP, (nint)1) };
        for (int n = 0; n < count; n++) { PostMessageW(h, down, key, l); PostMessageW(h, up, 0, l); if (n + 1 < count) Thread.Sleep(40); }
        return true;
    }

    bool Press(Step? step, WinInfo win, Spot spot, MouseButton b, int count, out string how)
    {
        bool quiet = _o.Quiet && _skill.Quiet && b == MouseButton.Left && count == 1 && spot.Node is { Pressable: true } && step?.Hardware != true;
        if (quiet && Uia.Press(spot.Node!)) { how = "pressed"; return true; }
        if (RealClick(win, spot.X, spot.Y, b, count)) { how = "clicked"; return true; }
        if (MessageClick(spot.X, spot.Y, b, count)) { how = "messaged"; return true; }
        how = "";
        return false;
    }

    bool DoClick(int i, Step step, out string note)
    {
        note = "";
        if (step.Target == null) throw new StopRun("This step has nothing to press");
        var sought = Seek(i, step, step.Target);
        if (sought.Done) { note = "already done"; return true; }
        if (sought.Skip) { note = "left out"; return false; }
        var (win, spot) = (sought.Win!, sought.Spot!);
        string label = spot.Node?.Label is { Length: > 0 } l ? l : step.Target.Label;
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win));
        input.Label = label; input.WindowTitle = win.Title; if (win.IsBrowser) input.Url = UrlOf(win.Hwnd);
        if (!Gate(i, step, input, win)) { note = "you said skip"; return false; }
        Check();
        try { _ui.Aim(i, step, spot, Ct).Wait(Ct); } catch (AggregateException a) when (a.InnerException is OperationCanceledException) { throw new OperationCanceledException(); }
        Check();
        var before = Note(win, step);
        _surprisesAt = _surprises;
        var (button, count) = step.Kind switch { StepKind.RightClick => (MouseButton.Right, 1), StepKind.MiddleClick => (MouseButton.Middle, 1), StepKind.DoubleClick => (MouseButton.Left, 2), _ => (MouseButton.Left, 1) };
        if (!Press(step, win, spot, button, count, out string how)) throw new StopRun("I am not allowed to use the mouse here, and this cannot be pressed without it");
        _ui.Pressed(i, step, spot.X, spot.Y);
        bool effect = After(i, step, win, before);
        if (!effect && how == "pressed" && _o.Real && step.Expect.Kind is "window" or "close" or "title" && _surprisesAt == _surprises)
        {
            // the app took the press and nothing came of it: once more, by hand
            Check(redo: false);
            if (RealClick(win, spot.X, spot.Y, button, count)) { how = "pressed, then clicked"; effect = After(i, step, win, before); }
        }
        note = $"{spot.How}, {how}" + (effect ? "" : ", no visible effect");
        return true;
    }

    bool DoDrag(int i, Step step, out string note)
    {
        note = "";
        if (step.Target == null || step.DragTo == null) throw new StopRun("This drag has no ends");
        var from = Seek(i, step, step.Target);
        if (from.Done) return true;
        if (from.Skip) return false;
        // where to let go: found the same way, in the same window (or wherever it now is)
        var endWin = from.Win!;
        var to = Finder.Locate(_skill, step.DragTo, endWin, step.Window, true);
        int tx, ty;
        if (to is { Good: true }) { tx = to.X; ty = to.Y; }
        else
        {
            // no landmark at the far end: the same move as taught, from where the thing is now
            var wr = endWin.Rect;
            tx = from.Spot!.X + (int)Math.Round((step.DragTo.RelX - step.Target.RelX) * wr.W); ty = from.Spot.Y + (int)Math.Round((step.DragTo.RelY - step.Target.RelY) * wr.H);
        }
        var input = Learner.RiskOf(step, taught: true, outside: Outside(endWin));
        if (!Gate(i, step, input, endWin)) return false;
        if (!_o.Real) throw new StopRun("A drag needs the real mouse");
        try { _ui.Aim(i, step, from.Spot!, Ct).Wait(Ct); } catch (AggregateException a) when (a.InnerException is OperationCanceledException) { throw new OperationCanceledException(); }
        Check();
        Hands();
        BringUp(endWin, from.Spot!.X, from.Spot.Y);
        var before = Note(endWin, step);
        InputOut.Drag(from.Spot.X, from.Spot.Y, tx, ty, MouseButton.Left, 480, Ct);
        _ui.Pressed(i, step, tx, ty);
        After(i, step, endWin, before);
        note = from.Spot.How + ", dragged";
        return true;
    }

    bool DoType(int i, Step step, out string note)
    {
        note = "";
        var target = step.Target is { HasName: true } ? step.Target : null;
        var sought = Seek(i, step, target);
        if (sought.Done) return true;
        if (sought.Skip) return false;
        var win = sought.Win!;
        var field = sought.Spot?.Node;
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win));
        input.Label = field?.Label ?? step.Target?.Label ?? ""; input.WindowTitle = win.Title;
        input.Password = step.Secret || field?.Password == true;

        // ---- a password: he never has it. You type it yourself, he waits, then goes on.
        if (step.Secret)
        {
            if (field != null) Focus(win, sought.Spot!);
            _log.Write("needs the user to type", new { i });
            string answer = AskUser(new AskCard("Type the password yourself", "I never keep or type passwords. Type it in the box, then tell me to go on.", "private things", ["Continue", "Skip", "Stop"], i, WantsText: true, Kind: "secret"));
            if (answer == "Stop") throw new StopRun("You stopped it", user: true);
            note = "typed by you";
            return answer == "Continue";
        }
        string text = step.Text;
        if (step.Param.Length > 0)
        {
            if (_o.Inputs.TryGetValue(step.Param, out var given)) text = given;
            // (nobody was asked this time, a run by the clock: what you gave the last time)
            else if (_skill.Inputs.FirstOrDefault(kv => string.Equals(kv.Key, step.Param, StringComparison.OrdinalIgnoreCase)) is { Key: not null } last) text = last.Value;
            // (a text that changes every time and was never given: what was taught is used, and said)
            else _log.Write("no input given, using the taught text", new { step.Param });
        }
        if (!Gate(i, step, input, win)) { note = "you said skip"; return false; }
        Check();
        if (sought.Spot != null) { try { _ui.Aim(i, step, sought.Spot, Ct).Wait(Ct); } catch (AggregateException a) when (a.InnerException is OperationCanceledException) { throw new OperationCanceledException(); } }
        Check();
        var before = Note(win, step);
        // ---- through the app itself, when the box takes it and the text is all there is to be in it
        if (_o.Quiet && _skill.Quiet && field is { CanSetValue: true, Password: false } && step.Whole && !step.Hardware && Uia.SetValue(field, text)) { note = "set"; After(i, step, win, before); return true; }
        if (_o.Real)
        {
            Hands();
            if (field != null) Focus(win, sought.Spot!); else BringUp(win);
            if (step.Whole && field != null && (Uia.GetValue(field, 600) ?? "").Length > 0) { InputOut.Chord([InputOut.VK_CONTROL], 'A'); Sleep(40, check: false); }
            if (step.Hardware) InputOut.TextAsKeys(text, true, 18, Ct); else InputOut.Text(text, text.Length > 400 ? 1 : 6, Ct);
            note = "typed";
        }
        else if (_o.Messages && field != null && field.Hwnd != 0) { SendMessageW(field.Hwnd, WM_SETTEXT, 0, text); note = "messaged"; }
        else if (field is { CanSetValue: true } && Uia.SetValue(field, text)) note = "set";
        else throw new StopRun("I am not allowed to use the keyboard here, and this box cannot be filled in without it");
        _ui.Pressed(i, step, sought.Spot?.X ?? win.Rect.Left + win.Rect.W / 2, sought.Spot?.Y ?? win.Rect.Top + win.Rect.H / 2);
        After(i, step, win, before);
        return true;
    }

    /// <summary>Puts the keyboard into a field: through the app when it can be done silently, else with a click.</summary>
    void Focus(WinInfo win, Spot spot)
    {
        var focused = Uia.Focused(600);
        if (focused != null && spot.Node != null && Math.Abs(focused.Rect.Left - spot.Node.Rect.Left) <= 2 && Math.Abs(focused.Rect.Top - spot.Node.Rect.Top) <= 2 && focused.Rect.W == spot.Node.Rect.W) { if (_o.Real) BringUp(win); return; }
        if (_o.Real) { RealClick(win, spot.X, spot.Y); Sleep(90, check: false); }
        else if (spot.Node != null) Uia.Focus(spot.Node);
    }

    /// <summary>Keys with nothing to aim at wait for the screen they were pressed on (a menu that takes its time to appear).</summary>
    void WaitForScreen(Step step, WinInfo win)
    {
        double wait = Math.Min(step.WaitBefore, 30) * Math.Min(1, _o.Patience);
        if (step.Screen.Length == 0 || _skill.Picture(step.Screen) is not { } want) { if (step.Kind == StepKind.Macro) Sleep(wait * 1000); return; }
        ulong hash = Vision.Hash(want);
        double limit = Math.Clamp(wait * 2 + 1.5, 1.5, 45);
        var sw = Stopwatch.StartNew();
        Frame? last = null;
        while (true)
        {
            Check();
            double el = sw.Elapsed.TotalSeconds;
            // (pictured the way it was when taught: the screen where the window is)
            var now = Capture.WindowAsShown(win.Hwnd)?.Fit(240, out _);
            if (now != null && Vision.HashDistance(Vision.Hash(now), hash) <= 6 && el >= Math.Min(wait, 0.3)) return;
            // it has settled on something else (another file name in the title, a clock): your own timing is what is left to go by
            bool still = now != null && last != null && Vision.Changed(last, now) < 0.004;
            if (el >= wait && (still || !step.ScreenStill)) return;
            if (el >= limit) return;
            last = now;
            Sleep(120);
        }
    }

    bool DoKeys(int i, Step step, out string note)
    {
        note = "";
        var sought = Seek(i, step, null);
        if (sought.Done) return true;
        if (sought.Skip) return false;
        var win = sought.Win!;
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win));
        input.WindowTitle = win.Title; if (win.IsBrowser) input.Url = UrlOf(win.Hwnd);
        if (!Gate(i, step, input, win)) { note = "you said skip"; return false; }
        if (_o.Real) BringUp(win);
        WaitForScreen(step, win);
        Check();
        var before = Note(win, step);
        var keys = step.Keys.Select(InputOut.KeyFromName).ToList();
        if (keys.Count == 0 || keys.Any(k => k == 0)) throw new StopRun($"I don't know the key in “{string.Join("+", step.Keys)}”");
        if (_o.Real)
        {
            Hands();
            BringUp(win);
            InputOut.Chord(keys.Take(keys.Count - 1).ToList(), keys[^1], step.Hardware || _skill.Game);
            note = "pressed";
        }
        else if (_o.Messages)
        {
            nint h = Uia.Focused(500)?.Hwnd is { } fh && fh != 0 && Root(fh) == win.Hwnd ? fh : win.Hwnd;
            PostMessageW(h, WM_KEYDOWN, keys[^1], 1); PostMessageW(h, WM_KEYUP, keys[^1], unchecked((nint)0xC0000001));
            note = "messaged";
        }
        else throw new StopRun("I am not allowed to use the keyboard here");
        _ui.Pressed(i, step, win.Rect.Left + win.Rect.W / 2, win.Rect.Top + win.Rect.H / 2);
        After(i, step, win, before);
        return true;
    }

    bool DoScroll(int i, Step step, out string note)
    {
        note = "";
        var sought = Seek(i, step, null);
        if (sought.Done) return true;
        if (sought.Skip) return false;
        var win = sought.Win!;
        var wr = win.Rect;
        int x = wr.Left + (int)((step.Target?.RelX ?? 0.5) * wr.W), y = wr.Top + (int)((step.Target?.RelY ?? 0.5) * wr.H);
        if (_o.Real)
        {
            Hands();
            BringUp(win, x, y);
            InputOut.MoveTo(x, y, -1, Ct);
            double left = step.Scroll;
            while (Math.Abs(left) > 0.01)
            {
                Check(redo: false);
                double n = Math.Abs(left) >= 1 ? Math.Sign(left) : left;
                InputOut.Wheel(n, step.ScrollSideways);
                left -= n;
                Sleep(35, check: false);
            }
        }
        else if (_o.Messages)
        {
            nint h = WindowFromPoint(new POINT(x, y));
            PostMessageW(h, step.ScrollSideways ? WM_MOUSEHWHEEL : WM_MOUSEWHEEL, (nint)((int)Math.Round(step.Scroll * 120) << 16), (nint)((y << 16) | (x & 0xFFFF)));
        }
        else throw new StopRun("Scrolling needs the real mouse");
        Sleep(180, check: false);
        note = "scrolled";
        return true;
    }

    bool DoMacro(int i, Step step, out string note)
    {
        note = "";
        if (step.Macro is not { Count: > 0 } macro) return true;
        var sought = Seek(i, step, null);
        if (sought.Done) return true;
        if (sought.Skip) return false;
        var win = sought.Win!;
        if (!_o.Real) throw new StopRun("Keys with timing need the real keyboard");
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win));
        if (!Gate(i, step, input, win)) return false;
        BringUp(win);
        WaitForScreen(step, win);
        Check();
        Hands();
        _ui.Pressed(i, step, win.Rect.Left + win.Rect.W / 2, win.Rect.Top + win.Rect.H / 2);
        try { PlayMacro(macro); }
        finally { InputOut.ReleaseAll(); }
        note = $"{macro.Count} inputs in {macro[^1].T:0.0} s";
        return true;
    }

    /// <summary>
    /// Replays raw input with the timing it was recorded with (to about a millisecond). If you touch the mouse or
    /// keyboard, everything is let go at once and the step starts again when you are done.
    /// </summary>
    void PlayMacro(List<MacroEvent> macro)
    {
        // (Windows' clock ticks every ~16 ms unless asked: a combo needs better than that)
        timeBeginPeriod(1);
        InputOut.Warm();
        // A game is running while this plays, and it takes every core it is given: at an ordinary priority one key in
        // forty came two clock ticks (31 ms) late. For the length of the performance this one thread goes above
        // everything that is not real-time; it sleeps between keys, so the game loses nothing to it.
        nint me = GetCurrentThread();
        int was = GetThreadPriority(me);
        SetThreadPriority(me, THREAD_PRIORITY_TIME_CRITICAL);
        using var timer = new FineTimer();
        // No garbage collection in the middle of a combo (one late key in a run of the whole test suite was 15 ms, a
        // collection's length): the heap is cleaned before the first key, and no collection is started while it plays,
        // for as long as what the island allocates meanwhile fits in the room set aside.
        bool held = false;
        try { GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false); held = GC.TryStartNoGCRegion(48L << 20); } catch { }
        try { PlayTimed(macro, timer); }
        finally
        {
            if (held) { try { if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion(); } catch { } }
            SetThreadPriority(me, was is > -16 and < 16 ? was : 0); timeEndPeriod(1);
        }
    }

    void PlayTimed(List<MacroEvent> macro, FineTimer timer)
    {
        var sw = Stopwatch.StartNew();
        foreach (var e in macro)
        {
            while (true)
            {
                double left = e.T - sw.Elapsed.TotalSeconds;
                if (left <= 0) break;
                // sleep for most of the wait (in slices, so a stop or your hand on the mouse is noticed), then watch the clock for the
                // last two milliseconds (a busy PC wakes a sleeper late; watching the clock does not depend on being woken)
                if (left > 0.003) { if (timer.Wait(Math.Min(0.04, left - 0.002), Ct.WaitHandle)) Ct.ThrowIfCancellationRequested(); }
                else Thread.SpinWait(30);
                if (_takeover) { InputOut.ReleaseAll(); Check(); }
            }
            switch (e.K)
            {
                case "kd": case "ku":
                    if (e.A != 0) InputOut.Scan((ushort)e.A, e.B != 0, e.K == "kd"); else if (e.Vk != 0) InputOut.Key(e.Vk, e.K == "kd");
                    break;
                case "md": case "mu": InputOut.Button((MouseButton)Math.Clamp(e.A, 0, 2), e.K == "md"); break;
                case "mv": InputOut.MoveRelative(e.A, e.B); break;
                case "wh": InputOut.Wheel(e.A / 120.0); break;
            }
        }
    }

    bool DoGoal(int i, Step step, out string note)
    {
        note = "";
        if (_o.Brain is not { Available: true }) throw new StopRun("This step is only words, and Claude is not available to do it");
        var hit = step.Window.ExeName.Length > 0 ? Finder.Window(step.Window) : null;
        var outcome = Surprise(i, step, "goal", step.Text, hit?.Win ?? Wins.Foreground());
        note = "done by thinking";
        return outcome != Outcome.Skip;
    }

    // ================================================================ surprises: what the lesson never showed

    /// <summary>
    /// Something does not fit the lesson. With the brain: it looks, and acts one move at a time until the way is clear
    /// (every move through the gate). Without it: the rules pick the answer that changes nothing, or you are asked.
    /// </summary>
    Outcome Surprise(int i, Step step, string situation, string detail, WinInfo? about, Target? wanted = null)
    {
        _surprises++;
        _log.Write("surprise", new { i, situation, detail });
        if (about != null) _ui.About(about.Rect);
        _ui.Surprise(detail);
        var brain = _o.Brain;
        if (brain is not { Available: true }) return ByRules(i, step, situation, detail, about);

        var history = new List<string>();
        var sw = Stopwatch.StartNew();
        for (int turn = 0; turn < 12; turn++)
        {
            Check(redo: false);
            if (_brainMoves >= 40) throw new StopRun("I needed to think too many times in this run: something is not right");
            if (sw.Elapsed.TotalSeconds > 240) throw new StopRun(detail + " I could not sort it out in time.");
            // ---- what he sees
            var all = Wins.All();
            WinInfo? win = about != null && IsWindow(about.Hwnd) && IsWindowVisible(about.Hwnd) ? Wins.Describe(about.Hwnd) : null;
            if (situation == "blocked" && win == null)
            {
                // the thing that was in the way is gone
                if (history.Count > 0) return Outcome.Resume;
                win = Wins.Foreground();
            }
            win ??= Finder.Window(step.Window, all)?.Win ?? Wins.Foreground();
            Frame? pic = win != null && !win.Minimized ? (situation == "blocked" ? Capture.Window(win.Hwnd) : Capture.WindowAsShown(win.Hwnd)) : Capture.Screen(MonitorAt(0, 0));
            if (pic == null || pic.Blank()) pic = Capture.Screen(win != null ? MonitorAt(win.Rect.Left + win.Rect.W / 2, win.Rect.Top + win.Rect.H / 2) : MonitorAt(0, 0));
            var small = pic?.Fit(1280, out _);
            var ask = new BrainAsk
            {
                Situation = situation, Detail = detail, Skill = _skill, StepIndex = i, Window = win, History = history,
                Url = win is { IsBrowser: true } ? UrlOf(win.Hwnd) : "", Picture = small, Scale = pic != null && small != null ? (double)small.W / pic.W : 1,
                Outline = win != null && !Fullscreen(win.Hwnd) ? Uia.Outline(win.Hwnd, 110, 4000) : new(),
                Wanted = wanted != null ? _skill.Picture(wanted.Context.Length > 0 ? wanted.Context : wanted.Image) : null,
            };
            if (small != null && pic != null) { small.X = pic.X; small.Y = pic.Y; }
            _ui.Status("Thinking…", true);
            _brainMoves++;
            var move = brain.Next(ask, Ct);
            Ct.ThrowIfCancellationRequested();
            if (move == null)
            {
                _log.Write("the brain did not answer");
                return history.Count == 0 ? ByRules(i, step, situation, detail, about) : throw new StopRun(detail + " Claude stopped answering.");
            }
            _log.Write("brain", new { turn, move.See, move.Action, move.Element, move.X, move.Y, move.Label, move.Risk, move.Why, text = move.Text.Length, pic = _log.Picture(small, "saw") });
            if (move.Say.Length > 0) _ui.Say(move.Say);
            switch (move.Action)
            {
                case "resume": return Outcome.Resume;
                case "step_done": return Outcome.StepDone;
                case "skip": return Outcome.Skip;
                case "fail": throw new StopRun(move.Why.Length > 0 ? move.Why : detail);
                case "wait":
                    Sleep(Math.Clamp(move.Seconds, 0.3, 30) * 1000);
                    history.Add($"waited {move.Seconds:0.#} s");
                    continue;
                case "ask":
                {
                    var options = move.Options.Count > 0 ? move.Options.Take(4).Append("Stop").Distinct().ToArray() : ["Yes", "No", "Stop"];
                    string answer = AskUser(new AskCard(move.Question.Length > 0 ? move.Question : detail, move.Why, "a choice", options, i, Kind: "choice"));
                    if (answer == "Stop") throw new StopRun("You stopped it", user: true);
                    history.Add($"asked the user “{move.Question}”: they answered “{answer}”");
                    continue;
                }
            }
            history.Add(Perform(i, move, ask, win));
            Sleep(650);
        }
        throw new StopRun(detail + " I tried, and could not get past it.");
    }

    /// <summary>Carries out one move of the brain's, after the gate. Returns what happened, for the next thought.</summary>
    string Perform(int i, BrainMove move, BrainAsk ask, WinInfo? win)
    {
        // ---- where: a named control (what Windows says it is counts, not what the brain says), or a point in the picture
        UiaNode? node = move.Element > 0 && move.Element <= ask.Outline.Count ? ask.Outline[move.Element - 1].Node : null;
        int x = int.MinValue, y = 0;
        if (node != null) { x = node.Rect.Left + node.Rect.W / 2; y = node.Rect.Top + node.Rect.H / 2; }
        else if (move.X >= 0 && move.Y >= 0 && ask.Picture != null)
        {
            x = ask.Picture.X + (int)Math.Round(move.X / ask.Scale); y = ask.Picture.Y + (int)Math.Round(move.Y / ask.Scale);
            node = Uia.At(x, y, 1200);
        }
        string label = node?.Label is { Length: > 0 } real ? real : move.Label;
        var kind = move.Action switch { "double_click" => StepKind.DoubleClick, "right_click" => StepKind.RightClick, "type" => StepKind.Type, "key" => StepKind.Keys, "scroll" => StepKind.Scroll, _ => StepKind.Click };
        var at = x != int.MinValue ? Wins.At(x, y) ?? win : win;
        var input = new RiskInput
        {
            Label = label, Kind = kind, Keys = move.Keys, WindowTitle = at?.Title ?? "", Url = at is { IsBrowser: true } ? UrlOf(at.Hwnd) : "",
            Context = string.Join(" | ", ask.Outline.Where(l => l.Node.Type == 50020).Select(l => l.Node.Name).Take(40)), Taught = false, Outside = Outside(at),
            Password = node?.Password == true,
        };
        if (kind == StepKind.Scroll) { }
        else if (!Gate(i, null, input, at, move.Risk.Equals("approve", StringComparison.OrdinalIgnoreCase) ? move.Why : null)) return $"the user said no to {move.Action} “{label}”";
        Check(redo: false);
        _noRedo = true;
        try
        {
        switch (move.Action)
        {
            case "click": case "double_click": case "right_click":
            {
                if (x == int.MinValue || at == null) return "that click had no place: give an element number or a point in the picture";
                var spot = new Spot(x, y, node?.Rect ?? default, 1, "brain", node, at.Hwnd);
                try { _ui.Aim(i, _skill.Steps[i], spot, Ct).Wait(Ct); } catch (AggregateException a) when (a.InnerException is OperationCanceledException) { throw new OperationCanceledException(); }
                var (b, n) = move.Action switch { "right_click" => (MouseButton.Right, 1), "double_click" => (MouseButton.Left, 2), _ => (MouseButton.Left, 1) };
                if (!Press(null, at, spot, b, n, out string how)) return "I am not allowed to use the mouse, and that cannot be pressed without it";
                _ui.Pressed(i, _skill.Steps[i], x, y);
                return $"{how} “{Learner.Short(label, 40)}”";
            }
            case "type":
            {
                if (input.Password) return "that is a password box: I do not type into those";
                if (node is { CanSetValue: true } && _o.Quiet && Uia.SetValue(node, move.Text)) return $"filled “{Learner.Short(label, 30)}” in";
                if (!_o.Real) return "I am not allowed to use the keyboard";
                Hands();
                if (x != int.MinValue && at != null) { RealClick(at, x, y); Sleep(120, check: false); } else if (at != null) BringUp(at);
                InputOut.Text(move.Text, 6, Ct);
                return $"typed {move.Text.Length} characters" + (label.Length > 0 ? $" in “{Learner.Short(label, 30)}”" : "");
            }
            case "key":
            {
                var keys = move.Keys.Select(InputOut.KeyFromName).ToList();
                if (keys.Count == 0 || keys.Any(k => k == 0)) return $"I don't know the key “{string.Join("+", move.Keys)}”";
                if (!_o.Real) return "I am not allowed to use the keyboard";
                Hands();
                if (at != null) BringUp(at);
                InputOut.Chord(keys.Take(keys.Count - 1).ToList(), keys[^1], _skill.Game);
                return "pressed " + string.Join("+", move.Keys);
            }
            case "scroll":
            {
                if (!_o.Real) return "I am not allowed to use the mouse";
                if (at == null) return "there is no window to scroll";
                if (x == int.MinValue) { x = at.Rect.Left + at.Rect.W / 2; y = at.Rect.Top + at.Rect.H / 2; }
                Hands();
                BringUp(at, x, y);
                InputOut.MoveTo(x, y, -1, Ct);
                double amount = Math.Clamp(move.Amount, -20, 20);
                for (int k = 0; k < Math.Abs((int)amount); k++) { InputOut.Wheel(Math.Sign(amount)); Sleep(35, check: false); }
                return $"scrolled {(amount > 0 ? "up" : "down")} {Math.Abs((int)amount)}";
            }
        }
        return $"“{move.Action}” is not something I can do";
        }
        finally { _noRedo = false; }
    }

    /// <summary>
    /// No brain to ask. A dialog with an answer that changes nothing ("Keep both", "Not now") gets that answer; a plain
    /// notice with one button gets it pressed; anything else is put to you, with the dialog's own buttons as the choices.
    /// </summary>
    Outcome ByRules(int i, Step step, string situation, string detail, WinInfo? about)
    {
        if (situation != "blocked" || about == null)
        {
            if (step.Optional) return Outcome.Skip;
            throw new StopRun(detail);
        }
        for (int round = 0; round < 3; round++)
        {
            if (!IsWindow(about.Hwnd) || !IsWindowVisible(about.Hwnd)) return Outcome.Resume;
            var lines = Uia.Outline(about.Hwnd, 60, 3000);
            var buttons = lines.Where(l => l.Node.Type is 50000 or 50005 or 50031 && l.Node.Label.Length > 0 && l.Node.Enabled && !IsCaption(l.Node)).Select(l => l.Node).ToList();
            string words = string.Join(" ", lines.Where(l => l.Node.Type == 50020).Select(l => l.Node.Name));
            _log.Write("dialog", new { about.Title, words = Learner.Short(words, 200), buttons = buttons.Select(b => b.Label).ToArray() });
            UiaNode? pick = null;
            string? safest = Risk.SafestOf(buttons.Select(b => b.Label));
            if (safest != null && Risk.SafeRank(safest) >= 3) pick = buttons.First(b => b.Label == safest);
            else if (buttons.Count == 1 && !Risk.Judge(new RiskInput { Label = buttons[0].Label, Kind = StepKind.Click, Context = words, WindowTitle = about.Title, Taught = false }).Ask) pick = buttons[0];
            if (pick == null)
            {
                if (buttons.Count == 0) throw new StopRun(detail);
                // his own rules cannot tell: your call, with the dialog's own answers
                string said = Learner.Short(words.Length > 0 ? words : about.Title, 90);
                var options = buttons.Select(b => b.Label).Distinct().Take(4).Append("Stop").ToArray();
                string answer = AskUser(new AskCard(said.Length > 0 ? said : detail, "I was not shown this. What should I answer?", "a choice", options, i, Kind: "choice"));
                if (answer == "Stop") throw new StopRun("You stopped it", user: true);
                pick = buttons.FirstOrDefault(b => b.Label == answer);
                if (pick == null) throw new StopRun(detail);
            }
            else
            {
                _ui.Say($"{pick.Label} is safe.");
                var verdict = new RiskInput { Label = pick.Label, Kind = StepKind.Click, Context = words, WindowTitle = about.Title, Taught = false };
                if (!Gate(i, null, verdict, about)) throw new StopRun(detail);
            }
            var spot = new Spot(pick.Rect.Left + pick.Rect.W / 2, pick.Rect.Top + pick.Rect.H / 2, pick.Rect, 1, "rules", pick, about.Hwnd);
            try { _ui.Aim(i, step, spot, Ct).Wait(Ct); } catch (AggregateException a) when (a.InnerException is OperationCanceledException) { throw new OperationCanceledException(); }
            if (!Press(null, about, spot, MouseButton.Left, 1, out _)) throw new StopRun(detail);
            _ui.Pressed(i, step, spot.X, spot.Y);
            _log.Write("answered the dialog", new { pick.Label });
            for (int w = 0; w < 25 && IsWindow(about.Hwnd) && IsWindowVisible(about.Hwnd); w++) Sleep(100);
        }
        return Outcome.Resume;
    }

    /// <summary>The close, minimise and maximise buttons of a title bar are not answers to a dialog.</summary>
    static bool IsCaption(UiaNode n) => n.Id is "Close" or "Minimize" or "Maximize" or "Restore" || n.Path.Count > 0 && n.Path[^1].Type == 50037;
}
