using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>
/// Where a step's target is right now: the point to press, the thing's rectangle, how sure he is (0–1), how he
/// found it, and (when Windows names it) the control itself.
/// </summary>
public sealed record Spot(int X, int Y, RECT Rect, double Sure, string How, UiaNode? Node, nint Hwnd)
{
    /// <summary>Sure enough to act on without a second opinion.</summary>
    public bool Good => Sure >= Finder.Enough;
}

/// <summary>
/// Finding again. A window by its program, kind and title; a target by its name, then its look, then its place,
/// each one checking the others. Nothing here waits or acts: the player asks again until the answer is good.
/// </summary>
public static class Finder
{
    public const double Enough = 0.62;

    /// <summary>A window that fits, and whether it is the very kind that was taught (false: the same app, another of its windows).</summary>
    public sealed record WinHit(WinInfo Win, bool Exact, double Fit);

    /// <summary>The open window that best fits a remembered one, or null when the app has no window.</summary>
    public static WinHit? Window(WindowSig sig, List<WinInfo>? all = null)
    {
        all ??= Wins.All();
        WinHit? best = null;
        foreach (var w in all)
        {
            double fit = Wins.Fit(w, sig.ExeName, sig.Class, sig.Title);
            if (sig.ExeName.Length == 0 && (sig.Class.Length == 0 || w.Class != sig.Class)) continue;
            if (fit < 0.5) continue;
            bool exact = sig.Class.Length == 0 || w.Class == sig.Class;
            // one kind of window can have several faces ("Save As" and "Open" are both dialogs): the title tells them apart
            if (exact && sig.Class == "#32770" && Wins.TitleFit(w.Title, sig.Title) < 0.5) exact = false;
            // (the front one wins among equals: the list comes front first)
            if (best == null || (exact && !best.Exact) || exact == best.Exact && fit > best.Fit + 0.02) best = new WinHit(w, exact, fit);
        }
        return best;
    }

    /// <summary>
    /// One look for a target in a window. <paramref name="patient"/>: also try the slower ways (other sizes of the picture).
    /// Null when nothing looks like it at all.
    /// </summary>
    public static Spot? Locate(Skill skill, Target t, WinInfo win, WindowSig? sig = null, bool patient = false, Frame? shot = null)
    {
        Spot? byName = null, byLook = null;
        var wr = win.Rect;
        // the window is the size it was taught at: a place in it means what it meant
        int tw = sig is { W: > 0 } ? sig.W : WinW(t), th = sig is { H: > 0 } ? sig.H : WinH(t);
        bool sameSize = tw > 0 && Math.Abs(wr.W - tw) <= 2 && Math.Abs(wr.H - th) <= 2;

        // ---- by name
        if (t.HasName)
        {
            var found = Uia.Find(win.Hwnd, t.AsNode(), t.RelX, t.RelY, 3000);
            if (found != null && !found.Node.Rect.Empty)
            {
                var r = found.Node.Rect;
                double sure = found.Sure;
                // the same name on something of quite another size is probably something else
                if (t.W > 0 && t.H > 0 && (r.W > t.W * 4 + 40 || r.H > t.H * 4 + 40 || r.W * 4 + 40 < t.W || r.H * 4 + 40 < t.H)) sure *= 0.6;
                if (t.NameLate) sure *= 0.8;
                byName = new Spot(r.Left + (int)Math.Round(r.W * t.InX), r.Top + (int)Math.Round(r.H * t.InY), r, sure, found.How, found.Node, win.Hwnd);
            }
        }
        if (byName is { Sure: >= 0.9 }) return byName;

        // ---- by look
        if (t.HasLook && skill.Picture(t.Image) is { } pic)
        {
            shot ??= Capture.Window(win.Hwnd);
            if (shot != null && !shot.Blank())
            {
                (int X, int Y) near = sameSize ? (t.WinX + wr.Left - shot.X, t.WinY + wr.Top - shot.Y)
                                               : ((int)(wr.Left + t.RelX * wr.W) - shot.X, (int)(wr.Top + t.RelY * wr.H) - shot.Y);
                var m = Vision.Find(shot, pic, 0.8, near, allScales: patient);
                if (m is { } hit)
                {
                    double sure = Math.Clamp((hit.Score - 0.8) / 0.2, 0, 1) * 0.35 + 0.6;        // 0.80 → 0.60, 1.00 → 0.95
                    if (hit.Ambiguous) sure -= 0.18;
                    // its surroundings: the wider picture should be there too, around the same place
                    if (t.Context.Length > 0 && (hit.Ambiguous || hit.Score < 0.9) && skill.Picture(t.Context) is { } ctx && ctx.W <= shot.W && ctx.H <= shot.H)
                    {
                        var cm = Vision.Find(shot, ctx, 0.6, (hit.Cx, hit.Cy), allScales: false);
                        if (cm is { } c && Math.Abs(c.Cx - hit.Cx) < ctx.W && Math.Abs(c.Cy - hit.Cy) < ctx.H) sure += 0.1;
                        else if (hit.Ambiguous) sure -= 0.1;
                    }
                    int px = shot.X + hit.X + (int)Math.Round(t.ImgDx * hit.Scale), py = shot.Y + hit.Y + (int)Math.Round(t.ImgDy * hit.Scale);
                    var rect = new RECT { Left = shot.X + hit.X, Top = shot.Y + hit.Y, Right = shot.X + hit.X + hit.W, Bottom = shot.Y + hit.Y + hit.H };
                    byLook = new Spot(px, py, rect, Math.Clamp(sure, 0, 0.95), $"look {hit.Score:0.00}" + (hit.Scale != 1 ? $" at {hit.Scale:0.##}x" : ""), null, win.Hwnd);
                }
            }
        }

        // ---- the two agree, or one of them decides
        if (byName != null && byLook != null)
        {
            bool agree = byName.Rect.Contains(byLook.X, byLook.Y) || byLook.Rect.Contains(byName.X, byName.Y);
            if (agree) return byName with { Sure = Math.Min(1, Math.Max(byName.Sure, byLook.Sure) + 0.1), How = byName.How + " + look" };
            // they point at different things: a name read too late loses to the look; otherwise the surer one, a little less sure
            if (t.NameLate && byLook.Sure >= Enough) return byLook;
            var pick = byName.Sure >= byLook.Sure ? byName : byLook;
            return pick with { Sure = pick.Sure * 0.9 };
        }
        if (byName != null) return byName;
        if (byLook != null) return byLook;

        // ---- by place alone: only worth anything when nothing better was ever known, or the window is exactly as it was
        bool nothingElse = !t.HasName && !t.HasLook;
        if (sameSize) return new Spot(wr.Left + t.WinX, wr.Top + t.WinY, PointRect(wr.Left + t.WinX, wr.Top + t.WinY), nothingElse ? 0.64 : 0.3, "place", null, win.Hwnd);
        if (nothingElse && wr.W > 0) return new Spot(wr.Left + (int)(t.RelX * wr.W), wr.Top + (int)(t.RelY * wr.H), PointRect(wr.Left + (int)(t.RelX * wr.W), wr.Top + (int)(t.RelY * wr.H)), 0.5, "place, resized", null, win.Hwnd);
        return null;
    }

