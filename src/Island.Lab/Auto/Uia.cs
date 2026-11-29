using System.Collections.Concurrent;
using System.Text;
using Interop.UIAutomationClient;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>One step on the way from a window down to a control: what kind of thing, what it is called.</summary>
public sealed record UiaPart(int Type, string Name, string Id, string Class);

/// <summary>
/// A control as Windows describes it (UI Automation): enough to recognise it again another day, to say what it is,
/// and to press it without the mouse.
/// </summary>
public sealed class UiaNode
{
    public string Name = "", Id = "", Class = "", Framework = "", Value = "", Help = "";
    public int Type;
    public RECT Rect;
    public bool Enabled = true, Offscreen, Password, Focusable, CanInvoke, CanToggle, CanSelect, CanExpand, CanSetValue;
    public nint Hwnd;
    /// <summary>Its parents, from the one just under the window down to the one that holds it.</summary>
    public List<UiaPart> Path = new();
    internal IUIAutomationElement? El;

    public string TypeName => Uia.TypeName(Type);
    /// <summary>What a person would call it: its name, else its tooltip, else what is written in it.</summary>
    public string Label => Name.Length > 0 ? Name : Help.Length > 0 ? Help : !Password && Value.Length > 0 ? Value : Id;
    public bool Pressable => CanInvoke || CanToggle || CanSelect || CanExpand;
    public override string ToString() => $"{TypeName} \"{Label}\" id={Id} {Rect}";
}

/// <summary>
/// Windows UI Automation: the names behind the pixels. Desktop apps, browsers and Electron apps all describe their
/// buttons, fields and links here. Every call runs on a worker thread with a time limit, so an app that has frozen
/// (or a button whose press opens a blocking dialog) can never freeze Bloub.
/// </summary>
public static class Uia
{
    // ------------------------------------------------------------ the worker: one thread, replaced if a call gets stuck

    sealed class Worker
    {
        public readonly BlockingCollection<Action> Q = new();
        public volatile bool Abandoned;
        public Worker()
        {
            var t = new Thread(() => { foreach (var a in Q.GetConsumingEnumerable()) { a(); if (Abandoned) break; } }) { IsBackground = true, Name = "auto-uia" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }
    }

    static Worker? _worker;
    static readonly object _lock = new();
    static IUIAutomation? _auto;
    static IUIAutomationCacheRequest? _cache;

    /// <summary>How many calls gave up waiting (an app that does not answer). For the log.</summary>
    public static int Timeouts;

    static T Run<T>(Func<IUIAutomation, T> f, T fallback, int timeoutMs = 2500)
    {
        Worker w;
        lock (_lock) w = _worker ??= new Worker();
        var done = new ManualResetEventSlim();
        T result = fallback;
        w.Q.Add(() =>
        {
            try { result = f(Auto()); }
            catch (Exception ex) { if (ex is not System.Runtime.InteropServices.COMException) Diag.Log("auto: uia: " + ex.Message); }
            finally { done.Set(); }
        });
        if (done.Wait(timeoutMs)) return result;
        // stuck inside another app: leave that thread to come back by itself, and carry on with a new one
        Interlocked.Increment(ref Timeouts);
        lock (_lock) if (_worker == w) { w.Abandoned = true; w.Q.CompleteAdding(); _worker = null; }
        return fallback;
    }

    static IUIAutomation Auto()
    {
        if (_auto != null) return _auto;
        var a = new CUIAutomation8();
        if (a is IUIAutomation2 a2) { try { a2.ConnectionTimeout = 2000; a2.TransactionTimeout = 2500; a2.AutoSetFocus = 0; } catch { } }
        var c = a.CreateCacheRequest();
        foreach (int p in CachedProps) c.AddProperty(p);
        _cache = c;
        return _auto = a;
    }

