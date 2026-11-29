using System.Collections.Concurrent;
using System.Diagnostics;
using Island.Lab.Island;

namespace Island.Lab.Auto;

public enum AutoPhase { Idle, Teaching, Thinking, Ready, Running, Done }

/// <summary>Something that happened in a run that Bloub acts out on the stage, in order.</summary>
public sealed record StageEvent(string Kind, int X = 0, int Y = 0, string Color = "", string Text = "", TaskCompletionSource<bool>? Landed = null, int Step = -1, int W = 0, int H = 0, bool Ok = true);

/// <summary>A step you just showed him, as a dot: where on the screen, which colour.</summary>
public sealed record TaughtDot(int X, int Y, string Color, string Goal, double At);

/// <summary>
/// The one place that knows what he is doing right now: being taught, thinking it over, ready, running, done. The
/// island draws from it every frame and tells it what you pressed; the lesson, the run and Claude work on threads
/// of their own behind it. Nothing in here draws.
///
/// On show (<c>--showcase</c>) and for the made-up skills of <see cref="Demo"/> nothing real happens: nothing is
/// watched, pressed, read or saved; he acts it out.
/// </summary>
public sealed class AutoHost : IDisposable
{
    public static readonly AutoHost I = new();

    AutoHost()
    {
        // dev: ISLAND_AUTO_DIR=<folder> keeps the skills and the run logs there (a test's own, not yours)
        if (Environment.GetEnvironmentVariable("ISLAND_AUTO_DIR") is { Length: > 0 } dir)
        {
            SkillStore.Root = Path.Combine(dir, "skills");
            RunLog.Root = Path.Combine(dir, "runs");
        }
        else if (Showcase.On)
        {
            // on show: your own skills stay out of sight, and nothing lands among them
            SkillStore.Root = Path.Combine(Path.GetTempPath(), "island-showcase", "skills");
            RunLog.Root = Path.Combine(Path.GetTempPath(), "island-showcase", "runs");
        }
    }

    /// <summary>On show he acts everything out (dev: ISLAND_AUTO_REAL=1 lets him really work while on show, for a test of the whole thing).</summary>
    public static readonly bool Pretend = Showcase.On && Environment.GetEnvironmentVariable("ISLAND_AUTO_REAL") != "1";
    /// <summary>He is really looking at the screen (a real lesson, a real run): the island and his stage keep out of the pictures he takes.</summary>
    public bool Looking => Phase == AutoPhase.Teaching && _rec != null || Phase == AutoPhase.Running && _player != null;
    static bool MadeUp(Skill s) => s.Id.StartsWith("demo", StringComparison.Ordinal);

    readonly Stopwatch _clock = Stopwatch.StartNew();
    public double Now => _clock.Elapsed.TotalSeconds;

    public volatile AutoPhase Phase = AutoPhase.Idle;
    /// <summary>When the phase began (<see cref="Now"/>).</summary>
    public double PhaseAt;
    /// <summary>The skill being taught, shown or run.</summary>
    public Skill? Skill;
    /// <summary>Why the last lesson or run came to nothing ("I didn't see you do anything"), for one notice.</summary>
    public string? Notice;

    void Go(AutoPhase p) { PhaseAt = Now; Phase = p; Diag.Log($"auto: phase {p}"); }

    /// <summary>Saves a skill (a made-up one is never written anywhere).</summary>
    public void Keep(Skill s)
    {
        if (MadeUp(s)) return;
        try { SkillStore.Save(s); } catch (Exception ex) { Diag.Log("auto: save skill: " + ex.Message); }
        _all = null;
    }

    // ================================================================ teaching

    InputIn? _in;
    Recorder? _rec;
    CancellationTokenSource? _thinking;
    public readonly List<TaughtDot> Dots = new();
    public int Taught { get { lock (Dots) return Dots.Count; } }
    /// <summary>The last step he wrote down, in words ("Choose MP4").</summary>
    public string LastTaught = "";
    /// <summary>
    /// During a lesson: the app in front runs as administrator and the island does not, so Windows shows him nothing
    /// of what you do in it (its name; "" when all is well).
    /// </summary>
    public volatile string TeachBlind = "";
    double _nextBlindLook;

    /// <summary>Looked at about once a second while a lesson is on.</summary>
    public void LookForBlind()
    {
        if (Pretend) return;   // (on show it is only ever set by the demo word)
        if (Phase != AutoPhase.Teaching) { if (TeachBlind.Length > 0) TeachBlind = ""; return; }
        if (Now < _nextBlindLook) return;
        _nextBlindLook = Now + 0.8;
        string name = "";
        try
        {
            if (Wins.Foreground() is { } fg && Win32.AboveUs(fg.Pid))
                name = fg.Exe.Length > 0 ? Auto.Skill.Pretty(System.IO.Path.GetFileName(fg.Exe)) : fg.Title.Length > 0 ? Learner.Short(fg.Title, 28) : "This app";
        }
        catch { }
        TeachBlind = name;
    }
    /// <summary>The shortcut that starts and ends a lesson.</summary>
    public static readonly string[] TeachChord = ["Ctrl", "Alt", "T"];

    public bool Busy => Phase is AutoPhase.Teaching or AutoPhase.Thinking or AutoPhase.Running;

