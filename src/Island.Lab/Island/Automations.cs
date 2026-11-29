using Island.Lab.Auto;
using Island.Lab.Motion;

namespace Island.Lab.Island;

/// <summary>
/// The Automations tab, past its list: one automation's dashboard. Four things can be decided about a job, and no
/// more are ever on the screen at once: when it runs, what he should know about it (your rules), which of its steps
/// he does, and how its past runs went. Each is a tile that says in words how it stands now; a click opens it into
/// a page with one question on it. What is changed is kept at once (there is no Save).
/// </summary>
public sealed class Automations
{
    /// <summary>The automation whose dashboard is open ("": the list).</summary>
    public string OpenId { get; private set; } = "";
    /// <summary>The page that is open ("": the four tiles): "when", "rules", "steps", "history".</summary>
    public string Page { get; private set; } = "";
    string _lastPage = "when";
    /// <summary>The page to draw (while it folds back into its tile it is still that page).</summary>
    public string ShownPage => Page.Length > 0 ? Page : _lastPage;
    /// <summary>The dashboard is folding back into its row of the list.</summary>
    public bool Closing { get; private set; }
    /// <summary>0: the list, 1: the dashboard. 0: the tiles, 1: a page.</summary>
    public readonly Spring Open = new(0, new SpringSpec(0.44f, 0.84f), 0.002f), PageK = new(0, new SpringSpec(0.42f, 0.84f), 0.002f);
    /// <summary>Where each automation's row is in the list (the dashboard grows out of its row, and folds back into it).</summary>
    public readonly Dictionary<string, System.Drawing.RectangleF> Rows = new();
    public System.Drawing.RectangleF FromRow;

    /// <summary>Where you type: a rule, a step in words, or the automation's new name.</summary>
    public readonly TextField Field = new("");
    public bool Renaming { get; private set; }
    /// <summary>Which five of the steps are shown.</summary>
    public int StepPage;
    public const int StepsPerPage = 5, MaxRules = 5;
    /// <summary>When a thing was last pressed (it gives a little under the press).</summary>
    public readonly Dictionary<string, double> Pressed = new();

    public static readonly string[] Suggestions = ["Skip what is already done", "Never spend money", "Stop if you are not sure"];
    public static readonly (int Minutes, string Label)[] Every = [(15, "15 min"), (30, "30 min"), (60, "1 hour"), (120, "2 hours"), (240, "4 hours")];
    public static readonly (int Times, string Label)[] Repeats = [(1, "Once"), (3, "3 times"), (10, "10 times"), (0, "Until I stop")];

    public Skill? Skill(AutoHost h) => OpenId.Length == 0 ? null : h.All.FirstOrDefault(s => s.Id == OpenId);

    public void Update(IslandModel m, float dt)
    {
        Open.Step(dt); PageK.Step(dt);
        var h = SkillsUi.Host;
        if (OpenId.Length == 0) return;
        // (it was forgotten somewhere else, or it has folded all the way back)
        if (Skill(h) == null || Closing && Open.Value < 0.015f) { Shut(m); return; }
        // (the island went on to something else: nothing of this keeps the keyboard)
        if ((m.Mode != Mode.Full || m.Tabs.Selected != "skills") && (m.Focused == Field || Renaming)) { Renaming = false; if (m.Focused == Field) m.FocusField(null); }
        if (Renaming && m.Focused != Field) { Renaming = false; Field.Clear(); }
    }

    void Shut(IslandModel m)
    {
        OpenId = ""; Page = ""; Closing = false; Renaming = false;
        Open.Snap(0); PageK.Snap(0);
        if (m.Focused == Field) m.FocusField(null);
    }

    void Press(IslandModel m, string key) => Pressed[key] = m.Clock;

    static bool Time(string at, out int h, out int min)
    {
        h = 9; min = 0;
        var p = at.Split(':');
        return p.Length == 2 && int.TryParse(p[0], out h) && int.TryParse(p[1], out min) && h is >= 0 and <= 23 && min is >= 0 and <= 59;
    }

    /// <summary>A step that is looked for on the screen can be "only if it is there"; the others are done or not done.</summary>
    public static bool CanBeOptional(Step s) => s.NeedsTarget;