    static int WinW(Target t) => t.RelX > 0.001 ? (int)Math.Round(t.WinX / t.RelX) : 0;
    static int WinH(Target t) => t.RelY > 0.001 ? (int)Math.Round(t.WinY / t.RelY) : 0;
    static RECT PointRect(int x, int y) => new() { Left = x - 14, Top = y - 10, Right = x + 14, Bottom = y + 10 };

    /// <summary>
    /// A window of the same program that stands in front of the one a step needs and was not part of the lesson: a
    /// dialog, a prompt, an error. Null when the way is clear.
    /// </summary>
    public static WinInfo? Blocker(WinInfo target, Skill skill, int stepIndex, List<WinInfo>? all = null, Expect? expected = null)
    {
        all ??= Wins.All();
        long style = GetWindowLongPtrW(target.Hwnd, GWL_STYLE);
        bool disabled = (style & WS_DISABLED) != 0;      // an app greys its window out while a dialog of its own is up
        foreach (var w in all)
        {
            if (w.Hwnd == target.Hwnd) break;            // (front first: everything from here on is behind the target)
            if (w.Minimized || w.Pid != target.Pid && !disabled) continue;
            bool owned = w.Owner == target.Hwnd || Root(GetWindow(w.Hwnd, GW_OWNER)) == target.Hwnd;
            if (!owned && w.Pid != target.Pid) continue;
            if (!owned && !disabled && w.Class != "#32770") continue;
            // a window the lesson itself goes on to use is not in the way: it is the way
            bool taught = expected is { Kind: "window" } && expected.Class == w.Class && Wins.TitleFit(expected.Title, w.Title) >= 0.5;
            for (int i = Math.Max(0, stepIndex - 1); !taught && i < skill.Steps.Count && i <= stepIndex + 2; i++)
            {
                var sig = skill.Steps[i].Window;
                if (sig.Class == w.Class && Wins.TitleFit(sig.Title, w.Title) >= 0.5) { taught = true; break; }
            }
            if (!taught) return w;
        }
        return null;
    }
}
