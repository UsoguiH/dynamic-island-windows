namespace Island.Lab.Auto;

/// <summary>
/// A made-up game to test the player on: a small world you walk around in, drawn in software, with things to talk
/// to and to pick up. It exists to be different every time: from a number (the seed) it draws its own keys, mouse
/// speed, camera, walking speed, screen shape, colours, clutter, where its prompts sit and how its "use" key works,
/// so that what he learns to do is "play a game", not "play this game". It keeps the truth about what happened
/// (who was talked to, what was picked up), and that truth, not his opinion, is what a test is scored by.
/// Nothing here is real time: the game moves when <see cref="Step"/> is called, so a thousand games run in minutes.
/// </summary>
public sealed class SimGame
{
    public enum Shape { Npc, Crate, Rock, Post, Item, Barrel }

    public sealed class Thing
    {
        public int Id; public string Name = ""; public Shape Shape;
        public double X, Z, R, Height;
        public (byte B, byte G, byte R) Color;
        public string Label = "";          // the floating marker over it ("TALK", "PICK UP"), seen from afar
        public int Lines;                  // a character: how many lines it says
        public bool Pickup, Taken, Solid = true;
    }

    // ------------------------------------------------------------ what kind of game this is
    public int W = 640, H = 360;
    public double Fov = 1.4;                       // horizontal, radians
    public double LookX = 0.0025, LookY = 0.0025;  // radians a mouse count
    public bool InvertY;
    public double Smooth;                          // seconds the view lags behind the mouse (0: none)
    public double MouseAccel;                      // 0: linear; more: fast moves turn more than their counts
    public double Speed = 5, Accel = 0.08;
    public int Forward = 'W', Back = 'S', Left = 'A', Right = 'D', Sprint = 0x10, Use = 'F', Next = 'F';
    public bool HoldUse; public double HoldSeconds = 0.8;
    public bool ThirdPerson; public double Bob = 2;
    public int PromptStyle;                        // 0: bottom middle, 1: right of the middle, 2: beside the thing
    public bool NeedsAim; public double Reach = 2.4, AimAngle = 0.5;
    public bool Markers = true; public double MarkerRange = 80;
    public bool Clouds = true, Compass = true, Minimap = true, TalkFreezes = true;
    public bool Generic;                           // the prompt says what to do ("TALK"), not to whom
    public double PanelAlpha = 0.85;
    public (byte B, byte G, byte R) SkyTop, SkyLow, GroundA, GroundB, Haze, Hill, Panel, Ink, Accent;
    public double CamH = 1.7, Cell = 2.2;
    readonly double[] _hillAmp = new double[5], _hillPhase = new double[5];
    readonly int[] _hillFreq = new int[5];
    public double SunYaw, SunUp = 0.35;
    public readonly int Seed;

    // ------------------------------------------------------------ the world and where you are in it
    public readonly List<Thing> Things = new();
    public double X, Z, Yaw, Pitch;
    double _yawWant, _pitchWant, _vx, _vz, _walk, _hold;
    readonly HashSet<int> _down = new();
    public double T;
    public Thing? Talking; public int Line;
    public readonly List<string> Events = new();
    public readonly List<string> Said = new();
    static readonly string[] Words = ["WELL", "HOWDY", "STRANGER", "THE", "GOLD", "IS", "GONE", "RIDE", "NORTH", "AT", "DAWN", "TAKE", "THIS", "OLD", "IRON", "WATCH", "YOUR", "BACK", "OUT", "THERE", "FRESH", "BOOTS", "ON", "DIRT", "BRAVE", "SOUL", "ANOTHER", "DAY", "COMES"];
    static readonly string[] Names = ["BULL", "BOB", "MARA", "DOC", "SLIM", "ROSA", "HANK", "IVY", "CLAY", "JUNE", "OTIS", "WREN"];
    static readonly string[] Items = ["REVOLVER", "AMMO", "MAP", "KEY", "LAMP", "ROPE", "COIN", "FLASK"];

