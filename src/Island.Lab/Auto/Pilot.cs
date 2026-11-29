namespace Island.Lab.Auto;

/// <summary>
/// The seat the pilot plays from: it can look at the game, press what a game reads, and let time pass. The real
/// seat is a game's window and the real keyboard and mouse; the test seat is a simulated game with a clock of its
/// own. Everything the pilot does goes through this, so what is proven on a thousand made-up games is the same code
/// that plays a real one.
/// </summary>
public interface ISeat
{
    double Now { get; }
    void Wait(double seconds);
    /// <summary>The game as it shows now, 640 dots wide (all the pilot's places and distances are in these dots).</summary>
    Frame? Look();
    void Key(int vk, bool down);
    /// <summary>The mouse moved as a game reads it (counts, not a pointer's place).</summary>
    void Turn(int dx, int dy);
}

/// <summary>What has been measured about a game: how far the view turns for a mouse count, and how long it lags.</summary>
public sealed class GameFacts
{
    /// <summary>Dots the view turns right for one mouse count to the right (negative: the game turns the other way).</summary>
    public double LookX { get; set; }
    /// <summary>Dots the view turns down for one count down (negative: an inverted mouse).</summary>
    public double LookY { get; set; }
    /// <summary>Seconds the view goes on moving after the mouse has stopped.</summary>
    public double Lag { get; set; }
    public bool Known => Math.Abs(LookX) > 1e-6;
}

/// <summary>Something on the screen that says "now": the prompt you answered in the lesson, cut out of the lesson's picture.</summary>
public sealed class Cue
{
    public Gray Edge = null!;           // its outlines, softened (what a see-through panel over a changing world keeps)
    public long Sum, Sq;                // how much outline there is in it
    public int X, Y, W, H;              // where it was in the lesson's picture
    public string What = "";

    public static Cue? From(Frame shot, int x, int y, int w, int h, string what = "")
    {
        x = Math.Clamp(x, 0, shot.W - 4); y = Math.Clamp(y, 0, shot.H - 4);
        w = Math.Clamp(w, 4, shot.W - x); h = Math.Clamp(h, 4, shot.H - y);
        if (w < 8 || h < 6) return null;
        var edge = Pilot.Cut(Pilot.Soft(Pilot.Edges(Gray.From(shot))), x, y, w, h);
        if (edge.Stats().Std < 4) return null;                  // nothing to tell it by
        long sum = 0, sq = 0;
        foreach (byte b in edge.V) { sum += b; sq += b * b; }
        return new Cue { Edge = edge, Sum = sum, Sq = sq, X = x, Y = y, W = w, H = h, What = what };
    }
}

/// <summary>One look at the game, with what is worked out from it kept (each only when asked for).</summary>
public sealed class View(Frame pic)
{
    public readonly Frame Pic = pic;
    public readonly Gray G = Gray.From(pic);
    Gray? _edge, _half, _small; int[]? _sums;
    public int W => G.W;
    public int H => G.H;
    public Gray Edge => _edge ??= Pilot.Soft(Pilot.Edges(G));
    public Gray Half => _half ??= G.Shrink(2);
    public Gray Small => _small ??= G.Shrink(4);

    /// <summary>The outlines added up from the top left corner, so the amount in any box is four look-ups.</summary>
    public int[] Sums
    {
        get
        {
            if (_sums != null) return _sums;
            var e = Edge; int stride = e.W + 1;
            var s = new int[stride * (e.H + 1)];
            for (int y = 0; y < e.H; y++)
            {
                int row = 0;
                for (int x = 0; x < e.W; x++) { row += e.V[y * e.W + x]; s[(y + 1) * stride + x + 1] = s[y * stride + x + 1] + row; }
            }
            return _sums = s;
        }
    }
}

public enum GoEnd { Cue, Blocked, Lost, Time }
public sealed record GoResult(GoEnd End, double Seconds, Cue? Cue, int X, int Y, double Score = 0, double Least = 0);

/// <summary>
/// The pilot: what he can do in a game by himself, many times a second, without asking Claude. Claude looks once
/// and says what to go to; the pilot measures how this game's mouse turns the view, turns to face the thing, keeps
/// it in sight, walks, and stops when the screen shows what the lesson showed at that moment (a prompt), or when he
/// is stopped by something, or loses sight of it. Nothing in it knows any one game: what differs from game to game
/// is measured (<see cref="GameFacts"/>) or read from the lesson (the keys, the cues).
/// </summary>
public sealed class Pilot(ISeat seat, GameFacts facts, Action<string>? log = null)
{
    public const double Tick = 1 / 15.0;
    public readonly GameFacts Facts = facts;
    public int Frames;
    /// <summary>For looking over his shoulder in a test: what he was doing, the picture he had, and the point he was holding on to.</summary>
    public Action<string, Frame, int, int>? Watch;
    /// <summary>For a test's counting: every time he looked for a cue, which one and how alike the best place was.</summary>
    public Action<Cue, double, double>? OnSee;
    double _quiet = 0.2;        // how much the picture changes from look to look when nothing is done
    double _pitched;            // how far he has turned the view down since he began (to look level again)
    int _pitchedCounts, _viewH = 360;
    // what stays put on the screen when the view turns (a crosshair, your own character, the bars): not the world,
    // so nothing is held on to by it
    byte[]? _fixed, _fixedHalf; int _fw;

    // ================================================================ pictures

    /// <summary>The outlines of a picture: how sharply each dot differs from its neighbours.</summary>
    public static Gray Edges(Gray g)
    {
        var e = new Gray(g.W, g.H);
        for (int y = 1; y < g.H - 1; y++)
            for (int x = 1; x < g.W - 1; x++)
            {
                int i = y * g.W + x;
                e.V[i] = (byte)Math.Min(255, Math.Abs(g.V[i + 1] - g.V[i - 1]) + Math.Abs(g.V[i + g.W] - g.V[i - g.W]));
            }
        return e;
    }

    /// <summary>A picture softened a little (each dot the mean of itself and its neighbours), so a match one dot off still counts.</summary>
    public static Gray Soft(Gray g)
    {
        var o = new Gray(g.W, g.H);
        for (int y = 1; y < g.H - 1; y++)
            for (int x = 1; x < g.W - 1; x++)
            {
                int i = y * g.W + x;
                o.V[i] = (byte)((g.V[i - g.W - 1] + g.V[i - g.W] + g.V[i - g.W + 1] + g.V[i - 1] + g.V[i] + g.V[i + 1] + g.V[i + g.W - 1] + g.V[i + g.W] + g.V[i + g.W + 1]) / 9);
            }
        return o;
    }

    public static Gray Cut(Gray g, int x, int y, int w, int h)
    {
        w = Math.Min(w, g.W); h = Math.Min(h, g.H);
        x = Math.Clamp(x, 0, g.W - w); y = Math.Clamp(y, 0, g.H - h);
        var t = new Gray(w, h);
        for (int r = 0; r < h; r++) Array.Copy(g.V, (y + r) * g.W + x, t.V, r * w, w);
        return t;
    }

    /// <summary>How alike a remembered picture and a place in the scene are (1: the same, 0: nothing in common), whatever their brightness.</summary>
    static double Alike(Gray s, int sx, int sy, Gray t, double tSum, double tVar)
    {
        long sum = 0, sq = 0, cross = 0;
        for (int y = 0; y < t.H; y++)
        {
            int so = (sy + y) * s.W + sx, to = y * t.W;
            for (int x = 0; x < t.W; x++) { int a = s.V[so + x], b = t.V[to + x]; sum += a; sq += a * a; cross += a * b; }
        }
        double n = t.W * t.H, sVar = sq - sum * (double)sum / n;
        if (sVar < n * 4 || tVar < n * 4) return 0;
        return (cross - sum * tSum / n) / Math.Sqrt(sVar * tVar);
    }

    /// <summary>The best place for a remembered picture in a part of the scene.</summary>
    public static (int X, int Y, double Score) Find(Gray scene, Gray templ, int x0, int y0, int x1, int y1, int step = 2)
    {
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(scene.W - templ.W, x1); y1 = Math.Min(scene.H - templ.H, y1);
        if (x1 < x0 || y1 < y0) return (0, 0, 0);
        long ts = 0, tq = 0;
        foreach (byte b in templ.V) { ts += b; tq += b * b; }
        double n = templ.W * templ.H, tVar = tq - ts * (double)ts / n;
        int bx = x0, by = y0; double best = -1;
        for (int y = y0; y <= y1; y += step)
            for (int x = x0; x <= x1; x += step)
            {
                double s = Alike(scene, x, y, templ, ts, tVar);
                if (s > best) { best = s; bx = x; by = y; }
            }
        if (step > 1)
        {
            int cx = bx, cy = by;
            for (int y = Math.Max(y0, cy - step + 1); y <= Math.Min(y1, cy + step - 1); y++)
                for (int x = Math.Max(x0, cx - step + 1); x <= Math.Min(x1, cx + step - 1); x++)
                {
                    double s = Alike(scene, x, y, templ, ts, tVar);
                    if (s > best) { best = s; bx = x; by = y; }
                }
        }
        return (bx, by, best);
    }

