using System.Diagnostics;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

public enum MouseButton { Left, Right, Middle }

/// <summary>
/// Sending input as if from the mouse and keyboard. Everything sent carries <see cref="Win32.Tag"/> (so the listener knows
/// it is his own), is remembered while held, and <see cref="ReleaseAll"/> lets go of all of it: a run that stops for any
/// reason never leaves a key or a button down.
/// </summary>
public static unsafe class InputOut
{
    /// <summary>Tests: what would have been sent goes here instead, and nothing reaches Windows.</summary>
    public static Action<INPUT>? Sink;

    static readonly object _gate = new();
    static readonly HashSet<int> _keysDown = new();          // virtual keys held
    static readonly HashSet<(ushort Scan, bool Ext)> _scansDown = new();
    static readonly HashSet<MouseButton> _buttonsDown = new();

    /// <summary>
    /// Gets every path a performance uses ready (compiled, its Windows entry points found) without sending anything,
    /// so that the first key of a combo is not a few milliseconds late.
    /// </summary>
    public static void Warm()
    {
        lock (_gate)
        {
            _scansDown.Add((0, false)); _scansDown.Remove((0, false));
            _keysDown.Add(0); _keysDown.Remove(0);
            _buttonsDown.Add(MouseButton.Middle); _buttonsDown.Remove(MouseButton.Middle);
        }
        var none = new INPUT { type = INPUT_KEYBOARD };
        SendInput(0, &none, sizeof(INPUT));
        foreach (string name in new[] { nameof(Send), nameof(Scan), nameof(Key), nameof(Button), nameof(MoveRelative), nameof(Wheel) })
            foreach (var m in typeof(InputOut).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                if (m.Name == name) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle);
        MapVirtualKeyW(0x41, 0);
    }

    static bool Send(INPUT input)
    {
        if (Sink is { } sink) { sink(input); return true; }
        Win32.BeforeOurInput();
        return SendInput(1, &input, sizeof(INPUT)) == 1;
    }

    // ------------------------------------------------------------ the mouse

    /// <summary>When he last moved or pressed the mouse himself (<see cref="Environment.TickCount64"/>): the island lets his clicks through it.</summary>
    public static long LastMouse;
    static int _aimX = int.MinValue, _aimY;
    static long _aimAt;

    /// <summary>He put the pointer on (about) this pixel a moment ago: a move seen there is his own, not a hand on the mouse.</summary>
    public static bool AimedAt(int x, int y) =>
        _aimX != int.MinValue && Math.Abs(x - _aimX) <= 2 && Math.Abs(y - _aimY) <= 2 && Environment.TickCount64 - Volatile.Read(ref _aimAt) < 400;

    /// <summary>Puts the pointer exactly on a screen pixel.</summary>
    public static void Jump(int x, int y)
    {
        var v = VirtualScreen();
        x = Math.Clamp(x, v.Left, v.Right - 1); y = Math.Clamp(y, v.Top, v.Bottom - 1);
        _aimX = x; _aimY = y; Volatile.Write(ref _aimAt, Environment.TickCount64);
        Volatile.Write(ref LastMouse, Environment.TickCount64);
        var input = new INPUT { type = INPUT_MOUSE };
        input.mi.dx = (int)Math.Round((x - v.Left) * 65535.0 / Math.Max(1, v.W - 1));
        input.mi.dy = (int)Math.Round((y - v.Top) * 65535.0 / Math.Max(1, v.H - 1));
        input.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
        input.mi.dwExtraInfo = Tag;
        Send(input);
        // (the 0..65535 grid can land one pixel off on a wide desktop: say exactly where)
        if (Sink == null && GetCursorPos(out var at) && (at.X != x || at.Y != y)) SetCursorPos(x, y);
    }

