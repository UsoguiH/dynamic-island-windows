namespace Island.Lab.Auto;

/// <summary>What the player shows the brain when the lesson no longer fits the screen.</summary>
public sealed class BrainAsk
{
    /// <summary>"blocked": something is in the way. "lost": the step's target cannot be found. "goal": a step that is only words. "check": is this step already done?</summary>
    public string Situation = "";
    /// <summary>What went wrong, in a sentence.</summary>
    public string Detail = "";
    public Skill Skill = null!;
    public int StepIndex;
    public WinInfo? Window;
    public string Url = "";
    /// <summary>What he sees (already made small). A point (x, y) in it is the screen point (X + x / Scale, Y + y / Scale).</summary>
    public Frame? Picture;
    public double Scale = 1;
    /// <summary>The controls Windows names in that window, numbered.</summary>
    public List<Uia.Line> Outline = new();
    /// <summary>What has already been tried in this episode, oldest first.</summary>
    public List<string> History = new();
    /// <summary>The picture of the thing he was taught to press (when there is one).</summary>
    public Frame? Wanted;
    /// <summary>What the second picture is, when it is not "what he was taught to press" (a picture of the game from the lesson).</summary>
    public string WantedWords = "";
    /// <summary>More pictures, after the first (and the second, when there is one), each with what it is: the lesson's pictures of a performance, and the same moments of a replay.</summary>
    public List<(string Words, Frame Pic)> Film = new();
    /// <summary>A game: what he noted about it in earlier runs.</summary>
    public List<string> Notes = new();
}

/// <summary>The brain's answer: one action, with its own reading of how risky it is.</summary>
public sealed class BrainMove
{
    /// <summary>click, double_click, right_click, type, key, scroll, wait, resume, step_done, skip, ask, fail; in a game also hold (keys, seconds) and look (x, y: how far the view turns)</summary>
    public string Action { get; set; } = "";
    /// <summary>The number of a control in the outline (0: a point in the picture is given instead).</summary>
    public int Element { get; set; }
    public int X { get; set; } = -1;
    public int Y { get; set; } = -1;
    public string Text { get; set; } = "";
    public List<string> Keys { get; set; } = new();
    public double Amount { get; set; }
    public double Seconds { get; set; }
    /// <summary>What the thing to press says.</summary>
    public string Label { get; set; } = "";
    /// <summary>"safe" or "approve".</summary>
    public string Risk { get; set; } = "safe";
    public string Why { get; set; } = "";
    /// <summary>What the screen shows, in a sentence (for the log).</summary>
    public string See { get; set; } = "";
    /// <summary>A few words for his speech bubble.</summary>
    public string Say { get; set; } = "";
    public string Question { get; set; } = "";
    public List<string> Options { get; set; } = new();
    /// <summary>A game: more moves to do straight after this one, before the next look (hold, look, key, wait, a click where the view is aimed).</summary>
    public List<BrainMove> Then { get; set; } = new();
    /// <summary>A game: something found out about it that is worth knowing the next time.</summary>
    public string Note { get; set; } = "";
}

/// <summary>Something that can look at a screen and say what to do next. Claude Code in the real island; a script in tests.</summary>
public interface IBrain : IDisposable
{
    bool Available { get; }
    /// <summary>The next action, or null when the brain could not be reached or made no sense.</summary>
    BrainMove? Next(BrainAsk ask, CancellationToken ct);
    /// <summary>How many times it was asked in this run.</summary>
    int Calls { get; }
}