    /// <summary>
    /// How far the whole picture moved between two looks (in the dots of the pictures given). Many small squares each
    /// say where they went; the middle answer is taken, so what stays put on the screen (a health bar, a map) and what
    /// moves by itself (a cloud) are outvoted by the world. Squares that could be anywhere (flat sky, a level horizon)
    /// have no vote. <c>Agree</c>: how many of the votes are close to the answer.
    /// </summary>
    public static (double Dx, double Dy, int Votes, int Agree) Shift(Gray a, Gray b, int rx, int ry, byte[]? bad = null, int badW = 0, int scale = 1)
    {
        const int B = 20;
        var dxs = new List<int>(); var dys = new List<int>();
        if (a.W != b.W || a.H != b.H) return (0, 0, 0, 0);
        int stepX = Math.Max(B, (a.W - 2 * rx - B) / 7), stepY = Math.Max(B, (a.H - 2 * ry - B) / 5);
        for (int y0 = ry; y0 + B + ry <= a.H; y0 += stepY)
            for (int x0 = rx; x0 + B + rx <= a.W; x0 += stepX)
            {
                long s = 0, q = 0;
                for (int y = 0; y < B; y++) for (int x = 0; x < B; x++) { int v = a.V[(y0 + y) * a.W + x0 + x]; s += v; q += v * v; }
                double var = q / (double)(B * B) - s / (double)(B * B) * (s / (double)(B * B));
                if (var < 30) continue;                           // (a flat patch of sky says nothing)
                if (bad != null)
                {
                    int marked = 0;
                    for (int y = 0; y < B; y++) for (int x = 0; x < B; x++) marked += bad[(y0 + y) * scale * badW + (x0 + x) * scale];
                    if (marked * 6 > B * B) continue;             // (mostly things that stay put on the screen)
                }
                long best = long.MaxValue, total = 0; int bdx = 0, bdy = 0, count = 0;
                for (int dy = -ry; dy <= ry; dy++)
                    for (int dx = -rx; dx <= rx; dx++)
                    {
                        long sad = 0;
                        for (int y = 0; y < B && sad < best; y++)
                        {
                            int ao = (y0 + y) * a.W + x0, bo = (y0 + y + dy) * b.W + x0 + dx;
                            for (int x = 0; x < B; x++) sad += Math.Abs(a.V[ao + x] - b.V[bo + x]);
                        }
                        if (sad < best) { best = sad; bdx = dx; bdy = dy; }
                        total += Math.Min(sad, 1 << 20); count++;
                    }
                if (best >= B * B * 12 || best * 3 >= total / Math.Max(1, count)) continue;
                // (does it fit somewhere else nearly as well? Then it says nothing: a floor of equal tiles, a level line)
                long limit = best + best / 2 + B * B / 4;
                bool twice = false;
                for (int dy = -ry; dy <= ry && !twice; dy++)
                    for (int dx = -rx; dx <= rx && !twice; dx++)
                    {
                        if (rx >= ry ? Math.Abs(dx - bdx) <= 3 : Math.Abs(dy - bdy) <= 3) continue;
                        long sad = 0;
                        for (int y = 0; y < B && sad < limit; y++)
                        {
                            int ao = (y0 + y) * a.W + x0, bo = (y0 + y + dy) * b.W + x0 + dx;
                            for (int x = 0; x < B; x++) sad += Math.Abs(a.V[ao + x] - b.V[bo + x]);
                        }
                        if (sad < limit) twice = true;
                    }
                if (!twice) { dxs.Add(bdx); dys.Add(bdy); }
            }
        if (dxs.Count == 0) return (0, 0, 0, 0);
        var sx = dxs.OrderBy(v => v).ToList(); var sy = dys.OrderBy(v => v).ToList();
        int mx = sx[sx.Count / 2], my = sy[sy.Count / 2], agree = 0;
        for (int k = 0; k < dxs.Count; k++)
            if (Math.Abs(dxs[k] - mx) <= 3 + Math.Abs(mx) / 4 && Math.Abs(dys[k] - my) <= 3 + Math.Abs(my) / 4) agree++;
        return (mx, my, dxs.Count, agree);
    }

    static double Differ(Gray a, Gray b)
    {
        if (a.W != b.W || a.H != b.H) return 255;
        long s = 0;
        for (int i = 0; i < a.V.Length; i++) s += Math.Abs(a.V[i] - b.V[i]);
        return s / (double)Math.Max(1, a.V.Length);
    }

    View? Eye()
    {
        var frame = seat.Look(); Frames++;
        if (frame != null) _viewH = frame.H;
        return frame == null ? null : new View(frame);
    }

    // ================================================================ how this game's mouse turns the view

    /// <summary>
    /// Waits until the view has come to rest (a game may go on turning for a moment after the mouse stops), and says
    /// for how long it was still moving: until the picture changed a tenth as much as it did at first.
    /// </summary>
    double Settle(double longest = 0.9)
    {
        double t0 = seat.Now, first = -1, moving = 0;
        seat.Wait(0.06);
        var was = Eye()?.Small;
        while (seat.Now - t0 < longest)
        {
            seat.Wait(0.04);
            var now = Eye()?.Small;
            if (was == null || now == null) break;
            double d = Differ(was, now);
            if (first < 0) first = d;
            if (d <= Math.Max(_quiet * 1.5 + 0.3, first * 0.1)) break;
            moving = seat.Now - t0;
            was = now;
        }
        return moving;
    }