    /// <summary>"Show me once": from now on he watches what you do.</summary>
    public bool StartTeaching()
    {
        if (Busy) return false;
        if (Pretend) { Demo("teach"); return true; }
        try
        {
            lock (Dots) Dots.Clear();
            LastTaught = ""; TeachBlind = ""; Notice = null; Result = null; Due = null;
            var skill = new Skill { Id = SkillStore.NewId() };
            _in = new InputIn(rawMouse: true);
            _rec = new Recorder(_in, skill) { StopChord = TeachChord };
            _rec.StepAdded += (step, x, y) =>
            {
                lock (Dots)
                {
                    // (two things you did can turn out to be one step: a click into a box, then typing in it)
                    int had = Math.Max(0, (_rec?.StepCount ?? 1) - 1);
                    while (Dots.Count > had) Dots.RemoveAt(Dots.Count - 1);
                    Dots.Add(new TaughtDot(x, y, Skill.Colors[Dots.Count % Skill.Colors.Length], step.Goal, Now));
                }
                LastTaught = step.Goal.Length > 0 ? step.Goal : Learner.Describe(step);
            };
            Skill = skill;
            // (the shortcut that ends the lesson is also heard at the keyboard itself: another app may own it)
            _in.Event += OnTeachKey;
            _rec.Start();
            Go(AutoPhase.Teaching);
            return true;
        }
        catch (Exception ex)
        {
            Diag.Log("auto: could not start teaching: " + ex);
            try { _rec?.Dispose(); _in?.Dispose(); } catch { }
            _in = null; _rec = null;
            Notice = "I could not start watching";
            return false;
        }
    }

    void OnTeachKey(InEvent e)
    {
        if (e.Kind != InKind.KeyDown || e.Ours || e.Vk != 'T' || Now - PhaseAt < 0.8) return;
        if (Win32.GetAsyncKeyState(InputOut.VK_CONTROL) < 0 && Win32.GetAsyncKeyState(InputOut.VK_MENU) < 0) StopTeaching();
    }

    /// <summary>The lesson is over: he writes it down, thinks it through with Claude, and shows you what he understood.</summary>
    public void StopTeaching()
    {
        if (Phase != AutoPhase.Teaching) return;
        var rec = _rec;
        Go(AutoPhase.Thinking);
        var cts = _thinking = new CancellationTokenSource();
        new Thread(() =>
        {
            if (rec == null)
            {
                // (acted out: he thinks a moment, and has understood the made-up job)
                cts.Token.WaitHandle.WaitOne(2200);
                Skill = DemoSkill();
                Go(AutoPhase.Ready);
                return;
            }
            try
            {
                var skill = rec.Stop();
                _in?.Dispose(); _in = null; _rec = null;
                if (skill.Steps.Count == 0)
                {
                    SkillStore.Delete(skill);
                    Skill = null; Notice = "I didn't see you do anything";
                    Go(AutoPhase.Idle);
                    return;
                }
                // Claude reads it and names the goals (when it is there; the names the rules gave stay otherwise)
                if (Brain.Installed && !cts.IsCancellationRequested)
                {
                    try { if (!Brain.Understand(skill, cts.Token, out string error) && error.Length > 0) Diag.Log("auto: understand: " + error); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Diag.Log("auto: understand: " + ex.Message); }
                }
                // (the fixed rules have the last word on what needs you, whatever Claude made of it)
                foreach (var s in skill.Steps)
                    if (s.Risk == RiskLevel.Safe && Risk.Judge(Learner.RiskOf(s, taught: true)) is { Ask: true } v) { s.Risk = RiskLevel.Approve; s.RiskWhy = v.Why; }
                SkillStore.Save(skill);
                _all = null;
                Skill = skill;
                Go(AutoPhase.Ready);
            }
            catch (Exception ex)
            {
                Diag.Log("auto: the lesson was lost: " + ex);
                try { _in?.Dispose(); } catch { }
                _in = null; _rec = null;
                Notice = "I lost that lesson. Show me again";
                Skill = null;
                Go(AutoPhase.Idle);
            }
        }) { IsBackground = true, Name = "auto-learn" }.Start();
    }

    /// <summary>He stops waiting for Claude and shows the lesson as the rules named it.</summary>
    public void SkipThinking() { try { _thinking?.Cancel(); } catch { } }

    /// <summary>The lesson is thrown away.</summary>
    public void CancelTeaching()
    {
        if (Phase != AutoPhase.Teaching) return;
        var skill = Skill;
        try { _rec?.Dispose(); _in?.Dispose(); } catch { }
        _rec = null; _in = null;
        if (skill != null && !MadeUp(skill)) SkillStore.Delete(skill);
        Skill = null;
        Go(AutoPhase.Idle);
    }

    // ================================================================ showing, keeping

    /// <summary>Shows a saved skill's card (from the list).</summary>
    public void Show(Skill skill)
    {
        if (Busy) return;
        Skill = skill; Result = null;
        Go(AutoPhase.Ready);
    }

    public void Close()
    {
        if (Busy) return;
        Go(AutoPhase.Idle);
    }

    public void Delete(Skill skill)
    {
        if (Doing(skill)) return;
        if (MadeUp(skill)) _all?.Remove(skill);
        else { SkillStore.Delete(skill); _all = null; }
        if (Due is { } due && due.Skill.Id == skill.Id) Due = null;
        if (Skill?.Id == skill.Id) { Skill = null; Go(AutoPhase.Idle); }
    }

    /// <summary>He is being taught it, thinking it over or doing it right now.</summary>
    public bool Doing(Skill s) => Busy && Skill?.Id == s.Id;

    /// <summary>
    /// The dashboard changed a skill: it is kept, and whoever else holds that skill (its card, the notice that it is
    /// due) holds what was changed. Nothing of a skill is changed while he is doing it: the run has its own.
    /// </summary>
    public void Changed(Skill s)
    {
        Keep(s);
        if (!Busy && Skill is { } cur && cur != s && cur.Id == s.Id) Skill = s;
        if (Due is { } d && d.Skill != s && d.Skill.Id == s.Id) Due = (s, d.StartAt, d.Asked);
    }

    List<Skill>? _all;
    double _allAt = -100;

    /// <summary>Your skills, newest first (read from disk at most every few seconds).</summary>
    public List<Skill> All
    {
        get
        {
            if (Pretend) return _all ??= DemoSkills();
            // (kept in memory; read again when something of his changed it, and now and then in case a file was changed by hand)
            if (_all == null || Now - _allAt > 30) { _all = SkillStore.All(); _allAt = Now; }
            return _all;
        }
    }

