using System.Diagnostics;
using System.Runtime.InteropServices;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>A top-level window as he sees it: which app, what it is called, where it is.</summary>
public sealed record WinInfo(nint Hwnd, string Title, string Class, string Exe, uint Pid, RECT Rect, bool Minimized, nint Owner)
{
    /// <summary>"chrome.exe"</summary>
    public string ExeName => Exe.Length > 0 ? Path.GetFileName(Exe).ToLowerInvariant() : "";
    public bool IsBrowser => Wins.IsBrowserExe(ExeName);
}

/// <summary>Finding, describing, raising and starting windows.</summary>
public static unsafe class Wins
{
    static readonly uint OwnPid = (uint)Environment.ProcessId;

    /// <summary>The window belongs to the island itself (he never records or presses those).</summary>
    public static bool Ours(nint hwnd) => hwnd != 0 && PidOf(hwnd) == OwnPid;

    /// <summary>
    /// The window class of a game engine (Unreal, Unity, SDL, GLFW, LWJGL, Source, CryEngine, GameMaker, Godot): a
    /// lesson in such a window is a lesson in a game even when it was all clicks (a daily reward, a menu), so that
    /// Claude reads it as one. No game is named here: these are the engines thousands of them are built on.
    /// </summary>
    public static bool GameClass(string cls) => cls is "UnrealWindow" or "UnityWndClass" or "SDL_app" or "GLFW30" or "LWJGL" or "Valve001" or "CryENGINE" or "YYGameMakerYY" or "Engine" or "SFML_Window";

    public static bool IsBrowserExe(string exeName) => exeName is "chrome.exe" or "msedge.exe" or "firefox.exe" or "brave.exe" or "opera.exe" or "vivaldi.exe" or "arc.exe" or "chromium.exe";