    public SimGame(int seed)
    {
        Seed = seed;
        var r = new Random(seed * 7919 + 13);
        double U(double a, double b) => a + r.NextDouble() * (b - a);
        T Pick<T>(params T[] xs) => xs[r.Next(xs.Length)];
        (W, H) = Pick((640, 360), (640, 360), (640, 400), (640, 480), (640, 274));
        Fov = U(1.05, 1.9);
        // (mouse speed spans twenty-five times from the slowest game to the fastest)
        LookX = Math.Exp(U(Math.Log(0.0004), Math.Log(0.01)));
        LookY = LookX * U(0.7, 1.2);
        InvertY = r.NextDouble() < 0.12;
        Smooth = r.NextDouble() < 0.45 ? U(0.04, 0.16) : 0;
        MouseAccel = r.NextDouble() < 0.2 ? U(0.2, 0.8) : 0;
        Speed = U(2.6, 8.5); Accel = r.NextDouble() < 0.5 ? U(0.05, 0.3) : 0.01;
        (Forward, Back, Left, Right) = Pick<(int, int, int, int)>(('W', 'S', 'A', 'D'), ('W', 'S', 'A', 'D'), ('W', 'S', 'A', 'D'), (0x26, 0x28, 0x25, 0x27), ('E', 'D', 'S', 'F'), ('Z', 'S', 'Q', 'D'));
        var free = new List<int> { 'F', 'E', 'R', 'X', 0x0D, 'G', 'T' }.Where(k => k != Forward && k != Back && k != Left && k != Right).ToList();
        Use = free[r.Next(free.Count)];
        Next = r.NextDouble() < 0.6 ? Use : Pick(0x20, 0x0D, Use);
        HoldUse = r.NextDouble() < 0.25; HoldSeconds = U(0.5, 1.3);
        ThirdPerson = r.NextDouble() < 0.4; Bob = r.NextDouble() < 0.7 ? U(1, 5) : 0;
        PromptStyle = r.Next(3);
        NeedsAim = r.NextDouble() < 0.35; Reach = U(1.8, 3.4); AimAngle = NeedsAim ? U(0.12, 0.22) : U(0.45, 0.8);
        Markers = r.NextDouble() < 0.8; MarkerRange = U(45, 120);
        Clouds = r.NextDouble() < 0.7; Compass = r.NextDouble() < 0.5; Minimap = r.NextDouble() < 0.6; TalkFreezes = r.NextDouble() < 0.8;
        PanelAlpha = U(0.55, 1);
        Generic = r.NextDouble() < 0.3;
        // colours: a day, a dusk, a night, a snowfield, a green place...
        int mood = r.Next(6);
        (SkyTop, SkyLow, GroundA, GroundB, Haze, Hill) = mood switch
        {
            0 => (C(200, 150, 90), C(220, 200, 170), C(90, 150, 190), C(80, 135, 172), C(205, 200, 190), C(140, 130, 150)),
            1 => (C(150, 110, 190), C(140, 170, 235), C(70, 110, 190), C(60, 96, 170), C(150, 165, 220), C(110, 90, 140)),
            2 => (C(60, 30, 20), C(90, 60, 50), C(50, 60, 60), C(42, 50, 52), C(80, 62, 56), C(46, 36, 34)),
            3 => (C(230, 215, 190), C(245, 240, 235), C(235, 232, 228), C(214, 210, 206), C(240, 238, 235), C(200, 190, 185)),
            4 => (C(215, 170, 110), C(230, 215, 180), C(70, 150, 90), C(60, 132, 78), C(205, 215, 195), C(110, 140, 110)),
            _ => (C(120, 90, 60), C(160, 150, 120), C(60, 90, 120), C(70, 100, 130), C(140, 140, 130), C(80, 80, 90)),
        };
        Panel = Pick(C(30, 30, 34), C(40, 60, 90), C(20, 40, 30), C(230, 230, 225), C(60, 40, 70));
        Ink = Panel.R + Panel.G + Panel.B > 380 ? C(20, 20, 24) : C(245, 245, 240);
        Accent = Pick(C(60, 200, 255), C(90, 230, 120), C(255, 190, 60), C(240, 110, 200), C(250, 250, 250));
        Cell = U(1.4, 3.5);
        for (int k = 0; k < 5; k++) { _hillFreq[k] = r.Next(1, 14); _hillAmp[k] = U(0.2, 1) / (1 + k * 0.6); _hillPhase[k] = U(0, 6.283); }
        SunYaw = U(0, 6.283); SunUp = U(0.15, 0.6);

        // ---- the world: things to walk to, and a good deal that only stands about
        int npcs = r.Next(2, 5), items = r.Next(1, 4), clutter = r.Next(6, 16);
        var names = Names.OrderBy(_ => r.Next()).ToList(); var things = Items.OrderBy(_ => r.Next()).ToList();
        bool Free(double x, double z, double gap) => Things.All(t => Dist(t.X, t.Z, x, z) > t.R + gap) && Dist(0, 0, x, z) > 4;
        void Place(Thing t, double near, double far, double gap)
        {
            for (int tries = 0; tries < 200; tries++)
            {
                double a = U(0, 6.283), d = U(near, far);
                if (Free(Math.Sin(a) * d, Math.Cos(a) * d, gap)) { t.X = Math.Sin(a) * d; t.Z = Math.Cos(a) * d; t.Id = Things.Count; Things.Add(t); return; }
            }
        }
        for (int k = 0; k < npcs; k++)
            Place(new Thing { Name = names[k], Shape = Shape.Npc, R = 0.55, Height = U(1.7, 2.1), Color = C(r.Next(40, 230), r.Next(40, 230), r.Next(40, 230)), Label = "TALK", Lines = r.Next(1, 5) }, 9, 34, 5);
        for (int k = 0; k < items; k++)
            Place(new Thing { Name = things[k], Shape = Shape.Item, R = 0.35, Height = U(0.35, 0.7), Color = C(r.Next(120, 255), r.Next(120, 255), r.Next(60, 255)), Label = "PICK UP", Pickup = true, Solid = false }, 8, 32, 4);
        for (int k = 0; k < clutter; k++)
        {
            var shape = Pick(Shape.Crate, Shape.Rock, Shape.Post, Shape.Barrel, Shape.Rock);
            Place(new Thing { Name = "", Shape = shape, R = shape == Shape.Post ? 0.25 : U(0.5, 1.3), Height = shape == Shape.Post ? U(2.5, 4) : U(0.6, 1.8), Color = C(r.Next(50, 200), r.Next(50, 190), r.Next(50, 190)) }, 5, 45, 2.2);
        }
    }