    /// <summary>The mouse moved by so many counts, in small equal pieces (a game that speeds up fast moves then turns the same for every piece).</summary>
    void Send(int dx, int dy)
    {
        int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy)) / 12.0)), sx = 0, sy = 0;
        for (int k = 1; k <= n; k++)
        {
            int tx = (int)((long)dx * k / n), ty = (int)((long)dy * k / n);
            if (tx != sx || ty != sy) seat.Turn(tx - sx, ty - sy);
            sx = tx; sy = ty;
            if (k % 8 == 0 && k < n) seat.Wait(0.004);
        }
    }

    /// <summary>
    /// Measures how far the view turns for a mouse count, sideways and up and down, by turning a little and seeing how
    /// far the picture went (and turning back). Games differ by more than twenty times in this, and some turn the
    /// other way up and down; without it a turn is a guess, which is how he walked past things.
    /// </summary>
    public bool Calibrate()
    {
        if (Facts.Known) return true;
        var q0 = Eye(); seat.Wait(0.07); var q1 = Eye(); seat.Wait(0.07); var q2 = Eye();
        if (q0 == null || q1 == null || q2 == null) return false;
        _quiet = Math.Max(Differ(q0.Small, q1.Small), Differ(q1.Small, q2.Small));
        double lag = 0;
        bool well = false;          // the last try was told by many squares, nearly all agreeing
        var pairs = new List<(View A, View B)>();
        // one try: the mouse moved, how far the picture went, and back. Null: it could not be told
        double? Measure(bool side, int counts)
        {
            var a = Eye();
            Send(side ? counts : 0, side ? 0 : counts);
            lag = Math.Max(lag, (Settle() - 0.06) / 2.3);        // (a view that eases to rest: to a tenth takes 2.3 of its lags)
            var b = Eye();
            Send(side ? -counts : 0, side ? 0 : -counts);
            Settle();
            if (a == null || b == null) return null;
            int high = Math.Clamp((a.Half.H - 20) / 2 - 8, 8, 56);
            var (dx, dy, votes, agree) = Shift(a.Half, b.Half, side ? 72 : 6, side ? 6 : high);
            double went = -(side ? dx : dy) * 2;                  // the picture goes left when the view goes right
            log?.Invoke($"  probe {(side ? "sideways" : "down")} {counts} counts: the picture moved {dx * 2:0},{dy * 2:0} ({votes} votes, {agree} agree)");
            // (believed when the squares that have a say mostly say the same. Squares that say "nothing moved" while
            // the others are at odds are things fixed on the screen: his own character, the bars)
            if (votes < 3 || agree * 10 < votes * 6)
            {
                // (the squares cannot tell: a low wide picture, a floor of equal tiles. Up and down, its rows can)
                if (side || RowShift(a.Half, b.Half, high) is not { } rows) return null;
                log?.Invoke($"  by its rows: the picture moved {rows * 2} down");
                well = true;
                if (Math.Abs(rows) >= 8) pairs.Add((a, b));
                return -rows * 2;
            }
            well = votes >= 5 && agree * 10 >= votes * 7;
            if (Math.Abs(went) >= 16) pairs.Add((a, b));
            return went;
        }
        double Gain(bool side, double guess, double[] sizes)
        {
            double gain = 0;
            if (guess == 0)
            {
                // knowing nothing: from a tiny move, doubling, until the picture is seen to go (a small slide is the
                // surest to read: a big one changes the look of things)
                for (int counts = 2; counts <= 8192 && gain == 0; counts *= 2)
                    if (Measure(side, counts) is { } went && Math.Abs(went) >= 4) gain = went / counts;
                if (gain == 0) return 0;
            }
            // then by bigger moves, which measure finer and are not cut short by a view that eases to rest: the
            // biggest move that many squares agree on is the one believed (the first small one was only to get the size)
            double biggest = 0;
            foreach (double dots in sizes)
            {
                int counts = (int)Math.Round(dots / (gain != 0 ? Math.Abs(gain) : guess));
                if (counts < 2 || Measure(side, counts) is not { } went || Math.Abs(went) < 6) continue;
                double g = went / counts;
                if (gain == 0 || (well && Math.Abs(went) > biggest && Math.Sign(g) == Math.Sign(gain))) { gain = g; biggest = Math.Abs(went); }
            }
            return gain;
        }
        Facts.LookX = Gain(true, 0, [16, 32, 60, 100]);
        // up and down: a game turns about as far that way as sideways, so only moves of that size are tried
        // (a blind big move would leave him staring at the sky or his feet, where a game stops the view)
        if (Facts.Known) Facts.LookY = Gain(false, Math.Abs(Facts.LookX), [16, 30, 55]);
        Facts.Lag = Math.Clamp(lag, 0, 0.4);
        LearnFixed(pairs);
        log?.Invoke($"calibrated: {Facts.LookX:0.###} dots a count sideways, {Facts.LookY:0.###} down, lag {Facts.Lag:0.00} s");
        return Facts.Known;
    }

    /// <summary>
    /// How far the picture went up or down between two looks, read from its rows alone: where the sky ends and the
    /// ground begins, and the bands in both, lie across the whole picture and move as one when the view tips. Null:
    /// the rows do not tell either (nothing level in the picture, or it fits in two places).
    /// </summary>
    static int? RowShift(Gray a, Gray b, int reach)
    {
        if (a.W != b.W || a.H != b.H) return null;
        int h = a.H, w = a.W;
        reach = Math.Min(reach, h / 3);
        double[] Rows(Gray g)
        {
            var m = new double[h];
            for (int y = 0; y < h; y++) { long sum = 0; int o = y * w; for (int x = 0; x < w; x++) sum += g.V[o + x]; m[y] = sum / (double)w; }
            var d = new double[h];
            for (int y = 1; y < h - 1; y++) d[y] = m[y + 1] - m[y - 1];
            return d;
        }
        var da = Rows(a); var db = Rows(b);
        var like = new double[2 * reach + 1];
        double best = -2, second = -2; int at = 0;
        for (int dy = -reach; dy <= reach; dy++)
        {
            double sab = 0, saa = 0, sbb = 0; int n = 0;
            for (int y = Math.Max(1, 1 - dy); y < Math.Min(h - 1, h - 1 - dy); y++) { sab += da[y] * db[y + dy]; saa += da[y] * da[y]; sbb += db[y + dy] * db[y + dy]; n++; }
            double r = n < h / 3 || saa < n * 0.5 || sbb < n * 0.5 ? -1 : sab / Math.Sqrt(saa * sbb);
            like[dy + reach] = r;
            if (r > best) { best = r; at = dy; }
        }
        for (int dy = -reach; dy <= reach; dy++) if (Math.Abs(dy - at) > 3 && like[dy + reach] > second) second = like[dy + reach];
        return best >= 0.7 && best - second >= 0.2 ? at : null;
    }

    /// <summary>
    /// From pictures before and after the view was turned: what has an outline in the same place in both, though
    /// the world moved, is drawn on the screen and not in the world (a crosshair, your own character, the bars).
    /// </summary>
    void LearnFixed(List<(View A, View B)> pairs)
    {
        if (pairs.Count == 0) return;
        int w = pairs[0].A.W, h = pairs[0].A.H;
        var m = new byte[w * h];
        Array.Fill(m, (byte)1);
        foreach (var (a, b) in pairs)
        {
            if (a.W != w || b.W != w || a.H != h || b.H != h) return;
            byte[] ea = a.Edge.V, eb = b.Edge.V, ga = a.G.V, gb = b.G.V;
            for (int i = 0; i < m.Length; i++)
                if (m[i] != 0 && !(ea[i] >= 14 && eb[i] >= 14 && Math.Abs(ga[i] - gb[i]) <= 12)) m[i] = 0;
        }
        var wide = new byte[w * h];
        for (int y = 2; y < h - 2; y++)
            for (int x = 2; x < w - 2; x++)
                if (m[y * w + x] != 0)
                    for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++) wide[(y + dy) * w + x + dx] = 1;
        int count = 0;
        foreach (byte v in wide) count += v;
        if (count > w * h / 4) return;       // (a quarter of the screen "standing still": the view did not really turn)
        int hw = w / 2, hh = h / 2;
        var half = new byte[hw * hh];
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
                half[y * hw + x] = (byte)(wide[2 * y * w + 2 * x] | wide[2 * y * w + 2 * x + 1] | wide[(2 * y + 1) * w + 2 * x] | wide[(2 * y + 1) * w + 2 * x + 1]);
        _fixed = wide; _fixedHalf = half; _fw = w;
        log?.Invoke($"fixed on the screen: {count} dots");
    }

    /// <summary>A line for whoever is watching a test (with the picture as it is now).</summary>
    void Mark(string what)
    {
        if (Watch == null) return;
        var f = seat.Look();
        if (f != null) Watch(what, f, f.W / 2, f.H / 2);
    }

    byte[]? Bad(View v) => _fixed != null && _fixed.Length == v.W * v.H ? _fixed : null;

    /// <summary>
    /// Turns the view by so many dots of the picture (right and down are positive), and says how far it really
    /// asked for: up and down he never goes far from level, since a game stops the view at the sky and at his feet
    /// and he would no longer know where level is.
    /// </summary>
    public (double X, double Y) TurnBy(double dotsRight, double dotsDown)
    {
        double cap = _viewH * 0.8;
        dotsDown = Math.Clamp(_pitched + dotsDown, -cap, cap) - _pitched;
        int dx = Facts.Known ? (int)Math.Round(dotsRight / Facts.LookX) : 0;
        int dy = Math.Abs(Facts.LookY) > 1e-6 ? (int)Math.Round(dotsDown / Facts.LookY) : 0;
        if (dy != 0) { _pitched += dotsDown; _pitchedCounts += dy; }
        if (dx != 0 || dy != 0) Send(dx, dy);
        return (dx != 0 ? dotsRight : 0, dy != 0 ? dotsDown : 0);
    }

    /// <summary>Looks level again (as he began): after looking down at a thing, the next thing is not on the ground at his feet.</summary>
    public void Level()
    {
        if (_pitchedCounts == 0) return;
        Send(0, -_pitchedCounts);                                // (the very counts back)
        _pitched = 0; _pitchedCounts = 0;
        seat.Wait(Math.Max(0.1, Facts.Lag * 3));
    }

    /// <summary>
    /// What he was holding on to did not move when he turned the view: it is drawn on the screen, not in the world
    /// (his own character in a game seen from behind, a crosshair). That patch of the screen is not looked at again.
    /// </summary>
    void MarkFixed(View v, int x, int y, int r)
    {
        int w = v.W, h = v.H, hw = w / 2, hh = h / 2;
        if (_fixed == null || _fixed.Length != w * h || _fixedHalf == null) { _fixed = new byte[w * h]; _fixedHalf = new byte[hw * hh]; _fw = w; }
        for (int yy = Math.Max(0, y - r); yy < Math.Min(h, y + r); yy++)
            for (int xx = Math.Max(0, x - r); xx < Math.Min(w, x + r); xx++)
            {
                _fixed[yy * w + xx] = 1;
                if (yy / 2 < hh && xx / 2 < hw) _fixedHalf[yy / 2 * hw + xx / 2] = 1;
            }
        log?.Invoke($"fixed on the screen at {x},{y}: it did not move when he turned");
    }

    // ================================================================ seeing a cue

    /// <summary>
    /// Is one of these cues on the screen, anywhere? (A prompt may sit where the lesson had it, or beside the thing
    /// it is about.) Only places with about as much outline in them as the cue has are compared at all.
    /// <c>Score</c>: how alike the whole is. <c>Least</c>: how alike its least alike part is: two prompts of one
    /// kind ("Talk to Bull", "Talk to Doc") are alike as wholes and quite unlike where the name stands.
    /// </summary>
    public (Cue Cue, int X, int Y, double Score, double Least)? See(View v, IReadOnlyList<Cue> cues, double atLeast = 0.7)
    {
        if (cues.Count == 0) return null;
        var e = v.Edge; var sums = v.Sums; int stride = e.W + 1;
        foreach (var c in cues)
        {
            if (c.W > e.W || c.H > e.H) continue;
            double n = c.W * c.H, tVar = c.Sq - c.Sum * (double)c.Sum / n;
            double lo = c.Sum * 0.6, hi = c.Sum * 2.0, best = -1;
            int bx = 0, by = 0;
            for (int y = 0; y <= e.H - c.H; y += 2)
                for (int x = 0; x <= e.W - c.W; x += 2)
                {
                    long sum = sums[(y + c.H) * stride + x + c.W] - sums[y * stride + x + c.W] - sums[(y + c.H) * stride + x] + sums[y * stride + x];
                    if (sum < lo || sum > hi) continue;
                    double s = Alike(e, x, y, c.Edge, c.Sum, tVar);
                    if (s > best) { best = s; bx = x; by = y; }
                }
            if (best < atLeast - 0.15) { OnSee?.Invoke(c, best, 0); continue; }
            int cx = bx, cy = by;
            for (int y = Math.Max(0, cy - 1); y <= Math.Min(e.H - c.H, cy + 1); y++)
                for (int x = Math.Max(0, cx - 1); x <= Math.Min(e.W - c.W, cx + 1); x++)
                {
                    double s = Alike(e, x, y, c.Edge, c.Sum, tVar);
                    if (s > best) { best = s; bx = x; by = y; }
                }
            double least = best >= atLeast ? Least(e, bx, by, c.Edge) : 0;
            OnSee?.Invoke(c, best, least);
            if (best >= atLeast) return (c, bx, by, best, least);
        }
        return null;
    }

    /// <summary>The cue laid on the scene, cut into upright strips: how alike the least alike strip is.</summary>
    static double Least(Gray scene, int sx, int sy, Gray t)
    {
        int strips = Math.Clamp(t.W / 14, 3, 10);
        double least = 1;
        for (int k = 0; k < strips; k++)
        {
            int x0 = k * t.W / strips, x1 = (k + 1) * t.W / strips, n = (x1 - x0) * t.H;
            long a = 0, aa = 0, b = 0, bb = 0, ab = 0;
            for (int y = 0; y < t.H; y++)
            {
                int so = (sy + y) * scene.W + sx, to = y * t.W;
                for (int x = x0; x < x1; x++) { int p = scene.V[so + x], q = t.V[to + x]; a += p; aa += p * p; b += q; bb += q * q; ab += p * q; }
            }
            double va = aa - a * (double)a / n, vb = bb - b * (double)b / n;
            double like;
            // (a strip with nothing in it in the lesson must have nothing in it now: a longer name would stand there)
            if (vb < n * 9.0) like = va < n * 36.0 ? 1 : 0;
            else if (va < n * 4.0) like = 0;
            else like = (ab - a * (double)b / n) / Math.Sqrt(va * vb);
            if (like < least) least = like;
        }
        return least;
    }

    public (Cue Cue, int X, int Y, double Score, double Least)? SeeNow(IReadOnlyList<Cue> cues) => Eye() is { } v ? See(v, cues) : null;

    /// <summary>Waits for one of the cues to show (a talk's box takes a moment to come up).</summary>
    public bool WaitFor(IReadOnlyList<Cue> cues, double seconds, bool expected = false)
    {
        double t0 = seat.Now;
        while (true)
        {
            var v = Eye();
            if (v != null && See(v, cues) != null) return true;
            // (what follows a key by itself, a talk's box, comes where it came in the lesson: there, and when it is
            // due, it is known by less. What shows through such a box is never the same twice)
            if (expected && v != null && cues.Any(c => LikeAt(v, c) >= 0.5)) return true;
            if (seat.Now - t0 >= seconds) return false;
            seat.Wait(0.1);
        }
    }

    /// <summary>How alike the screen is to a cue at the place the cue had in the lesson (a few dots either way).</summary>
    double LikeAt(View v, Cue c)
    {
        var e = v.Edge;
        if (c.W > e.W || c.H > e.H) return -1;
        double n = c.W * c.H, tVar = c.Sq - c.Sum * (double)c.Sum / n, best = -1;
        for (int y = Math.Max(0, c.Y - 6); y <= Math.Min(e.H - c.H, c.Y + 6); y += 2)
            for (int x = Math.Max(0, c.X - 6); x <= Math.Min(e.W - c.W, c.X + 6); x += 2)
                best = Math.Max(best, Alike(e, x, y, c.Edge, c.Sum, tVar));
        return best;
    }

    /// <summary>
    /// Does the game let him turn the view now? In a talk or a menu many do not. A small turn, a look, and back.
    /// </summary>
    bool CanTurn()
    {
        if (!Facts.Known) return true;
        var a = Eye();
        if (a == null) return true;
        var (tx, _) = TurnBy(48, 0);
        seat.Wait(Math.Max(0.12, Facts.Lag * 3));
        var b = Eye();
        TurnBy(-tx, 0);
        seat.Wait(Math.Max(0.1, Facts.Lag * 3));
        return b == null || Differ(a.Small, b.Small) > _quiet * 1.5 + 0.35;
    }

    // ================================================================ keeping a thing in sight

    /// <summary>How alike, counting only dots that are the world in both (not what is fixed on the screen).</summary>
    static double AlikeWorld(Gray s, int sx, int sy, Gray t, byte[]? tBad, byte[]? sBad)
    {
        long sum = 0, sq = 0, cross = 0, tsum = 0, tsq = 0; int n = 0;
        for (int y = 0; y < t.H; y++)
        {
            int so = (sy + y) * s.W + sx, to = y * t.W;
            for (int x = 0; x < t.W; x++)
            {
                if ((tBad != null && tBad[to + x] != 0) || (sBad != null && sBad[so + x] != 0)) continue;
                int a = s.V[so + x], b = t.V[to + x];
                sum += a; sq += a * a; cross += a * b; tsum += b; tsq += b * b; n++;
            }
        }
        if (n * 3 < t.W * t.H) return 0;
        double sVar = sq - sum * (double)sum / n, tVar = tsq - tsum * (double)tsum / n;
        if (sVar < n * 4.0 || tVar < n * 4.0) return 0;
        return (cross - sum * (double)tsum / n) / Math.Sqrt(sVar * tVar);
    }

    static (int X, int Y, double Score) FindWorld(Gray scene, Gray templ, byte[]? tBad, byte[]? sBad, int x0, int y0, int x1, int y1)
    {
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(scene.W - templ.W, x1); y1 = Math.Min(scene.H - templ.H, y1);
        if (x1 < x0 || y1 < y0) return (Math.Max(0, Math.Min(x0, scene.W - templ.W)), Math.Max(0, Math.Min(y0, scene.H - templ.H)), 0);
        int bx = x0, by = y0; double best = -1;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double v = AlikeWorld(scene, x, y, templ, tBad, sBad);
                if (v > best) { best = v; bx = x; by = y; }
            }
        return (bx, by, best);
    }

    /// <summary>A point of the picture, held on to from look to look by what is around it.</summary>
    sealed class Track
    {
        readonly int R;                      // half the side of the remembered square
        readonly byte[]? _bad, _badHalf;
        Gray _t = null!, _th = null!;
        byte[]? _tb, _thb;
        int _ox, _oy, _age;                 // where the point is inside the remembered square
        bool _whole;
        public double X, Y, Score = 1;

        public Track(View v, double x, double y, byte[]? bad, byte[]? badHalf, int size = 0)
        {
            // (a big thing is held by its whole outline, not by a patch of its coat)
            R = Math.Clamp(size / 2, 16, Math.Min(44, Math.Min(v.W, v.H) / 4)) & ~1;
            if (bad != null && bad.Length == v.W * v.H) { _bad = bad; _badHalf = badHalf; }
            Seed(v, x, y);
        }

        static byte[]? CutBad(byte[]? bad, int w, int x, int y, int cw, int ch)
        {
            if (bad == null) return null;
            var o = new byte[cw * ch];
            for (int r = 0; r < ch; r++) Array.Copy(bad, (y + r) * w + x, o, r * cw, cw);
            return o;
        }

        public void Seed(View v, double x, double y)
        {
            X = Math.Clamp(x, 0, v.W - 1); Y = Math.Clamp(y, 0, v.H - 1);
            int x0 = Math.Clamp((int)X - R, 0, v.W - 2 * R) & ~1, y0 = Math.Clamp((int)Y - R, 0, v.H - 2 * R) & ~1;
            _ox = (int)X - x0; _oy = (int)Y - y0;
            _t = Cut(v.G, x0, y0, 2 * R, 2 * R); _th = Cut(v.Half, x0 / 2, y0 / 2, R, R);
            _tb = CutBad(_bad, v.W, x0, y0, 2 * R, 2 * R); _thb = CutBad(_badHalf, v.Half.W, x0 / 2, y0 / 2, R, R);
            // (a square that is mostly fixed things cannot be held by what is left of it: then it is held whole)
            _whole = _tb != null && _tb.Count(b => b != 0) * 2 > _tb.Length;
            if (_whole) { _tb = null; _thb = null; }
            _age = 0; Score = 1;
        }

        /// <summary>Finds it again near where it should be now: roughly at half size first (a wide net), then to the dot.</summary>
        public bool Update(View v, double px, double py, int radius)
        {
            int cx = (int)Math.Round(px) - _ox, cy = (int)Math.Round(py) - _oy;
            var c = FindWorld(v.Half, _th, _thb, _whole ? null : _badHalf, (cx - radius) / 2, (cy - radius) / 2, (cx + radius) / 2, (cy + radius) / 2);
            var f = FindWorld(v.G, _t, _tb, _whole ? null : _bad, c.X * 2 - 2, c.Y * 2 - 2, c.X * 2 + 2, c.Y * 2 + 2);
            Score = f.Score;
            if (f.Score < 0.5) return false;
            X = f.X + _ox; Y = f.Y + _oy;
            // (a thing grows as you come near: what it looks like now is what to look for next)
            if (f.Score >= 0.7 && ++_age >= 2) Seed(v, X, Y);
            return true;
        }
    }

    /// <summary>
    /// After a turn of the view while standing: where the held point went. First by how far he meant to turn (and by
    /// how far the whole picture moved, when that says about the same: a floor of equal tiles can say anything),
    /// then to the dot by what is around the point.
    /// </summary>
    bool Follow(Track track, View before, View after, double tx, double ty)
    {
        double nx = track.X - tx, ny = track.Y - ty;
        var (sx, sy, votes, agree) = Shift(before.Small, after.Small, 40, 22, Bad(before), _fw, 4);
        bool whole = votes >= 3 && agree * 2 > votes && Math.Abs(sx * 4 + tx) <= 14 + 0.35 * Math.Abs(tx) && Math.Abs(sy * 4 + ty) <= 14 + 0.35 * Math.Abs(ty);
        if (whole) { nx = track.X + sx * 4; ny = track.Y + sy * 4; }
        double ox = track.X, oy = track.Y, turn = Math.Sqrt(tx * tx + ty * ty);
        if (track.Update(after, nx, ny, whole ? 14 : 20 + (int)(0.3 * (Math.Abs(tx) + Math.Abs(ty)))))
        {
            // (found, but about where it was before he turned: that is something drawn on the screen)
            double stayed = Math.Sqrt((track.X - ox) * (track.X - ox) + (track.Y - oy) * (track.Y - oy));
            if (turn < 20 || stayed > turn * 0.35) return false;
            MarkFixed(after, (int)track.X, (int)track.Y, 22);
            track.Seed(after, nx, ny);
            return true;
        }
        track.Seed(after, nx, ny);
        return false;
    }

    /// <summary>Stands until the picture has come to rest (a game lets you slide on a little after the key is up).</summary>
    void Rest(double longest = 0.8)
    {
        double t0 = seat.Now;
        var was = Eye()?.Small; int calm = 0;
        while (seat.Now - t0 < longest)
        {
            seat.Wait(0.07);
            var now = Eye()?.Small;
            if (was != null && now != null && Differ(was, now) <= _quiet * 1.5 + 0.3) { if (++calm >= 2) return; }
            else calm = 0;
            was = now;
        }
    }

    // ================================================================ going to a thing

    /// <summary>
    /// Goes to what is at a point of the picture. Standing, he turns until it is in the middle; then he walks, keeps
    /// it in the middle, and stops when a cue shows (arrived: the game offers what the lesson answered), when he is
    /// stopped by something (the picture stands still though he is walking), when he has lost sight of it, or when
    /// time is up. <paramref name="armed"/> false: a cue is on the screen already and is not the one meant; it has
    /// to go away first.
    /// </summary>
    public GoResult Go(int x, int y, IReadOnlyList<int> walk, IReadOnlyList<Cue> cues, double longest, IReadOnlyList<int>? sidestep = null, bool armed = true, int size = 0)
    {
        double t0 = seat.Now;
        var v = Eye();
        if (v == null) return new GoResult(GoEnd.Lost, 0, null, x, y);
        var track = new Track(v, x, y, _fixed, _fixedHalf, size);
        bool pitch = Math.Abs(Facts.LookY) > 1e-6, walking = false;
        double score = 0, least = 0;
        GoResult End(GoEnd end, Cue? cue = null) => new(end, seat.Now - t0, cue, (int)track.X, (int)track.Y, score, least);
        bool Cued(View w, out Cue? cue)
        {
            var hit = See(w, cues); cue = hit?.Cue;
            if (hit == null) { armed = true; return false; }
            score = hit.Value.Score; least = hit.Value.Least;
            return armed || seat.Now - t0 > 2.5;
        }
        void Walk(bool on)
        {
            if (on == walking) return;
            walking = on;
            foreach (int k in walk) seat.Key(k, on);
        }

        // ---- standing: turn until it is in the middle
        for (int k = 0; k < 7; k++)
        {
            if (Cued(v, out var c)) return End(GoEnd.Cue, c);
            double ex = track.X - v.W / 2.0, ey = pitch ? track.Y - v.H / 2.0 : 0;
            if (Math.Abs(ex) <= 7 && Math.Abs(ey) <= 12) break;
            double tx = Math.Abs(ex) <= 7 ? 0 : Math.Clamp(ex * 0.9, -v.W * 0.24, v.W * 0.24), ty = Math.Abs(ey) <= 12 ? 0 : Math.Clamp(ey * 0.9, -v.H * 0.24, v.H * 0.24);
            (tx, ty) = TurnBy(tx, ty);
            if (tx == 0 && ty == 0) break;                         // (as far as he may turn)
            seat.Wait(Math.Max(0.09, Facts.Lag * 3));
            var w = Eye();
            if (w == null) return End(GoEnd.Lost);
            Follow(track, v, w, tx, ty);
            Watch?.Invoke($"face {track.Score:0.00} turned {tx:0},{ty:0}", w.Pic, (int)track.X, (int)track.Y);
            v = w;
        }

        // ---- walking: at every look the thing is brought back toward the middle. A view that lags is still
        // turning from the moves before; what is still to come (owed) is counted, so he does not turn twice
        double owedX = 0, owedY = 0, stillSince = -1, dodgeUntil = -1, walkSince = seat.Now, last = seat.Now, steered = -1;
        int lost = 0, dodges = 0, dodgeKey = 0;
        double asked = 0, loX = 1e9, hiX = -1e9, loY = 1e9, hiY = -1e9;   // how far he has turned after it, and where on the screen it has been meanwhile
        try
        {
            Walk(true);
            while (true)
            {
                seat.Wait(Tick);
                var w = Eye();
                if (w == null) return End(GoEnd.Lost);
                double now = seat.Now;
                if (Cued(w, out var c)) return End(GoEnd.Cue, c);
                if (now - t0 > longest) return End(GoEnd.Time);

                double keep = Facts.Lag > 0.01 ? Math.Exp(-(now - last) / Facts.Lag) : 0;
                double cameX = owedX * (1 - keep), cameY = owedY * (1 - keep);
                owedX *= keep; owedY *= keep; last = now;
                bool seen = track.Update(w, track.X - cameX, track.Y - cameY, 16 + (int)(0.5 * (Math.Abs(cameX) + Math.Abs(cameY))) + 5 * lost);
                Watch?.Invoke($"go {(seen ? "seen" : "LOST")} {track.Score:0.00} came {cameX:0},{cameY:0} owed {owedX:0},{owedY:0} {(walking ? "walking" : "standing")}", w.Pic, (int)track.X, (int)track.Y);
                if (seen)
                {
                    lost = 0;
                    // (he turns and turns after it, and it sits in one place on the screen: is it drawn there, his own
                    // character or a mark, and not in the world? He stands, turns the view once, and sees if it comes along)
                    asked += Math.Sqrt(cameX * cameX + cameY * cameY);
                    loX = Math.Min(loX, track.X); hiX = Math.Max(hiX, track.X); loY = Math.Min(loY, track.Y); hiY = Math.Max(hiY, track.Y);
                    if (asked > 120)
                    {
                        if (hiX - loX <= 10 && hiY - loY <= 10)
                        {
                            Walk(false); Rest(0.5);
                            var a = Eye();
                            if (a == null || !track.Update(a, track.X, track.Y, 14)) return End(GoEnd.Lost);
                            var (px, _) = TurnBy(track.X > a.W / 2.0 ? -44 : 44, 0);
                            seat.Wait(Math.Max(0.09, Facts.Lag * 3));
                            var b = Eye();
                            if (b == null || Follow(track, a, b, px, 0)) return End(GoEnd.Lost);
                            owedX = owedY = 0; last = seat.Now; w = b; now = seat.Now;
                        }
                        asked = 0; loX = loY = 1e9; hiX = hiY = -1e9;
                    }
                    double off = track.X - w.W / 2.0, ex = off - owedX, ey = pitch ? track.Y - w.H / 2.0 - owedY : 0;
                    double tx = Math.Abs(ex) > 6 ? Math.Clamp(ex * 0.5, -48, 48) : 0, ty = Math.Abs(ey) > 10 ? Math.Clamp(ey * 0.5, -36, 36) : 0;
                    if (tx != 0 || ty != 0) { (tx, ty) = TurnBy(tx, ty); owedX += tx; owedY += ty; steered = now; }
                    // (it swings off to the side fast when he is nearly on it: he stands, faces it, and goes on)
                    double down = pitch ? track.Y - w.H / 2.0 : 0;
                    bool go = Math.Abs(off) < (walking ? 30 : 12) && Math.Abs(down) < (walking ? w.H * 0.14 : w.H * 0.06);
                    if (go && !walking) { walkSince = now; stillSince = -1; }
                    Walk(go);
                }
                else if (++lost * Tick > 0.6) return End(GoEnd.Lost);

                // walking, and the picture stands still: something is in the way
                if (walking && now - walkSince > 0.5 && now - steered > 0.25 + Facts.Lag * 2 && now > dodgeUntil + 0.3)
                {
                    if (Differ(v.Small, w.Small) <= _quiet * 1.5 + 0.35) { if (stillSince < 0) stillSince = now; }
                    else stillSince = -1;
                    if (stillSince >= 0 && now - stillSince > 0.5)
                    {
                        // (a step to the side, one way and then the other, before giving up on walking there)
                        if (sidestep is { Count: > 0 } && dodges < 4)
                        {
                            dodgeKey = sidestep[dodges % sidestep.Count]; dodges++;
                            seat.Key(dodgeKey, true); dodgeUntil = now + 0.55 + 0.2 * dodges; stillSince = -1;
                        }
                        else return End(GoEnd.Blocked);
                    }
                }
                if (dodgeKey != 0 && now >= dodgeUntil) { seat.Key(dodgeKey, false); dodgeKey = 0; }
                v = w;
            }
        }
        finally
        {
            Walk(false);
            if (dodgeKey != 0) seat.Key(dodgeKey, false);
        }
    }

    /// <summary>
    /// He was at it and the prompt went: a game lets you slide on a little after the key is up, and he slid past.
    /// Small steps back until it shows again.
    /// </summary>
    bool StepBack(IReadOnlyList<Cue> cues, IReadOnlyList<int> back, int steps = 10)
    {
        if (back.Count == 0) return false;
        for (int k = 0; k < steps; k++)
        {
            foreach (int key in back) seat.Key(key, true);
            seat.Wait(0.13);
            foreach (int key in back) seat.Key(key, false);
            Rest(0.5);
            bool there = SeeNow(cues) != null;
            Mark($"step back {k + 1}: {(there ? "the prompt is back" : "no prompt")}");
            if (there) return true;
        }
        return false;
    }

    /// <summary>
    /// He is at the thing and the game shows no prompt: many games only offer it when the middle of the screen is on
    /// the thing. Passes the middle over where the thing is (so wide, so high), row by row, until the prompt shows;
    /// if it never does, the view is put back.
    /// </summary>
    public bool Sweep(IReadOnlyList<Cue> cues, double w = 130, double h = 110)
    {
        if (SeeNow(cues) != null) return true;
        if (!Facts.Known) return false;
        double sx = Math.Clamp(w / 7, 8, 30), sy = Math.Clamp(h / 6, 10, 40), cx = 0, cy = 0;
        double[] rows = Math.Abs(Facts.LookY) > 1e-6 ? [0, sy, -sy, 2 * sy, -2 * sy] : [0];
        foreach (double y in rows)
            foreach (double x in new[] { 0, -sx, sx, -2 * sx, 2 * sx, -3 * sx, 3 * sx })
            {
                if (x == 0 && y == 0) continue;
                TurnBy(x - cx, y - cy); cx = x; cy = y;
                seat.Wait(Math.Max(0.08, Facts.Lag * 3));
                if (SeeNow(cues) != null) return true;
            }
        TurnBy(-cx, -cy);
        seat.Wait(Math.Max(0.08, Facts.Lag * 3));
        return false;
    }

    /// <summary>
    /// Looks all the way round: a picture every part-turn until the first view comes back. One question to Claude
    /// ("in which of these is it, and where?") instead of a question after every turn. Returns the views, each with
    /// how far the view had been turned when it was taken, and how far it is turned now.
    /// </summary>
    public (List<(View View, double Turned)> Views, double Turned) LookRound(int most = 16)
    {
        var views = new List<(View, double)>();
        if (!Facts.Known) return (views, 0);
        var first = Eye();
        if (first == null) return (views, 0);
        views.Add((first, 0));
        double step = first.W * 0.5, turned = 0;
        for (int k = 1; k < most; k++)
        {
            TurnBy(step, 0); turned += step;
            seat.Wait(Math.Max(0.12, Facts.Lag * 3));
            var v = Eye();
            if (v == null) break;
            if (k >= 4 && SameView(first, v, views[^1].Item1)) break;   // (the first view again: round once)
            views.Add((v, turned));
        }
        return (views, turned);
    }

    /// <summary>
    /// Are these two looks the same view of the world, a little to the side of each other? Told by where things
    /// stand upright in the picture (a tree, a post, the side of a house, the dip between two hills): the level line
    /// of the horizon, the sky and what is drawn on the screen are in every view and say nothing.
    /// </summary>
    bool SameView(View a, View b, View? turnedFrom = null)
    {
        Gray ga = a.Small, gb = b.Small;
        Gray? gp = turnedFrom?.Small is { } g0 && g0.W == gb.W && g0.H == gb.H ? g0 : null;
        if (ga.W != gb.W || ga.H != gb.H) return false;
        int w = ga.W, h = ga.H;
        var bad = Bad(a);
        var xa = new byte[w * h]; var xb = new byte[w * h];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (bad != null && bad[y * 4 * a.W + x * 4] != 0) continue;
                // (it stood in the very same place before he last turned: drawn on the screen, a talk's box, a prompt)
                if (gp != null && Math.Abs(gb.V[i] - gp.V[i]) <= 8 && Math.Abs(gb.V[i + 1] - gp.V[i + 1]) <= 8 && Math.Abs(gb.V[i - 1] - gp.V[i - 1]) <= 8 && Math.Abs(gb.V[i + 1] - gb.V[i - 1]) >= 6) continue;
                xa[i] = (byte)Math.Min(255, Math.Abs(ga.V[i + 1] - ga.V[i - 1]));
                xb[i] = (byte)Math.Min(255, Math.Abs(gb.V[i + 1] - gb.V[i - 1]));
            }
        int reach = Math.Min(56, w / 3);
        var like = new List<double>();
        double best = -1;
        for (int dx = -reach; dx <= reach; dx += 2)
        {
            long sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0; int n = 0;
            for (int y = 1; y < h - 1; y++)
                for (int x = Math.Max(1, 1 - dx); x < Math.Min(w - 1, w - 1 - dx); x++)
                {
                    int p = xa[y * w + x], q = xb[y * w + x + dx];
                    sa += p; sb += q; saa += p * p; sbb += q * q; sab += p * q; n++;
                }
            if (n < 500) continue;
            double va = saa - sa * (double)sa / n, vb = sbb - sb * (double)sb / n;
            double r = va < n * 2.0 || vb < n * 2.0 ? 0 : (sab - sa * (double)sb / n) / Math.Sqrt(va * vb);
            like.Add(r);
            if (r > best) best = r;
        }
        if (like.Count < 8) return false;
        like.Sort();
        return best >= 0.6 && best >= like[like.Count / 2] + 0.3;
    }

    // ================================================================ a performance, beat by beat

    /// <summary>
    /// Does what a performance did, beat by beat. A beat is a key you pressed in the lesson because of something the
    /// screen showed (its cue). So: is the cue there? Then the key, as you pressed it. If you walked to it in the
    /// lesson, he has to get to where it shows: Claude says what to go to (one look), and the pilot walks there and
    /// stops when the cue comes. What came by itself after a key in the lesson (a talk's box, its next line) is
    /// waited for, not walked to, and a talk that is shorter or longer this time is followed to its end. He never
    /// needs to know how long to walk.
    /// </summary>
    public PlayResult Play(IReadOnlyList<Beat> beats, Legs legs, IGuide guide, double longest)
    {
        int reached = 0;
        double t0 = seat.Now;
        int done = 0;
        PlayResult End(bool ok, string why) => new(ok, why, done, seat.Now - t0);
        if (beats.Count == 0) return End(true, "");
        bool turns = Calibrate();
        int again0 = 0, at = -1;
        for (int i = 0; i < beats.Count; i++)
        {
            var b = beats[i];
            if (i != at) { at = i; again0 = 0; }
            if (seat.Now - t0 > longest) return End(false, "it took too long");
            if (b.Cue == null)
            {
                // (nothing on the screen told you when: as you did it)
                Press(b.Vk, b.Held); seat.Wait(0.3); done++;
                continue;
            }
            Cue[] cues = [b.Cue];
            bool there = !b.Walked && WaitFor(cues, i == 0 ? 0.6 : 1.6, expected: i > 0);
            if (!there)
            {
                if (!b.Walked && i > 0) continue;                  // (it did not come this time: the talk was shorter)
                if (!turns) return End(false, "I could not turn the view in this game");
                if (i > 0 && !CanTurn())
                {
                    // The view does not turn: what he did last is not over (a talk with a line more than he knew of,
                    // a press that did not take). The key that went on in it, again, until the game lets him look.
                    var last = beats[i - 1];
                    bool free = false;
                    for (int k = 0; k < 8 && !free; k++) { Press(last.Vk, last.Held); seat.Wait(0.5); free = CanTurn(); }
                    Mark(free ? "the view was held: went on in what was open until it let go" : "the view is held and does not let go");
                    if (!free) return End(false, "the game does not let me look around: something is open that I do not know");
                }
                // (after the first thing he is looking at where he has been: the next is seldom in the view, so he looks round first)
                string? why = Reach(b, cues, legs, guide, t0 + longest, roundFirst: reached++ > 0);
                if (why != null) return End(false, why);
            }
            if (b.Held >= 0.3 && b.Walked) HoldOn(b, cues, legs);
            else Press(b.Vk, b.Held);
            done++;
            var next = i + 1 < beats.Count ? beats[i + 1] : null;
            if (next is { Walked: false, Cue: not null } && Math.Abs(next.Cue.X - b.Cue.X) <= 8 && Math.Abs(next.Cue.Y - b.Cue.Y) <= 8)
            {
                // (the same prompt again is the next line: the next beat answers it, in the lesson's rhythm)
                seat.Wait(Math.Clamp((next.T - b.T) * 0.5, 0.25, 0.8));
                continue;
            }
            if (next is { Walked: false, Cue: not null })
            {
                // what came by itself after this key in the lesson (a talk's box) should come now. If it does not,
                // the key did not take (he slid off the thing, or held too short): once more, from finding it
                if (WaitFor([next.Cue], 2.2, expected: true)) continue;
                if (b.Walked && again0++ < 2) { done--; i--; continue; }
                continue;
            }
            // did it take? What it answered should be gone. Still there: once more (and a talk that is longer this time, to its end)
            for (int again = 0; again < 7; again++)
            {
                seat.Wait(again == 0 ? 0.45 : 0.6);
                if (SeeNow(cues) == null) break;
                if (again == 0 && b.Walked) { seat.Wait(0.5); if (SeeNow(cues) == null) break; }
                Press(b.Vk, b.Held);
            }
        }
        return End(true, "");
    }

    /// <summary>
    /// Gets to where a beat's cue shows, standing. Null when there; else why not, in words. A prompt that names its
    /// thing and is the lesson's to the letter is believed; one that only looks like it (or names nothing: "Talk",
    /// whoever it is) is asked about: one look by Claude, "is this the one?".
    /// </summary>
    string? Reach(Beat b, Cue[] cues, Legs legs, IGuide guide, double until, bool roundFirst)
    {
        string name = b.What.Length > 0 ? b.What : "it";
        var walk = legs.Walk; var sidestep = legs.Side;
        int nowhere = 0, blocked = 0;
        Aim? aim = null; bool asked = false, showing = false;
        for (int attempt = 0; attempt < 9; attempt++)
        {
            if (seat.Now > until) return "it took too long";
            if (!asked)
            {
                var v = Eye();
                if (v == null) return "I could not see the game";
                showing = See(v, cues) != null;
                if (!showing && Math.Abs(_pitched) >= 6)
                {
                    Level();
                    v = Eye();
                    if (v == null) return "I could not see the game";
                    showing = See(v, cues) != null;
                }
                aim = roundFirst && attempt == 0 && !showing ? null : guide.Where(v.Pic, b);
                Mark($"asked where {name} is: {(aim is { } a0 ? $"{a0.X},{a0.Y}{(a0.Here ? " (here)" : "")}" : "not in sight")}; a prompt {(showing ? "is up" : "is not up")}");
            }
            asked = false;
            // (a prompt is up already, and Claude says it is this one: nothing to walk to)
            if (showing && aim is { Here: true } && SeeNow(cues) != null) return null;
            if (aim == null)
            {
                // not in sight: all the way round, and one question about all the views
                var (views, turned) = LookRound();
                if (views.Count == 0) return "I could not look around";
                var hit = guide.WhereRound(views.Select(x => x.View.Pic).ToList(), b);
                Mark($"looked round ({views.Count} views): {(hit is { } h0 ? $"in view {h0.View} at {h0.Aim.X},{h0.Aim.Y}" : "nowhere")}");
                if (hit == null)
                {
                    if (++nowhere >= 3) return $"I could not find {name} anywhere around";
                    // (nowhere in sight: it may be at his feet or hidden by what he stands against. A few steps back, and look again)
                    var step = legs.Back.Count > 0 ? legs.Back : walk;
                    foreach (int k in step) seat.Key(k, true);
                    seat.Wait(0.9);
                    foreach (int k in step) seat.Key(k, false);
                    Rest(0.6);
                    continue;
                }
                // back to that view, and where the thing is in it now (by how the picture lies against the one Claude saw)
                var (seen, at) = views[hit.Value.View];
                TurnBy(at - turned, 0);
                seat.Wait(Math.Max(0.2, Facts.Lag * 2.5));
                var back = Eye();
                if (back == null) return "I could not see the game";
                var (sx, sy, votes, agree) = Shift(seen.Small, back.Small, 56, 8, Bad(back), _fw, 4);
                // (not the view Claude saw, or it cannot be told: ask again from here)
                if (votes < 3 || agree * 2 <= votes || Math.Abs(sx * 4) > back.W * 0.3) continue;
                aim = hit.Value.Aim with { X = (int)(hit.Value.Aim.X + sx * 4), Y = (int)(hit.Value.Aim.Y + sy * 4) };
                showing = See(back, cues) != null;
            }
            // (a thing that is big in the picture is near: a short walk at most. One that is a speck is far, and Claude's
            // finger is wider than it: not too far on that word before asking again)
            var to = aim.Value;
            bool near = to.W >= 80 || to.H >= 120, speck = to.W > 0 && to.W < 16 && to.H < 30;
            var went = Go(to.X, to.Y, walk, cues, near ? 3 : speck ? 5 : 8, sidestep, armed: !showing, size: Math.Max(to.W, to.H));
            log?.Invoke($"go: {went.End} after {went.Seconds:0.0} s");
            (Cue Cue, int X, int Y, double Score, double Least)? found = null;
            Mark($"went: {went.End} after {went.Seconds:0.0} s (prompt likeness {went.Score:0.00})");
            if (went.End == GoEnd.Cue)
            {
                Rest(); found = SeeNow(cues);
                Mark($"stood still: {(found != null ? "the prompt is there" : "the prompt is gone")}");
                if (found == null && StepBack(cues, legs.Back)) found = SeeNow(cues);
            }
            if (found == null && (near || went.End != GoEnd.Time) && Sweep(cues, near ? to.W * 1.4 : 130, near ? to.H * 1.2 : 110)) found = SeeNow(cues);
            if (found != null)
            {
                // (the lesson's prompt to the letter, and it names its thing: believed. Anything less is asked about)
                if (b.Named && found.Value.Score >= 0.9 && found.Value.Least >= 0.85) return null;
                var v = Eye();
                if (v == null) return "I could not see the game";
                aim = guide.Where(v.Pic, b);
                Mark($"asked if this prompt is {name}'s: {(aim is { Here: true } ? "yes" : "no")}");
                if (aim is { Here: true }) return null;
                asked = true; showing = true;                      // (another thing's prompt: on, to where Claude says this one is)
                continue;
            }
            if (went.End == GoEnd.Blocked) Around(walk, ++blocked % 2 == 1);
        }
        return $"I could not get to {name}";
    }

    /// <summary>Something stands in the way and a step to the side did not help: a turn, a few steps, and the turn back.</summary>
    void Around(IReadOnlyList<int> walk, bool left)
    {
        var v = Eye();
        double w = v?.W ?? 640;
        TurnBy((left ? -1 : 1) * w * 0.5, 0); seat.Wait(Math.Max(0.15, Facts.Lag * 2));
        foreach (int k in walk) seat.Key(k, true);
        seat.Wait(1.1);
        foreach (int k in walk) seat.Key(k, false);
        TurnBy((left ? 1 : -1) * w * 0.5, 0); seat.Wait(Math.Max(0.15, Facts.Lag * 2));
    }

    /// <summary>
    /// A key held on a prompt, as long as you held it, watching the prompt. If the prompt goes well before your time
    /// was up, he slid off the thing while holding (a game lets you slide on after the walking key is up): small
    /// steps back until the prompt shows again, and the hold once more. If it does not come back, it was done.
    /// </summary>
    void HoldOn(Beat b, IReadOnlyList<Cue> cues, Legs legs)
    {
        for (int tries = 0; tries < 3; tries++)
        {
            double t0 = seat.Now, gone = -1;
            seat.Key(b.Vk, true);
            while (seat.Now - t0 < b.Held + 0.25)
            {
                seat.Wait(0.1);
                if (gone < 0 && SeeNow(cues) == null) gone = seat.Now - t0;
            }
            seat.Key(b.Vk, false);
            if (gone < 0 || gone >= b.Held * 0.6) return;
            Mark($"the prompt went {gone:0.0} s into a hold of {b.Held:0.0} s");
            if (!StepBack(cues, legs.Back, 6)) return;
            Rest();
            if (SeeNow(cues) == null) return;
        }
    }

    /// <summary>Presses a key the way the lesson did: a tap, or held as long as you held it.</summary>
    public void Press(int vk, double held)
    {
        seat.Key(vk, true);
        seat.Wait(held >= 0.3 ? held + 0.25 : Math.Clamp(held, 0.06, 0.12));
        seat.Key(vk, false);
    }
}

