using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace Island.Lab.Auto;

/// <summary>
/// `IslandLab --gauntlet &lt;result file&gt; [how many] [first seed] [--pictures &lt;folder&gt;]`: the hard test of the player in games.
///
/// Every number is a different made-up game (<see cref="SimGame"/>): its own keys, mouse speed (twenty-five times
/// apart), camera, screen shape, colours, walking speed, clutter, where its prompts sit, whether "use" is a tap or a
/// hold, whether you must aim at a thing. In each one a teacher who knows the game plays a small job once (walk to
/// someone, talk through what they say, pick something up): that is the lesson, recorded the way a real one is. Then
/// the game is started again, usually somewhere else and facing another way, and the pilot has to do the job from
/// the lesson alone. A referee who knows the truth of the game says whether it was done: not his opinion, the
/// game's. What Claude would be asked in a real game (what to go to) the referee answers here, a little off the
/// mark and after five seconds in which the game goes on, as Claude's answers are.
///
/// The figure that matters is the share of jobs done, over hundreds of games nobody tuned him for.
/// </summary>
public static class Gauntlet
{
    public const double LookSeconds = 5;

    sealed class Pose { public double Yaw, Pitch; public int Prompted = -1; }

    sealed class SimSeat(SimGame game) : ISeat
    {
        public readonly ConditionalWeakTable<Frame, Pose> Poses = new();
        public double Now => game.T;
        public void Wait(double seconds) => game.Step(seconds);
        public Frame? Look()
        {
            var f = game.Render();
            Poses.Add(f, new Pose { Yaw = game.Yaw, Pitch = game.Pitch, Prompted = game.Prompted()?.Id ?? -1 });
            return f;
        }
        public void Key(int vk, bool down) => game.Key(vk, down);
        public void Turn(int dx, int dy) => game.Turn(dx, dy);
    }

    /// <summary>The referee answering for Claude: it knows where the thing is, says so a little off, and takes its time.</summary>
    sealed class Oracle(SimGame game, SimSeat seat, Random r) : IGuide
    {
        public int Looks;
        public Action<string>? Note;

        /// <summary>Claude's pointing: on the thing, but not to the dot (up to fourteen dots off, any way).</summary>
        Aim? Off((int X, int Y)? at, bool here = false, (int W, int H) size = default)
        {
            if (at is not { } p) return null;
            double a = r.NextDouble() * 6.283, d = Math.Sqrt(r.NextDouble()) * 14;
            // (and its size as Claude would say it: about right, a fifth off either way)
            double k = 0.8 + r.NextDouble() * 0.4;
            return new Aim(Math.Clamp(p.X + (int)(Math.Cos(a) * d), 2, game.W - 3), Math.Clamp(p.Y + (int)(Math.Sin(a) * d * 0.7), 2, game.H - 3), here, (int)(size.W * k), (int)(size.H * k));
        }

        public Aim? Where(Frame now, Beat beat)
        {
            Looks++;
            var t = game.Things[beat.Tag];
            bool known = seat.Poses.TryGetValue(now, out var pose);
            var at = known ? game.SpotAt(t, pose!.Yaw, pose.Pitch) : game.BodyAt(t) ?? game.MarkerAt(t);
            game.Step(LookSeconds);
            // (the prompt is this thing's: Claude reads its name, or saw him walk up to it, though the thing itself is under the view now)
            bool here = known && pose!.Prompted == t.Id;
            return Off(at, here, known ? game.SizeAt(t, pose!.Yaw, pose.Pitch) : default) ?? (here ? new Aim(game.W / 2, game.H / 2, true) : null);
        }