    static (byte, byte, byte) C(int b, int g, int r) => ((byte)b, (byte)g, (byte)r);
    static double Dist(double ax, double az, double bx, double bz) => Math.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
    public static double Wrap(double a) { while (a > Math.PI) a -= 2 * Math.PI; while (a < -Math.PI) a += 2 * Math.PI; return a; }
    public double Focal => W / 2.0 / Math.Tan(Fov / 2);

    /// <summary>The same game again, at its beginning (a lesson and a run are two sittings of one game).</summary>
    public SimGame Again() => new(Seed);

    public void Put(double x, double z, double yaw, double pitch = 0)
    {
        X = x; Z = z; Yaw = _yawWant = yaw; Pitch = _pitchWant = pitch; _vx = _vz = 0;
    }

    // ------------------------------------------------------------ input, as a game reads it
    public void Key(int vk, bool down)
    {
        if (down)
        {
            if (!_down.Add(vk)) return;
            if (Talking != null) { if (vk == Next) NextLine(); return; }
            if (vk == Use && !HoldUse && Prompted() is { } t) Interact(t);
        }
        else { _down.Remove(vk); if (vk == Use) _hold = 0; }
    }

    public void Turn(int dx, int dy)
    {
        if (Talking != null && TalkFreezes) return;
        double k = 1 + MouseAccel * Math.Min(3, Math.Sqrt(dx * (double)dx + dy * (double)dy) / 40);
        _yawWant += dx * LookX * k;
        _pitchWant = Math.Clamp(_pitchWant + (InvertY ? dy : -dy) * LookY * k, -1.1, 1.1);
    }

    void Interact(Thing t)
    {
        if (t.Pickup) { t.Taken = true; Events.Add("picked:" + t.Id); return; }
        Talking = t; Line = 0; Events.Add("talk:" + t.Id);
        Said.Clear();
        var r = new Random(Seed * 31 + t.Id);
        for (int k = 0; k < t.Lines; k++) Said.Add(string.Join(" ", Enumerable.Range(0, r.Next(3, 6)).Select(_ => Words[r.Next(Words.Length)])));
    }

    void NextLine()
    {
        if (Talking == null) return;
        if (++Line >= Talking.Lines) { Events.Add("talked:" + Talking.Id); Talking = null; }
    }

    /// <summary>What the game would let you use right now: the nearest thing in reach and in your aim.</summary>
    public Thing? Prompted()
    {
        if (Talking != null) return null;
        Thing? best = null; double bd = 1e9;
        foreach (var t in Things)
        {
            if (t.Taken || (t.Lines == 0 && !t.Pickup)) continue;
            double d = Dist(X, Z, t.X, t.Z);
            if (d > Reach + t.R || d >= bd) continue;
            double bearing = Wrap(Math.Atan2(t.X - X, t.Z - Z) - Yaw);
            if (NeedsAim)
            {
                // (a game that wants you to look at it: the middle of the screen must be on the thing, or a hand's
                // breadth beside it, sideways and up and down)
                double far = Math.Max(0.3, d);
                if (Math.Abs(bearing) > Math.Atan2(t.R + 0.2, far)) continue;
                if (Pitch < Math.Atan2(-CamH - 0.2, far) || Pitch > Math.Atan2(t.Height - CamH + 0.2, far)) continue;
            }
            else if (Math.Abs(bearing) > AimAngle) continue;
            best = t; bd = d;
        }
        return best;
    }