/// <summary>
/// One beat of a performance: a key you pressed, how long you held it, the game as it was at that moment, and what
/// on that picture told you it was time (the prompt). <see cref="Walked"/>: you walked or looked about before it;
/// without that it came by itself after the beat before (a talk's box, its next line).
/// </summary>
public sealed class Beat
{
    public double T;
    public int Vk;
    public double Held;
    public Frame? Shot;
    public Cue? Cue;
    public bool Walked;
    /// <summary>The prompt says which thing it is about ("Talk to Bull"), not only what to do ("Talk").</summary>
    public bool Named = true;
    public string What = "";
    /// <summary>Free for whoever made the beat (the test's referee keeps here which thing it was about).</summary>
    public int Tag;

    /// <summary>
    /// Marks which beats you went to: since the beat before, a walking key was down for a while, or the view was
    /// turned by more than a nudge (<paramref name="look"/>: dots a mouse count, as measured in this game).
    /// </summary>
    public static void MarkWalked(IReadOnlyList<Beat> beats, IReadOnlyList<MacroEvent> macro, IReadOnlyList<int> walk, double look)
    {
        double from = 0;
        foreach (var b in beats)
        {
            double held = 0, turned = 0; var down = new Dictionary<int, double>();
            foreach (var e in macro)
            {
                if (e.T > b.T) break;
                if (e.K == "mv" && e.T > from) turned += Math.Abs(e.A * look);
                if (!walk.Contains(e.Vk)) continue;
                if (e.K == "kd") down.TryAdd(e.Vk, Math.Max(e.T, from));
                else if (e.K == "ku" && down.Remove(e.Vk, out double t0) && e.T > from) held += e.T - Math.Max(t0, from);
            }
            foreach (double t0 in down.Values) held += b.T - Math.Max(t0, from);
            b.Walked = held >= 0.3 || turned >= 45;
            from = b.T;
        }
    }
}

