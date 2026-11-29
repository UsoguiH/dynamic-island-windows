using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Island.Lab.Auto;

public enum StepKind { Click, DoubleClick, RightClick, MiddleClick, Drag, Type, Keys, Scroll, Wait, Macro, Goal }
public enum RiskLevel { Safe, Approve }

/// <summary>Which window a step happens in: the program, the kind of window, what it was called, and for a browser the site.</summary>
public sealed class WindowSig
{
    public string Exe { get; set; } = "";       // full path, to start it again
    public string ExeName { get; set; } = "";   // "chrome.exe"
    public string Class { get; set; } = "";
    public string Title { get; set; } = "";
    public string AppId { get; set; } = "";     // a Store app's launch name
    public string Url { get; set; } = "";       // a browser: the page it was on
    public int W { get; set; }
    public int H { get; set; }
    /// <summary>Where it stood on the screen when taught (so he can look where the thing was, and see that it has moved).</summary>
    public int X { get; set; }
    public int Y { get; set; }

    [JsonIgnore] public bool IsBrowser => Wins.IsBrowserExe(ExeName);
    /// <summary>"chatgpt.com" for a browser page, else "".</summary>
    [JsonIgnore] public string Site => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "";
    /// <summary>What to call the app in a sentence: "Notepad", "chatgpt.com".</summary>
    [JsonIgnore] public string AppName => Site.Length > 0 ? Site : ExeName.Length > 0 ? Skill.Pretty(Path.GetFileNameWithoutExtension(ExeName)) : Title;

    public bool SameApp(WindowSig o) => ExeName.Equals(o.ExeName, StringComparison.OrdinalIgnoreCase) && (ExeName.Length > 0 || Class == o.Class);
}

/// <summary>
/// One thing on the screen, described three ways so that it can be found again whatever changed: by name (UI
/// Automation), by look (a picture of it and of what is around it), and by place.
/// </summary>
public sealed class Target
{
    // ---- by name
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Class { get; set; } = "";
    public string Framework { get; set; } = "";
    public string Type { get; set; } = "";       // "Button", "Edit"… ("" when Windows could not say what it is)
    public List<UiaPart> Path { get; set; } = new();
    public bool Password { get; set; }
    /// <summary>The name was read only after the click had landed: it may describe what the click brought up. The look is trusted first.</summary>
    public bool NameLate { get; set; }
    /// <summary>Its size when taught (to tell a small button from a whole pane with the same name).</summary>
    public int W { get; set; }
    public int H { get; set; }

    // ---- by look
    /// <summary>A tight picture of it (file name inside the skill's img folder).</summary>
    public string Image { get; set; } = "";
    /// <summary>A wider picture, the thing in its surroundings.</summary>
    public string Context { get; set; } = "";
    /// <summary>Where the pressed point is inside the tight picture.</summary>
    public int ImgDx { get; set; }
    public int ImgDy { get; set; }
    /// <summary>The picture is too plain to look for (a blank area): only its place can be used.</summary>
    public bool Plain { get; set; }

    // ---- by place
    /// <summary>The pressed point inside the window, 0–1 across and down.</summary>
    public double RelX { get; set; }
    public double RelY { get; set; }
    /// <summary>The same point in pixels from the window's top-left (exact when the window has the same size).</summary>
    public int WinX { get; set; }
    public int WinY { get; set; }
    /// <summary>The pressed point inside the control, 0–1 (a click at the right end of a slider stays at the right end).</summary>
    public double InX { get; set; } = 0.5;
    public double InY { get; set; } = 0.5;

    [JsonIgnore] public bool HasName => Type.Length > 0 && (Name.Length > 0 || Uia.StableId(Id));
    [JsonIgnore] public bool HasLook => Image.Length > 0 && !Plain;
    /// <summary>What a person would call it.</summary>
    [JsonIgnore] public string Label => Name.Length > 0 ? Name : "";