    public void Step(double dt)
    {
        const double h = 1 / 120.0;
        for (double left = dt; left > 1e-9; left -= h)
        {
            double s = Math.Min(h, left);
            T += s;
            double a = Smooth > 0 ? 1 - Math.Exp(-s / Smooth) : 1;
            Yaw += Wrap(_yawWant - Yaw) * a; Pitch += (_pitchWant - Pitch) * a;
            if (Talking != null && TalkFreezes) { _vx = _vz = 0; continue; }
            double f = (_down.Contains(Forward) ? 1 : 0) - (_down.Contains(Back) ? 1 : 0), side = (_down.Contains(Right) ? 1 : 0) - (_down.Contains(Left) ? 1 : 0);
            double wx = Math.Sin(Yaw) * f + Math.Cos(Yaw) * side, wz = Math.Cos(Yaw) * f - Math.Sin(Yaw) * side;
            double n = Math.Sqrt(wx * wx + wz * wz);
            double sp = Speed * (_down.Contains(Sprint) ? 1.6 : 1);
            if (n > 0) { wx *= sp / n; wz *= sp / n; }
            double b = 1 - Math.Exp(-s / Math.Max(0.005, Accel));
            _vx += (wx - _vx) * b; _vz += (wz - _vz) * b;
            X += _vx * s; Z += _vz * s;
            foreach (var t in Things)
            {
                if (!t.Solid || t.Taken) continue;
                double d = Dist(X, Z, t.X, t.Z), min = t.R + 0.4;
                if (d < min && d > 1e-6) { X = t.X + (X - t.X) / d * min; Z = t.Z + (Z - t.Z) / d * min; }
            }
            double moving = Math.Sqrt(_vx * _vx + _vz * _vz);
            if (moving > 0.3) _walk += s * moving * 1.6;
            if (HoldUse && _down.Contains(Use) && Talking == null && Prompted() is { } p)
            {
                _hold += s;
                if (_hold >= HoldSeconds) { _hold = 0; Interact(p); }
            }
            else if (!_down.Contains(Use)) _hold = 0;
        }
    }

    // ------------------------------------------------------------ where things are on the screen (the truth, for the teacher and the referee)

    /// <summary>The place on the screen of a point in the world; false when it is behind you.</summary>
    public bool Project(double wx, double wz, double wy, out double sx, out double sy, out double depth)
    {
        double rx = wx - X, rz = wz - Z;
        depth = rx * Math.Sin(Yaw) + rz * Math.Cos(Yaw);
        double lat = rx * Math.Cos(Yaw) - rz * Math.Sin(Yaw);
        sx = sy = 0;
        if (depth < 0.25) return false;
        double f = Focal;
        sx = W / 2.0 + f * lat / depth;
        sy = Horizon + f * (CamH - wy) / depth;
        return true;
    }

    double BobNow => Bob * Math.Sin(_walk * 2.2);
    public double Horizon => H * 0.5 + Math.Tan(Pitch) * Focal + BobNow;

    /// <summary>Where its floating marker is drawn (its middle), if it shows.</summary>
    public (int X, int Y)? MarkerAt(Thing t)
    {
        if (!Markers || t.Taken || t.Label.Length == 0) return null;
        if (Dist(X, Z, t.X, t.Z) > MarkerRange) return null;
        if (!Project(t.X, t.Z, t.Height, out double sx, out double sy, out _)) return null;
        int x = (int)sx, y = (int)sy - 12;
        return x < 8 || x > W - 8 || y < 6 || y > H - 6 ? null : (x, y);
    }

    /// <summary>The part of the thing itself that is on the screen now: its middle, and how wide and high (null: none of it is).</summary>
    public (int X, int Y, int W, int H)? Seen(Thing t)
    {
        if (t.Taken || !Project(t.X, t.Z, 0, out double sx, out double yb, out double depth)) return null;
        double yt = Horizon + Focal * (CamH - t.Height) / depth, hw = Focal * t.R / depth;
        double x0 = Math.Max(0, sx - hw), x1 = Math.Min(W, sx + hw), y0 = Math.Max(0, yt), y1 = Math.Min(H, yb);
        if (x1 - x0 < 2 || y1 - y0 < 2) return null;
        return ((int)((x0 + x1) / 2), (int)((y0 + y1) / 2), (int)(x1 - x0), (int)(y1 - y0));
    }

