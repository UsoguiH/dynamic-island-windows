using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using Island.Lab.Auto;
using Island.Lab.Render;
using static Island.Lab.Render.Canvas;

namespace Island.Lab.Island;

/// <summary>
/// The Automations tab: the list of what he has learned, and one automation's dashboard (<see cref="Automations"/>).
/// Never more than four things to choose from at once: the list, then four tiles, then one question a page. What
/// you click grows into the next thing (a row into the dashboard, a tile into its page) and folds back the same way.
/// </summary>
public static partial class Scenes
{
    // a value on its way somewhere, by its name (a choice's pill sliding to the one you picked, a day lighting up)
    static readonly Dictionary<string, (float V, double At)> _glide = new();

    static float Glide(IslandModel m, string key, float to, float rate = 20)
    {
        // (not asked for a while: it is simply there)
        if (!_glide.TryGetValue(key, out var g) || m.Clock - g.At > 0.5) g = (to, m.Clock);
        float dt = (float)Math.Clamp(m.Clock - g.At, 0, 0.1);
        g.V += (to - g.V) * (1 - MathF.Exp(-dt * rate));
        if (MathF.Abs(to - g.V) < 0.004f) g.V = to;
        g.At = m.Clock;
        _glide[key] = g;
        return g.V;
    }

    /// <summary>What was just pressed gives a little and comes back (1 at rest).</summary>
    static float PressPop(IslandModel m, Automations au, string key, float amp = 0.07f)
    {
        if (!au.Pressed.TryGetValue(key, out double at)) return 1;
        float u = (float)((m.Clock - at) / 0.34);
        return u is < 0 or >= 1 ? 1 : 1 + amp * MathF.Sin(MathF.PI * u) * (1 - u);
    }

    /// <summary>How far along what followed a press is (0 to 1), for something that comes in after it.</summary>
    static float Since(IslandModel m, Automations au, string key, float seconds = 0.28f) =>
        au.Pressed.TryGetValue(key, out double at) ? Math.Clamp((float)((m.Clock - at) / seconds), 0, 1) : 1;

    static string WhenWords(DateTime at)
    {
        int days = (DateTime.Today - at.Date).Days;
        return (days == 0 ? "Today" : days == 1 ? "Yesterday" : days is > 1 and < 7 ? at.DayOfWeek.ToString() : at.ToString("d MMM")) + $" {at:HH:mm}";
    }

    /// <summary>The words in a box you type in, with its caret (the words slide left when they are longer than the box).</summary>
    static void FieldText(Canvas c, IslandModel m, TextField f, string placeholder, float x, float y, float avail, float size, float a, FontWeight weight = FontWeight.Medium)
    {
        bool blink = m.Focused == f && (float)((m.Clock - f.ChangedAt) % 1.06) < 0.6;
        c.PushClip(x - 3, y - 6, avail + 6, size + 16);
        if (f.Text.Length == 0)
        {
            c.Text(placeholder, x, y, size, WhiteA(0.36f * a), weight, 0, avail);
            if (blink) c.Round(x, y - 1, 1.6f, size + 6, 0.8f, Rgba(Blue, a));
        }
        else
        {
            float caret = c.Measure(f.Text[..Math.Min(f.Caret, f.Text.Length)], size, weight);
            float shift = MathF.Max(0, caret - avail + 4);
            c.Text(f.Text, x - shift, y, size, WhiteA(0.96f * a), weight);
            if (blink) c.Round(x - shift + caret, y - 1, 1.6f, size + 6, 0.8f, Rgba(Blue, a));
        }
        c.PopClip();
    }

    static void SkillsPanel(Canvas c, IslandModel m, float x, float y, float w, float h)
    {
        var host = SkillsUi.Host;
        var au = m.Skills.Au;
        var skill = au.Skill(host);
        float o = skill == null ? 0 : Math.Clamp(au.Open.Value, 0, 1);
        // the list steps aside as the dashboard grows out of the row you clicked
        float la = Math.Clamp(1 - o * 2.4f, 0, 1);
        if (la > 0.01f)
        {
            var was = c.Transform;
            if (o > 0) { c.Transform = Matrix3x2.CreateTranslation(-22 * FilmEase.O2(o), 0) * was; c.PushLayer(la); }
            AutoList(c, m, host, au, x, y, w, h, live: skill == null);
            if (o > 0) { c.PopLayer(); c.Transform = was; }
        }
        if (skill != null && o > 0.004f) AutoDash(c, m, host, au, skill, x, y, w, h, o);
    }

    // ---------------------------------------------------------------- the list: what he has learned