    public UiaNode AsNode() => new() { Name = Name, Id = Id, Class = Class, Framework = Framework, Type = Uia.TypeId(Type), Path = Path, Password = Password };
}

/// <summary>What happened right after a step when it was taught: the sign that it worked.</summary>
public sealed class Expect
{
    /// <summary>"none", "window" (a new one opened), "close" (its window went away), "title" (the title changed), "change" (the picture changed).</summary>
    public string Kind { get; set; } = "none";
    public string Title { get; set; } = "";
    public string Class { get; set; } = "";
    public string ExeName { get; set; } = "";
}

/// <summary>One raw input of a macro: seconds from its start, what, and two numbers (key: scan code and extended; mouse: x, y or the button).</summary>
public sealed class MacroEvent
{
    public double T { get; set; }
    /// <summary>"kd" key down, "ku" key up, "md" button down, "mu" button up, "mv" relative move, "wh" wheel.</summary>
    public string K { get; set; } = "";
    public int A { get; set; }
    public int B { get; set; }
    public int Vk { get; set; }
}

public sealed class Step
{
    public StepKind Kind { get; set; }
    /// <summary>The step in words ("Choose MP4").</summary>
    public string Goal { get; set; } = "";
    public WindowSig Window { get; set; } = new();
    public Target? Target { get; set; }
    public Target? DragTo { get; set; }

    /// <summary>Type: the text. Goal: what Claude is asked to do.</summary>
    public string Text { get; set; } = "";
    /// <summary>It was typed into a password box: the text was never kept, and he asks you for it.</summary>
    public bool Secret { get; set; }
    /// <summary>The typed text is everything the box held afterwards: it may be put there in one go, replacing what is in it.</summary>
    public bool Whole { get; set; }
    /// <summary>The text is different each time ("the file name"): the run asks for it, or takes it from the run's inputs.</summary>
    public string Param { get; set; } = "";
    /// <summary>
    /// A text that is different each time is written by him from what you ask for ("a logo like Pringles" becomes
    /// the whole request, said the right way), not typed as you gave it. Null: nobody chose: he writes it when what
    /// the lesson typed there reads like a request or a message, and types a short value (a name, a number) as it is.
    /// </summary>
    public bool? Writes { get; set; }
    /// <summary>The name it had before "different each time" was switched off on the card (switched on again, it has it back).</summary>
    [JsonIgnore] public string ParamWas = "";
    /// <summary>Keys: a shortcut, modifiers first (["Ctrl", "S"]).</summary>
    public List<string> Keys { get; set; } = new();
    /// <summary>Scroll: wheel notches, up positive.</summary>
    public double Scroll { get; set; }
    public bool ScrollSideways { get; set; }
    /// <summary>Wait: seconds.</summary>
    public double Seconds { get; set; }
    public List<MacroEvent>? Macro { get; set; }
    /// <summary>Keys with nothing to aim at: a small picture of the screen they were pressed on, and whether it stood still.</summary>
    public string Screen { get; set; } = "";
    public bool ScreenStill { get; set; }
    /// <summary>A performance in a game: pictures of the game while you played it (the first as you began, the last when you had finished).</summary>
    public List<GameScene> Scenes { get; set; } = new();
    /// <summary>A performance in a game: what the screen shows when what it was for has been achieved (Claude's sentence, from the pictures).</summary>
    public string Done { get; set; } = "";
    /// <summary>A performance in a game: the moments you used something (see <see cref="GameBeat"/>). With them he can go there by himself, wherever he starts.</summary>
    public List<GameBeat> Beats { get; set; } = new();

    /// <summary>How long you waited before doing it (he is at least this patient).</summary>
    public double WaitBefore { get; set; }
    public Expect Expect { get; set; } = new();

    public RiskLevel Risk { get; set; }
    public string RiskWhy { get; set; } = "";
    /// <summary>You answered "Always for this skill" on this step.</summary>
    public bool Allowed { get; set; }

