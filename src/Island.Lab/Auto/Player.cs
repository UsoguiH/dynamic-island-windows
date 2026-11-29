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
    /// <summary>Tests: what stands in for the game's window (the walker's eyes and hands), and for Claude pointing at things.</summary>
    public Func<WinInfo, ISeat>? Seat;
    public Func<Step, IGuide>? Guide;
    /// <summary>Listens for the user taking the mouse or keyboard back.</summary>
    public InputIn? Watch;
    /// <summary>Texts for the steps that are "different each time", by name.</summary>
    public Dictionary<string, string> Inputs = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Texts he wrote himself from what you asked for, by name: one for each time round (asked for three things, the
    /// job is done three times, each with its own). They come before <see cref="Inputs"/>.
    /// </summary>
    public Dictionary<string, List<string>> Each = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What he says as he sets off ("Wrote 3 prompts").</summary>
    public string Opening = "";
    /// <summary>Scales how long he waits for things (tests run with less).</summary>
    public double Patience = 1;
    /// <summary>Tests: is this program one Windows will not let us touch (it runs as administrator, we do not)?</summary>
    public Func<uint, bool> AboveUs = Win32.AboveUs;
    /// <summary>A click at this point is on the island itself (its stop and skip buttons, an answer): never "you took over".</summary>
    public Func<int, int, bool> OnIsland = (x, y) => Wins.Ours(Win32.Root(Win32.WindowFromPoint(new Win32.POINT(x, y))));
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
public sealed partial class Player
{
    readonly Skill _skill;
    readonly RunUi _ui;
    readonly PlayOptions _o;
    readonly CancellationTokenSource _cts = new();
    readonly HashSet<string> _lesson;
    RunLog _log = null!;
    int _step, _round, _surprises, _surprisesAt, _brainMoves;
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

    /// <summary>The step he is on (from 0).</summary>
    public int StepNow => _step;
    volatile int _skipStep = -1;
    /// <summary>The question to Claude that is out now, if any (a skip drops it).</summary>
    volatile CancellationTokenSource? _thinking;
    double _quietUntil;
    sealed class SkipNow : Exception;

    /// <summary>
    /// You said: leave this step, go on with the next (what it was for is already done, or is not wanted this time).
    /// He lets go of everything, and the step counts as skipped. A question to Claude that is still out is dropped.
    /// </summary>
    public void SkipStep()
    {
        _skipStep = _step;
        try { _thinking?.Cancel(); } catch { }
        // (the click or the keys that said so are yours, but they are not you taking over)
        _quietUntil = _clock.Elapsed.TotalSeconds + 0.8;
        _lastUser = _lastStrong = -100;
    }

    /// <summary>The skip you asked for, if it is for the step he is on: taken once.</summary>
    void TakeSkip()
    {
        int want = _skipStep;
        if (want < 0) return;
        _skipStep = -1;
        if (want != _step) return;                 // (it was for a step that has ended meanwhile)
        _takeover = false;
        InputOut.ReleaseAll();
        _log.Write("skip asked", new { i = _step });
        throw new SkipNow();
    }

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
        _log.Write("run", new { skill = _skill.Name, id = _skill.Id, steps = _skill.Steps.Count, real = _o.Real, quiet = _o.Quiet, brain = _o.Brain?.Available == true });
        Running = true;
        SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED);
        if (_o.Watch != null) _o.Watch.Event += OnInput;
        // (a step switched off in the dashboard is not part of the job: it is left out, and not counted)
        int count = _skill.Steps.Count;
        int rounds = _o.Rounds >= 0 ? _o.Rounds : Math.Max(0, _skill.Repeat), done = 0, total = _skill.Steps.Count(x => !x.Off);
        // (he wrote several texts, one for each thing you asked for: once round for each)
        if (rounds != 0 && _o.Each.Count > 0) rounds = Math.Max(rounds, _o.Each.Values.Max(l => l.Count));
        RunResult result;
        try
        {
            if (count == 0) throw new StopRun("This skill has no steps");
            if (total == 0) throw new StopRun("Every step of this one is switched off");
            for (int round = 0; rounds == 0 || round < rounds; round++)
            {
                _round = round;
                _ui.Started(_skill, round, rounds);
                if (round == 0 && _o.Opening.Length > 0) { _log.Write("opening", new { _o.Opening }); _ui.Say(_o.Opening); }
                for (int i = 0; i < count; i++)
                {
                    _step = i;
                    var step = _skill.Steps[i];
                    if (step.Off) { _log.Write("off", new { i }); _ui.StepDone(i, step, false, "switched off"); continue; }
                    _ui.StepStarted(i, step);
                    _log.Write("step", new { i, step.Kind, step.Goal });
                    bool ok = false; string note = "";
                    for (int tries = 0; ; )
                    {
                        try { Check(); ok = DoStep(i, step, out note); break; }
                        // (starting again because you had your hands on it is not a failure of the step: it never runs out)
                        catch (Redo r) when (r.Yours || tries < 6) { if (!r.Yours) tries++; _log.Write("again", new { i }); }
                        // (you said: leave this one)
                        catch (SkipNow) { ok = false; note = "you said skip"; break; }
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
        // (you have just told him to skip: that click, those keys and the hand going back are not a takeover)
        if (now < _quietUntil) return;
        // (a click on the island itself: its stop, its skip, an answer)
        if (e.Kind is InKind.MouseDown or InKind.MouseUp) { try { if (_o.OnIsland(e.X, e.Y)) return; } catch { } }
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
        TakeSkip();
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
                if (still || _skipStep >= 0) break;
                Sleep(150, check: false);
            }
            _takeover = false; _moved = 0;
            _ui.Resumed(); waited = true; yours = true;
            _log.Write("going on");
            TakeSkip();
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
            if (check && (_takeover || _skipStep >= 0)) Check();
        }
    }

    // ================================================================ one step

    static bool Taskbar(WindowSig w) => w.ExeName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && w.Class is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    /// <summary>
    /// A click on a taskbar button was only "go to that app". Its button is not hunted for: under a full-screen game
    /// the taskbar is not even there, and pressing the button of an app that is already in front would put it away.
    /// When the app the next steps happen in has a window, that window is brought to the front, or simply is there
    /// already. Only when the app is not running is the taught click done (a pinned app is started by it).
    /// </summary>
    bool Summon(int i, Step step, out string note)
    {
        note = "";
        if (!step.IsClick || !Taskbar(step.Window)) return false;
        var next = _skill.Steps.Skip(i + 1).FirstOrDefault(x => !x.Off && x.Window.ExeName.Length > 0 && !Taskbar(x.Window));
        if (next == null) return false;
        if (Finder.Window(next.Window, Wins.All())?.Win is not { } win) return false;
        Check();
        bool front = Root(GetForegroundWindow()) == win.Hwnd;
        if (!front) { _ui.Status($"Going to {(next.Window.AppName.Length > 0 ? next.Window.AppName : "the app")}"); BringUp(win); Sleep(250); }
        note = front ? "it is already in front" : "brought it to the front";
        return true;
    }

    bool DoStep(int i, Step step, out string note)
    {
        note = "";
        _hands = false; _noRedo = false;
        if (Summon(i, step, out note)) return true;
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
        Frame? stillPic = null; double stillSince = 0;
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
            // In a game (nothing has a name there, he goes by the look), a screen that stands still will not bring the
            // thing by itself: there is no point in waiting his patience out in front of a menu. He asks sooner.
            if (_skill.Game && t.Name.Length == 0 && el > 2.5 && el < patience && _o.Brain is { Available: true })
            {
                var seenNow = Capture.SmallWindow(win.Hwnd, 240);
                if (seenNow != null && stillPic != null && seenNow.W == stillPic.W && seenNow.H == stillPic.H && Vision.Changed(stillPic, seenNow) < 0.01)
                {
                    if (el - stillSince > 2.2) { _log.Write("still", new { i, seconds = Math.Round(el, 1) }); patience = el - 0.001; }
                }
                else { stillPic = seenNow; stillSince = el; }
            }
            if (!patient && el > Math.Min(2.5, patience * 0.3))
            {
                patient = true; Uia.WakeChromium(win.Hwnd);
                if (!toldWaiting) _ui.Status(t.Label.Length > 0 ? $"Looking for “{Learner.Short(t.Label, 28)}”…" : "Looking for what you showed me…", true);
            }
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
                sw.Restart(); patience = 10 * _o.Patience; toldWaiting = false; stillPic = null; stillSince = 0;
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

    /// <summary>
    /// Would acting on this control leave what the lesson showed? In a browser it is the page that counts: a site the
    /// lesson never went to. The browser's own frame (its tabs, its address bar, its buttons) is the same whatever
    /// page happens to be open, so a step on it, in a browser the lesson used, is never outside. (2026-11-29: he
    /// asked before pressing Chrome's "New Tab", the lesson's own first step, because another site was open in the
    /// tab.) When Windows cannot say where the control is, he asks as before.
    /// </summary>
    bool Outside(WinInfo? win, UiaNode? on)
    {
        if (!Outside(win)) return false;
        bool browser = win!.IsBrowser, ours = browser && _skill.Steps.Any(s => s.Window.ExeName.Equals(win.ExeName, StringComparison.OrdinalIgnoreCase));
        bool? inPage = ours && on != null ? Uia.InPage(on) : null;
        bool leaves = LeavesLesson(true, browser, ours, inPage);
        if (!leaves) _log.Write("the browser's own frame", new { on = on?.Label ?? "", kind = on?.TypeName ?? "" });
        return leaves;
    }

    /// <summary>The rule itself (see <see cref="Outside(WinInfo?, UiaNode?)"/>): the page is one the lesson never showed, and the control is not known to be the lesson's browser's own frame.</summary>
    internal static bool LeavesLesson(bool pageOutside, bool browser, bool lessonBrowser, bool? inPage) => pageOutside && !(browser && lessonBrowser && inPage == false);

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
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win, spot.Node));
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
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win, field));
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
            // (what he wrote himself from what you asked for: this round's)
            if (_o.Each.TryGetValue(step.Param, out var wrote) && wrote.Count > 0) text = wrote[_round % wrote.Count];
            else if (_o.Inputs.TryGetValue(step.Param, out var given)) text = given;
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
        // (keys go to whatever has the keyboard: the address bar is the browser's own, a box on a page is the page's)
        var input = Learner.RiskOf(step, taught: true, outside: Outside(win, Outside(win) ? Uia.FocusedIn(win.Hwnd) : null));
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
        // with pictures of the game from the lesson, and Claude to look with: it is played for what it was for
        if (step.Scenes.Count >= 2 && _o.Brain is { Available: true }) return PlayForGoal(i, step, win, macro, out note);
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
    /// The game shows now the screen it shows in a picture from the lesson: nearly every part of it is the same. (For
    /// screens that stand still, a menu. Not a fingerprint of rough shapes: a hazy menu and a hazy desert have the same
    /// one, and that sent a replay off from the wrong place.)
    /// </summary>
    static bool Alike(WinInfo win, Frame? pic)
    {
        if (pic == null) return false;
        var now = Capture.WindowAsShown(win.Hwnd);
        if (now == null || now.Blank()) return false;
        var a = now.Resize(160, 90); var b = pic.Resize(160, 90);
        return Vision.Changed(a, b) < 0.06 && Vision.HashDistance(Vision.Hash(a), Vision.Hash(b)) <= 6;
    }

    const int FilmSize = 640;

    /// <summary>
    /// What Claude is shown of a performance: the lesson's pictures (at most six, spread over it), and, after a replay,
    /// the same moments of the replay. The last screen alone says little (a menu looks like a menu): what happened on
    /// the way is what tells whether the replay did what the lesson did.
    /// </summary>
    List<(string, Frame)> FilmOf(Step step, Dictionary<int, Frame>? replay = null)
    {
        var film = new List<(string, Frame)>();
        int n = step.Scenes.Count;
        var picked = Learner.Spread(Enumerable.Range(0, n).ToList(), 6);
        foreach (int k in picked)
            if (_skill.Picture(step.Scenes[k].File) is { } pic)
                film.Add(($"the lesson, {(k == 0 ? "as the owner began" : k == n - 1 ? "when the owner had finished" : $"{step.Scenes[k].T:0.#} s in")}", pic));
        if (replay != null)
            lock (replay)
                foreach (int k in picked)
                    if (replay.TryGetValue(k, out var pic))
                        film.Add(($"the replay just now, {(k == 0 ? "as it began" : k == n - 1 ? "when it had finished" : $"{step.Scenes[k].T:0.#} s in")}", pic));
        return film;
    }

    /// <summary>
    /// A performance in a game (your keys and mouse, as you played them) is done for its aim, not for its keys.
    /// Before: is the game where it was when you began? The same picture: yes. Anything else: Claude looks, clears what
    /// is in the way, and when the game is somewhere else plays toward the aim itself. Then your hands are replayed,
    /// with someone watching for what would make them pointless (the game closing, another window, a menu coming up).
    /// After: Claude looks at the game next to the picture of how it ended in the lesson, and does what is missing.
    /// "Done" is only said when the screen shows it. Steps that follow each other at once in the same game are one
    /// flow of play: nothing is looked at between them (a look takes seconds, and the game does not wait).
    /// </summary>
    bool PlayForGoal(int i, Step step, WinInfo win, List<MacroEvent> macro, out string note)
    {
        note = "";
        var first = _skill.Picture(step.Scenes[0].File);
        // (no pointer on the screen as you began: the world, not a menu)
        bool world = !step.Scenes[0].Pointer;
        static bool Play(Step? s) => s is { Hardware: true, Kind: StepKind.Macro or StepKind.Keys };
        var before = _skill.Steps.Take(i).LastOrDefault(x => !x.Off);
        var after = _skill.Steps.Skip(i + 1).FirstOrDefault(x => !x.Off);
        bool flowsIn = Play(before) && step.WaitBefore < 2.5, flowsOn = Play(after) && after!.WaitBefore < 2.5;
        double own = Math.Min(step.WaitBefore, 6) * Math.Min(1, _o.Patience);

        // You went to things and used them, and the lesson has the prompt of each: he goes there himself, from
        // wherever the game is now (see ByPilot). When that is not his to do, or he could not: the old way below.
        if (ByPilot(i, step, win, macro, flowsOn, out note) is { } went) return went;

        if (flowsIn) Sleep(own * 1000);
        else
        {
            // A menu is the same screen or it is not, and that is seen at once (he waits for it as long as you waited
            // yourself). A world is never the same picture twice, and where you stand in it and which way you face
            // decide what your keys do: Claude looks, every time.
            var sw = Stopwatch.StartNew();
            bool there = false;
            if (world) Sleep(Math.Min(own, 1.5) * 1000);
            else while (!(there = Alike(win, first)) && sw.Elapsed.TotalSeconds < own + 0.6) Sleep(150);
            if (!there)
            {
                var o = Surprise(i, step, "perform_start", "", win, film: FilmOf(step), routine: true);
                if (o == Outcome.StepDone) { note = "done by thinking"; return true; }
                if (o == Outcome.Skip) return false;
            }
        }
        for (int round = 0; ; round++)
        {
            Check();
            if (!IsWindow(win.Hwnd)) throw new StopRun($"{(step.Window.AppName.Length > 0 ? step.Window.AppName : "The game")} closed");
            win = Wins.Describe(win.Hwnd) ?? win;
            BringUp(win);
            Hands();
            _ui.Pressed(i, step, win.Rect.Left + win.Rect.W / 2, win.Rect.Top + win.Rect.H / 2);
            string? broke;
            var seen = new Dictionary<int, Frame>();
            try { broke = PlayMacro(macro, Watch(step, win, seen)); }
            finally { InputOut.ReleaseAll(); }
            if (broke == null && flowsOn) { note = $"played, {macro[^1].T:0.0} s"; return true; }
            if (broke == null)
            {
                Sleep(600);                                      // (what came of it shows)
                if (Capture.SmallWindow(win.Hwnd, FilmSize) is { } end) lock (seen) seen[step.Scenes.Count - 1] = end;
            }
            else _log.Write("broke off", new { i, why = broke });
            var o = broke == null
                ? Surprise(i, step, "perform_check", "", win, film: FilmOf(step, seen), routine: true)
                : Surprise(i, step, "perform_broke", broke + ".", IsWindow(win.Hwnd) ? win : null, film: FilmOf(step));
            if (o == Outcome.StepDone) { note = broke == null && round == 0 ? "played, and looked: it worked" : "done, with thinking"; return true; }
            if (o == Outcome.Skip) return false;
            if (round >= 2) throw new StopRun($"I played “{step.Goal}” three times and it did not come out as in the lesson");
        }
    }

    /// <summary>
    /// What is watched while your hands are replayed blind. It answers with why the replay is pointless from now on,
    /// or null: the game's window is gone or has stopped answering, another app is in front, or a pointer is on the
    /// screen in a stretch you played without one (the world then, a menu or a message now).
    /// </summary>
    Func<string?> Watch(Step step, WinInfo win, Dictionary<int, Frame>? film = null)
    {
        var sw = Stopwatch.StartNew();
        double away = -1, hung = -1, shown = -1;
        var scenes = step.Scenes;
        int shot = 0;
        return () =>
        {
            double t = sw.Elapsed.TotalSeconds;
            // (a picture of the game at each moment the lesson has one: the film of the replay, for the look afterwards)
            if (film != null)
            {
                int due = -1;
                for (int k = shot; k < scenes.Count - 1 && scenes[k].T <= t + 0.08; k++) due = k;
                if (due >= 0)
                {
                    if (Capture.SmallWindow(win.Hwnd, FilmSize) is { } f) lock (film) film[due] = f;
                    shot = due + 1;
                }
            }
            if (!IsWindow(win.Hwnd)) return "the game's window closed in the middle of it";
            if (!IsHungAppWindow(win.Hwnd)) hung = -1; else if (hung < 0) hung = t; else if (t - hung > 8) return "the game stopped answering in the middle of it";
            if (_o.NoFocus) return null;
            nint fg = Root(GetForegroundWindow());
            bool other = fg != 0 && fg != win.Hwnd && !Wins.Ours(fg) && PidOf(fg) != win.Pid;
            if (!other) away = -1; else if (away < 0) away = t; else if (t - away > 0.6) return "another window came in front of the game in the middle of it";
            GameScene? a = null, b = null;
            foreach (var s in scenes) { if (s.T <= t) a = s; else { b = s; break; } }
            bool none = (a ?? b) is { Pointer: false } && (b ?? a) is { Pointer: false };
            if (!none || !InputIn.PointerShown()) shown = -1; else if (shown < 0) shown = t; else if (t - shown > 0.9) return "a menu or a message came up in the game in the middle of it";
            return null;
        };
    }

    /// <summary>
    /// Replays raw input with the timing it was recorded with (to about a millisecond). If you touch the mouse or
    /// keyboard, everything is let go at once and the step starts again when you are done.
    /// </summary>
    string? PlayMacro(List<MacroEvent> macro, Func<string?>? trip = null)
    {
        // (someone to watch while he plays without seeing: the answer is why to stop, or nothing)
        var wire = new Tripwire();
        if (trip != null)
            new Thread(() =>
            {
                while (!wire.Over)
                {
                    try { if (trip() is { } why) { wire.Why = why; return; } } catch { }
                    Thread.Sleep(150);
                }
            }) { IsBackground = true, Name = "auto-watch", Priority = ThreadPriority.BelowNormal }.Start();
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
        try { PlayTimed(macro, timer, wire); }
        finally
        {
            wire.Over = true;
            if (held) { try { if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion(); } catch { } }
            SetThreadPriority(me, was is > -16 and < 16 ? was : 0); timeEndPeriod(1);
        }
        return wire.Why;
    }

    sealed class Tripwire { public volatile string? Why; public volatile bool Over; }

    void PlayTimed(List<MacroEvent> macro, FineTimer timer, Tripwire wire)
    {
        var sw = Stopwatch.StartNew();
        foreach (var e in macro)
        {
            while (true)
            {
                if (wire.Why != null) { InputOut.ReleaseAll(); return; }
                double left = e.T - sw.Elapsed.TotalSeconds;
                if (left <= 0) break;
                // sleep for most of the wait (in slices, so a stop or your hand on the mouse is noticed), then watch the clock for the
                // last two milliseconds (a busy PC wakes a sleeper late; watching the clock does not depend on being woken)
                if (left > 0.003) { if (timer.Wait(Math.Min(0.04, left - 0.002), Ct.WaitHandle)) Ct.ThrowIfCancellationRequested(); }
                else Thread.SpinWait(30);
                if (_takeover || _skipStep >= 0) { InputOut.ReleaseAll(); Check(); }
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
    Outcome Surprise(int i, Step step, string situation, string detail, WinInfo? about, Target? wanted = null, List<(string, Frame)>? film = null, bool routine = false)
    {
        // (a look at the game before or after a performance is part of the step, not a surprise: it becomes one when Claude has to act)
        bool counted = !routine;
        if (counted) _surprises++;
        _log.Write(routine ? "look" : "surprise", new { i, situation, detail });
        if (!routine)
        {
            if (about != null) _ui.About(about.Rect);
            _ui.Surprise(detail);
        }
        var brain = _o.Brain;
        // playing in a game: more turns, and quicker ones (he moves in short pieces and looks again)
        bool play = _skill.Game && (step.Hardware || step.Kind is StepKind.Macro or StepKind.Goal);
        string exe = about?.ExeName is { Length: > 0 } named ? named : step.Window.ExeName;
        Outcome Alone() => situation switch { "perform_start" => Outcome.Resume, "perform_check" => Outcome.StepDone, _ => ByRules(i, step, situation, detail, about) };
        if (brain is not { Available: true }) return Alone();

        var history = new List<string>();
        var sw = Stopwatch.StartNew();
        int turns = play ? 40 : 12;
        for (int turn = 0; turn < turns; turn++)
        {
            Check(redo: false);
            if (_brainMoves >= (_skill.Game ? 240 : 40)) throw new StopRun("I needed to think too many times in this run: something is not right");
            if (sw.Elapsed.TotalSeconds > (play ? 600 : 240)) throw new StopRun((detail.Length > 0 ? detail + " " : "") + "I could not sort it out in time.");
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
                Outline = win != null && !play && !Fullscreen(win.Hwnd) ? Uia.Outline(win.Hwnd, 110, 4000) : new(),
                Wanted = wanted != null ? _skill.Picture(wanted.Context.Length > 0 ? wanted.Context : wanted.Image) : null,
                Film = turn == 0 && film != null ? film : new(),
                Notes = _skill.Game && exe.Length > 0 ? GameNotes.Of(exe) : new(),
            };
            if (small != null && pic != null) { small.X = pic.X; small.Y = pic.Y; }
            if (routine && history.Count == 0) _ui.Status("Looking at the game…"); else _ui.Status("Thinking…", true);
            _brainMoves++;
            BrainMove? move = null;
            using (var thinking = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                _thinking = thinking;
                try { if (_skipStep < 0) move = brain.Next(ask, thinking.Token); }
                catch (OperationCanceledException) when (!Ct.IsCancellationRequested) { }
                finally { _thinking = null; }
            }
            TakeSkip();
            Ct.ThrowIfCancellationRequested();
            if (move == null)
            {
                _log.Write("the brain did not answer");
                return history.Count == 0 ? Alone() : throw new StopRun((detail.Length > 0 ? detail + " " : "") + "Claude stopped answering.");
            }
            if (film is { Count: > 0 } && turn == 0) _log.Write("film", new { i, pictures = film.Select(f => new { what = f.Item1, pic = _log.Picture(f.Item2, "film") }).ToArray() });
            _log.Write("brain", new { turn, move.See, move.Action, move.Element, move.X, move.Y, move.Label, move.Risk, move.Why, text = move.Text.Length, pic = _log.Picture(small, "saw") });
            if (move.Say.Length > 0) _ui.Say(move.Say);
            if (_skill.Game && move.Note.Length > 0 && exe.Length > 0 && GameNotes.Add(exe, move.Note)) _log.Write("noted", new { move.Note });
            if (!counted && move.Action is not ("step_done" or "resume" or "wait")) { counted = true; _surprises++; }
            switch (move.Action)
            {
                case "resume": return Outcome.Resume;
                case "step_done": return Outcome.StepDone;
                case "skip": return Outcome.Skip;
                case "fail": throw new StopRun(move.Why.Length > 0 ? move.Why : detail.Length > 0 ? detail : $"I could not do “{step.Goal}”");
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
            // (in a game: the rest of a short run of moves, one after the other, before the next look)
            foreach (var next in move.Then.Take(5))
            {
                if (!play) { history.Add("\"then\" is only for games"); break; }
                bool aimed = next.Action is "click" or "right_click" && next.X < 0 && next.Element <= 0;
                if (next.Action is not ("hold" or "look" or "key" or "wait") && !aimed) { history.Add($"“{next.Action}” cannot come in \"then\": look again first"); break; }
                Check(redo: false);
                if (next.Action == "wait") { double secs = Math.Clamp(next.Seconds, 0.1, 10); Sleep(secs * 1000); history.Add($"waited {secs:0.#} s"); continue; }
                history.Add(Perform(i, next, ask, win));
            }
            Sleep(play ? 300 : 650);
        }
        throw new StopRun((detail.Length > 0 ? detail + " " : $"“{step.Goal}”: ") + "I tried, and could not get past it.");
    }

    /// <summary>Carries out one move of the brain's, after the gate. Returns what happened, for the next thought.</summary>
    string Perform(int i, BrainMove move, BrainAsk ask, WinInfo? win)
    {
        // ---- in a game: holding keys down, and turning the view (nothing on the screen is pressed, so there is nothing to gate)
        if (move.Action is "hold" or "look")
        {
            if (!_skill.Game) return $"“{move.Action}” is only for games";
            if (!_o.Real) return "I am not allowed to use the mouse or keyboard";
            Check(redo: false);
            _noRedo = true;
            try
            {
                Hands();
                if (win != null) BringUp(win);
                if (move.Action == "look")
                {
                    int dx = Math.Clamp(move.X, -2400, 2400), dy = Math.Clamp(move.Y, -1200, 1200);
                    // (in small pieces, the way a hand moves a mouse: a game reads one big jump badly)
                    int n = Math.Max(1, (Math.Abs(dx) + Math.Abs(dy)) / 30), sx = 0, sy = 0;
                    for (int k = 1; k <= n; k++)
                    {
                        int tx = dx * k / n, ty = dy * k / n;
                        InputOut.MoveRelative(tx - sx, ty - sy);
                        sx = tx; sy = ty;
                        Sleep(8, check: false);
                    }
                    return $"turned the view {Math.Abs(dx)} {(dx < 0 ? "left" : "right")}, {Math.Abs(dy)} {(dy < 0 ? "up" : "down")}";
                }
                // (never the keys that close or leave an app)
                if (move.Keys.Any(k => k.Trim().ToLowerInvariant() is "alt" or "win" or "lwin" or "rwin" or "f4" or "delete" or "del")) return "I do not hold that key down";
                var held = move.Keys.Select(InputOut.KeyFromName).ToList();
                if (held.Count == 0 || held.Any(k => k == 0)) return $"I don't know the key “{string.Join("+", move.Keys)}”";
                double secs = Math.Clamp(move.Seconds > 0 ? move.Seconds : 0.5, 0.05, 4);
                try { foreach (int k in held) InputOut.Key(k, true, true); Sleep(secs * 1000, check: false); }
                finally { for (int k = held.Count - 1; k >= 0; k--) InputOut.Key(held[k], false, true); }
                return $"held {string.Join("+", move.Keys)} for {secs:0.0} s";
            }
            finally { _noRedo = false; }
        }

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
                // (in a game, a click with no place is the mouse button pressed where the view is aimed)
                if (x == int.MinValue && _skill.Game && _o.Real && move.Action != "double_click")
                {
                    Hands();
                    if (win != null) BringUp(win);
                    var mb = move.Action == "right_click" ? MouseButton.Right : MouseButton.Left;
                    try { InputOut.Button(mb, true); Sleep(70, check: false); } finally { InputOut.Button(mb, false); }
                    return "pressed the mouse button";
                }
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