    static readonly int[] CachedProps =
    [
        UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_AutomationIdPropertyId, UIA_PropertyIds.UIA_ClassNamePropertyId,
        UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_BoundingRectanglePropertyId, UIA_PropertyIds.UIA_IsEnabledPropertyId,
        UIA_PropertyIds.UIA_IsOffscreenPropertyId, UIA_PropertyIds.UIA_IsPasswordPropertyId, UIA_PropertyIds.UIA_IsKeyboardFocusablePropertyId,
        UIA_PropertyIds.UIA_FrameworkIdPropertyId, UIA_PropertyIds.UIA_HelpTextPropertyId, UIA_PropertyIds.UIA_NativeWindowHandlePropertyId,
        UIA_PropertyIds.UIA_IsInvokePatternAvailablePropertyId, UIA_PropertyIds.UIA_IsTogglePatternAvailablePropertyId,
        UIA_PropertyIds.UIA_IsSelectionItemPatternAvailablePropertyId, UIA_PropertyIds.UIA_IsExpandCollapsePatternAvailablePropertyId,
        UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId, UIA_PropertyIds.UIA_ValueValuePropertyId,
    ];

    // ------------------------------------------------------------ describing

    static readonly string[] TypeNames =
    [
        "Button", "Calendar", "CheckBox", "ComboBox", "Edit", "Hyperlink", "Image", "ListItem", "List", "Menu", "MenuBar", "MenuItem", "ProgressBar",
        "RadioButton", "ScrollBar", "Slider", "Spinner", "StatusBar", "Tab", "TabItem", "Text", "ToolBar", "ToolTip", "Tree", "TreeItem", "Custom",
        "Group", "Thumb", "DataGrid", "DataItem", "Document", "SplitButton", "Window", "Pane", "Header", "HeaderItem", "Table", "TitleBar", "Separator",
        "SemanticZoom", "AppBar",
    ];