    static void AutoList(Canvas c, IslandModel m, AutoHost host, Automations au, float x, float y, float w, float h, bool live)
    {
        var all = host.All;
        bool teaching = host.Phase == AutoPhase.Teaching;
        string label = teaching ? "Stop watching" : "Show me once";
        float bw = c.Measure(label, 13.5f, FontWeight.SemiBold) + 40;
        {
            bool hover = live && m.Hit("sk:teach", x, y + 2, bw, 40);
            c.Round(x, y + 2, bw, 40, 20, Rgba(teaching ? Red : Blue, hover ? 1f : 0.9f));
            c.Text(label, x + bw / 2, y + 12, 13.5f, White, FontWeight.SemiBold, 0.5f);
        }
        c.Text("Then do the job one time. I watch, and I can do it again.", x + bw + 16, y + 6, 13, WhiteA(0.82f), maxWidth: w - bw - 16);
        c.Text("Ctrl+Alt+T starts and ends a lesson · Ctrl+Alt+End stops me at any time", x + bw + 16, y + 25, 11.5f, Tertiary, maxWidth: w - bw - 16);

        float ry = y + 58;
        if (all.Count == 0)
        {
            c.Text("Nothing learned yet", x + w / 2, y + h / 2 - 6, 15, Secondary, FontWeight.SemiBold, 0.5f);
            c.Text("Clicks, typing, shortcuts and game keys: show me, and I repeat it. I ask before anything that matters.", x + w / 2, y + h / 2 + 18, 12.5f, Tertiary, FontWeight.Regular, 0.5f, w - 20);
            return;
        }
        int rows = Math.Min(all.Count, (int)((y + h - ry) / 46));
        for (int i = 0; i < rows; i++)
        {
            var s = all[i];
            float top = ry + i * 46;
            au.Rows[s.Id] = new System.Drawing.RectangleF(x, top, w, 42);
            // (a click on the row opens its dashboard)
            bool hover = live && m.Hit("sk:au:open:" + s.Id, x, top, w, 42);
            c.Round(x, top, w, 42, 14, WhiteA(hover ? 0.1f : 0.055f));
            // its steps, as their dots
            int dots = Math.Min(s.Steps.Count, 5);
            for (int k = 0; k < dots; k++) c.Circle(x + 18 + k * 9, top + 21, 4.2f, Hex(s.Steps[k].Color));
            float tx = x + 18 + 5 * 9 + 8;
            string meta = $"{s.Steps.Count} step{(s.Steps.Count == 1 ? "" : "s")}"
                          + (Schedule.Words(s.Schedule) is { Length: > 0 } sw ? " · " + sw.ToLowerInvariant() : "")
                          + (s.LastResult.Length > 0 ? " · last time: " + s.LastResult : "");
            float right = x + w - 14;
            if (hover)
            {
                // (only when you are on the row: nothing to press by accident)
                if (m.Skills.Forgetting.Id == s.Id)
                {
                    // (the first click asked: this one forgets it)
                    float fw = c.Measure("Forget it?", 12.5f, FontWeight.SemiBold) + 26;
                    PillButton(c, m, "sk:del:" + s.Id, "Forget it?", right - fw, top + 6, fw, 30, Red);
                    right -= fw + 8;
                }
                else
                {
                    bool hx = m.Hit("sk:del:" + s.Id, right - 30, top + 6, 30, 30);
                    c.Circle(right - 15, top + 21, 13, WhiteA(hx ? 0.2f : 0.1f));
                    c.Line(right - 19.5f, top + 16.5f, right - 10.5f, top + 25.5f, 1.8f, hx ? Rgba(Red) : WhiteA(0.75f));
                    c.Line(right - 10.5f, top + 16.5f, right - 19.5f, top + 25.5f, 1.8f, hx ? Rgba(Red) : WhiteA(0.75f));
                    right -= 38;
                }
                float rw = c.Measure("Do it", 12.5f, FontWeight.SemiBold) + 28;
                PillButton(c, m, "sk:run:" + s.Id, "Do it", right - rw, top + 6, rw, 30, Blue);
                right -= rw + 10;
            }
            else
            {
                // the way in
                var cc = WhiteA(0.28f);
                c.Line(right - 9, top + 16, right - 3.5f, top + 21, 1.7f, cc); c.Line(right - 3.5f, top + 21, right - 9, top + 26, 1.7f, cc);
                right -= 20;
            }
            float nw = MathF.Min(c.Measure(s.Name, 14, FontWeight.SemiBold), (right - tx) * 0.5f);
            c.Text(s.Name, tx, top + 11, 14, White, FontWeight.SemiBold, 0, (right - tx) * 0.5f);
            c.Text(meta, tx + nw + 12, top + 12.5f, 12, Tertiary, maxWidth: right - tx - nw - 12);
        }
        if (all.Count > rows) c.Text($"and {all.Count - rows} more", x + 6, ry + rows * 46 + 2, 12, Tertiary);
    }

    // ---------------------------------------------------------------- one automation: its header, four tiles, a page

    static readonly string[] AutoPages = ["when", "rules", "steps", "history"];