    /// <summary>"Always", "If it's there", "Off".</summary>
    public static int StateOf(Step s) => s.Off ? 2 : s.Optional && CanBeOptional(s) ? 1 : 0;

    /// <summary>A click on something of the dashboard ("sk:au:…").</summary>
    public void Act(IslandModel m, SkillsUi ui, string[] p)
    {
        if (p.Length < 3) return;
        var h = SkillsUi.Host;
        string rest = string.Join(":", p.Skip(3));
        int N() => int.TryParse(rest, out int n) ? n : -1;
        if (p[2] == "open")
        {
            if (h.All.FirstOrDefault(x => x.Id == rest) is not { } s) return;
            OpenId = s.Id; Page = ""; Closing = false; Renaming = false; StepPage = 0;
            FromRow = Rows.TryGetValue(s.Id, out var r) ? r : default;
            Open.Snap(0); Open.To(1); PageK.Snap(0);
            Field.Clear();
            return;
        }
        if (Skill(h) is not { } skill) return;
        var sc = skill.Schedule;
        // (while he is doing it nothing of it is changed: the run has its own copy, and keeps it when it ends)
        bool looks = p[2] is "back" or "tile" or "field" || p[2] == "step" && p.Length > 3 && p[3] is "page" or "row" || p[2] == "rule" && p.Length > 3 && p[3] == "row";
        if (!looks && h.Doing(skill)) { m.ShowToast("Not while I am doing it"); return; }
        switch (p[2])
        {
            case "back":
                if (Renaming) { Renaming = false; m.FocusField(null); }
                else if (Page.Length > 0) { _lastPage = Page; Page = ""; PageK.To(0); Field.Clear(); }
                else { Closing = true; Open.To(0); FromRow = Rows.TryGetValue(skill.Id, out var r) ? r : FromRow; }
                break;
            case "tile" when rest is "when" or "rules" or "steps" or "history":
                Page = _lastPage = rest; PageK.To(1); StepPage = 0; Renaming = false;
                Field.Clear();
                Field.Placeholder = rest == "rules" ? "Write a rule…" : "Add a step in words…";
                break;
            case "run":
                Shut(m);
                ui.StartRun(m, skill);
                break;
            case "forget":
                if (ui.Forgetting.Id == skill.Id) { ui.Forgetting = default; Shut(m); h.Delete(skill); m.ShowToast("Forgotten"); }
                else ui.Forgetting = (skill.Id, m.Clock + 3.5);
                break;
            case "name":
                Renaming = true; Field.Set(skill.Name); Field.Placeholder = "Its name";
                m.FocusField(Field);
                break;
            case "field":
                if (!Renaming && Page is "rules" or "steps") m.FocusField(Field);
                else if (Renaming) m.FocusField(Field);
                break;

            // ---- when
            case "when" when rest is "off" or "daily" or "days" or "every":
                h.Reschedule(skill, kind: rest);
                Press(m, "when"); SkillsUi.React(m, 1.05f);
                break;
            case "hour" or "min" when int.TryParse(rest, out int by) && by != 0:
            {
                Time(sc.At, out int hh, out int mm);
                if (p[2] == "hour") hh = ((hh + by) % 24 + 24) % 24;
                else mm = ((mm / 5 * 5 + by) % 60 + 60) % 60;
                h.Reschedule(skill, at: $"{hh:00}:{mm:00}");
                Press(m, p[2] + rest);
                break;
            }
            case "day" when N() is >= 0 and <= 6 and var day:
            {
                int mask = (sc.Days & 127) ^ (1 << day);
                if (mask == 0) break;                              // (its last day stays: a job "on no day" is "only when you ask")
                h.Reschedule(skill, days: mask);
                Press(m, "day" + day);
                break;
            }
            case "every" when N() is > 0 and var minutes:
                h.Reschedule(skill, kind: "every", minutes: minutes);
                Press(m, "every");
                break;
            case "rep" when N() is >= 0 and var times:
                skill.Repeat = times; h.Changed(skill);
                Press(m, "rep");
                break;

            // ---- rules
            case "rule" when p.Length > 3:
                if (p[3] == "add") AddRule(m, skill, Field.Text);
                else if (p[3] == "sug" && p.Length > 4 && int.TryParse(p[4], out int si) && si >= 0 && si < Suggestions.Length) AddRule(m, skill, Suggestions[si], typed: false);
                else if (p[3] == "del" && p.Length > 4 && int.TryParse(p[4], out int ri) && ri >= 0 && ri < skill.Rules.Count) { skill.Rules.RemoveAt(ri); h.Changed(skill); }
                break;

            // ---- steps
            case "step" when p.Length > 3:
            {
                int i = p.Length > 4 && int.TryParse(p[4], out int n) ? n : -1;
                bool has = i >= 0 && i < skill.Steps.Count;
                switch (p[3])
                {
                    // a text he types: "the same every time", or "different each time" (then he asks for it before each run)
                    case "param" when has && skill.Steps[i] is { Kind: StepKind.Type, Secret: false } ps:
                        SkillsUi.NextKind(ps);
                        h.Changed(skill);
                        Press(m, "param" + i);
                        break;
                    case "state" when has:
                    {
                        var st = skill.Steps[i];
                        int next = (StateOf(st) + 1) % 3;
                        if (next == 1 && !CanBeOptional(st)) next = 2;
                        st.Off = next == 2; st.Optional = next == 1;
                        h.Changed(skill);
                        Press(m, "state" + i);
                        break;
                    }
                    case "risk" when has && skill.Steps[i].Risk == RiskLevel.Approve:
                        skill.Steps[i].Allowed = !skill.Steps[i].Allowed; h.Changed(skill);
                        Press(m, "risk" + i);
                        break;
                    case "del" when has && skill.Steps[i].Added:
                        skill.Steps.RemoveAt(i); h.Changed(skill);
                        StepPage = Math.Min(StepPage, Math.Max(0, (skill.Steps.Count - 1) / StepsPerPage));
                        break;
                    case "page" when i >= 0:
                        StepPage = Math.Clamp(i, 0, Math.Max(0, (skill.Steps.Count - 1) / StepsPerPage));
                        break;
                    case "add": AddStep(m, skill, Field.Text); break;
                }
                break;
            }
        }
    }

