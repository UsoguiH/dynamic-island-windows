using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;
using Island.Lab.Auto;
using Island.Lab.Render;
using static Island.Lab.Render.Canvas;

namespace Island.Lab.Island;

/// <summary>
/// "Show Bloub once" in the island: the lesson, the card of what he understood, the run, his question, Done; and
/// the Skills tab of the dashboard, where what he has learned is kept. (Places, sizes, words and timings follow the
/// motion study, design/show-bloub-once.html.)
/// </summary>
public static partial class Scenes
{
    static Color4 Hex(string hex, float a = 1) => SkillsUi.Hex(hex, a);

    static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    static Color4 Blend(Color4 a, uint b, float t) { var o = Rgba(b); return new(o.R + (a.R - o.R) * t, o.G + (a.G - o.G) * t, o.B + (a.B - o.B) * t, 1); }

    /// <summary>A round button with a square in it: stop.</summary>
    /// <summary>"Leave this step, go on with the next": the same dark circle as stop, with a "next" mark (an arrowhead against a bar).</summary>
    static void SkipButton(Canvas c, IslandModel m, float cx, float cy, float r, float a = 1)
    {
        if (a < 0.02f) return;
        bool hover = a > 0.6f && m.Hit("sk:skipstep", cx - r - 4, cy - r - 4, r * 2 + 8, r * 2 + 8);
        float k = hover ? 1.08f : 1;
        c.Circle(cx, cy, r * k, Rgba(hover ? 0x2C2C31u : 0x1F1F23u, a));
        float s = r * 0.36f * k;
        var col = WhiteA((hover ? 1f : 0.86f) * a);
        c.Polygon(col, new Vector2(cx - s * 1.05f, cy - s), new Vector2(cx + s * 0.45f, cy), new Vector2(cx - s * 1.05f, cy + s));
        c.Round(cx + s * 0.62f, cy - s, s * 0.5f, s * 2, s * 0.2f, col);
    }

    static void StopButton(Canvas c, IslandModel m, float cx, float cy, float r, float a = 1)
    {
        if (a < 0.02f) return;
        bool hover = a > 0.6f && m.Hit("sk:stop", cx - r - 4, cy - r - 4, r * 2 + 8, r * 2 + 8);
        float k = hover ? 1.08f : 1;
        c.Circle(cx, cy, r * k, Rgba(hover ? 0x2C2C31u : 0x1F1F23u, a));
        float s = r * 0.69f * k;
        c.Round(cx - s / 2, cy - s / 2, s, s, s * 0.27f, Rgba(Red, a));
    }

    // words that change roll: the old line goes up and out as the new one comes up into its place
    static readonly Dictionary<string, (string Cur, string Old, double At, double Seen)> _rolls = new();

    static void Roll(Canvas c, IslandModel m, string key, string text, float x, float y, float size, Color4 col,
        FontWeight weight = FontWeight.Regular, float align = 0, float maxWidth = 2000)
    {
        // (not drawn for a while: it is simply there, nothing to roll from)
        if (!_rolls.TryGetValue(key, out var r) || m.Clock - r.Seen > 0.4) r = (text, "", -10, m.Clock);
        if (r.Cur != text) r = (text, r.Cur, m.Clock, m.Clock);
        r.Seen = m.Clock;
        _rolls[key] = r;
        float u = Math.Clamp((float)(m.Clock - r.At) / 0.4f, 0, 1), e = FilmEase.O3(u);
        if (u < 1 && r.Old.Length > 0)
            c.Text(r.Old, x, y - 7 * u, size, WithA(col, col.A * Math.Clamp(1 - u * 2.4f, 0, 1)), weight, align, maxWidth);
        if (text.Length > 0)
            c.Text(text, x, y + 7 * (1 - e), size, WithA(col, col.A * (u >= 1 ? 1 : Math.Clamp(u * 1.8f - 0.25f, 0, 1))), weight, align, maxWidth);
    }