    static void AutoDash(Canvas c, IslandModel m, AutoHost host, Automations au, Skill skill, float x, float y, float w, float h, float o)
    {
        bool live = !au.Closing && o > 0.6f;
        float e = FilmEase.O3(o);
        float pk = Math.Clamp(au.PageK.Value, 0, 1);

        // the header: the row it came from, grown into its place
        var fr = au.FromRow.Width > 0 ? au.FromRow : new System.Drawing.RectangleF(x, y + 58, w, 42);
        float hy = Lerp(fr.Y, y, e), hh = Lerp(fr.Height, 62, e);
        c.Round(x, hy, w, hh, Lerp(14, 22, e), WhiteA(0.075f * Math.Clamp(o * 3, 0, 1)));
        float ha = Math.Clamp((o - 0.25f) / 0.5f, 0, 1);
        if (ha > 0.01f) AutoHeader(c, m, host, au, skill, x, hy + (hh - 62) / 2, w, ha, live);

        // four tiles, each saying how it stands now; they land one after the other
        float ty0 = y + 72, gap = 10, tw = (w - gap) / 2, ph = h - 72, th = (ph - gap) / 2;
        int open = Array.IndexOf(AutoPages, au.ShownPage);
        for (int k = 0; k < 4; k++)
        {
            if (k == open && pk > 0.001f) continue;                 // (it is the page, drawn over the others)
            float tk = Math.Clamp((o - 0.2f - k * 0.07f) / 0.5f, 0, 1);
            float fade = Math.Clamp(tk * 1.7f, 0, 1) * Math.Clamp(1 - pk * 1.8f, 0, 1);
            if (fade < 0.01f) continue;
            float tx = x + k % 2 * (tw + gap), ty = ty0 + k / 2 * (th + gap) + (1 - FilmEase.O3(tk)) * 18;
            float scale = (0.93f + 0.07f * FilmEase.Back(tk)) * (1 - 0.05f * pk);
            AutoTile(c, m, host, au, skill, AutoPages[k], tx, ty, tw, th, scale, fade, live && pk < 0.05f);
        }
        if (open < 0 || pk <= 0.001f) return;

        // the tile you clicked grows into its page
        {
            float tx = x + open % 2 * (tw + gap), ty = ty0 + open / 2 * (th + gap);
            float px = Lerp(tx, x, pk), py = Lerp(ty, ty0, pk), pw = Lerp(tw, w, pk), pph = Lerp(th, ph, pk);
            c.Round(px, py, pw, pph, 22, WhiteA(0.075f));
            float ta = Math.Clamp(1 - pk * 3.2f, 0, 1);
            if (ta > 0.01f) TileWords(c, host, skill, AutoPages[open], px, py, tw, th, ta);
            float pa = Math.Clamp((pk - 0.22f) / 0.45f, 0, 1);
            if (pa <= 0.01f) return;
            bool pl = live && au.Page.Length > 0 && pk > 0.8f;
            float rise = (1 - FilmEase.O3(pa)) * 12;
            c.PushClip(px, py, pw, pph);
            if (pa < 0.995f) c.PushLayer(pa);
            switch (AutoPages[open])
            {
                case "when": PageWhen(c, m, au, skill, x, ty0 + rise, w, ph, pl); break;
                case "rules": PageRules(c, m, au, skill, x, ty0 + rise, w, ph, pl); break;
                case "steps": PageSteps(c, m, host, au, skill, x, ty0 + rise, w, ph, pl); break;
                default: PageHistory(c, host, skill, x, ty0 + rise, w, ph); break;
            }
            if (pa < 0.995f) c.PopLayer();
            c.PopClip();
        }
    }

    static void AutoHeader(Canvas c, IslandModel m, AutoHost host, Automations au, Skill skill, float x, float y, float w, float a, bool live)
    {
        // back: a page folds into its tile, the dashboard into its row
        float bx = x + 28, cy = y + 31;
        bool hb = live && m.Hit("sk:au:back", bx - 18, cy - 18, 36, 36);
        c.Circle(bx, cy, 15, WhiteA((hb ? 0.2f : 0.1f) * a));
        var col = WhiteA((hb ? 1 : 0.8f) * a);
        c.Line(bx + 2.5f, cy - 6, bx - 3.5f, cy, 2, col); c.Line(bx - 3.5f, cy, bx + 2.5f, cy + 6, 2, col);

        int dots = Math.Min(skill.Steps.Count, 5);
        for (int k = 0; k < dots; k++) c.Circle(x + 58 + k * 9, cy, 4.2f, Hex(skill.Steps[k].Color, a));
        float tx = x + 58 + dots * 9 + 6;

        // Run; and forgetting it (two clicks: the first one asks)
        float rw = 70, rx = x + w - 16 - rw;
        bool busy = host.Busy;
        {
            bool hr = live && !busy && m.Hit("sk:au:run", rx, y + 14, rw, 34);
            c.Round(rx, y + 14, rw, 34, 17, WhiteA(a * (busy ? 0.3f : hr ? 1 : 0.94f)));
            c.Text("Run", rx + rw / 2, y + 22, 13, new Color4(0, 0, 0, a), FontWeight.Bold, 0.5f);
        }
        float right = rx - 12;
        if (m.Skills.Forgetting.Id == skill.Id)
        {
            float fw = c.Measure("Forget it?", 12.5f, FontWeight.SemiBold) + 26;
            bool hf = live && m.Hit("sk:au:forget", right - fw, y + 16, fw, 30);
            c.Round(right - fw, y + 16, fw, 30, 15, Rgba(Red, a * (hf ? 1 : 0.88f)));
            c.Text("Forget it?", right - fw / 2, y + 22, 12.5f, WhiteA(a), FontWeight.SemiBold, 0.5f);
            right -= fw + 10;
        }
        else
        {
            bool hf = live && m.Hit("sk:au:forget", right - 30, y + 16, 30, 30);
            c.Circle(right - 15, cy, 13, WhiteA((hf ? 0.2f : 0.08f) * a));
            var xc = hf ? Rgba(Red, a) : WhiteA(0.6f * a);
            c.Line(right - 19.5f, cy - 4.5f, right - 10.5f, cy + 4.5f, 1.8f, xc); c.Line(right - 10.5f, cy - 4.5f, right - 19.5f, cy + 4.5f, 1.8f, xc);
            right -= 40;
        }

        float tw = right - tx - 8;
        if (au.Renaming)
        {
            if (live) m.Hit("sk:au:field", tx - 10, y + 13, tw + 10, 36);
            c.Round(tx - 10, y + 13, tw + 10, 36, 12, WhiteA(0.1f * a));
            FieldText(c, m, au.Field, "Its name", tx, y + 21, tw - 14, 15, a, FontWeight.SemiBold);
            return;
        }
        string name = skill.Name.Length > 0 ? skill.Name : "New automation";
        float nw = MathF.Min(c.Measure(name, 16.5f, FontWeight.Bold), tw);
        // (a click on its name: you give it another)
        bool hn = live && m.Hit("sk:au:name", tx - 6, y + 8, nw + 12, 28);
        if (hn) c.Round(tx - 6, y + 9, nw + 12, 26, 9, WhiteA(0.09f * a));
        c.Text(name, tx, y + 11, 16.5f, WhiteA(a), FontWeight.Bold, 0, tw);
        string when = Schedule.Words(skill.Schedule);
        string sub = $"{skill.Steps.Count} step{(skill.Steps.Count == 1 ? "" : "s")} · " + (when.Length > 0 ? when.ToLowerInvariant() : "only when asked")
                     + (skill.Game ? " · in a game" : "") + (skill.Runs > 0 ? $" · done {skill.Runs} time{(skill.Runs == 1 ? "" : "s")}" : "");
        c.Text(sub, tx, y + 36, 12, WhiteA(0.5f * a), FontWeight.Regular, 0, tw);
    }