    /// <summary>How wide and high the thing itself shows on the screen (0, 0: not in view), the view turned this way.</summary>
    public (int W, int H) SizeAt(Thing t, double yaw, double pitch)
    {
        double y0 = Yaw, p0 = Pitch;
        Yaw = yaw; Pitch = pitch;
        try { return Seen(t) is { } s ? (s.W, s.H) : (0, 0); }
        finally { Yaw = y0; Pitch = p0; }
    }

    /// <summary>Where a thing would show (its marker, else itself) if the view were turned this way from here.</summary>
    public (int X, int Y)? SpotAt(Thing t, double yaw, double pitch)
    {
        double y0 = Yaw, p0 = Pitch;
        Yaw = yaw; Pitch = pitch;
        // (what Claude would point at: the middle of what can be seen of the thing; its marker if the thing itself is too small or out of the picture)
        try { return Seen(t) is { } s ? (s.X, s.Y) : MarkerAt(t); }
        finally { Yaw = y0; Pitch = p0; }
    }

    /// <summary>The middle of the thing itself on the screen, if it is in view.</summary>
    public (int X, int Y)? BodyAt(Thing t)
    {
        if (t.Taken || !Project(t.X, t.Z, t.Height * 0.5, out double sx, out double sy, out _)) return null;
        return sx < 4 || sx > W - 4 || sy < 4 || sy > H - 4 ? null : ((int)sx, (int)sy);
    }

    /// <summary>The prompt's rectangle on the screen when one shows ("[F] BULL"), or the "next" prompt of a talk.</summary>
    public (int X, int Y, int W, int H)? PromptBox;