    /// <summary>Input as a game reads it: scan codes, relative mouse.</summary>
    public bool Hardware { get; set; }
    /// <summary>Not being able to do it is fine (a notice that only sometimes shows).</summary>
    public bool Optional { get; set; }
    /// <summary>Switched off in the automation's dashboard: a run leaves it out.</summary>
    public bool Off { get; set; }
    /// <summary>Added by hand in the dashboard, in words (it may be taken away again there).</summary>
    public bool Added { get; set; }
    public string Color { get; set; } = "";

    [JsonIgnore] public bool IsClick => Kind is StepKind.Click or StepKind.DoubleClick or StepKind.RightClick or StepKind.MiddleClick;
    [JsonIgnore] public bool NeedsTarget => IsClick || Kind == StepKind.Drag;
}

/// <summary>The game at one moment of a performance: a small picture, and whether a pointer was on the screen (a menu) or not (the world).</summary>
public sealed class GameScene
{
    public double T { get; set; }
    public string File { get; set; } = "";
    public bool Pointer { get; set; }
}

/// <summary>
/// A moment of a performance in a game when you pressed a key that is not a walking key: you used something there
/// (talked, took, opened, went on in a talk). The game as it was just before the press is kept, and Claude, reading
/// the lesson, marks the prompt the game showed for it: that prompt showing again is how he knows he has arrived.
/// </summary>
/// <summary>What he wrote from what you asked for: one text for each thing asked (the job is done once for each).</summary>
public sealed class WrittenText
{
    /// <summary>What you asked for, as you typed it.</summary>
    public string From { get; set; } = "";
    public List<string> Texts { get; set; } = new();
    /// <summary>What he says he did, in a few words.</summary>
    public string Say { get; set; } = "";
}

public sealed class GameBeat
{
    /// <summary>Seconds into the performance.</summary>
    public double T { get; set; }
    /// <summary>The key (1, 2, 4: a mouse button).</summary>
    public int Vk { get; set; }
    public double Held { get; set; }
    /// <summary>The game a moment before the press (small).</summary>
    public string File { get; set; } = "";
    /// <summary>Where the game's prompt for it is in that picture (W 0: it showed none).</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; }
    public int H { get; set; }
    /// <summary>The prompt says which thing it is about ("Talk to Bull"), not only what to do ("Talk").</summary>
    public bool Named { get; set; }
    /// <summary>The thing it was for, in words it can be found by in another picture.</summary>
    public string What { get; set; } = "";
    /// <summary>The press needed no place (a jump on the way): left out.</summary>
    public bool Idle { get; set; }
    /// <summary>Claude has looked at it.</summary>
    public bool Read { get; set; }
}

public sealed class ScheduleSpec
{
    /// <summary>"daily" (at <see cref="At"/>), "days" (at <see cref="At"/>, on <see cref="Days"/>), "every" (<see cref="Minutes"/>), "off".</summary>
    public string Kind { get; set; } = "off";
    public string At { get; set; } = "09:00";
    public int Minutes { get; set; } = 60;
    /// <summary>"days": which days of the week, one bit each, Monday first (1) to Sunday (64).</summary>
    public int Days { get; set; } = 31;
    public DateTime LastRun { get; set; }
}