    static (string Title, char Glyph, uint Color, string Value, string Sub) TileOf(AutoHost host, Skill s, string id)
    {
        switch (id)
        {
            case "when":
            {
                string words = Schedule.Words(s.Schedule), next = Schedule.NextWords(s.Schedule, DateTime.Now);
                string rep = s.Repeat == 1 ? "" : s.Repeat == 0 ? "until you stop me" : $"{s.Repeat} times in a row";
                string sub = words.Length > 0 ? "Next: " + next + (rep.Length > 0 ? " · " + rep : "")
                           : rep.Length > 0 ? char.ToUpperInvariant(rep[0]) + rep[1..] : "Give it a time, and I do it by myself";
                return ("When", '', 0x3B82F6, words.Length > 0 ? words : "Only when asked", sub);
            }
            case "rules":
                return ("Rules", '', 0xE23D96, s.Rules.Count == 0 ? "No rules yet" : s.Rules[0],
                        s.Rules.Count == 0 ? "Tell me what to watch out for" : s.Rules.Count == 1 ? "1 rule" : $"{s.Rules.Count} rules");
            case "steps":
            {
                int off = s.Steps.Count(v => v.Off), opt = s.Steps.Count(v => Automations.StateOf(v) == 1), asks = s.Steps.Count(v => !v.Off && v.Risk == RiskLevel.Approve && !v.Allowed);
                var parts = new List<string>();
                if (off > 0) parts.Add($"{off} switched off");
                if (opt > 0) parts.Add($"{opt} only if there");
                if (asks > 0) parts.Add(asks == 1 ? "1 asks you" : $"{asks} ask you");
                int on = s.Steps.Count - off;
                return ("Steps", '', 0x22B558, $"{on} step{(on == 1 ? "" : "s")}", parts.Count > 0 ? string.Join(" · ", parts) : "All of them, every time");
            }
            default:
            {
                var past = host.History(s);
                if (past.Count == 0) return ("History", '', 0xF2801C, "Not run yet", "Its runs will be listed here");
                var p = past[0];
                return ("History", '', 0xF2801C, (p.Ok ? "Done · " : "") + p.Line, WhenWords(p.At) + (s.Runs > 1 ? $" · {s.Runs} runs" : ""));
            }
        }
    }

    static void TileWords(Canvas c, AutoHost host, Skill skill, string id, float x, float y, float w, float h, float a)
    {
        var (title, glyph, color, value, sub) = TileOf(host, skill, id);
        c.Circle(x + 31, y + 31, 15, Rgba(color, 0.2f * a));
        c.Icon(glyph, x + 31, y + 31, 8.5f, Rgba(color, a));
        c.Text(title, x + 56, y + 22, 13.5f, WhiteA(0.86f * a), FontWeight.SemiBold);
        c.Text(value, x + 18, y + h - 62, 16.5f, WhiteA(a), FontWeight.Bold, 0, w - 36);
        c.Text(sub, x + 18, y + h - 34, 12.5f, WhiteA(0.45f * a), FontWeight.Regular, 0, w - 36);
    }

    static void AutoTile(Canvas c, IslandModel m, AutoHost host, Automations au, Skill skill, string id, float x, float y, float w, float h, float scale, float a, bool live)
    {
        bool hover = live && m.Hit("sk:au:tile:" + id, x, y, w, h);
        float hv = Glide(m, "au.tile." + id, hover ? 1 : 0, 16);
        var was = c.Transform;
        float s = scale * (1 + 0.012f * hv);
        if (MathF.Abs(s - 1) > 0.0005f) c.Transform = Matrix3x2.CreateScale(s, s, new Vector2(x + w / 2, y + h / 2)) * was;
        c.Round(x, y, w, h, 22, WhiteA((0.075f + 0.04f * hv) * a));
        TileWords(c, host, skill, id, x, y, w, h, a);
        // the way in: a small arrowhead, top right (it leans in when you are on the tile)
        var cc = WhiteA((0.3f + 0.5f * hv) * a);
        float ax = x + w - 24 + 3 * hv, ay = y + 31;
        c.Line(ax - 3, ay - 5.5f, ax + 2.5f, ay, 1.8f, cc); c.Line(ax + 2.5f, ay, ax - 3, ay + 5.5f, 1.8f, cc);
        c.Transform = was;
    }