    // ------------------------------------------------------------ drawing
    public Frame Render()
    {
        var f = new Frame(W, H);
        var px = f.Px;
        double foc = Focal, horizon = Horizon;
        int hz = (int)Math.Round(horizon);
        double sinY = Math.Sin(Yaw), cosY = Math.Cos(Yaw);
        // sky, the far hills (they turn with you), the sun
        for (int y = 0; y < Math.Min(H, hz); y++)
        {
            double t = hz <= 0 ? 0 : (double)y / hz;
            byte b = (byte)(SkyTop.B + (SkyLow.B - SkyTop.B) * t), g = (byte)(SkyTop.G + (SkyLow.G - SkyTop.G) * t), r = (byte)(SkyTop.R + (SkyLow.R - SkyTop.R) * t);
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4) { px[o] = b; px[o + 1] = g; px[o + 2] = r; px[o + 3] = 255; }
        }
        if (Clouds)
            for (int k = 0; k < 7; k++)
            {
                double ang = Wrap(k * 0.9 + T * 0.004 * (1 + k % 3) - Yaw);
                if (Math.Abs(ang) > 1.4) continue;
                Blob(f, (int)(W / 2 + foc * Math.Tan(ang)), (int)(horizon - foc * (0.25 + 0.09 * (k % 4))), 46 + 9 * (k % 3), 12 + 3 * (k % 2), (250, 250, 250), 0.35);
            }
        double sun = Wrap(SunYaw - Yaw);
        if (Math.Abs(sun) < 1.4) Blob(f, (int)(W / 2 + foc * Math.Tan(sun)), (int)(horizon - foc * Math.Tan(SunUp)), 9, 9, (190, 240, 255), 0.95);
        for (int x = 0; x < W; x++)
        {
            double ang = Yaw + Math.Atan((x - W / 2.0) / foc), hh = 0;
            for (int k = 0; k < 5; k++) hh += _hillAmp[k] * (0.5 + 0.5 * Math.Sin(ang * _hillFreq[k] + _hillPhase[k]));
            int top = (int)(horizon - (0.02 + 0.05 * hh) * foc);
            for (int y = Math.Max(0, top); y < Math.Min(H, hz); y++) { int o = (y * W + x) * 4; px[o] = Hill.B; px[o + 1] = Hill.G; px[o + 2] = Hill.R; }
        }
        // the ground: a pattern that lies on the world, so walking and turning can be seen
        for (int y = Math.Max(0, hz); y < H; y++)
        {
            double d = CamH * foc / Math.Max(0.5, y - horizon + 0.5), fog = Math.Min(1, d / 70);
            double bx = X + sinY * d, bz = Z + cosY * d, k = d / foc;
            int o = y * W * 4;
            for (int x = 0; x < W; x++, o += 4)
            {
                double lat = (x - W / 2.0) * k, wx = bx + cosY * lat, wz = bz - sinY * lat;
                int cx = (int)Math.Floor(wx / Cell), cz = (int)Math.Floor(wz / Cell);
                var c = ((cx + cz) & 1) == 0 ? GroundA : GroundB;
                // (and patches of no regular shape, as real ground has: the same view never comes twice in one turn)
                int qx = (int)Math.Floor(wx / (Cell * 3.7) + 0.31), qz = (int)Math.Floor(wz / (Cell * 2.9) + 0.77);
                int n = (((cx * 73856093) ^ (cz * 19349663)) & 15) + ((((qx * 83492791) ^ (qz * 49979687)) >> 3) & 31) - 16;
                px[o] = (byte)Math.Clamp(c.B + (Haze.B - c.B) * fog + n - 8, 0, 255);
                px[o + 1] = (byte)Math.Clamp(c.G + (Haze.G - c.G) * fog + n - 8, 0, 255);
                px[o + 2] = (byte)Math.Clamp(c.R + (Haze.R - c.R) * fog + n - 8, 0, 255);
                px[o + 3] = 255;
            }
        }
        // things, far ones first
        foreach (var t in Things.Where(t => !t.Taken).OrderByDescending(t => Dist(X, Z, t.X, t.Z)))
        {
            if (!Project(t.X, t.Z, 0, out double sx, out double yb, out double depth)) continue;
            double yt = horizon + foc * (CamH - t.Height) / depth, hw = foc * t.R / depth, fog = Math.Min(0.8, depth / 80);
            var col = Mix(t.Color, Haze, fog);
            int x0 = (int)(sx - hw), x1 = (int)(sx + hw), y0 = (int)yt, y1 = (int)yb;
            if (x1 < 0 || x0 >= W || y1 < 0 || y0 >= H || x1 - x0 > W * 3) continue;
            switch (t.Shape)
            {
                case Shape.Npc:
                    Rect(f, x0, y0 + (y1 - y0) / 4, x1, y1, col);
                    Blob(f, (int)sx, y0 + (y1 - y0) / 8, Math.Max(1, (int)(hw * 0.6)), Math.Max(1, (y1 - y0) / 8), Mix((120, 170, 220), Haze, fog), 1);
                    Rect(f, (int)(sx - hw * 1.1), y0 - (y1 - y0) / 20, (int)(sx + hw * 1.1), y0 + (y1 - y0) / 30, Mix((30, 40, 60), Haze, fog));
                    break;
                case Shape.Crate:
                    Rect(f, x0, y0, x1, y1, col); Rect(f, x0, y0, x1, y0 + Math.Max(1, (y1 - y0) / 10), Mix(col, (0, 0, 0), 0.4)); Rect(f, x0, y1 - Math.Max(1, (y1 - y0) / 10), x1, y1, Mix(col, (0, 0, 0), 0.4));
                    Rect(f, (int)sx - Math.Max(1, (x1 - x0) / 16), y0, (int)sx + Math.Max(1, (x1 - x0) / 16), y1, Mix(col, (0, 0, 0), 0.3));
                    break;
                case Shape.Post:
                    Rect(f, x0, y0, x1, y1, col); Blob(f, (int)sx, y0, Math.Max(2, (int)(hw * 2.2)), Math.Max(2, (int)(hw * 2.2)), Mix((120, 220, 255), Haze, fog), 1);
                    break;
                case Shape.Item:
                    Blob(f, (int)sx, (y0 + y1) / 2, Math.Max(2, (int)hw), Math.Max(2, (y1 - y0) / 2), col, 1); Rect(f, (int)(sx - hw * 0.3), y0, (int)(sx + hw * 0.3), y1, Mix(col, (255, 255, 255), 0.5));
                    break;
                default:
                    Blob(f, (int)sx, (y0 + y1) / 2, Math.Max(2, (int)hw), Math.Max(2, (y1 - y0) / 2), col, 1);
                    break;
            }
        }
        // floating markers: the same size however far
        foreach (var t in Things)
            if (MarkerAt(t) is { } m)
            {
                int tw = TextW(t.Label, 1) + 8;
                Rect(f, m.X - tw / 2, m.Y - 6, m.X + tw / 2, m.Y + 6, Panel, PanelAlpha);
                Text(f, t.Label, m.X - tw / 2 + 4, m.Y - 3, 1, Ink);
            }
        if (ThirdPerson)
        {
            int cx = W / 2, by = H - 4 + (int)(BobNow * 0.5);
            Rect(f, cx - 26, by - 92, cx + 26, by, (52, 62, 84)); Blob(f, cx, by - 104, 15, 15, (70, 96, 140), 1); Rect(f, cx - 30, by - 118, cx + 30, by - 110, (30, 34, 44));
        }
        else { Rect(f, W / 2 - 1, H / 2 - 5, W / 2 + 1, H / 2 + 5, (255, 255, 255), 0.7); Rect(f, W / 2 - 5, H / 2 - 1, W / 2 + 5, H / 2 + 1, (255, 255, 255), 0.7); }
        // what stays where it is on the screen
        Rect(f, 14, H - 22, 134, H - 14, (30, 30, 30), 0.7); Rect(f, 16, H - 20, 96, H - 16, (60, 200, 90));
        Text(f, "0/0", W - 44, H - 22, 1, (240, 240, 240));
        if (Compass)
            for (int k = 0; k < 16; k++)
            {
                double ang = Wrap(k * Math.PI / 8 - Yaw);
                if (Math.Abs(ang) > 1) continue;
                int x = (int)(W / 2 + ang * 150);
                Rect(f, x, 6, x + 1, k % 4 == 0 ? 16 : 11, (240, 240, 240), 0.8);
                if (k % 4 == 0) Text(f, "NESW"[k / 4].ToString(), x - 2, 18, 1, (240, 240, 240));
            }
        if (Minimap) { Blob(f, W - 40, 40, 28, 28, (40, 40, 44), 0.75); Blob(f, W - 40 + (int)(Math.Sin(Yaw) * 14), 40 - (int)(Math.Cos(Yaw) * 14), 3, 3, Accent, 1); }