    public static void Skill(Canvas c, IslandModel m, float x0, float y0, float w, float h)
    {
        var ui = m.Skills;
        var host = SkillsUi.Host;
        switch (ui.View)
        {
            case SkillView.Teach: SkillTeach(c, m, host, x0, y0, w, h); break;
            case SkillView.Think: SkillCard(c, m, host, x0, y0, w, h, think: true); break;
            case SkillView.Recipe: SkillCard(c, m, host, x0, y0, w, h, think: false); break;
            case SkillView.Run:
                if (ui.RunCard) SkillCard(c, m, host, x0, y0, w, h, think: false);
                else if (ui.RunStrip) SkillStrip(c, m, host, y0);
                else SkillRun(c, m, host, x0, y0, w, h);
                break;
            case SkillView.Ask:
                if (ui.Out && ui.RunCard) SkillCard(c, m, host, x0, y0, w, h, think: false);
                else if (ui.Out && ui.RunStrip) SkillStrip(c, m, host, y0);
                else SkillAsk(c, m, host, x0, y0, w, h);
                break;
            case SkillView.Done: SkillDone(c, m, host, x0, y0, w, h); break;
            case SkillView.Due: SkillDue(c, m, host, x0, y0, w, h); break;
            case SkillView.Fill: SkillFill(c, m, x0, y0, w, h); break;
        }
    }

    /// <summary>
    /// Before a run: the text that is different each time. One question at a time; what was used the last time stands
    /// in the box in grey, and Enter with nothing typed keeps it.
    /// </summary>
    static void SkillFill(Canvas c, IslandModel m, float x0, float y0, float w, float h)
    {
        var ui = m.Skills;
        c.Circle(x0 + 58, y0 + 63, 32, Rgba(0x131316));
        float tx = x0 + 110, right = x0 + w - 24;
        float cw = c.Measure("Cancel", 12, FontWeight.SemiBold) + 22;
        bool hc = m.Hit("sk:fill:cancel", right - cw, y0 + 16, cw, 26);
        c.Round(right - cw, y0 + 16, cw, 26, 13, WhiteA(hc ? 0.2f : 0.1f));
        c.Text("Cancel", right - cw / 2, y0 + 21, 12, WhiteA(hc ? 1 : 0.8f), FontWeight.SemiBold, 0.5f);
        if (ui.WritingCard is { } wr)
        {
            // he is writing it (he himself is the three dots): what you asked for, greyed, in the box
            Roll(c, m, "sk.fq", "Writing it…", tx, y0 + 18, 16, White, FontWeight.Bold, 0, right - cw - 12 - tx);
            c.Text(wr.Skill.Length > 0 ? "for “" + wr.Skill + "”" : "A moment", tx, y0 + 40, 12.5f, WhiteA(0.55f), FontWeight.Regular, 0, right - cw - 12 - tx);
            float wy = y0 + 68, ww = right - tx;
            c.Round(tx, wy, ww, 40, 12, WhiteA(0.07f));
            c.Text(wr.Asked, tx + 16, wy + 11, 14, WhiteA(0.5f), FontWeight.Medium, 0, ww - 30);
            return;
        }
        if (ui.Filling is not { } q) return;
        var f = ui.Field;
        string name = q.Name.Length > 0 ? char.ToUpperInvariant(q.Name[0]) + q.Name[1..] : "Text";
        string of = q.Of > 1 ? $"{q.At + 1} of {q.Of} · " : "";
        // the switch: he writes it himself from what you ask for, or types it exactly as you give it
        string how = q.Writes ? "I write it" : "As you type it";
        float hw = c.Measure(how, 12, FontWeight.SemiBold) + 22, hx = right - cw - 8 - hw;
        bool hh = m.Hit("sk:fill:write", hx, y0 + 16, hw, 26);
        c.Round(hx, y0 + 16, hw, 26, 13, q.Writes ? Rgba(Blue, hh ? 0.42f : 0.3f) : WhiteA(hh ? 0.2f : 0.1f));
        c.Text(how, hx + hw / 2, y0 + 21, 12, q.Writes ? Rgba(0xBFD6FF) : WhiteA(hh ? 1 : 0.8f), FontWeight.SemiBold, 0.5f);
        Roll(c, m, "sk.fq", name, tx, y0 + 18, 16, White, FontWeight.Bold, 0, hx - 12 - tx);
        c.Text(of + (q.Writes ? "Say what you want. I'll write it" : q.Skill.Length > 0 ? "for “" + q.Skill + "”" : "What should I type this time?"), tx, y0 + 40, 12.5f, WhiteA(0.55f), FontWeight.Regular, 0, hx - 12 - tx);

        // the box, and Go
        float by = y0 + 68, bh = 40, gw = 64, bw = right - gw - 8 - tx;
        bool focused = m.Focused == f;
        bool hb = m.Hit("sk:fill:focus", tx, by, bw, bh);
        c.Round(tx, by, bw, bh, 12, WhiteA(focused ? 0.11f : hb ? 0.09f : 0.07f));
        bool blink = focused && (float)((m.Clock - f.ChangedAt) % 1.06) < 0.6;
        float ix = tx + 14, avail = bw - 28;
        c.PushClip(tx + 8, by, bw - 16, bh);
        if (f.Text.Length == 0)
        {
            c.Text(q.Last.Length > 0 ? q.Last : "Type it here", ix, by + 11, 14, WhiteA(0.36f), FontWeight.Medium, 0, avail);
            if (blink) c.Round(ix, by + 10, 1.6f, 20, 0.8f, Rgba(Blue));
        }
        else
        {
            float caret = c.Measure(f.Text[..Math.Min(f.Caret, f.Text.Length)], 14, FontWeight.SemiBold);
            float shift = MathF.Max(0, caret - avail + 4);
            c.Text(f.Text, ix - shift, by + 11, 14, WhiteA(0.96f), FontWeight.SemiBold);
            if (blink) c.Round(ix - shift + caret, by + 10, 1.6f, 20, 0.8f, Rgba(Blue));
        }
        c.PopClip();
        bool hg = m.Hit("sk:fill:go", right - gw, by, gw, bh);
        c.Round(right - gw, by, gw, bh, bh / 2, WhiteA(hg ? 1f : 0.94f));
        c.Text(q.At + 1 < q.Of ? "Next" : "Go", right - gw / 2, by + 11.5f, 13, new Color4(0, 0, 0, 1), FontWeight.Bold, 0.5f);
    }