    // ---------------------------------------------------------------- the pieces the pages are made of

    /// <summary>One of a few, side by side: the one that is chosen is under a white pill, which slides to the one you pick.</summary>
    static void Segments(Canvas c, IslandModel m, string key, string act, (string Id, string Label)[] items, int sel, float x, float y, float w, float h, bool live, float pop = 1, float size = 13)
    {
        const float gap = 8;
        float cw = (w - gap * (items.Length - 1)) / items.Length;
        for (int i = 0; i < items.Length; i++)
        {
            float ix = x + i * (cw + gap);
            bool hover = live && m.Hit(act + items[i].Id, ix, y, cw, h) && i != sel;
            c.Round(ix, y, cw, h, h / 2, WhiteA(hover ? 0.14f : 0.07f));
        }
        float at = sel >= 0 ? Glide(m, key, x + sel * (cw + gap)) : 0;
        if (sel >= 0) c.Round(at + cw / 2 - cw / 2 * pop, y + h / 2 - h / 2 * pop, cw * pop, h * pop, h / 2 * pop, WhiteA(0.95f));
        for (int i = 0; i < items.Length; i++)
        {
            float ix = x + i * (cw + gap);
            // (the words the pill is over are dark, by how much of them it covers)
            float cover = sel >= 0 ? Math.Clamp(1.25f - MathF.Abs(at - ix) / (cw * 0.5f), 0, 1) : 0;
            float v = 1 - cover;
            c.Text(items[i].Label, ix + cw / 2, y + h / 2 - size * 0.7f, size, new Color4(v, v, v, 0.78f + 0.22f * cover), FontWeight.SemiBold, 0.5f, cw - 10);
        }
    }

    /// <summary>A small round − or +.</summary>
    static void RoundStep(Canvas c, IslandModel m, Automations au, string act, string popKey, float cx, float cy, bool minus, bool live)
    {
        bool hover = live && m.Hit(act, cx - 17, cy - 17, 34, 34);
        float k = PressPop(m, au, popKey, 0.16f);
        c.Circle(cx, cy, 14 * k, WhiteA(hover ? 0.22f : 0.1f));
        var col = WhiteA(hover ? 1 : 0.8f);
        c.Line(cx - 5, cy, cx + 5, cy, 1.9f, col);
        if (!minus) c.Line(cx, cy - 5, cx, cy + 5, 1.9f, col);
    }

    /// <summary>The time of day: hours and minutes, each between a − and a + (the digits roll).</summary>
    static void TimeStepper(Canvas c, IslandModel m, Automations au, string at, float x, float y, bool live)
    {
        var p = at.Split(':');
        string hh = p.Length == 2 ? p[0] : "09", mm = p.Length == 2 ? p[1] : "00";
        float cy = y + 22, gx = x;
        void Group(string id, string text, int step)
        {
            RoundStep(c, m, au, $"sk:au:{id}:-{step}", $"{id}-{step}", gx + 15, cy, true, live);
            Roll(c, m, "au." + id, text, gx + 61, cy - 19, 27, White, FontWeight.Bold, 0.5f);
            RoundStep(c, m, au, $"sk:au:{id}:{step}", $"{id}{step}", gx + 107, cy, false, live);
            gx += 122;
        }
        Group("hour", hh, 1);
        c.Text(":", gx + 11, cy - 20, 27, WhiteA(0.55f), FontWeight.Bold, 0.5f);
        gx += 22;
        Group("min", mm, 5);
    }

    /// <summary>The days of the week, Monday first: a click switches one on or off.</summary>
    static void DayRow(Canvas c, IslandModel m, Automations au, int mask, float x, float y, bool live)
    {
        const string letters = "MTWTFSS";
        for (int d = 0; d < 7; d++)
        {
            float cx = x + 17 + d * 42, cy = y + 18;
            bool on = (mask & (1 << d)) != 0;
            bool hover = live && m.Hit($"sk:au:day:{d}", cx - 20, cy - 20, 40, 40);
            float k = PressPop(m, au, "day" + d, 0.16f), f = Glide(m, "au.day" + d, on ? 1 : 0, 16);
            c.Circle(cx, cy, 17 * k, WhiteA(hover ? 0.16f : 0.08f));
            if (f > 0.01f) c.Circle(cx, cy, 17 * k * (0.6f + 0.4f * f), Rgba(Blue, f));
            c.Text(letters[d].ToString(), cx, cy - 9, 12.5f, WhiteA(0.5f + 0.5f * f), FontWeight.SemiBold, 0.5f);
        }
    }