    public static WinInfo? Describe(nint hwnd)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return null;
        uint pid = PidOf(hwnd);
        string exe = ExeOf(pid), cls = ClassOf(hwnd);
        // a Store app's window belongs to a host process; the app itself is the window inside it
        if (cls == "ApplicationFrameWindow")
        {
            nint core = 0;
            EnumProc find = (child, _) => { if (ClassOf(child) == "Windows.UI.Core.CoreWindow" && PidOf(child) != pid) { core = child; return false; } return true; };
            EnumChildWindows(hwnd, Marshal.GetFunctionPointerForDelegate(find), 0);
            GC.KeepAlive(find);
            if (core != 0 && ExeOf(PidOf(core)) is { Length: > 0 } real) exe = real;
        }
        return new WinInfo(hwnd, Title(hwnd), cls, exe, pid, FrameRect(hwnd), IsIconic(hwnd), GetWindow(hwnd, GW_OWNER));
    }

    /// <summary>Every real window on the desktop, the front one first.</summary>
    public static List<WinInfo> All(bool withOurs = false)
    {
        var list = new List<nint>();
        EnumProc each = (h, _) => { list.Add(h); return true; };
        EnumWindows(Marshal.GetFunctionPointerForDelegate(each), 0);
        GC.KeepAlive(each);
        var res = new List<WinInfo>();
        foreach (nint h in list)
        {
            if (!IsWindowVisible(h) || Cloaked(h)) continue;
            if (!withOurs && Ours(h)) continue;
            long ex = GetWindowLongPtrW(h, GWL_EXSTYLE);
            GetWindowRect(h, out var r);
            if (r.W < 24 || r.H < 24) { if (!IsIconic(h)) continue; }
            string cls = ClassOf(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" && Title(h).Length == 0) continue;
            // (tool windows that never take the keyboard are overlays, tooltips and the like)
            if ((ex & WS_EX_TOOLWINDOW) != 0 && (ex & WS_EX_NOACTIVATE) != 0) continue;
            if (Describe(h) is { } w) res.Add(w);
        }
        return res;
    }

    /// <summary>The window a point of the screen belongs to (not one of the island's).</summary>
    public static WinInfo? At(int x, int y)
    {
        nint h = Root(WindowFromPoint(new POINT(x, y)));
        if (h != 0 && !Ours(h)) return Describe(h);
        // the island (or his stage) is over that point: the first real window under it
        foreach (var w in All()) if (!w.Minimized && w.Rect.Contains(x, y)) return w;
        return null;
    }

    public static WinInfo? Foreground() => Describe(Root(GetForegroundWindow()));

    /// <summary>The app answers its messages (false: it is frozen).</summary>
    public static bool Responding(nint hwnd, uint ms = 600)
    {
        if (!IsWindow(hwnd)) return false;
        if (IsHungAppWindow(hwnd)) return false;
        return SendMessageTimeoutW(hwnd, WM_NULL, 0, 0, SMTO_ABORTIFHUNG, ms, out _) != 0;
    }

    /// <summary>
    /// Brings a window to the front and gives it the keyboard. Windows only lets the app you are using do that, so he
    /// first becomes "the app that just received input" with an event that does nothing.
    /// </summary>
    public static bool Focus(nint hwnd, int waitMs = 1500)
    {
        if (hwnd == 0 || !IsWindow(hwnd)) return false;
        if (IsIconic(hwnd)) { ShowWindow(hwnd, SW_RESTORE); Thread.Sleep(120); }
        bool Front() => Root(GetForegroundWindow()) is var f && (f == hwnd || f != 0 && GetWindow(f, GW_OWNER) == hwnd && PidOf(f) == PidOf(hwnd));
        if (Front()) return true;
        var sw = Stopwatch.StartNew();
        for (int attempt = 0; sw.ElapsedMilliseconds < waitMs; attempt++)
        {
            if (InputOut.Sink == null)
            {
                var nothing = new INPUT { type = INPUT_MOUSE };
                nothing.mi.dwFlags = MOUSEEVENTF_MOVE; nothing.mi.dwExtraInfo = Tag;
                SendInput(1, &nothing, sizeof(INPUT));
            }
            uint me = GetCurrentThreadId(), fg = GetWindowThreadProcessId(GetForegroundWindow(), out _), target = GetWindowThreadProcessId(hwnd, out _);
            bool a1 = fg != 0 && fg != me && AttachThreadInput(me, fg, true), a2 = target != 0 && target != me && target != fg && AttachThreadInput(me, target, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (a1) AttachThreadInput(me, fg, false);
                if (a2) AttachThreadInput(me, target, false);
            }
            for (int i = 0; i < 12; i++) { if (Front()) return true; Thread.Sleep(20); }
            // last resort: a window that is shown again is put in front by Windows itself
            if (attempt == 1 && InputOut.Sink == null) { ShowWindow(hwnd, SW_MINIMIZE); Thread.Sleep(80); ShowWindow(hwnd, SW_RESTORE); Thread.Sleep(160); }
        }
        return Front();
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(nint process, ref uint length, char* id);

    /// <summary>A Store app's launch name ("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), or "" for an ordinary program.</summary>
    public static string AppIdOf(WinInfo w)
    {
        uint pid = w.Pid;
        if (w.Class == "ApplicationFrameWindow")
        {
            EnumProc find = (child, _) => { if (ClassOf(child) == "Windows.UI.Core.CoreWindow" && PidOf(child) != w.Pid) { pid = PidOf(child); return false; } return true; };
            EnumChildWindows(w.Hwnd, Marshal.GetFunctionPointerForDelegate(find), 0);
            GC.KeepAlive(find);
        }
        nint h = OpenProcess(0x1000, false, pid);
        if (h == 0) return "";
        try
        {
            char* buf = stackalloc char[256];
            uint n = 256;
            return GetApplicationUserModelId(h, ref n, buf) == 0 && n > 1 ? new string(buf, 0, (int)n - 1) : "";
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Starts an app: a Store app by its launch name, a site in the default browser, a program by its path. True when Windows took the request.</summary>
    public static bool Launch(string exe, string appId, string url)
    {
        try
        {
            // (never himself: starting the island again from a run would be a loop)
            if (exe.Length > 0 && Environment.ProcessPath is { } me && Path.GetFullPath(exe).Equals(Path.GetFullPath(me), StringComparison.OrdinalIgnoreCase)) return false;
            if (url.Length > 0 && IsBrowserExe(Path.GetFileName(exe).ToLowerInvariant()))
            {
                // in the browser it was taught in, when that one is still installed; else whatever opens links
                if (File.Exists(exe)) { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { url } })?.Dispose(); return true; }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                return true;
            }
            if (appId.Length > 0) { Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + appId) { UseShellExecute = false })?.Dispose(); return true; }
            if (exe.Length > 0 && File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) ?? "" })?.Dispose();
                return true;
            }
        }
        catch (Exception ex) { Diag.Log("auto: launch failed: " + ex.Message); }
        return false;
    }

    /// <summary>
    /// How well a window fits a remembered one, 0–1: the same program counts most, then the kind of window, then how
    /// much of the title is the same ("Untitled - Notepad" and "notes.txt - Notepad" are the same app).
    /// </summary>
    public static double Fit(WinInfo w, string exeName, string cls, string title)
    {
        double s = 0;
        if (exeName.Length > 0) { if (!w.ExeName.Equals(exeName, StringComparison.OrdinalIgnoreCase)) return 0; s += 0.55; }
        if (cls.Length > 0 && w.Class == cls) s += 0.2;
        s += 0.25 * TitleFit(w.Title, title);
        return s;
    }

    public static double TitleFit(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0) return 1;
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return 1;
        var ta = Words(a); var tb = Words(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        int same = ta.Count(tb.Contains);
        return (double)same / Math.Max(ta.Count, tb.Count);
    }

    static HashSet<string> Words(string s)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in s.Split([' ', '-', '—', '–', '|', '·', ':', '(', ')', '[', ']', '/', '\\', ',', '.'], StringSplitOptions.RemoveEmptyEntries))
            if (w.Length > 1 && !w.All(char.IsDigit)) set.Add(w);
        return set;
    }
}