        public (int View, Aim Aim)? WhereRound(IReadOnlyList<Frame> views, Beat beat)
        {
            Looks++;
            var t = game.Things[beat.Tag];
            (int View, Aim Aim)? best = null; double bestOff = 1e9;
            for (int k = 0; k < views.Count; k++)
            {
                if (!seat.Poses.TryGetValue(views[k], out var pose) || game.SpotAt(t, pose.Yaw, pose.Pitch) is not { } at) continue;
                double off = Math.Abs(at.X - game.W / 2.0);
                if (off < bestOff) { bestOff = off; best = (k, Off(at, false, game.SizeAt(t, pose.Yaw, pose.Pitch))!.Value); }
            }
            if (best == null && Note != null)
                Note($"     round, the truth: {t.Name} bears {SimGame.Wrap(Math.Atan2(t.X - game.X, t.Z - game.Z) - game.Yaw) * 57.3:0} deg now; the views looked " +
                     string.Join(" ", views.Select(v => seat.Poses.TryGetValue(v, out var p) ? $"{SimGame.Wrap(Math.Atan2(t.X - game.X, t.Z - game.Z) - p.Yaw) * 57.3:0}" : "?")) + " deg off it");
            game.Step(LookSeconds + 2);       // (many pictures in one question: a little longer)
            return best;
        }
    }

    /// <summary>
    /// The real Claude as the guide, in a made-up game: the game goes on while it thinks (as a real one does), and
    /// what it says is set against what the referee knows: how far off it points, what it misses, what it imagines.
    /// </summary>
    sealed class LiveGuide(Seer seer, SimGame game, SimSeat seat, List<int> thingOf, List<string> said) : IGuide
    {
        public int Looks;
        public readonly List<double> Off = new();
        public int Missed, Imagined, HereWrong, Asked;

        T Timed<T>(Func<T> ask)
        {
            Looks++;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var a = ask();
            game.Step(Math.Min(60, sw.Elapsed.TotalSeconds));
            return a;
        }

        void Judge(string kind, Frame pic, Aim? aim, Beat beat)
        {
            Asked++;
            var t = game.Things[thingOf[beat.Tag]];
            if (!seat.Poses.TryGetValue(pic, out var pose)) return;
            var truth = game.SpotAt(t, pose.Yaw, pose.Pitch);
            bool here = pose.Prompted == t.Id;
            string verdict;
            if (aim is { } a && !(a.Here && truth == null))
            {
                if (truth is { } p) { double d = Math.Sqrt((a.X - p.X) * (a.X - p.X) + (a.Y - p.Y) * (a.Y - p.Y)); Off.Add(d); verdict = $"{d:0} dots off"; }
                else { Imagined++; verdict = "IMAGINED (it is not in that picture)"; }
            }
            else if (truth != null && aim == null) { Missed++; verdict = $"MISSED (it is at {truth.Value.X},{truth.Value.Y})"; }
            else verdict = "right: not there";
            if ((aim?.Here ?? false) != here && kind == "where") { HereWrong++; verdict += here ? "; and did not see that its prompt is up" : "; and took another prompt for its own"; }
            said.Add($"   claude, {kind} {t.Name}: {(aim is { } x ? $"{x.X},{x.Y} {x.W}x{x.H}{(x.Here ? " here" : "")}" : "not seen")} -> {verdict}");
        }

        public Aim? Where(Frame now, Beat beat)
        {
            var a = Timed(() => seer.Where(now, beat));
            Judge("where", now, a, beat);
            return a;
        }

        public (int View, Aim Aim)? WhereRound(IReadOnlyList<Frame> views, Beat beat)
        {
            var a = Timed(() => seer.WhereRound(views, beat));
            if (a is { } hit) Judge("round", views[hit.View], hit.Aim, beat);
            else
            {
                Asked++;
                var t = game.Things[thingOf[beat.Tag]];
                bool any = views.Any(v => seat.Poses.TryGetValue(v, out var pose) && game.SpotAt(t, pose.Yaw, pose.Pitch) != null);
                if (any) Missed++;
                said.Add($"   claude, round {t.Name}: in none of the {views.Count} views -> {(any ? "MISSED (it is in one)" : "right")}");
            }
            return a;
        }
    }

    /// <summary>What the real Claude did in the `--live` games, added up.</summary>
    static readonly List<string> liveNotes = new();