    /// <summary>The box you type in, and Add.</summary>
    static void InputBar(Canvas c, IslandModel m, Automations au, string add, string placeholder, float x, float y, float w, bool live, bool full = false)
    {
        var f = au.Field;
        const float gw = 68, bh = 38;
        float bw = w - gw - 8;
        bool mine = !au.Renaming;
        bool focused = mine && m.Focused == f;
        bool hb = live && m.Hit("sk:au:field", x, y, bw, bh);
        c.Round(x, y, bw, bh, 12, WhiteA(focused ? 0.11f : hb ? 0.09f : 0.07f));
        if (mine) FieldText(c, m, f, full ? "That is as many as I keep" : placeholder, x + 14, y + 10, bw - 28, 13.5f, 1);
        else c.Text(placeholder, x + 14, y + 10, 13.5f, WhiteA(0.36f), FontWeight.Medium, 0, bw - 28);
        bool can = mine && !full && f.Text.Trim().Length > 0;
        bool hg = live && m.Hit(add, x + bw + 8, y, gw, bh);
        c.Round(x + bw + 8, y, gw, bh, bh / 2, WhiteA(can ? hg ? 1f : 0.94f : 0.14f));
        c.Text("Add", x + bw + 8 + gw / 2, y + 10.5f, 13, can ? new Color4(0, 0, 0, 1) : WhiteA(0.45f), FontWeight.Bold, 0.5f);
    }

    static void SmallX(Canvas c, IslandModel m, string act, float cx, float cy, bool live)
    {
        bool hx = live && m.Hit(act, cx - 13, cy - 13, 26, 26);
        c.Circle(cx, cy, 11, WhiteA(hx ? 0.2f : 0.1f));
        var xc = hx ? Rgba(Red) : WhiteA(0.7f);
        c.Line(cx - 3.5f, cy - 3.5f, cx + 3.5f, cy + 3.5f, 1.6f, xc); c.Line(cx + 3.5f, cy - 3.5f, cx - 3.5f, cy + 3.5f, 1.6f, xc);
    }

    // ---------------------------------------------------------------- When

    static void PageWhen(Canvas c, IslandModel m, Automations au, Skill skill, float x, float y, float w, float h, bool live)
    {
        var sc = skill.Schedule;
        c.Text("When should I do it?", x + 20, y + 15, 15, White, FontWeight.SemiBold);
        string next = Schedule.NextWords(sc, DateTime.Now);
        Roll(c, m, "au.next", next.Length > 0 ? "Next: " + next : "", x + w - 20, y + 17, 12.5f, WhiteA(0.55f), FontWeight.Medium, 1f);

        (string Id, string Label)[] kinds = [("off", "Only when asked"), ("daily", "Every day"), ("days", "Some days"), ("every", "Again and again")];
        int sel = Math.Max(0, Array.FindIndex(kinds, k => k.Id == sc.Kind));
        Segments(c, m, "au.kind", "sk:au:when:", kinds, sel, x + 20, y + 50, w - 40, 40, live, PressPop(m, au, "when", 0.05f));

        // what that choice needs to know: it comes in under the choice you made
        float u = Since(m, au, "when"), ry = y + 110 + (1 - FilmEase.O3(u)) * 8;
        if (u < 0.995f) c.PushLayer(u);
        switch (sc.Kind)
        {
            case "daily":
                TimeStepper(c, m, au, sc.At, x + 20, ry, live);
                c.Text("If you are at the PC then, I ask first.", x + 306, ry + 13, 12.5f, WhiteA(0.42f), FontWeight.Regular, 0, w - 326);
                break;
            case "days":
                TimeStepper(c, m, au, sc.At, x + 20, ry, live);
                DayRow(c, m, au, sc.Days, x + w - 20 - 286, ry + 4, live);
                break;
            case "every":
            {
                var items = Automations.Every.Select(v => (v.Minutes.ToString(), v.Label)).ToArray();
                Segments(c, m, "au.every", "sk:au:every:", items, Array.FindIndex(Automations.Every, v => v.Minutes == sc.Minutes), x + 20, ry + 3, w - 40, 38, live, PressPop(m, au, "every", 0.05f));
                break;
            }
            default:
                c.Text("I do it when you press Run here, or Do it in the list.", x + 22, ry + 13, 13, WhiteA(0.45f));
                break;
        }
        if (u < 0.995f) c.PopLayer();

        c.Text("How many times in a row", x + 20, y + 174, 12, WhiteA(0.42f), FontWeight.Medium);
        var reps = Automations.Repeats.Select(v => (v.Times.ToString(), v.Label)).ToArray();
        Segments(c, m, "au.rep", "sk:au:rep:", reps, Array.FindIndex(Automations.Repeats, v => v.Times == skill.Repeat), x + 20, y + 198, w - 40, 36, live, PressPop(m, au, "rep", 0.05f), 12.5f);
    }

    // ---------------------------------------------------------------- Rules: what you told him about this job