    public static string TypeName(int type) => type is >= 50000 and <= 50040 ? TypeNames[type - 50000] : type == 0 ? "" : "Control";
    public static int TypeId(string name) => Array.FindIndex(TypeNames, t => t.Equals(name, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? 50000 + i : 0;

    const int Button = 50000, CheckBox = 50002, ComboBox = 50003, Edit = 50004, Hyperlink = 50005, Image = 50006, ListItem = 50007, MenuItem = 50011,
        RadioButton = 50013, TabItem = 50019, Text = 50020, TreeItem = 50024, Custom = 50025, Group = 50026, DataItem = 50029, Document = 50030,
        SplitButton = 50031, Window = 50032, Pane = 50033, HeaderItem = 50035;

    /// <summary>Kinds of control a person presses or fills in.</summary>
    static bool Actionable(int type) => type is Button or CheckBox or ComboBox or Edit or Hyperlink or ListItem or MenuItem or RadioButton or TabItem or TreeItem or DataItem or SplitButton or HeaderItem
        or 50015 /* Slider */ or 50016 /* Spinner */;

    static string S(Func<string?> get) { try { return Clean(get() ?? ""); } catch { return ""; } }
    static int I(Func<int> get) { try { return get(); } catch { return 0; } }

    /// <summary>One line, no control characters, not endless.</summary>
    static string Clean(string s)
    {
        if (s.Length == 0) return s;
        var sb = new StringBuilder(Math.Min(s.Length, 200));
        foreach (char ch in s)
        {
            if (sb.Length >= 200) break;
            sb.Append(char.IsControl(ch) || ch is '​' or '‎' or '‏' or '﻿' ? ' ' : ch);
        }
        return sb.ToString().Trim();
    }

    static UiaNode Describe(IUIAutomationElement e, bool cached)
    {
        var n = new UiaNode { El = e };
        try
        {
            if (cached)
            {
                n.Name = S(() => e.CachedName); n.Id = S(() => e.CachedAutomationId); n.Class = S(() => e.CachedClassName);
                n.Type = I(() => e.CachedControlType); n.Framework = S(() => e.CachedFrameworkId); n.Help = S(() => e.CachedHelpText);
                var r = e.CachedBoundingRectangle; n.Rect = new RECT { Left = r.left, Top = r.top, Right = r.right, Bottom = r.bottom };
                n.Enabled = I(() => e.CachedIsEnabled) != 0; n.Offscreen = I(() => e.CachedIsOffscreen) != 0; n.Password = I(() => e.CachedIsPassword) != 0;
                n.Focusable = I(() => e.CachedIsKeyboardFocusable) != 0; n.Hwnd = e.CachedNativeWindowHandle;
                n.CanInvoke = B(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsInvokePatternAvailablePropertyId));
                n.CanToggle = B(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsTogglePatternAvailablePropertyId));
                n.CanSelect = B(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsSelectionItemPatternAvailablePropertyId));
                n.CanExpand = B(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsExpandCollapsePatternAvailablePropertyId));
                n.CanSetValue = B(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId));
                if (!n.Password) n.Value = S(() => e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ValueValuePropertyId) as string);
            }
            else
            {
                n.Name = S(() => e.CurrentName); n.Id = S(() => e.CurrentAutomationId); n.Class = S(() => e.CurrentClassName);
                n.Type = I(() => e.CurrentControlType); n.Framework = S(() => e.CurrentFrameworkId); n.Help = S(() => e.CurrentHelpText);
                var r = e.CurrentBoundingRectangle; n.Rect = new RECT { Left = r.left, Top = r.top, Right = r.right, Bottom = r.bottom };
                n.Enabled = I(() => e.CurrentIsEnabled) != 0; n.Offscreen = I(() => e.CurrentIsOffscreen) != 0; n.Password = I(() => e.CurrentIsPassword) != 0;
                n.Focusable = I(() => e.CurrentIsKeyboardFocusable) != 0; n.Hwnd = e.CurrentNativeWindowHandle;
                n.CanInvoke = B(e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_IsInvokePatternAvailablePropertyId));
                n.CanToggle = B(e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_IsTogglePatternAvailablePropertyId));
                n.CanSelect = B(e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_IsSelectionItemPatternAvailablePropertyId));
                n.CanExpand = B(e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_IsExpandCollapsePatternAvailablePropertyId));
                n.CanSetValue = B(e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId));
                if (!n.Password) n.Value = S(() => e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_ValueValuePropertyId) as string);
            }
        }
        catch { }
        return n;
    }

    static bool B(object? v) => v is bool b && b;

    /// <summary>Fills in the way down from the window to the control (its parents' kinds and names).</summary>
    static void FillPath(IUIAutomation a, UiaNode n, nint window)
    {
        if (n.El == null) return;
        var walker = a.ControlViewWalker;
        var parts = new List<UiaPart>();
        try
        {
            var p = walker.GetParentElement(n.El);
            for (int depth = 0; p != null && depth < 40; depth++)
            {
                nint h = 0; try { h = p.CurrentNativeWindowHandle; } catch { }
                if (h != 0 && (h == window || Root(h) != Root(window == 0 ? h : window) && window != 0)) break;
                int type = I(() => p.CurrentControlType);
                if (type == Window && h != 0 && Root(h) == h) break;
                string name = S(() => p.CurrentName);
                parts.Add(new UiaPart(type, name.Length <= 60 ? name : "", S(() => p.CurrentAutomationId), S(() => p.CurrentClassName)));
                p = walker.GetParentElement(p);
            }
        }
        catch { }
        parts.Reverse();
        // the nearest parents say the most; a very deep page keeps its last twelve
        n.Path = parts.Count > 12 ? parts.GetRange(parts.Count - 12, 12) : parts;
    }

    /// <summary>
    /// What is at a point of the screen. A click on the words or the icon inside a button is a click on the button:
    /// the pressable parent is what is returned.
    /// </summary>
    public static UiaNode? At(int x, int y, int timeoutMs = 1500) => Run<UiaNode?>(a =>
    {
        var e = a.ElementFromPoint(new tagPOINT { x = x, y = y });
        if (e == null) return null;
        var n = Describe(e, false);
        if (Wins.Ours(Root(TopWindowOf(e)))) return null;
        if (!n.Pressable && !Actionable(n.Type) || n.Type is Text or Image)
        {
            var walker = a.ControlViewWalker;
            var p = e;
            for (int up = 0; up < 3; up++)
            {
                try { p = walker.GetParentElement(p); } catch { p = null; }
                if (p == null) break;
                var pn = Describe(p, false);
                if (pn.Type is Window or Pane or Document or Group && !pn.Pressable) break;
                bool tight = pn.Rect.Contains(x, y) && pn.Rect.W <= Math.Max(600, n.Rect.W * 6) && pn.Rect.H <= Math.Max(220, n.Rect.H * 6);
                if (tight && (pn.Pressable || Actionable(pn.Type)))
                {
                    // (the inner words often carry the name the parent lacks)
                    if (pn.Name.Length == 0 && n.Name.Length > 0) pn.Name = n.Name;
                    n = pn;
                    break;
                }
            }
        }
        FillPath(a, n, Root(TopWindowOf(n.El!)));
        return n;
    }, null, timeoutMs);

    static nint TopWindowOf(IUIAutomationElement e)
    {
        try
        {
            var walker = Auto().ControlViewWalker;
            var p = e;
            for (int i = 0; p != null && i < 60; i++)
            {
                nint h = p.CurrentNativeWindowHandle;
                if (h != 0) return Root(h);
                p = walker.GetParentElement(p);
            }
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// Is this control part of a page (the document a browser or an app shows), or of the program's own frame: its
    /// tabs, its address bar, its toolbar? True: it is a document or has one above it. False: the way up to its
    /// window has none. Null: Windows could not say.
    /// </summary>
    public static bool? InPage(UiaNode n, int timeoutMs = 1200) => n.El == null ? null : Run<bool?>(a =>
    {
        var walker = a.ControlViewWalker;
        var p = n.El;
        for (int depth = 0; p != null && depth < 90; depth++)
        {
            int type = I(() => p.CurrentControlType);
            if (type == 0) return null;
            if (type == Document) return true;
            nint h = 0; try { h = p.CurrentNativeWindowHandle; } catch { }
            if (type == Window && h != 0 && Root(h) == h) return false;
            try { p = walker.GetParentElement(p); } catch { return null; }
        }
        return p == null ? false : null;
    }, null, timeoutMs);

    /// <summary>The control that has the keyboard, when it is in this window (null when it is somewhere else).</summary>
    public static UiaNode? FocusedIn(nint window, int timeoutMs = 800) => Run<UiaNode?>(a =>
    {
        var e = a.GetFocusedElement();
        return e == null || window == 0 || TopWindowOf(e) != Root(window) ? null : Describe(e, false);
    }, null, timeoutMs);

    /// <summary>The control that has the keyboard right now (is it a password box?).</summary>
    public static UiaNode? Focused(int timeoutMs = 800) => Run<UiaNode?>(a =>
    {
        var e = a.GetFocusedElement();
        return e == null ? null : Describe(e, false);
    }, null, timeoutMs);

    // ------------------------------------------------------------ finding again

    /// <summary>How sure a find is: 1 = its own id and name, the only one; lower = guessed from several or from a changed name.</summary>
    public sealed record Found(UiaNode Node, double Sure, string How);

    /// <summary>
    /// Looks in a window for the control that was taught: by its id, then its name and kind, then a close spelling.
    /// Several candidates: the one whose parents and place in the window fit best.
    /// <paramref name="relX"/>/<paramref name="relY"/>: where its centre was in the window, 0–1.
    /// </summary>
    public static Found? Find(nint window, UiaNode want, double relX = -1, double relY = -1, int timeoutMs = 3500) => Run<Found?>(a =>
    {
        var root = a.ElementFromHandle(window);
        if (root == null) return null;
        var typeCond = want.Type != 0 ? a.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, want.Type) : null;
        IUIAutomationCondition And(IUIAutomationCondition c) => typeCond == null ? c : a.CreateAndCondition(c, typeCond);

        List<UiaNode> All(IUIAutomationCondition cond)
        {
            var list = new List<UiaNode>();
            try
            {
                var arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, _cache);
                int n = arr?.Length ?? 0;
                for (int i = 0; i < n && i < 40; i++) list.Add(Describe(arr!.GetElement(i), true));
            }
            catch { }
            return list;
        }

        Found? Pick(List<UiaNode> c, double sure, string how)
        {
            c.RemoveAll(n => n.Rect.Empty && !n.Offscreen);
            if (c.Count == 0) return null;
            if (c.Count == 1) return new Found(c[0], sure, how);
            // several: parents and place decide
            GetWindowRect(window, out var wr);
            double best = -1, second = -1; UiaNode? pick = null;
            foreach (var n in c.Take(10))
            {
                FillPath(a, n, window);
                double s = PathFit(want.Path, n.Path) * 0.6;
                if (relX >= 0 && wr.W > 0 && wr.H > 0)
                {
                    double cx = (n.Rect.Left + n.Rect.W / 2.0 - wr.Left) / wr.W, cy = (n.Rect.Top + n.Rect.H / 2.0 - wr.Top) / wr.H;
                    s += 0.4 * Math.Max(0, 1 - Math.Sqrt((cx - relX) * (cx - relX) + (cy - relY) * (cy - relY)) * 2.5);
                }
                if (!n.Offscreen) s += 0.05;
                if (s > best) { second = best; best = s; pick = n; } else if (s > second) second = s;
            }
            // (two that fit equally well: he is honest about not being sure)
            double margin = Math.Clamp((best - second) * 2.5, 0, 1);
            return pick == null ? null : new Found(pick, sure * (0.55 + 0.45 * margin), how + $" (1 of {c.Count})");
        }

        // 1. its own id (when it has a real one: generated ids change every run)
        if (StableId(want.Id) && Pick(All(And(a.CreatePropertyCondition(UIA_PropertyIds.UIA_AutomationIdPropertyId, want.Id))), 1.0, "id") is { } byId)
        {
            // an id that now names something else entirely is not it
            if (want.Name.Length == 0 || byId.Node.Name.Length == 0 || NameFit(want.Name, byId.Node.Name) > 0.3 || want.Type == Edit) return byId;
        }
        // 2. its name and kind
        if (want.Name.Length > 0)
        {
            var exact = All(And(a.CreatePropertyCondition(UIA_PropertyIds.UIA_NamePropertyId, want.Name)));
            if (Pick(exact, 0.95, "name") is { } byName) return byName;
            IUIAutomationCondition? loose = null;
            try { loose = a.CreatePropertyConditionEx(UIA_PropertyIds.UIA_NamePropertyId, want.Name, PropertyConditionFlags.PropertyConditionFlags_IgnoreCase); } catch { }
            if (loose != null && Pick(All(And(loose)), 0.9, "name, any case") is { } byCase) return byCase;
        }
        // 3. everything of its kind: a close spelling ("Export…" for "Export"), or, nameless, the same parents and place
        if (typeCond != null)
        {
            var kind = All(typeCond);
            if (want.Name.Length > 0)
            {
                var close = kind.Where(n => NameFit(want.Name, n.Name) >= 0.72).OrderByDescending(n => NameFit(want.Name, n.Name)).ToList();
                if (close.Count > 0)
                {
                    double top = NameFit(want.Name, close[0].Name);
                    var tied = close.Where(n => top - NameFit(want.Name, n.Name) < 0.05).ToList();
                    if (Pick(tied, 0.5 + 0.3 * top, "close name") is { } byClose) return byClose;
                }
            }
            else if (kind.Count > 0 && Pick(kind, kind.Count == 1 ? 0.7 : 0.6, "kind and place") is { } byPlace) return byPlace;
        }
        return null;
    }, null, timeoutMs);

    /// <summary>An id a programmer gave it (not a number or a random string made up for this run).</summary>
    public static bool StableId(string id)
    {
        if (id.Length < 2 || id.Length > 80) return false;
        int digits = id.Count(char.IsDigit);
        if (digits == id.Length) return false;                        // "1001", "65432"
        if (digits > 6 && digits * 2 > id.Length) return false;       // mostly numbers
        if (id.Length >= 20 && id.Count(c => c is '-' or '_') >= 3 && digits >= 6) return false;   // looks like a GUID
        if (id.StartsWith(":r", StringComparison.Ordinal) || id.StartsWith("radix-", StringComparison.Ordinal) || id.StartsWith("headlessui-", StringComparison.Ordinal)) return false;   // web frameworks' per-load ids
        return true;
    }

    /// <summary>How alike two names are, 0–1, ignoring case, shortcuts ("&amp;Save", "Save\tCtrl+S") and trailing dots.</summary>
    public static double NameFit(string a, string b)
    {
        a = Norm(a); b = Norm(b);
        if (a.Length == 0 || b.Length == 0) return a.Length == b.Length ? 1 : 0;
        if (a == b) return 1;
        if (a.Length >= 4 && b.Length >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)))
            return 0.75 + 0.2 * Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length);
        int d = Edits(a, b);
        return Math.Max(0, 1 - (double)d / Math.Max(a.Length, b.Length));
    }

    static string Norm(string s)
    {
        int tab = s.IndexOf('\t');
        if (tab > 0) s = s[..tab];
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s) if (ch != '&' && ch != '…') sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString().Trim().TrimEnd('.', ':').Trim();
    }

    static int Edits(string a, string b)
    {
        if (a.Length > 80) a = a[..80];
        if (b.Length > 80) b = b[..80];
        var prev = new int[b.Length + 1]; var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++) cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>How much of the way down is the same, counted from the control upwards (the nearest parents weigh most).</summary>
    public static double PathFit(List<UiaPart> a, List<UiaPart> b)
    {
        if (a.Count == 0 && b.Count == 0) return 1;
        if (a.Count == 0 || b.Count == 0) return 0.3;
        double score = 0, total = 0;
        for (int k = 1; k <= Math.Max(a.Count, b.Count) && k <= 8; k++)
        {
            double weight = 1.0 / k;
            total += weight;
            if (k > a.Count || k > b.Count) continue;
            var x = a[^k]; var y = b[^k];
            if (x.Type != y.Type) continue;
            double s = 0.5;
            if (x.Id.Length > 0 && x.Id == y.Id) s += 0.3; else if (x.Id.Length == 0 && y.Id.Length == 0) s += 0.1;
            if (x.Name == y.Name) s += 0.2; else if (x.Name.Length > 0 && y.Name.Length > 0 && NameFit(x.Name, y.Name) > 0.7) s += 0.1;
            score += weight * Math.Min(1, s);
        }
        return total == 0 ? 0 : score / total;
    }

    // ------------------------------------------------------------ a window, written out (for the brain, and for surprises)

    /// <summary>One line of a window's outline: its number, and the control behind it.</summary>
    public sealed record Line(int No, UiaNode Node);

    /// <summary>
    /// Everything in a window a person could press, fill in or read, as numbered nodes. Capped, so a huge web page
    /// stays quick: what is on screen first.
    /// </summary>
    public static List<Line> Outline(nint window, int max = 140, int timeoutMs = 5000) => Run(a =>
    {
        var lines = new List<Line>();
        var root = a.ElementFromHandle(window);
        if (root == null) return lines;
        var onScreen = a.CreatePropertyCondition(UIA_PropertyIds.UIA_IsOffscreenPropertyId, false);
        var control = a.CreatePropertyCondition(UIA_PropertyIds.UIA_IsControlElementPropertyId, true);
        IUIAutomationElementArray? arr = null;
        try { arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, a.CreateAndCondition(onScreen, control), _cache); } catch { }
        int n = arr?.Length ?? 0;
        GetWindowRect(window, out var wr);
        var texts = new List<UiaNode>();
        for (int i = 0; i < n && i < 4000; i++)
        {
            var node = Describe(arr!.GetElement(i), true);
            if (node.Rect.Empty || node.Rect.Right < wr.Left || node.Rect.Left > wr.Right || node.Rect.Bottom < wr.Top || node.Rect.Top > wr.Bottom) continue;
            if (Actionable(node.Type) || node.Pressable && node.Type is not (Window or Pane or Document)) { if (lines.Count < max) lines.Add(new Line(lines.Count + 1, node)); }
            else if (node.Type == Text && node.Name.Length > 1 && texts.Count < 60) texts.Add(node);
        }
        // the words on the screen come after the controls: they are what a dialog says
        foreach (var t in texts) if (lines.Count < max + 60) lines.Add(new Line(lines.Count + 1, t));
        return lines;
    }, new List<Line>(), timeoutMs);

    /// <summary>The outline as text, one control a line, positions relative to the window's top-left.</summary>
    public static string Write(List<Line> lines, RECT window)
    {
        var sb = new StringBuilder();
        foreach (var (no, n) in lines)
        {
            sb.Append('[').Append(no).Append("] ").Append(n.TypeName);
            if (n.Label.Length > 0) sb.Append(" \"").Append(n.Label.Length > 80 ? n.Label[..80] + "…" : n.Label).Append('"');
            if (n.Type == Edit && !n.Password && n.Value.Length > 0 && n.Value != n.Label) sb.Append(" value=\"").Append(n.Value.Length > 60 ? n.Value[..60] + "…" : n.Value).Append('"');
            if (n.Password) sb.Append(" (password)");
            if (!n.Enabled) sb.Append(" (disabled)");
            sb.Append($" at {n.Rect.Left + n.Rect.W / 2 - window.Left},{n.Rect.Top + n.Rect.H / 2 - window.Top}").Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>All the words a window shows, joined (for the risk gate: is this a payment page?). Short, capped.</summary>
    public static string Words(nint window, int maxChars = 3000, int timeoutMs = 3000)
    {
        var sb = new StringBuilder();
        foreach (var (_, n) in Outline(window, 160, timeoutMs))
        {
            if (n.Label.Length == 0) continue;
            if (sb.Length + n.Label.Length > maxChars) break;
            sb.Append(n.Label).Append(" | ");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------ pressing, filling in (no mouse involved)

    /// <summary>
    /// Presses a control through the app itself. On a thread of its own: some apps only answer once the dialog the
    /// button opened is closed again, and he does not wait for that. True when the app took the press (or is still busy with it).
    /// </summary>
    public static bool Press(UiaNode n, int timeoutMs = 2500)
    {
        var e = n.El;
        if (e == null) return false;
        bool ok = false, finished = false;
        var t = new Thread(() =>
        {
            try
            {
                if (n.CanInvoke && e.GetCurrentPattern(UIA_PatternIds.UIA_InvokePatternId) is IUIAutomationInvokePattern inv) { inv.Invoke(); ok = true; }
                else if (n.CanSelect && e.GetCurrentPattern(UIA_PatternIds.UIA_SelectionItemPatternId) is IUIAutomationSelectionItemPattern sel) { sel.Select(); ok = true; }
                else if (n.CanToggle && e.GetCurrentPattern(UIA_PatternIds.UIA_TogglePatternId) is IUIAutomationTogglePattern tog) { tog.Toggle(); ok = true; }
                else if (n.CanExpand && e.GetCurrentPattern(UIA_PatternIds.UIA_ExpandCollapsePatternId) is IUIAutomationExpandCollapsePattern exp)
                {
                    if (exp.CurrentExpandCollapseState == ExpandCollapseState.ExpandCollapseState_Collapsed) exp.Expand(); else exp.Collapse();
                    ok = true;
                }
                else if (e.GetCurrentPattern(UIA_PatternIds.UIA_LegacyIAccessiblePatternId) is IUIAutomationLegacyIAccessiblePattern legacy
                         && legacy.CurrentDefaultAction is { Length: > 0 }) { legacy.DoDefaultAction(); ok = true; }
            }
            catch { }
            finished = true;
        }) { IsBackground = true, Name = "auto-uia-press" };
        t.SetApartmentState(ApartmentState.MTA);
        // (the app's windows as they are now: a new one while the press is still "going on" is the box that holds it)
        uint pid = n.Hwnd != 0 ? PidOf(Root(n.Hwnd)) : 0;
        var had = pid != 0 ? Wins.All(true).Where(w => w.Pid == pid).Select(w => w.Hwnd).ToHashSet() : null;
        t.Start();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!t.Join(sw.ElapsedMilliseconds < 300 ? 50 : 110))
        {
            // still inside the app: the press went in, and something modal came of it
            if (sw.ElapsedMilliseconds >= timeoutMs) return true;
            if (had != null && sw.ElapsedMilliseconds >= 300 && Wins.All(true).Any(w => w.Pid == pid && !had.Contains(w.Hwnd))) return true;
        }
        return finished && ok;
    }

    /// <summary>Writes text into a field through the app itself (no typing). False when the field does not take it that way.</summary>
    public static bool SetValue(UiaNode n, string text, int timeoutMs = 2500)
    {
        var e = n.El;
        if (e == null || !n.CanSetValue) return false;
        return Run(_ =>
        {
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is not IUIAutomationValuePattern v || v.CurrentIsReadOnly != 0) return false;
            v.SetValue(text);
            return true;
        }, false, timeoutMs);
    }

    public static string? GetValue(UiaNode n, int timeoutMs = 1500)
    {
        var e = n.El;
        if (e == null) return null;
        return Run<string?>(_ => e.GetCurrentPattern(UIA_PatternIds.UIA_ValuePatternId) is IUIAutomationValuePattern v ? v.CurrentValue : null, null, timeoutMs);
    }

    /// <summary>Brings a control into the visible part of its list or page.</summary>
    public static bool ScrollIntoView(UiaNode n, int timeoutMs = 2000)
    {
        var e = n.El;
        if (e == null) return false;
        return Run(_ =>
        {
            if (e.GetCurrentPattern(UIA_PatternIds.UIA_ScrollItemPatternId) is IUIAutomationScrollItemPattern s) { s.ScrollIntoView(); return true; }
            return false;
        }, false, timeoutMs);
    }

    public static bool Focus(UiaNode n, int timeoutMs = 1500)
    {
        var e = n.El;
        if (e == null) return false;
        return Run(_ => { e.SetFocus(); return true; }, false, timeoutMs);
    }

    /// <summary>The control as it is now (its place may have moved, it may have woken up). Null when it is gone.</summary>
    public static UiaNode? Refresh(UiaNode n, int timeoutMs = 1500)
    {
        var e = n.El;
        if (e == null) return null;
        return Run<UiaNode?>(a =>
        {
            try { int alive = e.CurrentProcessId; } catch { return null; }
            var now = Describe(e, false);
            now.Path = n.Path;
            return now.Rect.Empty && now.Name.Length == 0 && now.Type == 0 ? null : now;
        }, null, timeoutMs);
    }

    // ------------------------------------------------------------ browsers

    /// <summary>The address a browser window is showing ("https://chatgpt.com/…"), or "" when it cannot be read.</summary>
    public static string BrowserUrl(nint window, int timeoutMs = 2500) => Run(a =>
    {
        var root = a.ElementFromHandle(window);
        if (root == null) return "";
        GetWindowRect(window, out var wr);
        var arr = root.FindAllBuildCache(TreeScope.TreeScope_Descendants, a.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, Edit), _cache);
        int n = arr?.Length ?? 0;
        for (int i = 0; i < n && i < 30; i++)
        {
            var node = Describe(arr!.GetElement(i), true);
            // the address bar sits in the window's top strip; a field lower down belongs to the page
            if (node.Rect.Top - wr.Top > 140 || node.Value.Length < 4 || node.Value.Contains(' ')) continue;
            string v = node.Value.Trim();
            if (v.Contains("://")) return v;
            // (a file on this PC: the browser shows its path without the "file:///")
            if (v.Length > 3 && char.IsAsciiLetter(v[0]) && v[1] == ':' && v[2] is '/' or '\\') return "file:///" + v.Replace('\\', '/');
            if (v.Contains('.') || v.StartsWith("localhost", StringComparison.OrdinalIgnoreCase)) return "https://" + v;
        }
        return "";
    }, "", timeoutMs);

    /// <summary>
    /// Chromium (Chrome, Edge, Electron apps) only describes a page once something asks. This asks; the description
    /// is there a moment later.
    /// </summary>
    public static void WakeChromium(nint window)
    {
        if (!ClassOf(window).StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return;
        var kids = new List<nint>();
        EnumProc each = (h, _) => { if (ClassOf(h) == "Chrome_RenderWidgetHostHWND") kids.Add(h); return true; };
        EnumChildWindows(window, System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(each), 0);
        GC.KeepAlive(each);
        foreach (nint h in kids)
        {
            // (what a screen reader sends: "give me your accessible object")
            SendMessageTimeoutW(h, 0x003D /* WM_GETOBJECT */, 0, unchecked((nint)(-4)) /* OBJID_CLIENT */, SMTO_ABORTIFHUNG, 300, out _);
            SendMessageTimeoutW(h, 0x003D, 0, 1, SMTO_ABORTIFHUNG, 300, out _);
        }
        Run(a => { try { var e = a.ElementFromHandle(window); _ = e?.FindFirst(TreeScope.TreeScope_Descendants, a.CreatePropertyCondition(UIA_PropertyIds.UIA_ControlTypePropertyId, Document)); } catch { } return 0; }, 0, 2500);
    }
}