/// <summary>A job he was shown once: its name, where it happens, and its steps.</summary>
public sealed class Skill
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The whole job in a sentence.</summary>
    public string Summary { get; set; } = "";
    public DateTime Created { get; set; }
    public DateTime LastRun { get; set; }
    public int Runs { get; set; }
    public string LastResult { get; set; } = "";
    public List<Step> Steps { get; set; } = new();
    /// <summary>Taught in a game: his input is sent the way games read it, and your timing is kept.</summary>
    public bool Game { get; set; }
    /// <summary>How many times in a row a run does it (0 = until stopped).</summary>
    public int Repeat { get; set; } = 1;
    public ScheduleSpec Schedule { get; set; } = new();
    /// <summary>Claude has read it and rewritten the steps as goals.</summary>
    public bool Understood { get; set; }
    /// <summary>May use the app's own "press" (no mouse) where the app offers it.</summary>
    public bool Quiet { get; set; } = true;
    /// <summary>
    /// What you gave the last time for the texts that are different each time, by their name: offered again the next
    /// time, and used when nobody is there to ask (a run by the clock).
    /// </summary>
    public Dictionary<string, string> Inputs { get; set; } = new();
    /// <summary>
    /// What he wrote the last time from what you asked for, by the text's name: typed again when you ask for the
    /// same, and when nobody is there to ask (a run by the clock).
    /// </summary>
    public Dictionary<string, WrittenText> Written { get; set; } = new();
    /// <summary>
    /// What you told him about this job, a line each ("Skip what is already done"): Claude reads them whenever
    /// something is not as it was shown. They can make him more careful, never less.
    /// </summary>
    public List<string> Rules { get; set; } = new();
    /// <summary>A game: what the keys you used do in it, as far as the lesson showed ("W A S D walk, F uses what is in front").</summary>
    public string Controls { get; set; } = "";

    [JsonIgnore] public string Folder = "";
    [JsonIgnore] public string ImgFolder => Path.Combine(Folder, "img");

    public static readonly string[] Colors = ["#3B82F6", "#E23D96", "#22B558", "#F2801C", "#8B5CF6", "#06B6D4", "#EAB308", "#EF4444"];

    public Frame? Picture(string name) => name.Length == 0 ? null : Frame.LoadPng(Path.Combine(ImgFolder, name));

    /// <summary>"mspaint" → "Paint"-ish: a program's file name as a word.</summary>
    public static string Pretty(string exe)
    {
        string s = exe.Replace('_', ' ').Replace('-', ' ').Trim();
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }
}

/// <summary>Where skills live on disk: one folder each, under %APPDATA%\Island\skills.</summary>
public static class SkillStore
{
    /// <summary>Tests point this somewhere else.</summary>
    public static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Island", "skills");

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string NewId() => DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

    public static List<Skill> All()
    {
        var list = new List<Skill>();
        if (!Directory.Exists(Root)) return list;
        foreach (var dir in Directory.GetDirectories(Root))
            if (Load(dir) is { } s) list.Add(s);
        list.Sort((a, b) => b.Created.CompareTo(a.Created));
        return list;
    }

    public static Skill? Load(string folder)
    {
        try
        {
            string file = Path.Combine(folder, "skill.json");
            if (!File.Exists(file)) return null;
            var s = JsonSerializer.Deserialize<Skill>(File.ReadAllText(file), Json);
            if (s == null) return null;
            s.Folder = folder;
            if (s.Id.Length == 0) s.Id = Path.GetFileName(folder);
            return s;
        }
        catch (Exception ex) { Diag.Log($"auto: skill {folder} unreadable: {ex.Message}"); return null; }
    }

    public static Skill? Get(string id) => id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? null : Load(Path.Combine(Root, id));

    /// <summary>Writes the skill (to a temporary file first, so a crash never leaves half a skill).</summary>
    public static void Save(Skill s)
    {
        if (s.Id.Length == 0) s.Id = NewId();
        if (s.Folder.Length == 0) s.Folder = Path.Combine(Root, s.Id);
        Directory.CreateDirectory(s.Folder);
        string file = Path.Combine(s.Folder, "skill.json"), tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, file, true);
    }

    public static void Delete(Skill s)
    {
        try { if (s.Folder.Length > 0 && Directory.Exists(s.Folder) && Path.GetFullPath(s.Folder).StartsWith(Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase)) Directory.Delete(s.Folder, true); }
        catch (Exception ex) { Diag.Log("auto: delete skill: " + ex.Message); }
    }
}