    /// <summary>
    /// His moons, and the bullets of the goals: the far side of the ring is drawn before him, everything else after
    /// (and, when the job is done, the green circle with its tick on his shoulder, in a notch cut out of him).
    /// </summary>
    public static void SkillMoonsPass(Canvas c, IslandModel m, bool front)
    {
        var ui = m.Skills;
        if (m.Mode != Mode.Skill) return;
        float a = Math.Clamp(m.Visibility.Value, 0, 1) * Math.Clamp(1 - m.Retract.Value * 2, 0, 1);
        if (a < 0.01f) return;
        foreach (var mo in ui.Moons.All)
        {
            if (mo.Away || mo.Held || mo.Dead) continue;
            bool far = mo.Orb && mo.Fl == null && mo.Z < 0;
            if (far == front) continue;
            SkillMoons.Draw(c, mo, default, a);
        }
    }

    /// <summary>There is something of his to draw around Bloub.</summary>
    public static bool SkillMoonsAny(IslandModel m) => m.Mode == Mode.Skill && m.Skills.Moons.All.Count > 0;

    // ---------------------------------------------------------------- the lesson: he watches; each thing you do becomes a moon around him

    static void SkillTeach(Canvas c, IslandModel m, AutoHost host, float x0, float y0, float w, float h)
    {
        int n = host.Taught;
        float g = Math.Clamp(m.Skills.Grow.Value, 0, 1), big = Math.Clamp(g * 2 - 1, 0, 1), small = Math.Clamp(1 - g * 2, 0, 1);
        float breath = 0.45f + 0.55f * (0.5f + 0.5f * (float)Math.Cos((host.Now - host.PhaseAt) * 4.2));
        string time = Clock(host.Now - host.PhaseAt);
        if (small > 0.01f)
        {
            // the small pill, out of your way: he is watching, for how long, how much he has seen (laid out on the pill's own
            // size, not the shape of the moment, so nothing slides while it folds)
            float sx = IslandModel.CX - 118, cy = y0 + h / 2;
            c.Circle(sx + 52, cy, 4, Rgba(Red, breath * small));
            c.Text(time, sx + 63, cy - 9, 13, WhiteA(0.9f * small), FontWeight.SemiBold);
            float tw = c.Measure(time, 13, FontWeight.SemiBold);
            c.Text(n == 0 ? "watching" : n == 1 ? "1 step" : $"{n} steps", sx + 63 + tw + 10, cy - 8.5f, 12.5f, WithA(Secondary, Secondary.A * small));
        }
        if (big < 0.01f) return;
        float bx = IslandModel.CX - 240, by = y0 + h / 2 - 44;
        Roll(c, m, "sk.tt", host.TeachBlind.Length > 0 ? "I can't see this app" : n == 0 ? "Show me once" : "Watching", bx + 134, by + 22, 16, WhiteA(big), FontWeight.SemiBold);
        // (an app that runs as administrator: Windows shows him nothing of what you do there, and he says so)
        bool blind = host.TeachBlind.Length > 0;
        Roll(c, m, "sk.ts", blind ? "It runs as administrator" : n == 0 ? "Do it one time. I'll watch." : $"{n} · {host.LastTaught}",
             bx + 134, by + 48, 13, blind ? Rgba(0xFFB057, big) : WhiteA(0.6f * big), maxWidth: 480 - 134 - 142);
        // recording: the dot breathes, the time runs
        float tx = bx + 480 - 68, tw2 = c.Measure(time, 13, FontWeight.Medium);
        c.Text(time, tx, by + 35, 13, WhiteA(0.7f * big), FontWeight.Medium, 1f);
        c.Circle(tx - tw2 - 11, by + 44, 4, Rgba(Red, breath * big));
        StopButton(c, m, bx + 480 - 36, by + 44, 16, big);
    }