    // ================================================================ running

    Player? _player;
    InputIn? _watch;
    Brain? _brain;
    CancellationTokenSource? _acting;
    public volatile int StepIndex = -1;
    /// <summary>Which time round the job is on, of how many (0: until stopped).</summary>
    public volatile int Round, Rounds = 1;
    /// <summary>What each step came to in this run: 0 not yet, 1 being done, 2 done, 3 left out.</summary>
    public int[] StepState = [];
    public volatile string Status = "";
    /// <summary>Dev (ISLAND_ACT_SHOW=1): the acted run goes slowly, and looks for one thing and waits on another, so every one of his states can be seen.</summary>
    static readonly bool ActShow = Environment.GetEnvironmentVariable("ISLAND_ACT_SHOW") == "1";
    /// <summary>The acted run that is going (or about to) is the slow one: asked for by <see cref="Demo"/>, for that run only.</summary>
    bool _actSlow;
    /// <summary>An acted run is going: nothing is behind it and nothing is pressed.</summary>
    public bool Acting => _acting != null;
    /// <summary>What he says he is doing is a worry (something new, something slow), not a step.</summary>
    public volatile bool StatusWarn;
    public volatile bool Paused;
    public string PausedWhy = "";
    public RunResult? Result;
    /// <summary>What he says in his bubble, and when he said it.</summary>
    public (string Text, double At) Said;
    public AskCard? Asking;
    public double AskedAt;
    TaskCompletionSource<string>? _answer;
    public readonly ConcurrentQueue<StageEvent> Events = new();
    /// <summary>A stage is up (or about to be) and Bloub acts the run out on it: the run waits for him to land before each press.</summary>
    public volatile bool StageOn;
    /// <summary>The island is in sight, so a run would get a stage (told by the island every frame).</summary>
    public volatile bool StageLikely;
    /// <summary>Texts for the steps that differ each time, by their name.</summary>
    public readonly Dictionary<string, string> Inputs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The texts a run of this skill wants from you first (the steps marked "different each time"; never a password),
    /// each with what was used the last time.
    /// </summary>
    public static List<(string Name, string Last)> Wants(Skill skill)
    {
        var list = new List<(string Name, string Last)>();
        foreach (var st in skill.Steps)
        {
            if (st.Kind != StepKind.Type || st.Secret || st.Param.Length == 0) continue;
            if (list.Any(x => string.Equals(x.Name, st.Param, StringComparison.OrdinalIgnoreCase))) continue;
            string last = st.Text;
            foreach (var kv in skill.Inputs) if (string.Equals(kv.Key, st.Param, StringComparison.OrdinalIgnoreCase)) last = kv.Value;
            list.Add((st.Param, last));
        }
        return list;
    }

    /// <summary>You said what to type this time (kept with the skill: it is offered again, and a run by the clock uses it).</summary>
    public void Give(Skill skill, string name, string text)
    {
        foreach (var k in skill.Inputs.Keys.Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList()) skill.Inputs.Remove(k);
        skill.Inputs[name] = text;
        Keep(skill);
    }

    // ================================================================ he writes it himself

    /// <summary>
    /// He writes this step's text himself from what you ask for. Chosen on the step; when nobody chose: he does when
    /// what the lesson typed there reads like a request or a message (some words, or long), and types a short value
    /// (a file name, a number) exactly as you give it.
    /// </summary>
    public static bool Writes(Step st) => st.Kind == StepKind.Type && !st.Secret && st.Param.Length > 0 && (st.Writes ?? PromptLike(st.Text));

    static bool PromptLike(string text) => text.Length >= 32 || text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length >= 4;