    sealed class Taught
    {
        public readonly List<MacroEvent> Macro = new();
        public readonly List<Beat> Beats = new();
        public double Seconds;
    }

    /// <summary>The teacher: plays the job once in the game, knowing the game, and is recorded as you would be.</summary>
    static Taught? Teach(SimGame g, List<SimGame.Thing> goals, Random r)
    {
        var l = new Taught();
        double t0 = g.T;
        void Ev(string k, int a, int b, int vk) => l.Macro.Add(new MacroEvent { T = Math.Round(g.T - t0, 4), K = k, A = a, B = b, Vk = vk });
        void Key(int vk, bool down) { g.Key(vk, down); Ev(down ? "kd" : "ku", 0, 0, vk); }
        void Turn(int dx, int dy) { if (dx == 0 && dy == 0) return; g.Turn(dx, dy); Ev("mv", dx, dy, 0); }
        void BeatNow(int vk, double held, SimGame.Thing t, bool follows)
        {
            var shot = g.Render();
            Cue? cue = null;
            if (g.PromptBox is { } box)
            {
                // (the box Claude would give for "what told you it was time": about right, a little generous)
                int x0 = box.X - r.Next(0, 7), y0 = box.Y - r.Next(0, 5), x1 = box.X + box.W + r.Next(0, 7), y1 = box.Y + box.H + r.Next(0, 5);
                cue = Cue.From(shot, x0, y0, x1 - x0, y1 - y0, follows ? "the next line" : t.Name);
            }
            l.Beats.Add(new Beat { T = g.T - t0, Vk = vk, Held = held, Shot = shot, Cue = cue, Named = follows || !g.Generic, What = follows ? "the next line" : t.Name, Tag = t.Id });
        }
        const double dt = 1 / 30.0;
        foreach (var t in goals)
        {
            bool walking = false;
            double seenSince = -1, stuck = 0, lastD = 1e9, began = g.T, dodgeUntil = -1;
            while (true)
            {
                if (g.T - began > 45) { if (walking) Key(g.Forward, false); if (dodgeUntil > 0) Key(g.Right, false); return null; }
                double d = Math.Sqrt((t.X - g.X) * (t.X - g.X) + (t.Z - g.Z) * (t.Z - g.Z));
                double bearing = SimGame.Wrap(Math.Atan2(t.X - g.X, t.Z - g.Z) - g.Yaw);
                int dx = (int)Math.Round(Math.Clamp(bearing * 0.2, -0.07, 0.07) / g.LookX), dy = 0;
                if (g.NeedsAim && d < 8)
                {
                    double want = Math.Atan2(t.Height * 0.5 - g.CamH, Math.Max(0.3, d));
                    dy = (int)Math.Round(Math.Clamp((want - g.Pitch) * 0.2, -0.05, 0.05) / g.LookY) * (g.InvertY ? 1 : -1);
                }
                Turn(dx, dy);
                bool prompted = g.Prompted() == t, want2 = !prompted && Math.Abs(bearing) < 0.3;
                if (want2 != walking) { Key(g.Forward, want2); walking = want2; }
                if (prompted) { if (seenSince < 0) seenSince = g.T; if (g.T - seenSince > 0.22 + r.NextDouble() * 0.12) break; }
                else seenSince = -1;
                // (something in the way: a step to the side)
                if (walking) { stuck = d > lastD - 0.004 ? stuck + dt : 0; if (stuck > 0.5 && dodgeUntil < 0) { Key(g.Right, true); dodgeUntil = g.T + 0.8; stuck = 0; } }
                if (dodgeUntil > 0 && g.T >= dodgeUntil) { Key(g.Right, false); dodgeUntil = -1; }
                lastD = d;
                g.Step(dt);
            }
            if (walking) Key(g.Forward, false);
            if (dodgeUntil > 0) Key(g.Right, false);
            g.Step(0.12);
            if (g.Prompted() != t) return null;
            int before = g.Events.Count;
            double held = g.HoldUse ? g.HoldSeconds + 0.2 : 0.09;
            BeatNow(g.Use, held, t, false);
            Key(g.Use, true); g.Step(held); Key(g.Use, false);
            for (int line = 0; g.Talking != null && line < 12; line++)
            {
                g.Step(0.45 + r.NextDouble() * 0.4);
                BeatNow(g.Next, 0.08, t, true);
                Key(g.Next, true); g.Step(0.08); Key(g.Next, false);
            }
            g.Step(0.35);
            if (!g.Events.Skip(before).Contains((t.Pickup ? "picked:" : "talked:") + t.Id)) return null;
        }
        l.Seconds = g.T - t0;
        return l;
    }