/// <summary>
/// Where a thing is on a picture (its middle), and how wide and high it shows there (0: not said); <c>Here</c>: the
/// game is already offering it (its prompt is up and is about this thing).
/// </summary>
public readonly record struct Aim(int X, int Y, bool Here = false, int W = 0, int H = 0);

/// <summary>Who says what to go to: Claude in the real island, the referee's knowledge of the made-up game in the tests.</summary>
public interface IGuide
{
    /// <summary>Where on this picture is what the beat is about? Null: not in sight.</summary>
    Aim? Where(Frame now, Beat beat);
    /// <summary>The same question about views taken all the way round: in which one, and where?</summary>
    (int View, Aim Aim)? WhereRound(IReadOnlyList<Frame> views, Beat beat);
}

public sealed record PlayResult(bool Ok, string Why, int Beats, double Seconds);

/// <summary>
/// The keys he walks with in a game. Forward is read from the lesson (the key you held longest, and a run key held
/// with it). The steps to the side and back are the keys that go with it on a keyboard (W: A, D and S; the up arrow:
/// left, right and down), since a lesson seldom shows them; with a forward key that belongs to no known set he has
/// none, and does without.
/// </summary>
public sealed record Legs(IReadOnlyList<int> Walk, IReadOnlyList<int> Side, IReadOnlyList<int> Back)
{
    public static Legs From(IReadOnlyList<MacroEvent> macro, IEnumerable<int> notThese)
    {
        var skip = notThese.ToHashSet();
        var down = new Dictionary<int, double>(); var held = new Dictionary<int, double>();
        foreach (var e in macro)
        {
            if (e.K == "kd") down.TryAdd(e.Vk, e.T);
            else if (e.K == "ku" && down.Remove(e.Vk, out double t0)) held[e.Vk] = held.GetValueOrDefault(e.Vk) + e.T - t0;
        }
        var by = held.Where(kv => !skip.Contains(kv.Key) && kv.Value >= 0.35).OrderByDescending(kv => kv.Value).ToList();
        var main = by.FirstOrDefault(kv => !InputOut.IsModifier(kv.Key));
        if (main.Value <= 0) return new Legs([], [], []);
        var walk = new List<int> { main.Key };
        walk.AddRange(by.Where(kv => InputOut.IsModifier(kv.Key) && kv.Value > main.Value * 0.6).Select(kv => kv.Key));
        (int[] side, int[] back) = main.Key switch
        {
            'W' => (new int[] { 'A', 'D' }, new int[] { 'S' }),
            0x26 => (new[] { 0x25, 0x27 }, new[] { 0x28 }),
            'E' => (new int[] { 'S', 'F' }, new int[] { 'D' }),
            'Z' => (new int[] { 'Q', 'D' }, new int[] { 'S' }),
            'I' => (new int[] { 'J', 'L' }, new int[] { 'K' }),
            0x68 => (new[] { 0x64, 0x66 }, new[] { 0x62 }),
            _ => (Array.Empty<int>(), Array.Empty<int>()),
        };
        return new Legs(walk, side, back);
    }
}