    /// <summary>What he wrote from exactly this the last time, if he did.</summary>
    public static WrittenText? WrittenFor(Skill skill, string name, string asked)
    {
        foreach (var kv in skill.Written)
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) && kv.Value.Texts.Count > 0 && kv.Value.From == asked) return kv.Value;
        return null;
    }

    /// <summary>The texts he has to write before a run: those he writes, where what you ask for now is not what he last wrote from.</summary>
    public static List<(Step Step, string Asked)> ToWrite(Skill skill)
    {
        var list = new List<(Step Step, string Asked)>();
        foreach (var st in skill.Steps)
        {
            if (!Writes(st) || list.Any(x => string.Equals(x.Step.Param, st.Param, StringComparison.OrdinalIgnoreCase))) continue;
            string asked = skill.Inputs.FirstOrDefault(kv => string.Equals(kv.Key, st.Param, StringComparison.OrdinalIgnoreCase)).Value ?? "";
            if (asked.Trim().Length == 0 || WrittenFor(skill, st.Param, asked) != null) continue;
            list.Add((st, asked));
        }
        return list;
    }

    /// <summary>He is writing (Claude, in a process of its own, with no tools). The island waits for it, then calls <see cref="Wrote"/>.</summary>
    public volatile bool Writing;
    CancellationTokenSource? _writing;
    List<(string Name, WrittenText? Text)> _wrote = [];
    string _opening = "";

    /// <summary>Starts writing what <see cref="ToWrite"/> lists. False: there is nothing to write.</summary>
    public bool Write(Skill skill)
    {
        if (Writing) return true;
        var todo = ToWrite(skill);
        if (todo.Count == 0) return false;
        Writing = true;
        var cts = _writing = new CancellationTokenSource();
        var wrote = new List<(string Name, WrittenText? Text)>();
        new Thread(() =>
        {
            try
            {
                foreach (var (st, asked) in todo)
                {
                    WrittenText? w = null;
                    // (on show nothing is asked of anyone: he takes a moment, as he would)
                    if (Pretend) { cts.Token.WaitHandle.WaitOne(1600); w = new WrittenText { From = asked, Texts = [asked], Say = "Wrote it" }; }
                    else if (Brain.Installed) w = Brain.Write(skill, st, asked, cts.Token);
                    if (cts.IsCancellationRequested) break;
                    wrote.Add((st.Param, w));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Diag.Log("auto: writing: " + ex.Message); }
            finally { if (!cts.IsCancellationRequested) _wrote = wrote; Writing = false; }
        }) { IsBackground = true, Name = "auto-write" }.Start();
        return true;
    }

    /// <summary>What he wrote is kept with the skill (the island calls this when <see cref="Writing"/> is over); what he could not write is typed as you gave it, and he says so as he sets off.</summary>
    public void Wrote(Skill skill)
    {
        var wrote = _wrote; _wrote = [];
        if (wrote.Count == 0) return;
        int texts = 0; bool failed = false; string say = "";
        foreach (var (name, w) in wrote)
        {
            foreach (var k in skill.Written.Keys.Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList()) skill.Written.Remove(k);
            if (w == null) { failed = true; continue; }
            skill.Written[name] = w; texts += w.Texts.Count; say = w.Say;
        }
        Keep(skill);
        _opening = failed ? "I could not write it. Typing it as you gave it" : wrote.Count == 1 && say.Length > 0 ? say : texts == 1 ? "Wrote it" : $"Wrote {texts} texts";
    }

    /// <summary>You cancelled while he was writing.</summary>
    public void StopWriting() { try { _writing?.Cancel(); } catch { } _wrote = []; _opening = ""; }

    void Post(StageEvent e)
    {
        // (nobody is acting it out: what happened long ago is of no use to a stage that comes up later)
        if (!StageOn) while (Events.Count > 24 && Events.TryDequeue(out _)) { }
        Events.Enqueue(e);
    }

    void Begin(Skill skill)
    {
        Skill = skill;
        Result = null; Asking = null; Paused = false; Status = ""; StatusWarn = false; Said = default; StepIndex = -1; Due = null;
        Round = 0; Rounds = 1;
        StepState = new int[skill.Steps.Count];
        while (Events.TryDequeue(out _)) { }
        StageOn = StageLikely && !skill.Game;
    }

    public bool Run(Skill? skill = null)
    {
        skill ??= Skill;
        if (skill == null || Busy) return false;
        if (skill.Steps.Count == 0) { Notice = "There is nothing in that one to do"; return false; }
        if (Pretend || MadeUp(skill)) { Act(skill); return true; }
        Begin(skill);
        try
        {
            _watch = new InputIn();
            _watch.Event += OnKill;
            _brain = Brain.Installed ? new Brain() : null;
        }
        catch (Exception ex) { Diag.Log("auto: run setup: " + ex.Message); }
        // (the texts that differ each time: what you gave for this skill, last time or just now)
        var inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in skill.Inputs) inputs[kv.Key] = kv.Value;
        foreach (var kv in Inputs) inputs[kv.Key] = kv.Value;
        // (and those he wrote himself from what you asked for, when that is still what is asked)
        var each = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var st in skill.Steps)
            if (Writes(st) && inputs.TryGetValue(st.Param, out var asked) && WrittenFor(skill, st.Param, asked) is { } w) each[st.Param] = w.Texts;
        var options = new PlayOptions { Real = true, Quiet = skill.Quiet, Brain = _brain, Watch = _watch, Inputs = inputs, Each = each, Opening = _opening };
        _opening = "";
        var player = _player = new Player(skill, new HostUi(this), options);
        Go(AutoPhase.Running);
        new Thread(() =>
        {
            RunResult result;
            try { result = player.Run(); }
            catch (Exception ex) { Diag.Log("auto: run: " + ex); result = new RunResult(false, "Something broke on my side", 0, skill.Steps.Count, 0, 0); }
            try { if (_watch != null) _watch.Event -= OnKill; _watch?.Dispose(); _brain?.Dispose(); } catch { }
            _watch = null; _brain = null; _player = null;
            _answer?.TrySetResult("Stop"); Asking = null; Paused = false;
            Result = result;
            // (a job that runs by the clock has had its turn, however it ended: it is not tried again every minute)
            if (skill.Schedule.Kind != "off") { skill.Schedule.LastRun = DateTime.Now; Keep(skill); }
            _all = null;
            Post(new StageEvent("home"));
            Go(AutoPhase.Done);
        }) { IsBackground = true, Name = "auto-run" }.Start();
        return true;
    }

    /// <summary>The kill switch also listens at the keyboard itself (another app may own the shortcut): Ctrl+Alt+End.</summary>
    void OnKill(InEvent e)
    {
        if (e.Kind != InKind.KeyDown || e.Ours || e.Vk is not (0x23 /* End */ or 0x22 /* Page Down */)) return;
        if (Win32.GetAsyncKeyState(InputOut.VK_CONTROL) >= 0 || Win32.GetAsyncKeyState(InputOut.VK_MENU) >= 0) return;
        // Ctrl+Alt+End: stop. Ctrl+Alt+Page Down: leave this step, go on with the next (in a game that holds the
        // mouse there is no button to click).
        if (e.Vk == 0x23) Stop(); else SkipStep();
    }

    double _skippedAt = -10;
    volatile bool _actSkip;

    /// <summary>Leave the step he is on and go on with the next one (its button on the island, or Ctrl+Alt+Page Down).</summary>
    public void SkipStep()
    {
        if (Phase != AutoPhase.Running || Asking != null) return;
        // (a key held down repeats: one press is one step)
        if (Now - _skippedAt < 0.7) return;
        _skippedAt = Now;
        Diag.Log("auto: skip asked");
        if (_player is { } p) p.SkipStep(); else _actSkip = true;
    }

    /// <summary>Stop, now: a lesson ends (and is kept), a run ends and lets go of everything.</summary>
    public void Stop()
    {
        if (Phase == AutoPhase.Teaching) { StopTeaching(); return; }
        if (Phase == AutoPhase.Thinking) { SkipThinking(); return; }
        if (Due != null) { DueAnswer("later"); return; }
        if (Phase != AutoPhase.Running) return;
        Diag.Log("auto: stop asked");
        try { _acting?.Cancel(); } catch { }
        _player?.Stop();
        _answer?.TrySetResult("Stop");
    }

    /// <summary>Your answer to what he asked.</summary>
    public void Answer(string option)
    {
        if (Asking == null) return;
        Diag.Log("auto: answered " + option);
        _answer?.TrySetResult(option);
    }

    sealed class HostUi(AutoHost h) : RunUi
    {
        public override void Started(Skill skill, int round, int rounds) { h.Round = round; h.Rounds = rounds; h.StepIndex = -1; Array.Clear(h.StepState); h.Post(new StageEvent("start")); }
        Win32.RECT? _about;
        bool _wasTold;
        public override void Status(string text, bool warn = false) { h.Status = text; h.StatusWarn = warn; h.Post(new StageEvent("status", Text: text, Ok: !warn)); }
        public override void About(Win32.RECT window) => _about = window;
        public override void StepStarted(int index, Step step)
        {
            h.StepIndex = index; h.Status = step.Goal; h.StatusWarn = false;
            if (index < h.StepState.Length) h.StepState[index] = 1;
            h.Post(new StageEvent("step", Color: step.Color, Text: step.Goal, Step: index));
        }
        public override Task Aim(int index, Step step, Spot spot, CancellationToken ct)
        {
            if (!h.StageOn) return Task.CompletedTask;
            // the first thing that is not where it was in the lesson: he looks there first, then where it is now
            if (!_wasTold && step.Target is { } t && step.Window is { } w && (w.X != 0 || w.Y != 0) && (t.WinX != 0 || t.WinY != 0)
                && Math.Abs(w.X + t.WinX - spot.X) + Math.Abs(w.Y + t.WinY - spot.Y) > 120)
            {
                _wasTold = true;
                h.Post(new StageEvent("was", w.X + t.WinX, w.Y + t.WinY, step.Color));
                h.Status = "Found it. The window moved."; h.StatusWarn = false;
            }
            var landed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Post(new StageEvent("aim", spot.X, spot.Y, step.Color, step.Goal, landed, index, spot.Rect.W, spot.Rect.H));
            // (he is never waited for longer than his way there takes: a stage that has gone away must not hold the run up)
            return Task.WhenAny(landed.Task, Task.Delay(3200, ct));
        }
        public override void Pressed(int index, Step step, int x, int y) => h.Post(new StageEvent("press", x, y, step.Color, Step: index));
        public override void StepDone(int index, Step step, bool ok, string note)
        {
            if (index < h.StepState.Length) h.StepState[index] = ok ? 2 : 3;
            h.Post(new StageEvent("done", Color: step.Color, Step: index, Ok: ok));
        }
        public override void Surprise(string what)
        {
            h.Status = "Something new."; h.StatusWarn = true;
            var r = _about; _about = null;
            h.Post(r is { } a ? new StageEvent("surprise", a.Left, a.Top, Text: what, W: a.W, H: a.H) : new StageEvent("surprise", Text: what));
        }
        public override void Say(string text) { h.Said = (text, h.Now); h.Status = text; h.StatusWarn = false; h.Post(new StageEvent("say", Text: text)); }
        public override Task<string> Ask(AskCard card, CancellationToken ct)
        {
            var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            h._answer = answer;
            h.AskedAt = h.Now;
            h.Asking = card;
            Diag.Log($"auto: asks “{card.Title}” ({string.Join(" / ", card.Options)})");
            ct.Register(() => answer.TrySetResult("Stop"));
            return answer.Task.ContinueWith(t => { h.Asking = null; return t.Result; }, TaskScheduler.Default);
        }
        public override void Paused(string why) { h.PausedWhy = why; h.Paused = true; h.Post(new StageEvent("pause", Text: why)); }
        public override void Resumed() { h.Paused = false; h.Post(new StageEvent("resume")); }
    }

    // ================================================================ acted out: on show, and to look at his screens

    static Skill DemoSkill(bool buys = false)
    {
        var skill = new Skill { Id = "demo", Name = "Export video", Summary = "Exports the clip as an MP4 at 1080p", Understood = true };
        (string Goal, string Type, StepKind Kind)[] steps = [("Open Export", "Button", StepKind.Click), ("Choose MP4", "RadioButton", StepKind.Click), ("Set the size to 1080p", "RadioButton", StepKind.Click), ("Name the file", "Edit", StepKind.Type), ("Export the video", "Button", StepKind.Click)];
        foreach (var (goal, type, kind) in steps)
            skill.Steps.Add(new Step { Kind = kind, Goal = goal, Param = kind == StepKind.Type ? "file name" : "", Color = Skill.Colors[skill.Steps.Count % Skill.Colors.Length], Target = new Target { Name = goal, Type = type } });
        if (buys) skill.Steps[4] = new Step { Kind = StepKind.Click, Goal = "Buy Pro", Color = Skill.Colors[4], Risk = RiskLevel.Approve, RiskWhy = "This spends money", Target = new Target { Name = "Buy Pro — $9.99", Type = "Button" } };
        return skill;
    }

    static List<Skill> DemoSkills()
    {
        var export = DemoSkill();
        export.Runs = 6; export.LastResult = "5 steps · 38 s";
        var report = new Skill { Id = "demo-report", Name = "Post the weekly report", Runs = 12, LastResult = "4 steps · 21 s", Understood = true, Schedule = new ScheduleSpec { Kind = "daily", At = "09:00" } };
        report.Rules.Add("Skip the numbers that are already in the chat");
        foreach (var goal in (string[])["Open the sales sheet", "Copy this week's numbers", "Paste them in the team chat", "Send"])
            report.Steps.Add(new Step { Kind = StepKind.Click, Goal = goal, Color = Skill.Colors[(report.Steps.Count + 2) % Skill.Colors.Length], Target = new Target { Name = goal, Type = "Button" } });
        var quest = new Skill { Id = "demo-quest", Name = "Daily quest", Runs = 3, LastResult = "3 steps · 1 min 12 s", Understood = true, Game = true };
        foreach (var (goal, kind) in ((string, StepKind)[])[("Open the quest board", StepKind.Keys), ("Play 46 keys · 58 s", StepKind.Macro), ("Collect the reward", StepKind.Click)])
            quest.Steps.Add(new Step { Kind = kind, Goal = goal, Color = Skill.Colors[(quest.Steps.Count + 5) % Skill.Colors.Length] });
        return [export, report, quest];
    }

    /// <summary>
    /// Acts a run out with nothing behind it: the same things reach the island and the stage as in a real run (each
    /// step, where he goes, a surprise and what he makes of it, a question), but nothing is pressed anywhere.
    /// </summary>
    void Act(Skill skill, int askAt = -1)
    {
        Begin(skill);
        var cts = _acting = new CancellationTokenSource();
        bool show = ActShow || _actSlow;
        _actSlow = false;
        Go(AutoPhase.Running);
        new Thread(() =>
        {
            var ui = new HostUi(this);
            var ct = cts.Token;
            double t0 = Now;
            int done = 0, n = skill.Steps.Count, surprises = 0;
            bool stopped = false;
            int sw = Win32.GetSystemMetrics(0), sh = Win32.GetSystemMetrics(1);
            (double X, double Y)[] at = [(0.30, 0.36), (0.43, 0.48), (0.57, 0.48), (0.50, 0.59), (0.64, 0.69), (0.38, 0.62), (0.6, 0.4)];
            try
            {
                ui.Started(skill, 1, 1);
                ct.WaitHandle.WaitOne(450);
                for (int i = 0; i < n && !ct.IsCancellationRequested; i++)
                {
                    var step = skill.Steps[i];
                    _actSkip = false;
                    ui.StepStarted(i, step);
                    int x = (int)(sw * at[i % at.Length].X), y = (int)(sh * at[i % at.Length].Y);
                    if (i == 0 && StageOn)
                    {
                        // (as in the study: the window is not where it was yesterday)
                        Status = $"Looking for {step.Target?.Name ?? step.Goal}…";
                        ct.WaitHandle.WaitOne(500);
                        Post(new StageEvent("was", x - (int)(sw * 0.08), y - (int)(sh * 0.07), step.Color));
                        Status = "Found it. The window moved.";
                    }
                    if (show && i == 2 && StageOn)
                    {
                        ui.Status($"Looking for {step.Target?.Name ?? step.Goal}…");
                        ct.WaitHandle.WaitOne(3200);
                        ui.Status("Found it.");
                    }
                    ui.Aim(i, step, new Spot(x, y, default, 1, "name", null, 0), ct).Wait(4000);
                    if (i == askAt || askAt < 0 && step.Risk == RiskLevel.Approve && !step.Allowed)
                    {
                        string label = step.Target?.Name is { Length: > 0 } name ? name : step.Goal;
                        string answer = ui.Ask(new AskCard($"This spends money: “{label}”", "I ask before anything about money.", "money", ["Allow once", "Always for this skill", "Skip", "Stop"], i), ct).Result;
                        if (answer == "Stop") { stopped = true; break; }
                        if (answer == "Skip") { ui.StepDone(i, step, false, "skipped"); continue; }
                        if (answer.StartsWith("Always", StringComparison.Ordinal)) step.Allowed = true;
                    }
                    if (ct.IsCancellationRequested) break;
                    if (_actSkip) { _actSkip = false; ui.StepDone(i, step, false, "you said skip"); continue; }
                    if (show && i == 1 && StageOn)
                    {
                        ui.Status("Waiting for the page…");
                        ct.WaitHandle.WaitOne(3600);
                        ui.Status(step.Goal);
                    }
                    ui.Pressed(i, step, x, y);
                    ct.WaitHandle.WaitOne(show ? 2600 : 620);
                    ui.StepDone(i, step, true, "");
                    done++;
                    if (i == 3 && n > 4 && !ct.IsCancellationRequested)
                    {
                        surprises++;
                        ui.Surprise("A window I wasn't shown: “File already exists”");
                        ct.WaitHandle.WaitOne(1200);
                        ui.Say("Keep both is safe.");
                        ct.WaitHandle.WaitOne(1500);
                    }
                }
            }
            catch (Exception ex) { Diag.Log("auto: acting: " + ex.Message); }
            stopped |= ct.IsCancellationRequested;
            _answer?.TrySetResult("Stop"); Asking = null; Paused = false;
            // (the film's numbers when it went the whole way: a real job of this kind takes that long)
            Result = stopped ? new RunResult(false, "Stopped", done, n, surprises, Now - t0, Math.Max(0, StepIndex), true)
                             : new RunResult(true, "Done", done, n, surprises, Math.Max(Now - t0, n * 7.6));
            _acting = null;
            Post(new StageEvent("home"));
            Go(AutoPhase.Done);
        }) { IsBackground = true, Name = "auto-act" }.Start();
    }

    /// <summary>
    /// Puts the island in one of his states with a made-up skill (the film's "Export video"), without listening to
    /// anything or touching anything: to look at the screens. Nothing is saved.
    /// </summary>
    /// <summary>On show: the island should ask for the text that differs each time (taken once by the island).</summary>
    public bool DemoFill;

    public void Demo(string what, bool slow = false)
    {
        if (_player != null || _rec != null || _acting != null) return;
        _actSlow = slow;
        var skill = DemoSkill(what is "ask" or "askin" or "risky");
        Skill = skill; Result = null; Asking = null; Paused = false; Due = null; Notice = null; TeachBlind = "";
        StepState = new int[skill.Steps.Count];
        while (Events.TryDequeue(out _)) { }
        lock (Dots) Dots.Clear();
        switch (what)
        {
            case "teach":
                // (the lesson of the motion study, acted out: one thing after another is "clicked" somewhere on the screen)
                Go(AutoPhase.Teaching);
                new Thread(() =>
                {
                    int sw = Win32.GetSystemMetrics(0), sh = Win32.GetSystemMetrics(1);
                    (double X, double Y)[] at = [(0.30, 0.36), (0.43, 0.48), (0.57, 0.48), (0.50, 0.59), (0.64, 0.69)];
                    Thread.Sleep(1300);
                    for (int i = 0; i < skill.Steps.Count && Phase == AutoPhase.Teaching; i++)
                    {
                        lock (Dots) Dots.Add(new TaughtDot((int)(sw * at[i % at.Length].X), (int)(sh * at[i % at.Length].Y), skill.Steps[i].Color, skill.Steps[i].Goal, Now));
                        LastTaught = skill.Steps[i].Goal;
                        Thread.Sleep(1150);
                    }
                }) { IsBackground = true, Name = "auto-demo" }.Start();
                break;
            // (the lesson as it stands after three things: its small pill, its moons)
            case "taught":
                for (int i = 0; i < 3; i++) lock (Dots) Dots.Add(new TaughtDot(0, 0, skill.Steps[i].Color, skill.Steps[i].Goal, Now - 4 + i * 0.8));
                LastTaught = skill.Steps[2].Goal;
                Go(AutoPhase.Teaching);
                break;
            // (a lesson in an app that runs as administrator: he says that he cannot see into it)
            case "blind": TeachBlind = "Game Launcher"; Go(AutoPhase.Teaching); break;
            case "think": Go(AutoPhase.Thinking); break;
            case "run": Act(skill); break;
            case "ask": Act(skill, 4); break;
            // (as in a game: he stays in the island, and asks there)
            case "runin": skill.Game = true; Act(skill); break;
            case "askin": skill.Game = true; Act(skill, 4); break;
            case "done": Result = new RunResult(true, "Done", 5, 5, 1, 38); Go(AutoPhase.Done); break;
            // (as after a job in a game: he never left the island)
            case "donein": skill.Game = true; Result = new RunResult(true, "Done", 8, 9, 1, 190); Go(AutoPhase.Done); break;
            case "failed": Result = new RunResult(false, "I can't find “Export the video” in Reel", 4, 5, 0, 21, 4); Go(AutoPhase.Done); break;
            case "due": Go(AutoPhase.Idle); Due = (skill, Now + 10, true); break;
            case "soon": Go(AutoPhase.Idle); Due = (skill, Now + 10, false); break;
            case "fill": Go(AutoPhase.Ready); DemoFill = true; break;
            default: Go(AutoPhase.Ready); break;
        }
    }

    // ================================================================ "every day"

    /// <summary>A skill whose time has come, waiting for the island to announce it (and for you to cancel if you are there).</summary>
    public (Skill Skill, double StartAt, bool Asked)? Due;
    double _nextLook, _snoozeUntil;

    /// <summary>
    /// Looked at about once a second. A skill that is due starts by itself after a ten-second notice when the PC has
    /// been left alone; when you are using it, he asks first. One that is hours late is not sprung on you, and
    /// nothing starts while the PC is locked.
    /// </summary>
    public void Tick()
    {
        double now = Now;
        if (now < _nextLook) return;
        // (a countdown is watched by the second; the clock of "every day" by a few)
        _nextLook = now + (Due != null ? 1 : 5);
        if (Busy || Phase == AutoPhase.Ready) return;
        if (Due is { } due)
        {
            if (!due.Asked) { if (now >= due.StartAt) { Due = null; Run(due.Skill); } }
            // (you were here, so he asked; you have gone since: he gives the notice and goes ahead)
            else if (Win32.IdleSeconds() >= 90) Due = (due.Skill, now + 10, false);
            return;
        }
        if (Pretend || now < _snoozeUntil || !Win32.DesktopReachable()) return;
        foreach (var s in All)
        {
            switch (Schedule.Check(s.Schedule, DateTime.Now))
            {
                case Schedule.State.Missed:
                    s.Schedule.LastRun = DateTime.Now;
                    Keep(s);
                    Notice = $"I skipped “{s.Name}”: its time went by while the PC was off";
                    return;
                case Schedule.State.Due:
                    bool away = Win32.IdleSeconds() >= 60;
                    Due = (s, now + 10, !away);
                    Diag.Log($"auto: “{s.Name}” is due (you are {(away ? "away" : "here")})");
                    return;
            }
        }
    }

    /// <summary>Your answer to "it is time for …": now, later (when you have left the PC alone), or not today.</summary>
    public void DueAnswer(string what)
    {
        if (Due is not { } due) return;
        Due = null;
        switch (what)
        {
            case "now": Run(due.Skill); break;
            case "later": _snoozeUntil = Now + 600; break;
            default:
                due.Skill.Schedule.LastRun = DateTime.Now;
                Keep(due.Skill);
                break;
        }
    }

    public void SetSchedule(Skill skill, string kind, string at = "09:00", int minutes = 60)
    {
        skill.Schedule.Kind = kind; skill.Schedule.At = at; skill.Schedule.Minutes = minutes;
        // (counted from now: a time of day that has just gone by waits for tomorrow)
        skill.Schedule.LastRun = DateTime.Now;
        Keep(skill);
    }

    /// <summary>The dashboard changed when it runs (what is not said stays as it was).</summary>
    public void Reschedule(Skill skill, string? kind = null, string? at = null, int? minutes = null, int? days = null)
    {
        var sc = skill.Schedule;
        if (kind != null) sc.Kind = kind;
        if (at != null) sc.At = at;
        if (minutes is { } m) sc.Minutes = Math.Clamp(m, 5, 24 * 60);
        if (days is { } d && (d & 127) != 0) sc.Days = d & 127;
        // (counted from now: a time of day that has just gone by waits for its next day)
        sc.LastRun = DateTime.Now;
        // (a notice that was up for the old time is dropped)
        if (Due is { } due && due.Skill.Id == skill.Id) Due = null;
        Changed(skill);
    }

    /// <summary>A step in words, added at the end: Claude does it by looking at the screen.</summary>
    public Step? AddGoal(Skill skill, string text)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text.Length == 0 || skill.Steps.Count >= 60 || Doing(skill)) return null;
        var last = skill.Steps.LastOrDefault();
        var step = new Step
        {
            Kind = StepKind.Goal, Goal = Learner.Short(char.ToUpperInvariant(text[0]) + text[1..], 60), Text = text, Added = true,
            Window = last?.Window ?? new WindowSig(), Hardware = skill.Game, Color = Skill.Colors[skill.Steps.Count % Skill.Colors.Length],
        };
        // (the fixed rules have their say on what needs you, as for a taught step)
        if (Risk.Judge(Learner.RiskOf(step, taught: true)) is { Ask: true } v) { step.Risk = RiskLevel.Approve; step.RiskWhy = v.Why; }
        skill.Steps.Add(step);
        Changed(skill);
        return step;
    }

    /// <summary>One past run, for the dashboard: when, how it ended, and the first thing that was not as shown.</summary>
    public sealed record PastRun(DateTime At, bool Ok, bool Stopped, string Line, string Note);

    readonly Dictionary<string, (double At, List<PastRun> Runs)> _past = new();

    /// <summary>The last runs of a skill, newest first (read from its run logs; kept a few seconds).</summary>
    public List<PastRun> History(Skill skill, int max = 5)
    {
        if (_past.TryGetValue(skill.Id, out var have) && Now - have.At < 6) return have.Runs;
        var list = new List<PastRun>();
        if (MadeUp(skill))
        {
            // (on show: a made-up past)
            var t = DateTime.Today;
            list.Add(new PastRun(t.AddHours(9), true, false, skill.LastResult.Length > 0 ? skill.LastResult : "5 steps · 38 s", ""));
            list.Add(new PastRun(t.AddDays(-1).AddHours(9), true, false, "5 steps · 41 s · 1 surprise handled", "A window I wasn't shown: “File already exists”"));
            list.Add(new PastRun(t.AddDays(-2).AddHours(9).AddMinutes(2), false, true, "Stopped at step 3", ""));
            list.Add(new PastRun(t.AddDays(-3).AddHours(9), true, false, "5 steps · 36 s", ""));
        }
        else try
        {
            string name = string.Concat(skill.Name.Where(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-')).Trim();
            if (name.Length > 30) name = name[..30];
            if (Directory.Exists(RunLog.Root))
                foreach (var dir in Directory.GetDirectories(RunLog.Root).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal))
                {
                    if (list.Count >= max) break;
                    string folder = Path.GetFileName(dir);
                    if (folder.Length < 15 || !DateTime.TryParseExact(folder[..15], "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var at)) continue;
                    string file = Path.Combine(dir, "run.jsonl");
                    if (!File.Exists(file)) continue;
                    string[] lines;
                    try { lines = File.ReadAllLines(file); } catch { continue; }
                    if (lines.Length == 0) continue;
                    // (its first line names the skill: by its id in new logs, by its name in old ones)
                    bool mine = false, named = false;
                    try
                    {
                        using var first = System.Text.Json.JsonDocument.Parse(lines[0]);
                        if (first.RootElement.TryGetProperty("data", out var d0) && d0.ValueKind == System.Text.Json.JsonValueKind.Object)
                        {
                            if (d0.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } sid) { named = true; mine = sid == skill.Id; }
                            else if (d0.TryGetProperty("skill", out var sn)) { named = true; mine = sn.GetString() == skill.Name; }
                        }
                    }
                    catch { }
                    if (!named) mine = name.Length > 0 && folder.Length > 16 && folder[16..] == name;
                    if (!mine) continue;
                    bool ok = false, stopped = false, ended = false; string line = "", note = "";
                    foreach (var l in lines)
                    {
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(l);
                            var root = doc.RootElement;
                            string what = root.TryGetProperty("what", out var w) ? w.GetString() ?? "" : "";
                            bool has = root.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object;
                            if (what == "surprise" && note.Length == 0 && has && data.TryGetProperty("detail", out var det)) note = det.GetString() ?? "";
                            if (what == "end" && has)
                            {
                                ended = true;
                                ok = data.TryGetProperty("Ok", out var o) && o.GetBoolean();
                                string text = data.TryGetProperty("Text", out var tx) ? tx.GetString() ?? "" : "";
                                int done = data.TryGetProperty("StepsDone", out var sd) ? sd.GetInt32() : 0;
                                int surprises = data.TryGetProperty("Surprises", out var su) ? su.GetInt32() : 0;
                                double secs = data.TryGetProperty("seconds", out var se) ? se.GetDouble() : 0;
                                stopped = !ok && text is "Stopped" or "You stopped it";
                                line = ok ? new RunResult(true, text, done, Math.Max(done, skill.Steps.Count(x => !x.Off)), surprises, secs).Line : stopped ? $"Stopped after {done} step{(done == 1 ? "" : "s")}" : text;
                            }
                        }
                        catch { }
                    }
                    if (!ended) { line = "It did not finish"; }
                    list.Add(new PastRun(at, ok, stopped, line, ok ? note : ""));
                }
        }
        catch (Exception ex) { Diag.Log("auto: history: " + ex.Message); }
        _past[skill.Id] = (Now, list);
        return list;
    }

    public void Dispose()
    {
        try { _acting?.Cancel(); _player?.Stop(); _rec?.Dispose(); _in?.Dispose(); _watch?.Dispose(); _brain?.Dispose(); _thinking?.Cancel(); } catch { }
    }
}