    /// <summary>How alike he found a cue each time he looked: when the game showed that very prompt, another one, or none.</summary>
    sealed class Scores { public readonly List<double> Right = new(), Other = new(), None = new(), RightLeast = new(), OtherLeast = new(); }
    static readonly Scores scores = new();

    public sealed record Outcome(int Seed, int Level, bool Valid, bool Ok, bool Clean, double Seconds, double Lesson, int Looks, int Goals, string Why, double LookError, string About, int Got = 0);

    static Outcome One(int seed, string? pictures, string? watch = null, bool live = false)
    {
        var r = new Random(seed * 104729 + 7);
        double U(double a, double b) => a + r.NextDouble() * (b - a);
        var game = new SimGame(seed);
        var can = game.Things.Where(t => t.Lines > 0 || t.Pickup).ToList();
        int n = r.NextDouble() < 0.45 ? 1 : r.NextDouble() < 0.6 ? 2 : 3;
        var goals = can.OrderBy(_ => r.Next()).Take(Math.Min(n, can.Count)).ToList();
        string about = $"{game.W}x{game.H} fov {game.Fov * 57.3:0} look {game.LookX * game.Focal:0.00}{(game.InvertY ? " inv" : "")}{(game.Smooth > 0 ? $" lag {game.Smooth:0.00}" : "")}{(game.MouseAccel > 0 ? " accel" : "")} walk {SimGame.KeyName(game.Forward)} use {SimGame.KeyName(game.Use)}{(game.HoldUse ? " hold" : "")}{(game.NeedsAim ? " aim" : "")}{(game.ThirdPerson ? " 3rd" : "")}{(game.Markers ? "" : " no-markers")}{(game.Generic ? " generic" : "")} prompt {game.PromptStyle}";
        // ---- the lesson
        double first = Math.Atan2(goals[0].X, goals[0].Z);
        game.Put(0, 0, first + U(-0.5, 0.5));
        game.Step(0.2);
        var taught = Teach(game, goals, r);
        if (taught == null) return new Outcome(seed, -1, false, false, false, 0, 0, 0, goals.Count, "the teacher could not do it", 0, about);

        // ---- the run: the game started again, usually somewhere else and facing another way
        var run = game.Again();
        double roll = r.NextDouble();
        int level = roll < 0.2 ? 0 : roll < 0.6 ? 1 : 2;
        if (level == 0) run.Put(0, 0, first + U(-0.5, 0.5));
        else
        {
            double a = U(0, 6.283), d = level == 1 ? U(2, 6) : U(6, 16);
            double x = Math.Sin(a) * d, z = Math.Cos(a) * d;
            double to = Math.Atan2(goals[0].X - x, goals[0].Z - z);
            run.Put(x, z, level == 1 ? to + U(-0.45, 0.45) : U(0, 6.283));
        }
        run.Step(0.3);
        var seat = new SimSeat(run);
        var facts = new GameFacts();
        var said = new List<string>();
        var pilot = new Pilot(seat, facts, said.Add);
        var oracle = new Oracle(run, seat, r);
        IGuide guide = oracle;
        LiveGuide? claude = null;
        var beats = taught.Beats;
        if (live)
        {
            // The lesson as the real island keeps it (pictures as PNG, the presses without a word about them), read by
            // the real Claude: where is the prompt in each, what is it for. Then the real Claude points the way.
            var stored = new List<GameBeat>(); var pics = new Dictionary<string, Frame>();
            for (int k = 0; k < taught.Beats.Count; k++)
            {
                var b = taught.Beats[k];
                pics[k + ".png"] = Frame.FromPng(b.Shot!.Png())!;
                stored.Add(new GameBeat { T = Math.Round(b.T, 3), Vk = b.Vk, Held = b.Held, File = k + ".png" });
            }
            bool read = Brain.ReadBeats("a small test game", "Go to " + string.Join(", then ", goals.Select(g => g.Name)) + " and use each", "", stored, f => pics.GetValueOrDefault(f), default);
            for (int k = 0; k < stored.Count; k++)
            {
                var gb = stored[k]; var c = taught.Beats[k].Cue;
                double iou = 0;
                if (c != null && gb.W > 0)
                {
                    int ix = Math.Max(0, Math.Min(gb.X + gb.W, c.X + c.W) - Math.Max(gb.X, c.X)), iy = Math.Max(0, Math.Min(gb.Y + gb.H, c.Y + c.H) - Math.Max(gb.Y, c.Y));
                    iou = ix * iy / (double)(gb.W * gb.H + c.W * c.H - ix * iy);
                }
                said.Add($"   claude, press {k + 1} ({taught.Beats[k].What}): prompt {(gb.W > 0 ? $"{gb.X},{gb.Y} {gb.W}x{gb.H}" : "none")}; the truth {(c != null ? $"{c.X},{c.Y} {c.W}x{c.H}" : "none")}; overlap {iou:0.00}; names {gb.Named} (truth {taught.Beats[k].Named}); idle {gb.Idle}; what: {gb.What}");
                lock (liveNotes) liveNotes.Add($"box {iou:0.00}");
            }
            var mine = read ? Player.BeatsOf(stored, f => pics.GetValueOrDefault(f), said.Add) : null;
            if (mine == null || mine.Count == 0)
            {
                if (pictures != null) { Directory.CreateDirectory(pictures); File.WriteAllText(Path.Combine(pictures, $"{seed}.txt"), about + "\n" + string.Join("\n", said)); }
                return new Outcome(seed, level, true, false, false, 0, taught.Seconds, 1, goals.Count, read ? "Claude's reading of the lesson's prompts could not be used" : "Claude did not read the lesson", 0, about);
            }
            var thingOf = taught.Beats.Select(b => b.Tag).ToList();
            beats = mine;
            guide = claude = new LiveGuide(new Seer("a small test game", default), run, seat, thingOf, said);
        }
        if (watch != null)
        {
            Directory.CreateDirectory(watch);
            int shot = 0;
            var lines = new List<string>();
            oracle.Note = lines.Add;
            pilot.Watch = (what, pic, x, y) =>
            {
                var next = run.Things[(goals.FirstOrDefault(t => !run.Events.Contains((t.Pickup ? "picked:" : "talked:") + t.Id)) ?? goals[^1]).Id];
                double d = Math.Sqrt((next.X - run.X) * (next.X - run.X) + (next.Z - run.Z) * (next.Z - run.Z));
                double bearing = SimGame.Wrap(Math.Atan2(next.X - run.X, next.Z - run.Z) - run.Yaw) * 57.3;
                var at = run.MarkerAt(next) ?? run.BodyAt(next);
                lines.Add($"{shot,4} t={run.T,6:0.00} {what,-46} he holds {x},{y}; truth: tilt {run.Pitch * 57.3:0}, {next.Name} {d:0.0} m away, {bearing:0} deg, on screen {(at is { } a ? $"{a.X},{a.Y}" : "no")}, prompt {(run.Prompted()?.Name ?? "-")}");
                if (shot % 3 == 0 && shot < 900)
                {
                    var copy = new Frame(pic.W, pic.H, (byte[])pic.Px.Clone());
                    for (int k = -9; k <= 9; k++)
                        foreach (var (px, py) in new[] { (x + k, y), (x, y + k) })
                            if (px >= 0 && py >= 0 && px < copy.W && py < copy.H) { int o = (py * copy.W + px) * 4; copy.Px[o] = 255; copy.Px[o + 1] = 0; copy.Px[o + 2] = 255; }
                    copy.SavePng(Path.Combine(watch, $"{shot:0000}.png"));
                }
                shot++;
                File.WriteAllLines(Path.Combine(watch, "watch.txt"), lines);
            };
        }
        var legs = Legs.From(taught.Macro, beats.Select(b => b.Vk));
        pilot.Calibrate();
        Beat.MarkWalked(beats, taught.Macro, legs.Walk, facts.LookX);
        // (how alike he found each cue, against what the game was really showing)
        pilot.OnSee = (cue, score, least) =>
        {
            string shown = run.Talking != null ? "the next line" : run.Prompted()?.Name ?? "";
            if (run.Generic && shown.Length > 0 && shown != "the next line" && cue.What != "the next line") return;      // (a prompt that names nothing is the same for all)
            var into = shown.Length == 0 ? scores.None : shown == cue.What ? scores.Right : scores.Other;
            lock (scores)
            {
                into.Add(score);
                if (score >= 0.7 && shown.Length > 0) (shown == cue.What ? scores.RightLeast : scores.OtherLeast).Add(least);
            }
        };
        double limit = Math.Max(150, taught.Seconds * 8);
        PlayResult res;
        try { res = pilot.Play(beats, legs, guide, limit); }
        catch (Exception ex) { res = new PlayResult(false, "crashed: " + ex.GetType().Name + " " + ex.Message, 0, run.T); }
        finally { (guide as LiveGuide)?.ToString(); }
        if (claude != null)
            lock (liveNotes)
            {
                foreach (double d in claude.Off) liveNotes.Add($"off {d:0}");
                liveNotes.Add($"asked {claude.Asked} missed {claude.Missed} imagined {claude.Imagined} herewrong {claude.HereWrong}");
            }

        // ---- the referee
        int at = 0, got = 0;
        foreach (var t in goals)
        {
            int k = run.Events.IndexOf((t.Pickup ? "picked:" : "talked:") + t.Id, at);
            if (k < 0) { at = -1; break; }
            at = k + 1; got++;
        }
        bool ok = at >= 0 && run.T <= limit + 30;
        var wanted = goals.Select(t => t.Id.ToString()).ToHashSet();
        bool clean = run.Events.All(e => wanted.Contains(e[(e.IndexOf(':') + 1)..]));
        double truth = game.LookX * game.Focal;
        double lookError = facts.Known ? Math.Abs(facts.LookX - truth) / truth : 1;
        string why = ok ? "" : res.Why.Length > 0 ? res.Why : $"he said it was done; the game says: {string.Join(", ", run.Events.DefaultIfEmpty("nothing happened"))}";
        if ((!ok || live) && pictures != null)
        {
            try
            {
                Directory.CreateDirectory(pictures);
                run.Render().SavePng(Path.Combine(pictures, $"{seed}-end.png"));
                if (taught.Beats.Count > 0 && taught.Beats[0].Shot is { } shot) shot.SavePng(Path.Combine(pictures, $"{seed}-lesson.png"));
                File.WriteAllText(Path.Combine(pictures, $"{seed}.txt"), about + "\n" + why + "\nevents: " + string.Join(", ", run.Events) + "\nwanted: " + string.Join(", ", goals.Select(g => (g.Pickup ? "picked:" : "talked:") + g.Id)) + "\n" + string.Join("\n", said));
            }
            catch { }
        }
        return new Outcome(seed, level, true, ok, clean, run.T, taught.Seconds, claude?.Looks ?? oracle.Looks, goals.Count, why, lookError, about, got);
    }