    // ---------------------------------------------------------------- the card: what he understood, as goals; Do it; and the run on it

    static void SkillCard(Canvas c, IslandModel m, AutoHost host, float x0, float y0, float w, float h, bool think)
    {
        var ui = m.Skills;
        var skill = host.Skill;
        bool running = ui.View is SkillView.Run or SkillView.Ask;
        // the seat he lives in (it shows while he is out)
        c.Circle(x0 + 58, y0 + 58, 32, Rgba(0x131316));
        bool named = !think && skill != null && m.Clock >= ui.NameAt;
        string title = "Understanding…", sub = "Turning clicks into goals";
        if (named)
        {
            title = skill!.Name.Length > 0 ? skill.Name : "New skill";
            sub = $"{skill.Steps.Count} step{(skill.Steps.Count == 1 ? "" : "s")}"
                  + (Schedule.Words(skill.Schedule) is { Length: > 0 } sw ? " · " + sw.ToLowerInvariant()
                     : skill.Runs == 0 ? " · learned just now" : $" · done {skill.Runs} time{(skill.Runs == 1 ? "" : "s")}");
        }
        Roll(c, m, "sk.ht", title, x0 + 110, y0 + 34, 18, White, FontWeight.Bold, 0, w - 110 - 124);
        Roll(c, m, "sk.hs", sub, x0 + 110, y0 + 62, 13, WhiteA(0.58f), FontWeight.Regular, 0, w - 110 - 124);
        if (think)
        {
            // (Claude can take its time: after a while the lesson can be taken as it is)
            if (host.Now - host.PhaseAt > 8)
            {
                float bw = c.Measure("Use it as it is", 12.5f, FontWeight.SemiBold) + 30;
                PillButton(c, m, "sk:skip", "Use it as it is", x0 + w - bw - 24, y0 + h / 2 - 17, bw, 34, null);
            }
            return;
        }
        if (skill == null) return;

        // (the three answers pop in when the goals have landed, and go when he sets off: then, up here, stop)
        float d = Math.Clamp(ui.DoBtn, 0, 1.1f);
        float bcy = y0 + 58;
        if (running)
        {
            // (while he works: skip this step, at the right of stop. Not while he asks, where "Skip" is one of the answers, nor on his way home)
            bool skip = host.Phase == AutoPhase.Running && host.Asking == null;
            float ba = 1 - MathF.Min(1, d);
            StopButton(c, m, x0 + w - 24 - 16 - (skip ? 40 : 0), bcy, 16, ba);
            if (skip) SkipButton(c, m, x0 + w - 24 - 16, bcy, 16, ba);
        }

        int rows = Math.Min(skill.Steps.Count, SkillsUi.MaxRows);
        bool more = skill.Steps.Count > rows;
        // the bar that slides to the step he is on, in that step's colour
        if (ui.HlK > 0.01f)
            c.Round(x0 + 22, y0 + ui.HlY.Value - 15, w - 44, 30, 10, WithA(Blend(ui.HlC, 0x0A0A0C, 0.27f), Math.Clamp(ui.HlK, 0, 1)));
        for (int i = 0; i < rows; i++)
        {
            var s = skill.Steps[i];
            float a = Math.Clamp(ui.Rw[i], 0, 1);
            if (a < 0.01f) continue;
            float cy = y0 + SkillsUi.RowC0 + i * SkillsUi.RowH, dx = (1 - a) * -12, tone = ui.Tone[i];
            float right = x0 + w - 32;
            if (s.Risk == RiskLevel.Approve)
            {
                // a step that matters: he asks every time, unless you say here that he may
                string word = s.Allowed ? "Allowed" : "Asks you";
                float bw = c.Measure(word, 11.5f, FontWeight.SemiBold) + 20;
                bool hover = !running && m.Hit($"sk:risk:{i}", right - bw, cy - 12, bw, 24);
                uint col = s.Allowed ? Green : Orange;
                c.Round(right - bw, cy - 12, bw, 24, 12, Rgba(col, (hover ? 0.3f : 0.18f) * a));
                c.Text(word, right - bw / 2, cy - 8, 11.5f, Rgba(col, a), FontWeight.SemiBold, 0.5f);
                right -= bw + 10;
            }
            else
            {
                string kind = SkillsUi.KindWord(s).ToUpperInvariant();
                float kw = c.Measure(kind, 10.5f, FontWeight.SemiBold);
                // (a text he types: the word is a switch between "the same every time" and "different each time")
                bool sw = !running && ui.View == SkillView.Recipe && s is { Kind: StepKind.Type, Secret: false };
                bool hk = sw && a > 0.9f && m.Hit($"sk:param:{i}", right - kw - 8, cy - 12, kw + 16, 24);
                if (sw && (hk || s.Param.Length > 0)) c.Round(right - kw - 8, cy - 11, kw + 16, 22, 11, WhiteA((hk ? 0.14f : 0.07f) * a));
                c.Text(kind, right, cy - 7, 10.5f, WhiteA((hk ? 0.8f : sw && s.Param.Length > 0 ? 0.55f : 0.32f) * a), FontWeight.SemiBold, 1f);
                right -= kw + (sw ? 20 : 12);
            }
            c.Text(s.Goal, x0 + 66 + dx, cy - 9.5f, 14, WhiteA(tone * a), FontWeight.Medium, 0, right - (x0 + 66));
        }
        float last = y0 + SkillsUi.RowC0 + (rows - 1) * SkillsUi.RowH;
        if (more)
        {
            c.Text($"and {skill.Steps.Count - rows} more", x0 + 66, last + SkillsUi.RowH - 9, 12.5f, WithA(Tertiary, Tertiary.A * Math.Clamp(ui.Rw[rows - 1], 0, 1)));
            last += 22;
        }

        // what he is doing, in words; and the job as pieces of a bar, one per step, filling in its colour
        int n = skill.Steps.Count, at = Math.Clamp(host.StepIndex, 0, Math.Max(0, n - 1));
        string status = ""; bool warn = false;
        if (running)
        {
            if (host.Phase == AutoPhase.Done) status = host.Result?.Ok == false ? "Coming back…" : n == 1 ? "Done" : $"All {n} done";
            else if (host.Asking is { } card) { status = "I need your answer" + (card.Area.Length > 0 ? " · " + card.Area : ""); warn = true; }
            else if (host.Paused) status = "You took over. I'll go on when you stop";
            else if (host.StepIndex < 0) status = "Running";
            else if (host.Status == skill.Steps[at].Goal || host.Status.Length == 0) status = $"{at + 1} of {n} · {skill.Steps[at].Goal}";
            else { status = host.Status; warn = host.StatusWarn; }
        }
        Roll(c, m, "sk.st", status, x0 + 30, last + 27, 12.5f, warn ? Rgba(0xFFB057) : WhiteA(0.6f), FontWeight.Medium, 0, w - 60);

        // What he understood, and three things to say to it, side by side and the same size: Do it, Modify (its
        // dashboard: when, rules, steps), No (not now; it is kept). They land one after the other.
        float answers = running ? 0 : MathF.Min(1, d);
        if (d > 0.02f && !running)
        {
            (string Id, string Label)[] three = [("sk:do", "Do it"), ("sk:modify", "Modify"), ("sk:no", "No")];
            const float g3 = 8, bh = 36;
            float bw = (w - 60 - g3 * 2) / 3, by = last + 24;
            for (int i = 0; i < 3; i++)
            {
                float t = Math.Clamp((d - i * 0.13f) / 0.74f, 0, 1);
                if (t < 0.02f) continue;
                float k = 0.72f + 0.28f * FilmEase.Back(t), a = MathF.Min(1, t * 1.6f);
                float bx = x0 + 30 + i * (bw + g3), cx = bx + bw / 2, cy = by + bh / 2;
                bool hover = t > 0.6f && m.Hit(three[i].Id, bx, by, bw, bh);
                if (hover) k *= 1.025f;
                bool first = i == 0;
                c.Round(cx - bw / 2 * k, cy - bh / 2 * k, bw * k, bh * k, bh / 2 * k, first ? WhiteA(a * (hover ? 1f : 0.94f)) : Rgba(hover ? 0x2E2E34u : 0x1F1F23u, a));
                c.Text(three[i].Label, cx, cy - 8.5f, 13 * k, first ? new Color4(0, 0, 0, a) : WhiteA(a * (hover ? 1 : 0.9f)), first ? FontWeight.Bold : FontWeight.SemiBold, 0.5f);
            }
        }
        float gap = n > 40 ? 0 : n > 16 ? 3 : 6, sw2 = (w - 60 - gap * (n - 1)) / Math.Max(1, n), sy = last + 58;
        // (the job's bar is under the answers: it shows when he sets off)
        float sa = Math.Clamp(ui.Rw[0], 0, 1) * (1 - answers);
        for (int k = 0; k < n; k++)
        {
            float sx = x0 + 30 + k * (sw2 + gap);
            c.Round(sx, sy, sw2, 4, 2, Rgba(0x1D1D22, sa));
            float f = k < ui.Seg.Length ? Math.Clamp(ui.Seg[k], 0, 1) : 0;
            if (f > 0.01f) c.Round(sx, sy, MathF.Max(4, sw2 * f), 4, 2, Hex(skill.Steps[k].Color, sa));
        }
    }