    void AddRule(IslandModel m, Skill skill, string text, bool typed = true)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text.Length == 0) { if (typed) m.FocusField(Field); return; }
        if (skill.Rules.Count >= MaxRules) { m.ShowToast($"{MaxRules} rules is the most"); return; }
        if (text.Length > 200) text = text[..200];
        if (skill.Rules.Any(r => string.Equals(r, text, StringComparison.OrdinalIgnoreCase))) { if (typed) Field.Clear(); return; }
        skill.Rules.Add(text);
        SkillsUi.Host.Changed(skill);
        Pressed["rule" + (skill.Rules.Count - 1)] = m.Clock;
        SkillsUi.React(m, 1.06f);
        if (typed) { Field.Clear(); m.FocusField(Field); }
    }

    void AddStep(IslandModel m, Skill skill, string text)
    {
        if (text.Trim().Length == 0) { m.FocusField(Field); return; }
        if (SkillsUi.Host.AddGoal(skill, text) == null) { m.ShowToast("Not now"); return; }
        StepPage = (skill.Steps.Count - 1) / StepsPerPage;
        Pressed["step" + (skill.Steps.Count - 1)] = m.Clock;
        SkillsUi.React(m, 1.06f);
        Field.Clear(); m.FocusField(Field);
    }

    /// <summary>Enter in the box: the name is kept, the rule or the step is added.</summary>
    public void Enter(IslandModel m)
    {
        if (Skill(SkillsUi.Host) is not { } skill) return;
        if (Renaming)
        {
            string name = Field.Text.ReplaceLineEndings(" ").Trim();
            if (name.Length > 40) name = name[..40];
            if (name.Length > 0 && name != skill.Name && !SkillsUi.Host.Doing(skill)) { skill.Name = name; SkillsUi.Host.Changed(skill); }
            Renaming = false; Field.Clear(); m.FocusField(null);
        }
        else if (Page == "rules") AddRule(m, skill, Field.Text);
        else if (Page == "steps") AddStep(m, skill, Field.Text);
    }

    /// <summary>Esc in the box: nothing is kept.</summary>
    public void Escape(IslandModel m)
    {
        Renaming = false; Field.Clear();
        m.FocusField(null);
    }
}
