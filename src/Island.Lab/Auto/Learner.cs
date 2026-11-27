namespace Island.Lab.Auto;

/// <summary>
/// Understanding, first pass: every step gets a name in words the moment it is recorded, by rules (no waiting, no
/// network). Claude then reads the lesson with its pictures and rewrites the steps as goals (see <see cref="Brain"/>);
/// when Claude is not available these names are what the skill keeps.
/// </summary>
public static class Learner
{
    /// <summary>A step in a few words: "Choose MP4", "Type “holiday”", "Press Ctrl+S".</summary>
    public static string Describe(Step s)
    {
        string name = Short(s.Target?.Label ?? "", 34);
        string type = s.Target?.Type ?? "";
        string app = s.Window.AppName;
        switch (s.Kind)
        {
            case StepKind.Click:
                if (name.Length == 0) return app.Length > 0 ? $"Click in {app}" : "Click";
                return type switch
                {
                    "RadioButton" or "ListItem" or "MenuItem" or "TreeItem" or "DataItem" => $"Choose {name}",
                    "TabItem" => $"Open the {name} tab",
                    "CheckBox" => $"Tick {name}",
                    "Edit" or "ComboBox" or "Document" => $"Click in {name}",
                    "Hyperlink" => $"Open {name}",
                    _ => $"Click {name}",
                };
            case StepKind.DoubleClick: return name.Length > 0 ? $"Open {name}" : "Double-click";
            case StepKind.RightClick: return name.Length > 0 ? $"Right-click {name}" : "Right-click";
            case StepKind.MiddleClick: return name.Length > 0 ? $"Middle-click {name}" : "Middle-click";
            case StepKind.Drag:
                string to = Short(s.DragTo?.Label ?? "", 24);
                return name.Length > 0 && to.Length > 0 && to != name ? $"Drag {name} to {to}" : name.Length > 0 ? $"Drag {name}" : "Drag";
            case StepKind.Type:
                if (s.Secret) return name.Length > 0 ? $"Type the password in {name}" : "Type the password";
                if (s.Param.Length > 0) return name.Length > 0 ? $"Type {s.Param} in {name}" : $"Type {s.Param}";
                string text = Short(s.Text.Replace('\n', ' '), 26);
                return name.Length > 0 && name != text ? $"Type “{text}” in {name}" : $"Type “{text}”";
            case StepKind.Keys: return "Press " + string.Join("+", s.Keys);
            case StepKind.Scroll: return s.ScrollSideways ? (s.Scroll > 0 ? "Scroll right" : "Scroll left") : s.Scroll > 0 ? "Scroll up" : "Scroll down";
            case StepKind.Wait: return $"Wait {s.Seconds:0.#} s";
            case StepKind.Macro:
                int keys = s.Macro?.Count(e => e.K == "kd") ?? 0;
                return keys > 0 ? $"Play {keys} key{(keys == 1 ? "" : "s")} · {s.Seconds:0.#} s" : $"Play the mouse · {s.Seconds:0.#} s";
            case StepKind.Goal: return Short(s.Text, 60);
        }
        return s.Kind.ToString();
    }

    /// <summary>A name for the whole job, from what it ends with and where: "Export video", "Send in chatgpt.com".</summary>
    public static string NameFor(Skill skill)
    {
        var named = skill.Steps.LastOrDefault(s => s.IsClick && (s.Target?.Label.Length ?? 0) is > 1 and <= 28);
        string app = skill.Steps.FirstOrDefault()?.Window.AppName ?? "";
        if (named != null) return Short(named.Target!.Label, 28);
        if (app.Length > 0) return $"{app} job";
        return "New skill";
    }

    /// <summary>The apps and sites a skill was taught in ("reel.exe", "chatgpt.com"): anything else is outside the lesson.</summary>
    public static HashSet<string> Lesson(Skill skill)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in skill.Steps)
        {
            if (s.Window.ExeName.Length > 0 && !s.Window.IsBrowser) set.Add(s.Window.ExeName);
            if (s.Window.Site.Length > 0) set.Add(s.Window.Site);
            if (s.Window.IsBrowser && s.Window.Site.Length == 0) set.Add(s.Window.ExeName);
        }
        return set;
    }

    /// <summary>What the risk gate needs to know about a step as it was taught.</summary>
    public static RiskInput RiskOf(Step s, bool taught, string context = "", bool outside = false) => new()
    {
        Label = s.Target?.Label ?? "",
        Kind = s.Kind,
        Keys = s.Keys,
        WindowTitle = s.Window.Title,
        Url = s.Window.Url,
        Context = context,
        Taught = taught,
        Outside = outside,
        Password = s.Secret || s.Target?.Password == true,
    };

    public static string Short(string s, int n)
    {
        s = s.Trim();
        return s.Length <= n ? s : s[..(n - 1)].TrimEnd() + "…";
    }
}
