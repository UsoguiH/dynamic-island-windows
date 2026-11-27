using System.Text.Json;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>What a run came to.</summary>
public sealed record RunResult(bool Ok, string Text, int StepsDone, int Steps, int Surprises, double Seconds, int FailedStep = -1, bool Stopped = false)
{
    /// <summary>"4 steps · 38 s · 1 surprise handled" (or "2 of 4 steps · …" when some were left out)</summary>
    public string Line => (StepsDone < Steps ? $"{StepsDone} of {Steps} steps" : $"{StepsDone} step{(StepsDone == 1 ? "" : "s")}") + $" · {Time(Seconds)}"
                          + (Surprises > 0 ? $" · {Surprises} surprise{(Surprises == 1 ? "" : "s")} handled" : "");

    static string Time(double s) => s < 90 ? $"{s:0} s" : s < 5400 ? $"{(int)s / 60} min {(int)s % 60} s" : $"{(int)s / 3600} h {(int)s % 3600 / 60} min";
}

/// <summary>
/// A question for the user: an approval ("This spends money: “Pay now”") or a choice. <see cref="WantsText"/>: he needs
/// you to type something yourself (a password), then continue.
/// </summary>
public sealed record AskCard(string Title, string Why, string Area, string[] Options, int StepIndex, bool WantsText = false, string Kind = "approve");

/// <summary>
/// What a run tells whoever is showing it (the island, a test, nobody). Called from the run's own thread: an
/// implementation only notes things down for its drawing thread. The defaults do nothing, and answer every
/// question with "stop": with nobody to ask, nothing risky ever happens.
/// </summary>
public class RunUi
{
    public virtual void Started(Skill skill, int round, int rounds) { }
    public virtual void Status(string text, bool warn = false) { }
    public virtual void StepStarted(int index, Step step) { }
    /// <summary>The target is found: Bloub goes there. Returns when he has landed on it (the click follows).</summary>
    public virtual Task Aim(int index, Step step, Spot spot, CancellationToken ct) => Task.CompletedTask;
    public virtual void Pressed(int index, Step step, int x, int y) { }
    public virtual void StepDone(int index, Step step, bool ok, string note) { }
    /// <summary>Something he was never shown.</summary>
    public virtual void Surprise(string what) { }
    /// <summary>The window the surprise that follows is about (so he can go and look at it).</summary>
    public virtual void About(RECT window) { }
    /// <summary>A line for his speech bubble ("Reading it…", "Keep both is safe.").</summary>
    public virtual void Say(string text) { }
    public virtual Task<string> Ask(AskCard card, CancellationToken ct) => Task.FromResult("stop");
    public virtual void Paused(string why) { }
    public virtual void Resumed() { }
    public virtual void Finished(RunResult result) { }
}

/// <summary>
/// The diary of a run: one line per thing he did or decided, with small pictures of what he saw. Kept under
/// %APPDATA%\Island\runs so that after a night of work you can see exactly what happened.
/// </summary>
public sealed class RunLog
{
    public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Island", "runs");
    public readonly string Folder;
    readonly object _lock = new();
    readonly DateTime _t0 = DateTime.Now;
    int _pics;

    public RunLog(Skill skill)
    {
        string name = string.Concat(skill.Name.Where(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '-')).Trim();
        if (name.Length > 30) name = name[..30];
        Folder = Path.Combine(Root, $"{_t0:yyyyMMdd-HHmmss} {name}".Trim());
        try { Directory.CreateDirectory(Folder); Prune(); } catch { }
    }

    public void Write(string what, object? data = null)
    {
        string line = JsonSerializer.Serialize(new { t = Math.Round((DateTime.Now - _t0).TotalSeconds, 2), what, data }, SkillStore.Json).ReplaceLineEndings(" ");
        lock (_lock) { try { File.AppendAllText(Path.Combine(Folder, "run.jsonl"), line + Environment.NewLine); } catch { } }
        Diag.Log("auto: " + what + (data != null ? " " + Learner.Short(JsonSerializer.Serialize(data), 200) : ""));
    }

    /// <summary>Keeps a small copy of a picture (what he was looking at) and returns its file name.</summary>
    public string Picture(Frame? f, string label)
    {
        if (f == null || f.Empty) return "";
        try
        {
            string name = $"{Interlocked.Increment(ref _pics):000}-{label}.png";
            f.Fit(960, out _).SavePng(Path.Combine(Folder, name));
            return name;
        }
        catch { return ""; }
    }

    /// <summary>Thirty runs are kept; older ones go.</summary>
    static void Prune()
    {
        var dirs = Directory.GetDirectories(Root).OrderByDescending(d => d).Skip(30).ToList();
        foreach (var d in dirs) { try { Directory.Delete(d, true); } catch { } }
    }
}