    // ---------------------------------------------------------------- the run pill: where he is, in the island and no bigger

    /// <summary>
    /// A run stays the island: one line that says what he is doing now (the step's goal; what he is waiting for or
    /// thinking over; that he needs you), which step of how many, and under it the job as a bar with a piece for each
    /// step. A piece fills in its step's colour when its circle comes home with a tick; the one he is on stands a
    /// little taller and breathes. Stop and skip at the right.
    /// </summary>
    static void SkillStrip(Canvas c, IslandModel m, AutoHost host, float y0)
    {
        var ui = m.Skills;
        if (host.Skill is not { } skill) return;
        // (laid out on the pill's own size, not the shape of the moment, so nothing slides while the card folds into it)
        float l = IslandModel.CX - SkillsUi.StripW / 2, r = l + SkillsUi.StripW, cy = y0 + SkillsUi.StripH / 2;
        // the seat he lives in (it shows while he is out)
        c.Circle(l + SkillsUi.StripSeat, cy, 19, Rgba(0x131316));
        int n = skill.Steps.Count, at = Math.Clamp(host.StepIndex, 0, Math.Max(0, n - 1));
        bool back = host.Phase == AutoPhase.Done, live = host.Phase == AutoPhase.Running, begun = host.StepIndex >= 0;
        string text; bool warn = false, quiet = false;
        if (back) text = host.Result?.Ok == false ? "Coming back…" : n == 1 ? "Done" : $"All {n} done";
        else if (host.Asking is { } card) { text = "I need your answer" + (card.Area.Length > 0 ? " · " + card.Area : ""); warn = true; }
        else if (host.Paused) { text = "You took over. I'll go on when you stop"; quiet = true; }
        else if (!begun) text = skill.Name.Length > 0 ? skill.Name : "Starting";
        else if (host.Status.Length == 0 || host.Status == skill.Steps[at].Goal) text = skill.Steps[at].Goal;
        else { text = host.Status; warn = host.StatusWarn; }

        float tx = l + SkillsUi.BarL, bw = SkillsUi.StripW - SkillsUi.BarL - SkillsUi.BarR;
        string count = back && host.Result?.Ok != false ? $"{n} / {n}" : begun ? $"{at + 1} / {n}" : "";
        // (he does the job once for each thing you asked for: which time round this is)
        if (count.Length > 0 && host.Rounds != 1) count = (host.Rounds > 1 ? $"{host.Round + 1} of {host.Rounds}" : $"round {host.Round + 1}") + " · " + count;
        float cw = c.Measure(count.Length > 0 ? count : $"{n} / {n}", 12.5f, FontWeight.SemiBold);
        Roll(c, m, "sk.rt", text, tx, y0 + 11, 14, warn ? Rgba(0xFFB057) : quiet ? Secondary : White, FontWeight.SemiBold, 0, bw - cw - 14);
        Roll(c, m, "sk.rn", count, tx + bw, y0 + 12.5f, 12.5f, Secondary, FontWeight.SemiBold, 1f);

        // the job, a piece for each step
        var (gap, pw) = SkillsUi.Pieces(n);
        float by = y0 + SkillsUi.BarY, rise = FilmEase.O3(Math.Clamp((float)(m.Clock - ui.StepAt) / 0.3f, 0, 1));
        for (int k = 0; k < n; k++)
        {
            float px = tx + k * (pw + gap), f = k < ui.Seg.Length ? Math.Clamp(ui.Seg[k], 0, 1) : 0;
            bool on = live && begun && k == at && f < 0.99f;
            float hh = on ? 5 + 2 * rise : 5, rr = MathF.Min(hh, pw) / 2;
            c.Round(px, by - hh / 2, pw, hh, rr, Rgba(0x26262B));
            // (the one he is on: its colour, breathing; still while he waits for you)
            if (on) c.Round(px, by - hh / 2, pw, hh, rr, Hex(skill.Steps[k].Color, (host.Paused || host.Asking != null ? 0.5f : 0.5f + 0.4f * (0.5f + 0.5f * MathF.Sin((float)(m.Clock - ui.StepAt) * 4.2f))) * rise));
            if (f > 0.01f) c.Round(px, by - 2.5f, MathF.Max(MathF.Min(5, pw), pw * f), 5, MathF.Min(5, pw) / 2, Hex(skill.Steps[k].Color));
        }

        bool skip = live && host.Asking == null;
        if (!back) StopButton(c, m, r - 30 - (skip ? 38 : 0), cy, 15);
        if (skip) SkipButton(c, m, r - 30, cy, 15);
    }