    static void PageRules(Canvas c, IslandModel m, Automations au, Skill skill, float x, float y, float w, float h, bool live)
    {
        c.Text("Anything I should know?", x + 20, y + 15, 15, White, FontWeight.SemiBold);
        c.Text("I read these when something is not as you showed me", x + w - 20, y + 17, 12, WhiteA(0.42f), FontWeight.Regular, 1f);
        var rules = skill.Rules;
        int n = Math.Min(rules.Count, Automations.MaxRules);
        float ry = y + 50;
        for (int i = 0; i < n; i++)
        {
            float top = ry + i * 30;
            bool hover = live && m.Hit($"sk:au:rule:row:{i}", x + 12, top, w - 24, 28);
            if (hover) c.Round(x + 12, top, w - 24, 28, 10, WhiteA(0.06f));
            // (one that has just been added lands with a little bounce)
            float u = Since(m, au, "rule" + i, 0.4f);
            c.Circle(x + 30, top + 14, 4.4f * PressPop(m, au, "rule" + i, 0.7f), Rgba(0xE23D96));
            float right = x + w - 24;
            if (hover) { SmallX(c, m, $"sk:au:rule:del:{i}", right - 13, top + 14, live); right -= 34; }
            c.Text(rules[i], x + 46 + (1 - FilmEase.O3(u)) * -10, top + 5, 13.5f, WhiteA(0.9f * u), FontWeight.Medium, 0, right - (x + 46));
        }
        // a few to start from, while there is room for them
        if (n < 3)
        {
            float sx = x + 20, sy = ry + n * 30 + (n > 0 ? 10 : 2);
            if (n == 0) { c.Text("For example", sx, sy, 12, WhiteA(0.4f)); sy += 26; }
            for (int i = 0; i < Automations.Suggestions.Length; i++)
            {
                string s = Automations.Suggestions[i];
                if (rules.Any(r => string.Equals(r, s, StringComparison.OrdinalIgnoreCase))) continue;
                float cw = c.Measure(s, 12.5f, FontWeight.Medium) + 40;
                bool hover = live && m.Hit($"sk:au:rule:sug:{i}", sx, sy, cw, 30);
                c.Round(sx, sy, cw, 30, 15, WhiteA(hover ? 0.14f : 0.07f));
                c.Line(sx + 12, sy + 15, sx + 20, sy + 15, 1.6f, WhiteA(hover ? 0.95f : 0.5f)); c.Line(sx + 16, sy + 11, sx + 16, sy + 19, 1.6f, WhiteA(hover ? 0.95f : 0.5f));
                c.Text(s, sx + 28, sy + 6.5f, 12.5f, WhiteA(hover ? 1 : 0.75f), FontWeight.Medium);
                sx += cw + 8;
            }
        }
        InputBar(c, m, au, "sk:au:rule:add", "Write a rule…", x + 20, y + h - 54, w - 40, live, full: n >= Automations.MaxRules);
    }

    // ---------------------------------------------------------------- Steps: always, only if it is there, off

    static void PageSteps(Canvas c, IslandModel m, AutoHost host, Automations au, Skill skill, float x, float y, float w, float h, bool live)
    {
        const int per = Automations.StepsPerPage;
        int n = skill.Steps.Count, pages = Math.Max(1, (n + per - 1) / per), page = Math.Clamp(au.StepPage, 0, pages - 1);
        c.Text("Which steps should I do?", x + 20, y + 15, 15, White, FontWeight.SemiBold);
        if (pages > 1)
        {
            // five at a time
            float px = x + w - 20;
            StepArrow(c, m, $"sk:au:step:page:{page + 1}", px - 11, y + 25, true, live, page < pages - 1);
            string of = $"{page * per + 1}–{Math.Min(n, page * per + per)} of {n}";
            float ow = c.Measure(of, 12.5f, FontWeight.Medium);
            c.Text(of, px - 30, y + 17, 12.5f, WhiteA(0.55f), FontWeight.Medium, 1f);
            StepArrow(c, m, $"sk:au:step:page:{page - 1}", px - 30 - ow - 19, y + 25, false, live, page > 0);
        }
        bool busy = host.Doing(skill);
        // (the page turns: its lines slide in from the side you went to)
        float turn = page - Glide(m, "au.steppage", page, 15);
        float ry = y + 50, ta = Math.Clamp(1 - MathF.Abs(turn) * 1.6f, 0, 1);
        for (int r = 0; r < per; r++)
        {
            int i = page * per + r;
            if (i >= n) break;
            var st = skill.Steps[i];
            float top = ry + r * 30, dx = turn * 46;
            int state = Automations.StateOf(st);
            float dim = (state == 2 ? 0.4f : 1) * ta;
            bool hover = live && m.Hit($"sk:au:step:row:{i}", x + 12, top, w - 24, 28);
            if (hover) c.Round(x + 12, top, w - 24, 28, 10, WhiteA(0.05f));
            c.Circle(x + 30 + dx, top + 14, 4.6f * PressPop(m, au, "step" + i, 0.7f), Hex(st.Color, dim));
            float right = x + w - 22;

            // how it stands: always, only if it is there, off (a click moves it on to the next)
            string word = state == 0 ? "Always" : state == 1 ? "If it's there" : "Off";
            const float cw = 98;
            bool hs = live && !busy && m.Hit($"sk:au:step:state:{i}", right - cw, top + 2, cw, 24);
            float k = PressPop(m, au, "state" + i, 0.1f);
            var fill = state == 1 ? Rgba(Blue, (hs ? 0.36f : 0.24f) * ta) : WhiteA((state == 2 ? hs ? 0.12f : 0.05f : hs ? 0.17f : 0.09f) * ta);
            c.Round(right - cw / 2 - cw / 2 * k, top + 14 - 12 * k, cw * k, 24 * k, 12 * k, fill);
            Roll(c, m, "au.st" + i, word, right - cw / 2, top + 6, 11.5f, state == 1 ? Rgba(0x7CC0FF, ta) : WhiteA((state == 2 ? 0.45f : 0.82f) * ta), FontWeight.SemiBold, 0.5f);
            right -= cw + 8;

            if (st.Risk == RiskLevel.Approve && state != 2)
            {
                // a step that matters: he asks every time, unless you say here that he may
                string rwd = st.Allowed ? "Allowed" : "Asks you";
                float rw = c.Measure(rwd, 11.5f, FontWeight.SemiBold) + 20;
                bool hr = live && m.Hit($"sk:au:step:risk:{i}", right - rw, top + 2, rw, 24);
                uint col = st.Allowed ? Green : Orange;
                c.Round(right - rw, top + 2, rw, 24, 12, Rgba(col, (hr ? 0.3f : 0.18f) * ta));
                c.Text(rwd, right - rw / 2, top + 6, 11.5f, Rgba(col, ta), FontWeight.SemiBold, 0.5f);
                right -= rw + 8;
            }
            // (one you added in words can be taken away again)
            if (st.Added && hover && !busy) { SmallX(c, m, $"sk:au:step:del:{i}", right - 13, top + 14, live); right -= 32; }
            string kind = SkillsUi.KindWord(st).ToUpperInvariant();
            float kw = c.Measure(kind, 10, FontWeight.SemiBold);
            // (a text he types: the word is a switch between "the same every time" and "different each time")
            bool sw = st is { Kind: StepKind.Type, Secret: false } && state != 2;
            bool hk = sw && live && !busy && m.Hit($"sk:au:step:param:{i}", right - kw - 8, top + 2, kw + 16, 24);
            if (sw && (hk || st.Param.Length > 0)) c.Round(right - kw - 8, top + 3, kw + 16, 22, 11, WhiteA((hk ? 0.14f : 0.07f) * ta));
            c.Text(kind, right, top + 8, 10, WhiteA((hk ? 0.8f : sw && st.Param.Length > 0 ? 0.55f : 0.28f) * dim), FontWeight.SemiBold, 1f);
            right -= kw + (sw ? 20 : 12);
            c.Text(st.Goal.Length > 0 ? st.Goal : Learner.Describe(st), x + 46 + dx, top + 5, 13.5f, WhiteA(0.9f * dim), FontWeight.Medium, 0, right - (x + 46));
        }
        InputBar(c, m, au, "sk:au:step:add", "Add a step in words, like “close the shop window”", x + 20, y + h - 54, w - 40, live, full: n >= 60);
    }

