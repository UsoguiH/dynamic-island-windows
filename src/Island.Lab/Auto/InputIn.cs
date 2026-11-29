using System.Diagnostics;
using System.Runtime.InteropServices;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

public enum InKind { MouseDown, MouseUp, MouseMove, Wheel, KeyDown, KeyUp, RawMove }

/// <summary>
/// One thing that happened on the mouse or keyboard. <see cref="T"/> is in <see cref="Stopwatch"/> ticks.
/// <see cref="Ours"/>: Bloub sent it himself; <see cref="Injected"/>: some program sent it (not a hand).
/// </summary>
public readonly record struct InEvent(InKind Kind, long T, int X, int Y, MouseButton Button, int Delta, int Vk, int Scan, bool Extended, bool Injected, bool Ours)
{
    public double Seconds => (double)T / Stopwatch.Frequency;
}

/// <summary>
/// Listens to the mouse and keyboard everywhere (low-level hooks on a thread of their own; raw mouse motion for games
/// that hide the pointer). Used while he is being taught, and during a run to notice that you took over.
/// Handlers run on the hook thread and must return at once: they only put the event in a queue.
/// </summary>
public sealed unsafe class InputIn : IDisposable
{
    public event Action<InEvent>? Event;

    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    readonly bool _raw;
    uint _threadId;
    nint _mouse, _keys, _sink;
    HookProc? _mouseProc, _keyProc;
    WndProc? _sinkProc;
    long _lastEvent;
    volatile bool _stop;

    /// <summary>Events seen so far (tests, and the check that the hooks are still alive).</summary>
    public long Count;

    /// <param name="rawMouse">Also listen to raw mouse motion (games that hide the pointer).</param>
    /// <param name="hooks">False: listens to nothing; only <see cref="Inject"/> raises events (tests).</param>
    public InputIn(bool rawMouse = false, bool hooks = true)
    {
        _raw = rawMouse;
        _thread = new Thread(Run) { IsBackground = true, Name = "auto-hooks", Priority = ThreadPriority.AboveNormal };
        if (!hooks) return;
        _thread.Start();
        _ready.Wait(3000);
    }

    /// <summary>Tests: an event as if it had come from the hooks.</summary>
    public void Inject(InEvent e) { Interlocked.Increment(ref Count); Event?.Invoke(e); }

    void Run()
    {
        _threadId = GetCurrentThreadId();
        _mouseProc = MouseHook; _keyProc = KeyHook;
        Install();
        if (_raw) StartRaw();
        nuint timer = SetTimer(0, 0, 2000, 0);
        _ready.Set();
        while (!_stop && GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.message == WM_TIMER) Heal();
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        KillTimer(0, timer);
        if (_mouse != 0) UnhookWindowsHookEx(_mouse);
        if (_keys != 0) UnhookWindowsHookEx(_keys);
        if (_sink != 0) DestroyWindow(_sink);
    }

    void Install()
    {
        nint mod = GetModuleHandleW(null);
        if (_mouse != 0) UnhookWindowsHookEx(_mouse);
        if (_keys != 0) UnhookWindowsHookEx(_keys);
        _mouse = SetWindowsHookExW(WH_MOUSE_LL, Marshal.GetFunctionPointerForDelegate(_mouseProc!), mod, 0);
        _keys = SetWindowsHookExW(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(_keyProc!), mod, 0);
        _lastEvent = Stopwatch.GetTimestamp();
        if (_mouse == 0 || _keys == 0) Diag.Log($"auto: hooks failed mouse={_mouse != 0} keys={_keys != 0} err={Marshal.GetLastWin32Error()}");
    }

    /// <summary>
    /// Windows silently drops a hook that once answered too slowly. If the mouse or keyboard is being used and nothing
    /// has reached us for a while, the hooks are put back.
    /// </summary>
    void Heal()
    {
        double quiet = (double)(Stopwatch.GetTimestamp() - _lastEvent) / Stopwatch.Frequency;
        if (quiet > 3 && IdleSeconds() < 1) { Diag.Log("auto: hooks were quiet while input arrived, reinstalling"); Install(); }
    }