    // ---------------------------------------------------------------- the run in a game: a small pill, nothing of his over it

    static void SkillRun(Canvas c, IslandModel m, AutoHost host, float x0, float y0, float w, float h)
    {
        var skill = host.Skill;
        int n = skill?.Steps.Count ?? 0, i = Math.Clamp(host.StepIndex, 0, Math.Max(0, n - 1));
        string color = skill != null && n > 0 ? skill.Steps[i].Color : "#3B82F6";
        float tx = x0 + (m.Skills.Out ? 46 : 58);
        bool waiting = host.Paused, back = host.Phase == AutoPhase.Done;
        if (m.Skills.Out) c.Circle(x0 + 27, y0 + h / 2, 6.5f + (waiting ? 0 : 1.2f * (float)Math.Sin(m.Clock * 5)), waiting ? WhiteA(0.4f) : Hex(color));
        string text = back ? "Coming back…" : waiting ? "You took over. I'll go on when you stop" : host.Status.Length > 0 ? host.Status : skill?.Name ?? "";
        bool skip = !back && host.Phase == AutoPhase.Running && host.Asking == null;
        float shift = skip ? 38 : 0;
        c.Text(text, tx, y0 + h / 2 - 10, 14, waiting ? Secondary : White, FontWeight.SemiBold, 0, w - (tx - x0) - 112 - shift);
        if (n > 0 && !back) c.Text($"{i + 1}/{n}", x0 + w - 62 - shift, y0 + h / 2 - 9, 12.5f, Secondary, FontWeight.SemiBold, 1f);
        if (!back) StopButton(c, m, x0 + w - 32 - shift, y0 + h / 2, 15);
        if (skip) SkipButton(c, m, x0 + w - 32, y0 + h / 2, 15);
    }

