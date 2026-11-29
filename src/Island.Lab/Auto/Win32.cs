using System.Runtime.InteropServices;
using System.Text;

namespace Island.Lab.Auto;

/// <summary>The Windows calls only the automation uses (input, hooks, windows, capture). See docs/show-bloub-once.md.</summary>
public static unsafe class Win32
{
    /// <summary>Every input Bloub sends carries this, so his own clicks are never taken for yours ("BLOU").</summary>
    public const nuint Tag = 0x424C4F55;

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int W => Right - Left;
        public readonly int H => Bottom - Top;
        public readonly bool Empty => Right <= Left || Bottom <= Top;
        public readonly bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
        public override readonly string ToString() => $"{Left},{Top} {W}x{H}";
    }

    // ---------------------------------------------------------------- sending input

    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_MOVE = 0x1, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, MOUSEEVENTF_RIGHTDOWN = 0x8, MOUSEEVENTF_RIGHTUP = 0x10,
        MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40, MOUSEEVENTF_XDOWN = 0x80, MOUSEEVENTF_XUP = 0x100, MOUSEEVENTF_WHEEL = 0x800,
        MOUSEEVENTF_HWHEEL = 0x1000, MOUSEEVENTF_VIRTUALDESK = 0x4000, MOUSEEVENTF_ABSOLUTE = 0x8000;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_UNICODE = 0x4, KEYEVENTF_SCANCODE = 0x8;

    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [DllImport("user32", SetLastError = true)] public static extern uint SendInput(uint count, INPUT* inputs, int size);
    [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] public static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32")] public static extern short VkKeyScanW(char ch);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] public static extern int GetSystemMetrics(int index);
    [DllImport("user32")] public static extern uint GetDoubleClickTime();

    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [DllImport("user32")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("kernel32")] public static extern uint GetTickCount();

    static uint _userInput, _ourInput;
    static bool _haveUser, _haveOurs;
    static bool Ours(uint t) => _haveOurs && unchecked((int)(t - _ourInput)) is >= -40 and <= 80;

    /// <summary>
    /// He is about to send a key or a move himself. To Windows that is input like any other, so what it last saw
    /// from you is written down first: his own work must not look like you being at the PC.
    /// </summary>
    public static void BeforeOurInput()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        if (!GetLastInputInfo(ref li)) return;
        if (!Ours(li.dwTime)) { _userInput = li.dwTime; _haveUser = true; }
        _ourInput = GetTickCount(); _haveOurs = true;
    }

    /// <summary>Seconds since you last touched the mouse or keyboard (what he sends himself does not count).</summary>
    public static double IdleSeconds()
    {
        var li = new LASTINPUTINFO { cbSize = 8 };
        if (!GetLastInputInfo(ref li)) return 0;
        uint last = li.dwTime;
        if (_haveUser && Ours(last)) last = _userInput;
        return unchecked(GetTickCount() - last) / 1000.0;
    }

    // ---------------------------------------------------------------- listening (low-level hooks, raw input)

    public const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    public const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205,
        WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A, WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C, WM_MOUSEHWHEEL = 0x20E,
        WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_INPUT = 0xFF, WM_QUIT = 0x12, WM_CLOSE = 0x10,
        WM_COMMAND = 0x111, WM_SETTEXT = 0xC, WM_GETTEXT = 0xD, WM_GETTEXTLENGTH = 0xE, WM_NULL = 0, WM_DESTROY = 0x2, WM_PAINT = 0xF,
        WM_ERASEBKGND = 0x14, WM_CTLCOLORSTATIC = 0x138, WM_TIMER = 0x113, WM_SETFONT = 0x30, WM_ACTIVATE = 0x6, WM_APP = 0x8000;
    public const uint LLMHF_INJECTED = 0x1, LLKHF_EXTENDED = 0x1, LLKHF_INJECTED = 0x10, LLKHF_UP = 0x80;

    [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public nuint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; }

    public delegate nint HookProc(int code, nint wParam, nint lParam);
    [DllImport("user32", SetLastError = true)] public static extern nint SetWindowsHookExW(int id, nint proc, nint module, uint thread);
    [DllImport("user32")] public static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] public static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32")] public static extern int GetMessageW(out MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32")] public static extern bool PeekMessageW(out MSG msg, nint hwnd, uint min, uint max, uint remove);
    [DllImport("user32")] public static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32")] public static extern nint DispatchMessageW(ref MSG msg);
    [DllImport("user32")] public static extern bool PostThreadMessageW(uint thread, uint msg, nint wParam, nint lParam);
    [DllImport("user32")] public static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, string lParam);
    [DllImport("user32", SetLastError = true)] public static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint ms, out nint result);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string? name);

    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public nint hwndTarget; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTHEADER { public uint dwType, dwSize; public nint hDevice, wParam; }
    [StructLayout(LayoutKind.Sequential)] public struct RAWMOUSE { public ushort usFlags, pad; public ushort usButtonFlags, usButtonData; public uint ulRawButtons; public int lLastX, lLastY; public uint ulExtraInformation; }
    [DllImport("user32", SetLastError = true)] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, uint size);
    [DllImport("user32")] public static extern uint GetRawInputData(nint raw, uint command, void* data, ref uint size, uint headerSize);

    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public uint cbSize, flags; public nint hCursor; public POINT pt; }
    [DllImport("user32")] public static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32")] public static extern bool GetClipCursor(out RECT r);

    // ---------------------------------------------------------------- windows

    public delegate bool EnumProc(nint hwnd, nint lParam);
    [DllImport("user32")] public static extern bool EnumWindows(nint proc, nint lParam);
    [DllImport("user32")] public static extern bool EnumChildWindows(nint parent, nint proc, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint hwnd, char* buf, int max);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint hwnd, char* buf, int max);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] public static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] public static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] public static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] public static extern bool IsZoomed(nint hwnd);
    [DllImport("user32")] public static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32")] public static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32")] public static extern bool ShowWindowAsync(nint hwnd, int cmd);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] public static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32")] public static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32")] public static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32")] public static extern nint GetParent(nint hwnd);
    [DllImport("user32")] public static extern nint WindowFromPoint(POINT p);
    [DllImport("user32")] public static extern nint ChildWindowFromPointEx(nint parent, POINT p, uint flags);
    [DllImport("user32")] public static extern bool GetWindowRect(nint hwnd, out RECT r);
    [DllImport("user32")] public static extern bool GetClientRect(nint hwnd, out RECT r);
    [DllImport("user32")] public static extern bool ClientToScreen(nint hwnd, ref POINT p);
    [DllImport("user32")] public static extern bool ScreenToClient(nint hwnd, ref POINT p);
    [DllImport("user32")] public static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32")] public static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32")] public static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] public static extern bool MoveWindow(nint hwnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32")] public static extern nint SetFocus(nint hwnd);
    [DllImport("user32")] public static extern nint GetFocus();
    [DllImport("user32")] public static extern bool EnableWindow(nint hwnd, bool on);
    [DllImport("user32")] public static extern bool DestroyWindow(nint hwnd);
    [DllImport("kernel32")] public static extern nint GetCurrentThread();
    [DllImport("kernel32")] public static extern int GetThreadPriority(nint thread);
    [DllImport("kernel32")] public static extern bool SetThreadPriority(nint thread, int priority);
    public const int THREAD_PRIORITY_TIME_CRITICAL = 15;
    [DllImport("user32")] public static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
    [DllImport("user32")] public static extern bool UpdateWindow(nint hwnd);
    [DllImport("user32")] public static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport("user32")] public static extern int GetDlgCtrlID(nint hwnd);
    [DllImport("user32")] public static extern nint GetDlgItem(nint hwnd, int id);
    [DllImport("user32")] public static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("user32")] public static extern nint MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32")] public static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32")] public static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    [DllImport("user32")] public static extern nuint SetTimer(nint hwnd, nuint id, uint ms, nint proc);
    [DllImport("user32")] public static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport("user32")] public static extern void PostQuitMessage(int code);
    [DllImport("user32")] public static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowExW(int exStyle, string className, string? title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    public delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential)]
    public struct WNDCLASSEXW
    {
        public uint cbSize, style; public nint lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground, lpszMenuName, lpszClassName, hIconSm;
    }
    [DllImport("user32")] public static extern nint LoadCursorW(nint inst, nint id);
    [DllImport("user32")] public static extern nint BeginPaint(nint hwnd, out PAINTSTRUCT ps);
    [DllImport("user32")] public static extern bool EndPaint(nint hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32")] public static extern int FillRect(nint dc, ref RECT r, nint brush);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int DrawTextW(nint dc, string text, int count, ref RECT r, uint format);
    [DllImport("user32")] public static extern bool RegisterHotKey(nint hwnd, int id, uint mods, uint vk);
    [DllImport("user32")] public static extern bool UnregisterHotKey(nint hwnd, int id);

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT { public nint hdc; public int fErase; public RECT rcPaint; public int fRestore, fIncUpdate; public fixed byte rgbReserved[32]; }

    public const int GWL_STYLE = -16, GWL_EXSTYLE = -20, GWLP_HWNDPARENT = -8;
    public const long WS_VISIBLE = 0x10000000, WS_DISABLED = 0x08000000, WS_POPUP = 0x80000000, WS_CHILD = 0x40000000, WS_CAPTION = 0x00C00000,
        WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_TABSTOP = 0x00010000, WS_BORDER = 0x00800000, WS_SYSMENU = 0x00080000, WS_CLIPCHILDREN = 0x02000000,
        WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000,
        WS_EX_DLGMODALFRAME = 0x1, WS_EX_APPWINDOW = 0x40000;
    public const uint GA_ROOT = 2, GA_ROOTOWNER = 3, GW_OWNER = 4, GW_ENABLEDPOPUP = 6;
    public const int SW_HIDE = 0, SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWNOACTIVATE = 4, SW_SHOW = 5, SW_MINIMIZE = 6, SW_RESTORE = 9;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
    public const uint SMTO_ABORTIFHUNG = 0x2;

    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint hwnd, uint attr, void* value, uint size);
    public const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;

    public static string Title(nint hwnd)
    {
        char* buf = stackalloc char[512];
        int n = GetWindowTextW(hwnd, buf, 512);
        return n > 0 ? new string(buf, 0, n) : "";
    }

    public static string ClassOf(nint hwnd)
    {
        char* buf = stackalloc char[256];
        int n = GetClassNameW(hwnd, buf, 256);
        return n > 0 ? new string(buf, 0, n) : "";
    }

    public static uint PidOf(nint hwnd) { GetWindowThreadProcessId(hwnd, out uint pid); return pid; }

    /// <summary>The window's visible frame in screen pixels (without the invisible resize border Windows 10 adds).</summary>
    public static RECT FrameRect(nint hwnd)
    {
        RECT r;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, &r, 16) == 0 && !r.Empty) return r;
        GetWindowRect(hwnd, out r);
        return r;
    }

    /// <summary>The client area in screen pixels.</summary>
    public static RECT ClientOnScreen(nint hwnd)
    {
        GetClientRect(hwnd, out var c);
        var p = new POINT(0, 0);
        ClientToScreen(hwnd, ref p);
        return new RECT { Left = p.X, Top = p.Y, Right = p.X + c.Right, Bottom = p.Y + c.Bottom };
    }

    public static bool Cloaked(nint hwnd)
    {
        int v = 0;
        return DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, &v, 4) == 0 && v != 0;
    }

    public static nint Root(nint hwnd) => hwnd == 0 ? 0 : GetAncestor(hwnd, GA_ROOT) is var r && r != 0 ? r : hwnd;

    // ---------------------------------------------------------------- processes

    [DllImport("kernel32", SetLastError = true)] public static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32", SetLastError = true)] public static extern bool CloseHandle(nint h);
    [DllImport("advapi32", SetLastError = true)] static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32", SetLastError = true)] static extern bool GetTokenInformation(nint token, int cls, nint info, int len, out int needed);
    [DllImport("advapi32")] static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32")] static extern nint GetSidSubAuthority(nint sid, uint n);

    /// <summary>
    /// How much Windows trusts a program: 0x2000 an ordinary one, 0x3000 one that runs "as administrator", 0x4000 the
    /// system's own. -1 when Windows will not say (a protected program).
    /// </summary>
    public static int IntegrityOf(uint pid)
    {
        nint p = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (p == 0) return -1;
        try
        {
            if (!OpenProcessToken(p, 0x0008 /* TOKEN_QUERY */, out nint tok)) return -1;
            try
            {
                GetTokenInformation(tok, 25 /* TokenIntegrityLevel */, 0, 0, out int need);
                if (need <= 0 || need > 4096) return -1;
                nint buf = Marshal.AllocHGlobal(need);
                try
                {
                    if (!GetTokenInformation(tok, 25, buf, need, out _)) return -1;
                    nint sid = Marshal.ReadIntPtr(buf);                       // TOKEN_MANDATORY_LABEL.Label.Sid
                    int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    return count > 0 ? Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1))) : -1;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(p); }
    }

    static int _myIntegrity = -2;
    public static int MyIntegrity => _myIntegrity != -2 ? _myIntegrity : _myIntegrity = IntegrityOf((uint)Environment.ProcessId);

    /// <summary>
    /// The program is trusted more than we are (it runs as administrator, we do not). Windows then drops, without a
    /// word, every click and key we send it, will not let us press its buttons, and does not show us what you do in
    /// it. Nothing gets around that except running the island as administrator too. (Not known: false.)
    /// </summary>
    public static bool AboveUs(uint pid)
    {
        int theirs = IntegrityOf(pid), mine = MyIntegrity;
        return theirs > 0 && mine > 0 && theirs > mine;
    }
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageNameW(nint process, uint flags, char* name, ref uint size);

    static readonly Dictionary<uint, (string Path, long At)> _exeCache = new();

    /// <summary>The full path of a process's exe ("" when Windows will not say, e.g. an elevated process).</summary>
    public static string ExeOf(uint pid)
    {
        if (pid == 0) return "";
        long now = Environment.TickCount64;
        lock (_exeCache) if (_exeCache.TryGetValue(pid, out var hit) && now - hit.At < 5000) return hit.Path;
        string path = "";
        nint h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h != 0)
        {
            try
            {
                char* buf = stackalloc char[1024];
                uint n = 1024;
                if (QueryFullProcessImageNameW(h, 0, buf, ref n)) path = new string(buf, 0, (int)n);
            }
            finally { CloseHandle(h); }
        }
        lock (_exeCache) { if (_exeCache.Count > 256) _exeCache.Clear(); _exeCache[pid] = (path, now); }
        return path;
    }

    // ---------------------------------------------------------------- capture (GDI)

    [DllImport("user32")] public static extern nint GetDC(nint hwnd);
    [DllImport("user32")] public static extern nint GetWindowDC(nint hwnd);
    [DllImport("user32")] public static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32")] public static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] public static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] public static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] public static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [DllImport("gdi32")] public static extern bool StretchBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32")] public static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32")] public static extern nint CreateDIBSection(nint dc, ref BITMAPINFOHEADER bmi, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] public static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32")] public static extern nint GetStockObject(int id);
    [DllImport("gdi32")] public static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32")] public static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32")] public static extern uint SetBkColor(nint dc, uint color);
    [DllImport("gdi32", CharSet = CharSet.Unicode)]
    public static extern nint CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint outPrec, uint clipPrec, uint quality, uint pitch, string face);
    public const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    // ---------------------------------------------------------------- the session (lock screen, the secure desktop) and power

    [DllImport("user32", SetLastError = true)] public static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32")] public static extern bool CloseDesktop(nint desktop);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool GetUserObjectInformationW(nint obj, int index, char* info, uint length, out uint needed);
    [DllImport("kernel32")] public static extern uint SetThreadExecutionState(uint flags);
    public const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
    /// <summary>Asks Windows for a finer clock (1 ms instead of ~16) while exact timing matters; always paired with <see cref="timeEndPeriod"/>.</summary>
    [DllImport("winmm")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] public static extern uint timeEndPeriod(uint ms);

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32")] static extern bool SetWaitableTimer(nint timer, ref long due, int period, nint routine, nint arg, bool resume);
    [DllImport("kernel32")] static extern uint WaitForMultipleObjects(uint count, nint* handles, bool all, uint ms);

    /// <summary>
    /// A wait that ends when it should, to about half a millisecond, whatever Windows' clock tick is (the ordinary
    /// sleep can be 16 ms late). Used where his timing is the whole point: replaying a performance in a game.
    /// </summary>
    public sealed class FineTimer : IDisposable
    {
        nint _h = CreateWaitableTimerExW(0, null, 0x2 /* high resolution */, 0x1F0003);

        /// <summary>Waits that long, or until <paramref name="cancel"/> is set (then true).</summary>
        public bool Wait(double seconds, WaitHandle cancel)
        {
            if (seconds <= 0) return cancel.WaitOne(0);
            if (_h == 0) return cancel.WaitOne((int)Math.Max(1, seconds * 1000));        // (before Windows 10 1803)
            long due = -(long)(seconds * 10_000_000);
            if (!SetWaitableTimer(_h, ref due, 0, 0, 0, false)) return cancel.WaitOne((int)Math.Max(1, seconds * 1000));
            nint* handles = stackalloc nint[2];
            handles[0] = _h; handles[1] = cancel.SafeWaitHandle.DangerousGetHandle();
            return WaitForMultipleObjects(2, handles, false, 0xFFFFFFFF) == 1;
        }

        public void Dispose() { if (_h != 0) { CloseHandle(_h); _h = 0; } }
    }

    /// <summary>
    /// True while input goes to our desktop. False on the lock screen and while Windows' own "Do you want to allow…"
    /// prompt is up: nothing can be sent or seen there, by design.
    /// </summary>
    public static bool DesktopReachable()
    {
        nint d = OpenInputDesktop(0, false, 0x0001 /* DESKTOP_READOBJECTS */);
        if (d == 0) return false;
        try
        {
            char* name = stackalloc char[64];
            if (!GetUserObjectInformationW(d, 2 /* UOI_NAME */, name, 128, out _)) return true;
            return new string(name).Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally { CloseDesktop(d); }
    }

    /// <summary>The whole desktop across every monitor, in screen pixels.</summary>
    public static RECT VirtualScreen()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79);
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    // ---------------------------------------------------------------- keyboard layout, monitors, the clipboard

    [DllImport("user32")] public static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32")] public static extern short GetKeyState(int vk);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int ToUnicodeEx(uint vk, uint scan, byte* state, char* buf, int size, uint flags, nint layout);

    [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32")] public static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);

    /// <summary>The monitor a point is on, in screen pixels.</summary>
    public static RECT MonitorAt(int x, int y)
    {
        var mi = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        nint m = MonitorFromPoint(new POINT(x, y), 2 /* nearest */);
        return m != 0 && GetMonitorInfoW(m, ref mi) ? mi.rcMonitor : VirtualScreen();
    }

    /// <summary>The window fills its whole monitor (a game, a video, a presentation).</summary>
    public static bool Fullscreen(nint hwnd)
    {
        if (hwnd == 0 || !GetWindowRect(hwnd, out var r)) return false;
        var m = MonitorAt(r.Left + r.W / 2, r.Top + r.H / 2);
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    [DllImport("user32", SetLastError = true)] static extern bool OpenClipboard(nint owner);
    [DllImport("user32")] static extern bool CloseClipboard();
    [DllImport("user32")] static extern bool EmptyClipboard();
    [DllImport("user32")] static extern nint GetClipboardData(uint format);
    [DllImport("user32")] static extern nint SetClipboardData(uint format, nint data);
    [DllImport("kernel32")] static extern nint GlobalLock(nint mem);
    [DllImport("kernel32")] static extern bool GlobalUnlock(nint mem);
    [DllImport("kernel32")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32")] static extern nuint GlobalSize(nint mem);

    /// <summary>The text on the clipboard, or null (nothing there, not text, or another app is holding it).</summary>
    public static string? ClipboardText()
    {
        for (int i = 0; i < 6; i++)
        {
            if (OpenClipboard(0))
            {
                try
                {
                    nint h = GetClipboardData(13 /* CF_UNICODETEXT */);
                    if (h == 0) return null;
                    nint p = GlobalLock(h);
                    if (p == 0) return null;
                    try { int max = (int)(GlobalSize(h) / 2); var s = new string((char*)p, 0, max); int z = s.IndexOf('\0'); return z >= 0 ? s[..z] : s; }
                    finally { GlobalUnlock(h); }
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(15);
        }
        return null;
    }

    public static bool SetClipboardText(string text)
    {
        for (int i = 0; i < 6; i++)
        {
            if (OpenClipboard(0))
            {
                try
                {
                    EmptyClipboard();
                    nint mem = GlobalAlloc(0x2 /* GMEM_MOVEABLE */, (nuint)((text.Length + 1) * 2));
                    if (mem == 0) return false;
                    nint p = GlobalLock(mem);
                    fixed (char* src = text) Buffer.MemoryCopy(src, (void*)p, (text.Length + 1) * 2, text.Length * 2);
                    ((char*)p)[text.Length] = '\0';
                    GlobalUnlock(mem);
                    return SetClipboardData(13, mem) != 0;
                }
                finally { CloseClipboard(); }
            }
            Thread.Sleep(15);
        }
        return false;
    }

    public static string Utf8(byte* p, int n) => Encoding.UTF8.GetString(p, n);
}