    nint MouseHook(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var d = (MSLLHOOKSTRUCT*)lParam;
            uint m = (uint)wParam;
            bool injected = (d->flags & LLMHF_INJECTED) != 0, ours = d->dwExtraInfo == Tag;
            long t = Stopwatch.GetTimestamp();
            _lastEvent = t;
            InEvent? e = m switch
            {
                WM_MOUSEMOVE => new InEvent(InKind.MouseMove, t, d->pt.X, d->pt.Y, MouseButton.Left, 0, 0, 0, false, injected, ours),
                WM_LBUTTONDOWN => new InEvent(InKind.MouseDown, t, d->pt.X, d->pt.Y, MouseButton.Left, 0, 0, 0, false, injected, ours),
                WM_LBUTTONUP => new InEvent(InKind.MouseUp, t, d->pt.X, d->pt.Y, MouseButton.Left, 0, 0, 0, false, injected, ours),
                WM_RBUTTONDOWN => new InEvent(InKind.MouseDown, t, d->pt.X, d->pt.Y, MouseButton.Right, 0, 0, 0, false, injected, ours),
                WM_RBUTTONUP => new InEvent(InKind.MouseUp, t, d->pt.X, d->pt.Y, MouseButton.Right, 0, 0, 0, false, injected, ours),
                WM_MBUTTONDOWN => new InEvent(InKind.MouseDown, t, d->pt.X, d->pt.Y, MouseButton.Middle, 0, 0, 0, false, injected, ours),
                WM_MBUTTONUP => new InEvent(InKind.MouseUp, t, d->pt.X, d->pt.Y, MouseButton.Middle, 0, 0, 0, false, injected, ours),
                WM_MOUSEWHEEL => new InEvent(InKind.Wheel, t, d->pt.X, d->pt.Y, MouseButton.Left, (short)(d->mouseData >> 16), 0, 0, false, injected, ours),
                WM_MOUSEHWHEEL => new InEvent(InKind.Wheel, t, d->pt.X, d->pt.Y, MouseButton.Right, (short)(d->mouseData >> 16), 0, 0, false, injected, ours),
                _ => null,
            };
            if (e is { } ev) Raise(ev);
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    nint KeyHook(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var d = (KBDLLHOOKSTRUCT*)lParam;
            bool up = (d->flags & LLKHF_UP) != 0;
            long t = Stopwatch.GetTimestamp();
            _lastEvent = t;
            GetCursorPos(out var at);
            Raise(new InEvent(up ? InKind.KeyUp : InKind.KeyDown, t, at.X, at.Y, MouseButton.Left, 0, (int)d->vkCode, (int)d->scanCode,
                (d->flags & LLKHF_EXTENDED) != 0, (d->flags & LLKHF_INJECTED) != 0, d->dwExtraInfo == Tag));
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    void Raise(InEvent e)
    {
        Interlocked.Increment(ref Count);
        try { Event?.Invoke(e); } catch (Exception ex) { Diag.Log("auto: hook handler: " + ex.Message); }
    }

    // ---- raw mouse motion: in a game that hides the pointer, the pointer's position says nothing; the counts do

    void StartRaw()
    {
        _sinkProc = SinkProc;
        nint cls = Marshal.StringToHGlobalUni("IslandAutoRawSink");
        var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_sinkProc), hInstance = GetModuleHandleW(null), lpszClassName = cls };
        RegisterClassExW(ref wc);
        _sink = CreateWindowExW(0, "IslandAutoRawSink", "", 0, 0, 0, 0, 0, -3 /* HWND_MESSAGE */, 0, GetModuleHandleW(null), 0);
        if (_sink == 0) return;
        var dev = new RAWINPUTDEVICE { usUsagePage = 1, usUsage = 2 /* mouse */, dwFlags = 0x100 /* RIDEV_INPUTSINK */, hwndTarget = _sink };
        if (!RegisterRawInputDevices(&dev, 1, (uint)sizeof(RAWINPUTDEVICE))) Diag.Log("auto: raw mouse not available");
    }

    nint SinkProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_INPUT)
        {
            byte* buf = stackalloc byte[64];
            uint size = 64;
            if (GetRawInputData(lParam, 0x10000003 /* RID_INPUT */, buf, ref size, (uint)sizeof(RAWINPUTHEADER)) is > 0 and < 64)
            {
                var head = (RAWINPUTHEADER*)buf;
                if (head->dwType == 0)
                {
                    var m = (RAWMOUSE*)(buf + sizeof(RAWINPUTHEADER));
                    // (relative motion only; a tablet or a remote session reports absolute positions)
                    if ((m->usFlags & 1) == 0 && (m->lLastX != 0 || m->lLastY != 0))
                        Raise(new InEvent(InKind.RawMove, Stopwatch.GetTimestamp(), m->lLastX, m->lLastY, MouseButton.Left, 0, 0, 0, false, m->ulExtraInformation == (uint)Tag, m->ulExtraInformation == (uint)Tag));
                }
            }
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>A pointer is drawn on the screen (in a game: a menu or a message is up, not the world).</summary>
    public static bool PointerShown()
    {
        var ci = new CURSORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
        return !GetCursorInfo(ref ci) || (ci.flags & 1 /* CURSOR_SHOWING */) != 0 && ci.hCursor != 0;
    }

    /// <summary>The pointer is hidden or held inside a window: a game is reading the mouse as motion, not as a position.</summary>
    public static bool PointerCaptured()
    {
        // (a hidden pointer alone means little: Windows hides it while you type. Hidden in a full-screen window is a game.)
        var ci = new CURSORINFO { cbSize = (uint)sizeof(CURSORINFO) };
        if (GetCursorInfo(ref ci) && (ci.flags & 1 /* CURSOR_SHOWING */) == 0 && Fullscreen(GetForegroundWindow())) return true;
        if (GetClipCursor(out var clip))
        {
            var v = VirtualScreen();
            if (clip.W < v.W - 8 || clip.H < v.H - 8)
            {
                // (clipped to exactly one monitor is normal on some setups; clipped to less than a monitor is a game)
                return clip.W < GetSystemMetrics(0) - 8 || clip.H < GetSystemMetrics(1) - 8;
            }
        }
        return false;
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        if (_threadId != 0) PostThreadMessageW(_threadId, WM_QUIT, 0, 0);
        if (_thread.IsAlive) _thread.Join(1500);
    }
}