    // ---------------------------------------------------------------- his question: something that matters needs you

    static void SkillAsk(Canvas c, IslandModel m, AutoHost host, float x0, float y0, float w, float h)
    {
        if (host.Asking is not { } card) return;
        if (m.Skills.Out)
        {
            c.Circle(x0 + 27, y0 + h / 2, 6.5f + 1.4f * (float)Math.Sin(m.Clock * 4), Rgba(Orange));
            c.Text("I need your answer", x0 + 46, y0 + h / 2 - 10, 14, White, FontWeight.SemiBold);
            float nw = c.Measure("I need your answer", 14, FontWeight.SemiBold);
            c.Text(card.Area.Length > 0 ? "· " + card.Area : "", x0 + 46 + nw + 8, y0 + h / 2 - 9, 13, Secondary, maxWidth: w - 46 - nw - 8 - 60);
            StopButton(c, m, x0 + w - 32, y0 + h / 2, 15);
            return;
        }
        float tx = x0 + 88, tw = w - 88 - 30;
        float th = c.Wrapped(card.Title, tx, y0 + 22, tw, 15.5f, White, FontWeight.SemiBold);
        float wh = card.Why.Length > 0 ? c.Wrapped(card.Why, tx, y0 + 22 + th + 5, tw, 12.5f, Secondary) + 5 : 0;
        m.Skills.AskTextH = MathF.Max(40, th + wh);
        // the answers, as he offers them: the one that goes on first, Stop last
        float bx = tx, by = y0 + h - 54;
        for (int i = 0; i < card.Options.Length; i++)
        {
            string o = card.Options[i];
            float bw = c.Measure(o, 12.5f, FontWeight.SemiBold) + 30;
            uint? fill = i == 0 ? Blue : o == "Stop" ? Red : null;
            PillButton(c, m, $"sk:ask:{i}", o, bx, by, bw, 34, fill);
            bx += bw + 8;
        }
    }

    // ---------------------------------------------------------------- done