    /// <summary>
    /// Moves the pointer there the way a hand does: an eased glide along a slight curve (apps that react to hovering see
    /// every position on the way). <paramref name="ms"/> 0 jumps; negative picks a time from the distance.
    /// </summary>
    public static void MoveTo(int x, int y, int ms = -1, CancellationToken ct = default)
    {
        GetCursorPos(out var from);
        double dist = Math.Sqrt(Math.Pow(x - from.X, 2) + Math.Pow(y - from.Y, 2));
        if (ms < 0) ms = (int)Math.Clamp(70 + dist * 0.22, 80, 340);
        if (ms == 0 || dist < 3 || Sink != null) { Jump(x, y); return; }
        // the curve leans to one side of the straight line, a little
        double bend = Math.Min(60, dist * 0.12) * ((x - from.X) * (y - from.Y) >= 0 ? 1 : -1);
        double nx = -(y - from.Y) / dist, ny = (x - from.X) / dist;
        var sw = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            double u = Math.Min(1, sw.Elapsed.TotalMilliseconds / ms);
            double e = u * u * u * (10 + u * (-15 + 6 * u));               // minimum jerk
            double arc = Math.Sin(Math.PI * e) * bend;
            Jump((int)Math.Round(from.X + (x - from.X) * e + nx * arc), (int)Math.Round(from.Y + (y - from.Y) * e + ny * arc));
            if (u >= 1) break;
            Thread.Sleep(7);
        }
        Jump(x, y);
    }

    /// <summary>Moves the mouse by a number of counts, as a game reads it (no pointer position involved).</summary>
    public static void MoveRelative(int dx, int dy)
    {
        var input = new INPUT { type = INPUT_MOUSE };
        input.mi.dx = dx; input.mi.dy = dy; input.mi.dwFlags = MOUSEEVENTF_MOVE; input.mi.dwExtraInfo = Tag;
        Send(input);
    }

    public static void Button(MouseButton b, bool down)
    {
        var input = new INPUT { type = INPUT_MOUSE };
        input.mi.dwFlags = b switch
        {
            MouseButton.Right => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            MouseButton.Middle => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
            _ => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
        };
        input.mi.dwExtraInfo = Tag;
        lock (_gate) { if (down) _buttonsDown.Add(b); else _buttonsDown.Remove(b); }
        Send(input);
    }

    /// <summary>Goes to the point and clicks (<paramref name="count"/> 2 = a double click).</summary>
    public static void Click(int x, int y, MouseButton b = MouseButton.Left, int count = 1, int moveMs = -1, CancellationToken ct = default)
    {
        MoveTo(x, y, moveMs, ct);
        Pause(40, ct);                                                   // (a hover state gets a moment to show, as it does under a hand)
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            Button(b, true);
            Pause(45, CancellationToken.None);                           // (a press is never cut short: the button always comes up)
            Button(b, false);
            if (i + 1 < count) Pause(70, CancellationToken.None);
        }
    }

    public static void Drag(int x0, int y0, int x1, int y1, MouseButton b = MouseButton.Left, int ms = 420, CancellationToken ct = default)
    {
        MoveTo(x0, y0, -1, ct);
        Pause(60, ct);
        Button(b, true);
        try
        {
            Pause(90, ct);
            // a few pixels first: many apps only start a drag once the pointer has really moved
            MoveTo(x0 + Math.Sign(x1 - x0) * 6, y0 + Math.Sign(y1 - y0) * 6, 60, ct);
            MoveTo(x1, y1, ms, ct);
            Pause(90, ct);
        }
        finally { Button(b, false); }
    }

    /// <summary>Turns the wheel: positive is away from you (up), one notch is one click of the wheel.</summary>
    public static void Wheel(double notches, bool horizontal = false)
    {
        var input = new INPUT { type = INPUT_MOUSE };
        input.mi.mouseData = unchecked((uint)(int)Math.Round(notches * 120));
        input.mi.dwFlags = horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL;
        input.mi.dwExtraInfo = Tag;
        Send(input);
    }

    // ------------------------------------------------------------ the keyboard

    public const int VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B, VK_SPACE = 0x20,
        VK_END = 0x23, VK_HOME = 0x24, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_DELETE = 0x2E, VK_LWIN = 0x5B, VK_RWIN = 0x5C,
        VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5;

    /// <summary>Keys whose scan code needs the "extended" mark (the arrow block, the right-hand Ctrl and Alt, the Windows keys…).</summary>
    public static bool IsExtended(int vk) => vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or VK_RCONTROL or VK_RMENU;

    /// <summary>
    /// One key going down or up. <paramref name="hardware"/>: sent as the key's scan code, which is what games read
    /// (DirectInput, raw input); otherwise as a virtual key, which is what ordinary apps read.
    /// </summary>
    public static void Key(int vk, bool down, bool hardware = false)
    {
        ushort scan = (ushort)MapVirtualKeyW((uint)vk, 0 /* MAPVK_VK_TO_VSC */);
        bool ext = IsExtended(vk);
        if (hardware && scan != 0) { Scan(scan, ext, down); return; }
        var input = new INPUT { type = INPUT_KEYBOARD };
        input.ki.wVk = (ushort)vk; input.ki.wScan = scan;
        input.ki.dwFlags = (down ? 0 : KEYEVENTF_KEYUP) | (ext ? KEYEVENTF_EXTENDEDKEY : 0);
        input.ki.dwExtraInfo = Tag;
        lock (_gate) { if (down) _keysDown.Add(vk); else _keysDown.Remove(vk); }
        Send(input);
    }

    /// <summary>One key by its hardware scan code.</summary>
    public static void Scan(ushort scan, bool extended, bool down)
    {
        var input = new INPUT { type = INPUT_KEYBOARD };
        input.ki.wScan = scan;
        input.ki.dwFlags = KEYEVENTF_SCANCODE | (down ? 0 : KEYEVENTF_KEYUP) | (extended ? KEYEVENTF_EXTENDEDKEY : 0);
        input.ki.dwExtraInfo = Tag;
        lock (_gate) { if (down) _scansDown.Add((scan, extended)); else _scansDown.Remove((scan, extended)); }
        Send(input);
    }

    /// <summary>Press and let go.</summary>
    public static void Tap(int vk, bool hardware = false, int holdMs = 28)
    {
        Key(vk, true, hardware);
        Pause(holdMs, CancellationToken.None);
        Key(vk, false, hardware);
    }

    /// <summary>A shortcut: the modifiers go down in order, the key is tapped, the modifiers come up in reverse (Ctrl+Shift+S).</summary>
    public static void Chord(IReadOnlyList<int> modifiers, int vk, bool hardware = false)
    {
        try
        {
            foreach (int m in modifiers) { Key(m, true, hardware); Pause(12, CancellationToken.None); }
            Tap(vk, hardware);
        }
        finally { for (int i = modifiers.Count - 1; i >= 0; i--) { Key(modifiers[i], false, hardware); Pause(8, CancellationToken.None); } }
    }

    /// <summary>
    /// Types text into whatever has the keyboard, any language, whatever the keyboard layout (each character is sent as
    /// itself, not as a key). Enter and Tab are sent as their keys.
    /// </summary>
    public static void Text(string text, int perCharMs = 6, CancellationToken ct = default)
    {
        foreach (char ch in text)
        {
            ct.ThrowIfCancellationRequested();
            if (ch == '\r') continue;
            if (ch == '\n') { Tap(VK_RETURN); }
            else if (ch == '\t') { Tap(VK_TAB); }
            else
            {
                var input = new INPUT { type = INPUT_KEYBOARD };
                input.ki.wScan = ch; input.ki.dwFlags = KEYEVENTF_UNICODE; input.ki.dwExtraInfo = Tag;
                Send(input);
                input.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
                Send(input);
            }
            if (perCharMs > 0) Pause(perCharMs, CancellationToken.None);
        }
    }

    /// <summary>The same text as real key presses (for games and the few apps that ignore typed characters). Only what the keyboard layout can type.</summary>
    public static void TextAsKeys(string text, bool hardware = true, int perCharMs = 18, CancellationToken ct = default)
    {
        foreach (char ch in text)
        {
            ct.ThrowIfCancellationRequested();
            if (ch == '\r') continue;
            if (ch == '\n') { Tap(VK_RETURN, hardware); continue; }
            short k = VkKeyScanW(ch);
            if (k == -1) continue;
            int vk = k & 0xFF, shift = (k >> 8) & 0xFF;
            var mods = new List<int>();
            if ((shift & 1) != 0) mods.Add(VK_SHIFT);
            if ((shift & 2) != 0) mods.Add(VK_CONTROL);
            if ((shift & 4) != 0) mods.Add(VK_MENU);
            Chord(mods, vk, hardware);
            if (perCharMs > 0) Pause(perCharMs, CancellationToken.None);
        }
    }

    /// <summary>Lets go of every key and button he is holding. Safe to call at any time, from any thread.</summary>
    public static void ReleaseAll()
    {
        int[] keys; (ushort, bool)[] scans; MouseButton[] buttons;
        lock (_gate) { keys = [.. _keysDown]; scans = [.. _scansDown]; buttons = [.. _buttonsDown]; }
        foreach (var b in buttons) Button(b, false);
        foreach (var (scan, ext) in scans) Scan(scan, ext, false);
        foreach (int vk in keys) Key(vk, false);
    }

    /// <summary>Anything still held by him.</summary>
    public static bool AnythingHeld { get { lock (_gate) return _keysDown.Count + _scansDown.Count + _buttonsDown.Count > 0; } }

    static void Pause(int ms, CancellationToken ct)
    {
        if (ms <= 0 || Sink != null) return;
        if (ct.CanBeCanceled) { if (ct.WaitHandle.WaitOne(ms)) ct.ThrowIfCancellationRequested(); }
        else Thread.Sleep(ms);
    }

    // ------------------------------------------------------------ names of keys (for the skill file and for showing a step)

    static readonly (int Vk, string Name)[] Named =
    [
        (VK_BACK, "Backspace"), (VK_TAB, "Tab"), (VK_RETURN, "Enter"), (VK_ESCAPE, "Esc"), (VK_SPACE, "Space"), (0x21, "PageUp"), (0x22, "PageDown"),
        (VK_END, "End"), (VK_HOME, "Home"), (VK_LEFT, "Left"), (VK_UP, "Up"), (VK_RIGHT, "Right"), (VK_DOWN, "Down"), (0x2C, "PrintScreen"), (0x2D, "Insert"),
        (VK_DELETE, "Delete"), (VK_SHIFT, "Shift"), (VK_CONTROL, "Ctrl"), (VK_MENU, "Alt"), (VK_LWIN, "Win"), (VK_RWIN, "Win"), (0x5D, "Menu"),
        (VK_LSHIFT, "Shift"), (VK_RSHIFT, "Shift"), (VK_LCONTROL, "Ctrl"), (VK_RCONTROL, "Ctrl"), (VK_LMENU, "Alt"), (VK_RMENU, "Alt"),
        (0x14, "CapsLock"), (0x90, "NumLock"), (0x91, "ScrollLock"), (0x13, "Pause"),
        (0xBA, ";"), (0xBB, "="), (0xBC, ","), (0xBD, "-"), (0xBE, "."), (0xBF, "/"), (0xC0, "`"), (0xDB, "["), (0xDC, "\\"), (0xDD, "]"), (0xDE, "'"),
        (0x6A, "Num*"), (0x6B, "Num+"), (0x6D, "Num-"), (0x6E, "Num."), (0x6F, "Num/"),
    ];

    public static string KeyName(int vk)
    {
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        if (vk is >= 0x60 and <= 0x69) return "Num" + (vk - 0x60);
        foreach (var (v, name) in Named) if (v == vk) return name;
        return "VK" + vk.ToString("X2");
    }

    public static int KeyFromName(string name)
    {
        name = name.Trim();
        if (name.Length == 1 && char.ToUpperInvariant(name[0]) is var c && (c is >= '0' and <= '9' or >= 'A' and <= 'Z')) return c;
        if (name.Length is 2 or 3 && (name[0] is 'F' or 'f') && int.TryParse(name[1..], out int f) && f is >= 1 and <= 24) return 0x6F + f;
        if (name.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && name.Length == 4 && char.IsDigit(name[3])) return 0x60 + (name[3] - '0');
        if (name.StartsWith("VK", StringComparison.OrdinalIgnoreCase) && int.TryParse(name[2..], System.Globalization.NumberStyles.HexNumber, null, out int raw)) return raw;
        foreach (var (v, n) in Named) if (n.Equals(name, StringComparison.OrdinalIgnoreCase)) return v;
        return name.ToLowerInvariant() switch { "control" => VK_CONTROL, "return" => VK_RETURN, "escape" => VK_ESCAPE, "del" => VK_DELETE, "windows" or "cmd" or "super" => VK_LWIN, "pgup" => 0x21, "pgdn" => 0x22, _ => 0 };
    }

    public static bool IsModifier(int vk) => vk is VK_SHIFT or VK_CONTROL or VK_MENU or VK_LWIN or VK_RWIN or VK_LSHIFT or VK_RSHIFT or VK_LCONTROL or VK_RCONTROL or VK_LMENU or VK_RMENU;

    /// <summary>Left and right variants as the one key they are for a shortcut.</summary>
    public static int Plain(int vk) => vk switch { VK_LSHIFT or VK_RSHIFT => VK_SHIFT, VK_LCONTROL or VK_RCONTROL => VK_CONTROL, VK_LMENU or VK_RMENU => VK_MENU, VK_RWIN => VK_LWIN, _ => vk };
}