    public static int Run(string[] argv)
    {
        int at = Array.IndexOf(argv, "--gauntlet");
        var rest = argv.Skip(at + 1).ToList();
        string? pictures = null;
        int pi = rest.IndexOf("--pictures");
        if (pi >= 0 && pi + 1 < rest.Count) { pictures = rest[pi + 1]; rest.RemoveRange(pi, 2); }
        // `--watch <seed> <folder>`: one game, with what he saw and held on to at every look
        int wi = rest.IndexOf("--watch");
        if (wi >= 0 && wi + 2 < rest.Count && int.TryParse(rest[wi + 1], out int ws))
        {
            var o = One(ws, rest[wi + 2], rest[wi + 2]);
            File.AppendAllText(Path.Combine(rest[wi + 2], "watch.txt"), $"\n{(o.Ok ? "DONE" : "NOT DONE")}: {o.Why}  [{o.About}]\n");
            return o.Ok ? 0 : 1;
        }
        // `--live`: the real Claude reads the lesson and points the way (one game at a time; it costs plan usage)
        bool live = rest.Remove("--live");
        if (rest.Count == 0) return 2;
        string file = rest[0];
        int count = rest.Count > 1 && int.TryParse(rest[1], out int c) ? c : 200;
        int from = rest.Count > 2 && int.TryParse(rest[2], out int f) ? f : 1;
        var outcomes = new Outcome[count];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (live) for (int k = 0; k < count; k++) outcomes[k] = One(from + k, pictures, null, true);
        else Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, k => outcomes[k] = One(from + k, pictures));
        string report = Report(outcomes, sw.Elapsed.TotalSeconds);
        if (live)
        {
            var off = liveNotes.Where(n => n.StartsWith("off ")).Select(n => double.Parse(n[4..], System.Globalization.CultureInfo.InvariantCulture)).OrderBy(d => d).ToList();
            var box = liveNotes.Where(n => n.StartsWith("box ")).Select(n => double.Parse(n[4..], System.Globalization.CultureInfo.InvariantCulture)).OrderBy(d => d).ToList();
            report = "WITH THE REAL CLAUDE reading the lesson and pointing the way (not the referee):\n" +
                $"  its prompt boxes against the true ones (1 = the same box): {string.Join(" ", box.Select(b => b.ToString("0.00")))}\n" +
                $"  its pointing, dots off the thing: {string.Join(" ", off.Select(d => d.ToString("0")))}\n" +
                "  " + string.Join("; ", liveNotes.Where(n => n.StartsWith("asked"))) + "\n\n" + report;
        }
        File.WriteAllText(file, report);
        var valid = outcomes.Where(o => o.Valid).ToList();
        return valid.Count > 0 && valid.Count(o => o.Ok) >= valid.Count * 0.95 ? 0 : 1;
    }

    public static string Report(IReadOnlyList<Outcome> all, double took)
    {
        var sb = new StringBuilder();
        var valid = all.Where(o => o.Valid).ToList();
        static string Pct(int a, int b) => b == 0 ? "–" : $"{100.0 * a / b:0.0}%";
        static double Median(IEnumerable<double> xs) { var l = xs.OrderBy(x => x).ToList(); return l.Count == 0 ? 0 : l[l.Count / 2]; }
        sb.AppendLine($"The gauntlet: {all.Count} made-up games, seeds {all[0].Seed} to {all[^1].Seed} ({valid.Count} with a lesson; the teacher could not do {all.Count - valid.Count}), {took:0} s");
        sb.AppendLine($"JOBS DONE (the game's own word for it): {valid.Count(o => o.Ok)} of {valid.Count} = {Pct(valid.Count(o => o.Ok), valid.Count)}");
        sb.AppendLine($"STEPS DONE (each thing he had to go to and use, in its turn): {valid.Sum(o => o.Got)} of {valid.Sum(o => o.Goals)} = {Pct(valid.Sum(o => o.Got), valid.Sum(o => o.Goals))}");
        sb.AppendLine($"  jobs done without touching anything else on the way: {Pct(valid.Count(o => o.Ok && o.Clean), valid.Count)}");
        string[] names = ["the same start as the lesson", "a little way off, the thing in sight", "far off, facing anywhere"];
        for (int lv = 0; lv < 3; lv++)
        {
            var at = valid.Where(o => o.Level == lv).ToList();
            sb.AppendLine($"  {names[lv],-40} {at.Count(o => o.Ok),4} of {at.Count,4} = {Pct(at.Count(o => o.Ok), at.Count)}");
        }
        var done = valid.Where(o => o.Ok).ToList();
        if (done.Count > 0)
        {
            sb.AppendLine($"When done: {Median(done.Select(o => o.Seconds)):0} s in the middle (the lesson: {Median(done.Select(o => o.Lesson)):0} s), {Median(done.Select(o => o.Seconds / Math.Max(1, o.Lesson))):0.0} times the lesson's time; questions to Claude: {done.Average(o => o.Looks):0.0} a job, {done.Average(o => o.Looks / (double)Math.Max(1, o.Goals)):0.0} a thing to go to (each counted as {LookSeconds:0} s)");
            sb.AppendLine($"The mouse, measured: within a quarter of the truth in {Pct(valid.Count(o => o.LookError < 0.25), valid.Count)} of the games (in the middle {Median(valid.Select(o => o.LookError)) * 100:0}% off)");
        }
        string Spread(List<double> l)
        {
            if (l.Count == 0) return "never";
            var o = l.OrderBy(x => x).ToList();
            double P(double p) => o[(int)Math.Min(o.Count - 1, p * o.Count)];
            return $"{o.Count} looks: lowest {o[0]:0.00}, 1 in 100 under {P(0.01):0.00}, 1 in 20 under {P(0.05):0.00}, middle {P(0.5):0.00}, 1 in 20 over {P(0.95):0.00}, 1 in 100 over {P(0.99):0.00}, highest {o[^1]:0.00}";
        }
        lock (scores)
        {
            sb.AppendLine("How alike he found the cue he was looking for (1 = the same):");
            sb.AppendLine($"  when the game showed that prompt:   {Spread(scores.Right)}");
            sb.AppendLine($"  when it showed another prompt:      {Spread(scores.Other)}");
            sb.AppendLine($"  when it showed none:                {Spread(scores.None)}");
            sb.AppendLine("And its least alike part, when the whole passed for a prompt:");
            sb.AppendLine($"  that prompt:                        {Spread(scores.RightLeast)}");
            sb.AppendLine($"  another prompt:                     {Spread(scores.OtherLeast)}");
        }
        var failed = valid.Where(o => !o.Ok).ToList();
        if (failed.Count > 0)
        {
            sb.AppendLine("\nNOT DONE, by what he said:");
            foreach (var g in failed.GroupBy(o => o.Why.Length > 60 ? o.Why[..60] : o.Why).OrderByDescending(g => g.Count()))
                sb.AppendLine($"  {g.Count(),4}  {g.Key}   (seeds {string.Join(", ", g.Take(8).Select(o => o.Seed))})");
            sb.AppendLine("\nNOT DONE, by what kind of game (share of that kind that failed):");
            foreach (string trait in new[] { " inv", " lag", " accel", " hold", " aim", " 3rd", " no-markers", " generic", "prompt 0", "prompt 1", "prompt 2", "x274", "x480" })
            {
                var with = valid.Where(o => o.About.Contains(trait)).ToList();
                if (with.Count > 0) sb.AppendLine($"  {trait.Trim(),-12} {with.Count(o => !o.Ok),4} of {with.Count,4} = {Pct(with.Count(o => !o.Ok), with.Count)}");
            }
            sb.AppendLine("\nThe first that failed:");
            foreach (var o in failed.Take(30)) sb.AppendLine($"  seed {o.Seed} (start {o.Level}, {o.Goals} things, {o.Seconds:0} s, {o.Looks} questions): {o.Why}  [{o.About}]");
        }
        return sb.ToString();
    }
}