    static void StepArrow(Canvas c, IslandModel m, string act, float cx, float cy, bool right, bool live, bool on)
    {
        bool hover = on && live && m.Hit(act, cx - 13, cy - 13, 26, 26);
        c.Circle(cx, cy, 11, WhiteA(!on ? 0.04f : hover ? 0.2f : 0.1f));
        var col = WhiteA(!on ? 0.2f : hover ? 1 : 0.75f);
        float d = right ? 1 : -1;
        c.Line(cx - 2 * d, cy - 4.5f, cx + 2.5f * d, cy, 1.7f, col); c.Line(cx + 2.5f * d, cy, cx - 2 * d, cy + 4.5f, 1.7f, col);
    }

    // ---------------------------------------------------------------- History: how its last runs went

    static void PageHistory(Canvas c, AutoHost host, Skill skill, float x, float y, float w, float h)
    {
        var past = host.History(skill);
        c.Text("How did it go?", x + 20, y + 15, 15, White, FontWeight.SemiBold);
        if (skill.Runs > 0) c.Text(skill.Runs == 1 ? "Done once" : $"Done {skill.Runs} times", x + w - 20, y + 17, 12.5f, WhiteA(0.5f), FontWeight.Medium, 1f);
        if (past.Count == 0)
        {
            c.Text("It has not run yet", x + w / 2, y + h / 2 - 12, 15, Secondary, FontWeight.SemiBold, 0.5f);
            c.Text("Press Run, or give it a time", x + w / 2, y + h / 2 + 12, 12.5f, Tertiary, FontWeight.Regular, 0.5f);
            return;
        }
        float ry = y + 52;
        for (int i = 0; i < Math.Min(past.Count, 5); i++)
        {
            var p = past[i];
            float top = ry + i * 38;
            c.Round(x + 14, top, w - 28, 34, 12, WhiteA(0.045f));
            c.Circle(x + 32, top + 17, 4.5f, Rgba(p.Ok ? Green : p.Stopped ? Orange : Red));
            string when = WhenWords(p.At);
            c.Text(when, x + 46, top + 8, 13, WhiteA(0.92f), FontWeight.SemiBold);
            string line = (p.Ok ? "Done · " : "") + p.Line;
            float lx = x + 46 + MathF.Max(c.Measure(when, 13, FontWeight.SemiBold), 112) + 14, edge = x + w - 28;
            float lw = MathF.Min(c.Measure(line, 12.5f), edge - lx);
            c.Text(line, lx, top + 8.5f, 12.5f, WhiteA(0.72f), FontWeight.Regular, 0, edge - lx);
            if (p.Note.Length > 0 && edge - (lx + lw + 14) > 80) c.Text(p.Note, lx + lw + 14, top + 9, 12, WhiteA(0.36f), FontWeight.Regular, 0, edge - (lx + lw + 14));
        }
    }
}