        PromptBox = null;
        if (Talking != null)
        {
            int x0 = (int)(W * 0.14), x1 = (int)(W * 0.86), y0 = (int)(H * 0.66), y1 = (int)(H * 0.9);
            Rect(f, x0, y0, x1, y1, Panel, Math.Max(0.75, PanelAlpha));
            Text(f, Talking.Name, x0 + 12, y0 + 8, 2, Accent);
            Text(f, Line < Said.Count ? Said[Line] : "", x0 + 12, y0 + 30, 1, Ink);
            string next = "NEXT [" + KeyName(Next) + "]";
            int nw = TextW(next, 1) + 10;
            Rect(f, x1 - nw - 8, y1 - 18, x1 - 8, y1 - 5, Accent);
            Text(f, next, x1 - nw - 3, y1 - 15, 1, (20, 20, 24));
            PromptBox = (x1 - nw - 8, y1 - 18, nw, 13);
        }
        else if (Prompted() is { } p)
        {
            string words = "[" + KeyName(Use) + "] " + (HoldUse ? "HOLD " : "") + (p.Pickup ? "TAKE" : "TALK") + (Generic ? "" : " " + p.Name);
            int tw = TextW(words, 1) + 12, x, y;
            if (PromptStyle == 0) { x = W / 2 - tw / 2; y = (int)(H * 0.74); }
            else if (PromptStyle == 1) { x = W / 2 + 34; y = H / 2 - 7; }
            else
            {
                Project(p.X, p.Z, p.Height * 0.6, out double sx, out double sy, out double depth);
                x = (int)Math.Clamp(sx + Focal * p.R / Math.Max(0.4, depth) + 8, 6, W - tw - 6); y = (int)Math.Clamp(sy - 7, 30, H - 40);
            }
            Rect(f, x, y, x + tw, y + 14, Panel, PanelAlpha);
            Rect(f, x, y, x + TextW("[" + KeyName(Use) + "]", 1) + 6, y + 14, Accent);
            Text(f, "[" + KeyName(Use) + "]", x + 3, y + 3, 1, (20, 20, 24));
            Text(f, words[(KeyName(Use).Length + 3)..], x + TextW("[" + KeyName(Use) + "] ", 1) + 6, y + 3, 1, Ink);
            if (HoldUse && _hold > 0) Rect(f, x, y + 14, x + (int)(tw * Math.Min(1, _hold / HoldSeconds)), y + 17, Accent);
            PromptBox = (x, y, tw, 14);
        }
        return f;
    }

    public static string KeyName(int vk) => vk switch { 0x0D => "ENTER", 0x20 => "SPACE", 0x26 => "UP", 0x28 => "DOWN", 0x25 => "LEFT", 0x27 => "RIGHT", 0x10 => "SHIFT", _ => ((char)vk).ToString() };

    static (byte, byte, byte) Mix((byte B, byte G, byte R) a, (byte B, byte G, byte R) b, double t) =>
        ((byte)(a.B + (b.B - a.B) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.R + (b.R - a.R) * t));

    static void Rect(Frame f, int x0, int y0, int x1, int y1, (byte B, byte G, byte R) c, double alpha = 1)
    {
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(f.W, x1); y1 = Math.Min(f.H, y1);
        for (int y = y0; y < y1; y++)
        {
            int o = (y * f.W + x0) * 4;
            for (int x = x0; x < x1; x++, o += 4)
            {
                if (alpha >= 1) { f.Px[o] = c.B; f.Px[o + 1] = c.G; f.Px[o + 2] = c.R; }
                else { f.Px[o] = (byte)(f.Px[o] + (c.B - f.Px[o]) * alpha); f.Px[o + 1] = (byte)(f.Px[o + 1] + (c.G - f.Px[o + 1]) * alpha); f.Px[o + 2] = (byte)(f.Px[o + 2] + (c.R - f.Px[o + 2]) * alpha); }
            }
        }
    }

    static void Blob(Frame f, int cx, int cy, int rx, int ry, (byte B, byte G, byte R) c, double alpha)
    {
        int x0 = Math.Max(0, cx - rx), x1 = Math.Min(f.W - 1, cx + rx), y0 = Math.Max(0, cy - ry), y1 = Math.Min(f.H - 1, cy + ry);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                double dx = (x - cx) / (double)Math.Max(1, rx), dy = (y - cy) / (double)Math.Max(1, ry);
                if (dx * dx + dy * dy > 1) continue;
                int o = (y * f.W + x) * 4;
                f.Px[o] = (byte)(f.Px[o] + (c.B - f.Px[o]) * alpha); f.Px[o + 1] = (byte)(f.Px[o + 1] + (c.G - f.Px[o + 1]) * alpha); f.Px[o + 2] = (byte)(f.Px[o + 2] + (c.R - f.Px[o + 2]) * alpha);
            }
    }

    // ---- letters, five dots by seven (each row of a letter is one character of this table, 0 to 31)
    const string Rows = "0123456789ABCDEFGHIJKLMNOPQRSTUV";
    static readonly Dictionary<char, string> Font = new()
    {
        ['A'] = "EHHVHHH", ['B'] = "UHHUHHU", ['C'] = "EHGGGHE", ['D'] = "UHHHHHU", ['E'] = "VGGUGGV", ['F'] = "VGGUGGG", ['G'] = "EHGNHHF", ['H'] = "HHHVHHH", ['I'] = "E44444E",
        ['J'] = "72222IC", ['K'] = "HIKOKIH", ['L'] = "GGGGGGV", ['M'] = "HRLLHHH", ['N'] = "HPLJHHH", ['O'] = "EHHHHHE", ['P'] = "UHHUGGG", ['Q'] = "EHHHLID", ['R'] = "UHHUKIH",
        ['S'] = "FGGE11U", ['T'] = "V444444", ['U'] = "HHHHHHE", ['V'] = "HHHHHA4", ['W'] = "HHHLLRH", ['X'] = "HHA4AHH", ['Y'] = "HHA4444", ['Z'] = "V1248GV",
        ['0'] = "EHJLPHE", ['1'] = "4C4444E", ['2'] = "EH1248V", ['3'] = "U11E11U", ['4'] = "26AIV22", ['5'] = "VGU11HE", ['6'] = "68GUHHE", ['7'] = "V124888", ['8'] = "EHHEHHE", ['9'] = "EHHF12C",
        ['['] = "E88888E", [']'] = "E22222E", ['/'] = "122488G", ['.'] = "00000CC", ['!'] = "4444404", ['?'] = "EH12404", [':'] = "0CC0CC0", ['-'] = "000V000", ['\''] = "4480000", [','] = "0000C48",
    };

    public static int TextW(string s, int scale) => s.Length * 6 * scale;

    public static void Text(Frame f, string s, int x, int y, int scale, (byte B, byte G, byte R) c)
    {
        foreach (char ch in s)
        {
            if (Font.TryGetValue(char.ToUpperInvariant(ch), out var g))
                for (int row = 0; row < 7; row++)
                {
                    int bits = Rows.IndexOf(g[row]);
                    for (int col = 0; col < 5; col++)
                        if ((bits & (16 >> col)) != 0) Rect(f, x + col * scale, y + row * scale, x + (col + 1) * scale, y + (row + 1) * scale, c);
                }
            x += 6 * scale;
        }
    }
}