    /// <summary>One of Done's two chips: it pops in (<paramref name="k"/>: 0 to 1).</summary>
    static void DoneChip(Canvas c, IslandModel m, string id, string label, float x, float y, float w, float k, bool white, bool blue = false)
    {
        if (k < 0.02f) return;
        float a = MathF.Min(1, k), s = 0.6f + 0.4f * k, cx = x + w / 2, cy = y + 17;
        bool hover = k > 0.6f && m.Hit(id, x, y, w, 34);
        var fill = white ? WhiteA(a * (hover ? 1 : 0.94f)) : blue ? Rgba(Blue, a * (hover ? 1 : 0.9f)) : Rgba(hover ? 0x2C2C31u : 0x1F1F23u, a);
        c.Round(cx - w / 2 * s, cy - 17 * s, w * s, 34 * s, 17 * s, fill);
        c.Text(label, cx, cy - 8, 12.5f * s, white ? new Color4(0, 0, 0, a) : WhiteA(a), FontWeight.SemiBold, 0.5f);
    }

    static void SkillDone(Canvas c, IslandModel m, AutoHost host, float x0, float y0, float w, float h)
    {
        var ui = m.Skills;
        var res = host.Result;
        bool ok = res?.Ok != false;
        // (a little further from him than in the study: his moons pass between)
        float tx = x0 + 136;
        string again = ok ? "Run again" : "Try again", second = ok ? "Every day" : "Close";
        float w1 = c.Measure(again, 12.5f, FontWeight.SemiBold) + 28, w2 = c.Measure(second, 12.5f, FontWeight.SemiBold) + 28;
        float x2 = x0 + w - 24 - w2, x1 = x2 - 6 - w1;
        c.Text(ok ? "Done" : res!.Stopped ? "Stopped" : "I got stuck", tx, y0 + 25, 18, White, FontWeight.Bold);
        string line = res == null ? "" : ok ? res.Line : res.Stopped && res.Text is "Stopped" or "You stopped it" ? $"At step {Math.Max(1, res.FailedStep + 1)} of {res.Steps}" : res.Text;
        bool daily = host.Skill?.Schedule.Kind == "daily";
        if (ok && daily) line = $"From now on every day at {host.Skill!.Schedule.At}";
        Roll(c, m, "sk.ds", line, tx, y0 + 53, 13, WhiteA(0.6f), FontWeight.Regular, 0, x1 - tx - 14);
        DoneChip(c, m, "sk:again", again, x1, y0 + 31, w1, ui.Chip1, white: true);
        DoneChip(c, m, ok ? "sk:daily" : "sk:close", second, x2, y0 + 31, w2, ui.Chip2, white: false, blue: ok && daily);
    }

    // ---------------------------------------------------------------- "every day": it is time

    static void SkillDue(Canvas c, IslandModel m, AutoHost host, float x0, float y0, float w, float h)
    {
        if (host.Due is not { } due) return;
        float tx = x0 + 104;
        string name = $"“{due.Skill.Name}”";
        if (due.Asked)
        {
            float bx = x0 + w - 24;
            foreach (var (id, label, fill) in new (string, string, uint?)[] { ("skip", "Not today", null), ("later", "Later", null), ("now", "Run now", Blue) })
            {
                float bw = c.Measure(label, 12.5f, FontWeight.SemiBold) + 28;
                bx -= bw;
                PillButton(c, m, "sk:due:" + id, label, bx, y0 + h / 2 - 17, bw, 34, fill);
                bx -= 8;
            }
            c.Text("It is time for " + name, tx, y0 + 22, 15.5f, White, FontWeight.SemiBold, 0, bx - tx - 6);
            c.Text("You are here, so I ask first", tx, y0 + 47, 12.5f, Secondary, maxWidth: bx - tx - 6);
        }
        else
        {
            int left = Math.Max(0, (int)Math.Ceiling(due.StartAt - host.Now));
            float bw = c.Measure("Not now", 12.5f, FontWeight.SemiBold) + 28;
            PillButton(c, m, "sk:due:later", "Not now", x0 + w - 24 - bw, y0 + h / 2 - 17, bw, 34, null);
            c.Text($"{name} starts in {left} s", tx, y0 + 22, 15.5f, White, FontWeight.SemiBold, 0, w - 104 - bw - 40);
            string every = Schedule.Words(due.Skill.Schedule) is { Length: > 0 } sw ? sw : "Every day";
            c.Text(every + " · Ctrl+Alt+End stops me at any time", tx, y0 + 47, 12.5f, Secondary, maxWidth: w - 104 - bw - 40);
        }
    }
}
