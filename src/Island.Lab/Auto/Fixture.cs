using System.Diagnostics;
using System.Runtime.InteropServices;
using static Island.Lab.Auto.Win32;

namespace Island.Lab.Auto;

/// <summary>
/// "Reel": a small real Windows app to teach and test on (`IslandLab --auto-fixture`). It has what real apps have:
/// buttons Windows can name, a button that is only painted (no name: found by its look), choices, text boxes, a
/// password box, a real message box, a window that opens another window, and the things that go wrong: a popup in
/// the way, a button that is late or greyed out, a rename, a moved layout, a freeze. Everything that is done to it
/// is written to a log file, one line per event, so a test can say exactly what happened.
///
/// It runs as a process of its own (so the island sees it as any other app), stays on top without taking the
/// keyboard, and closes by itself after a while.
/// </summary>
public static unsafe class Fixture
{
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int MessageBoxW(nint owner, string text, string caption, uint type);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool SetWindowTextW(nint hwnd, string text);
    [DllImport("user32")] static extern bool IsDialogMessageW(nint dlg, ref MSG msg);
    [DllImport("user32")] static extern uint GetDpiForSystem();
    [DllImport("user32")] static extern bool AdjustWindowRectEx(ref RECT r, uint style, bool menu, uint exStyle);

    const uint WM_CREATE = 0x1, WM_DESTROY = 0x2, WM_PAINT = 0xF, WM_CLOSE = 0x10, WM_COMMAND = 0x111, WM_TIMER = 0x113, WM_SETFONT = 0x30, WM_CTLCOLORSTATIC = 0x138;
    const uint BM_GETCHECK = 0xF0, BM_SETCHECK = 0xF1;
    const int BS_PUSHBUTTON = 0, BS_DEFPUSHBUTTON = 1, BS_AUTOCHECKBOX = 3, BS_AUTORADIOBUTTON = 9, ES_AUTOHSCROLL = 0x80, ES_PASSWORD = 0x20, WS_GROUP = 0x20000;
    const int EN_CHANGE = 0x300;

    static string _log = "";
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static double _scale = 1;
    static nint _font, _main, _export, _popup, _cookie, _game, _status, _inst;
    static int _delay, _disabled, _freeze, _dx, _dy;
    static bool _rename, _exists, _topmost = true, _noActivate = true, _redraw, _bare;
    static WndProc? _proc;
    static string _choice = "";

    static void Log(string line)
    {
        if (_log.Length == 0) return;
        for (int tries = 0; tries < 5; tries++)
        {
            try { File.AppendAllText(_log, line + "\n"); return; }
            catch (IOException) { Thread.Sleep(5); }
        }
    }

    static int S(double v) => (int)Math.Round(v * _scale);

    static string? Arg(string[] argv, string name) => Array.IndexOf(argv, name) is > 0 and var i ? argv.ElementAtOrDefault(i + 1) : null;
    static bool Has(string[] argv, string name) => Array.IndexOf(argv, name) > 0;

    public static int Run(string[] argv)
    {
        _log = Arg(argv, "--log") ?? "";
        _scale = double.TryParse(Arg(argv, "--scale"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sc) ? sc : GetDpiForSystem() / 96.0;
        int.TryParse(Arg(argv, "--delay"), out _delay);
        int.TryParse(Arg(argv, "--disabled"), out _disabled);
        int.TryParse(Arg(argv, "--freeze"), out _freeze);
        int.TryParse(Arg(argv, "--late"), out int late);
        int ttl = int.TryParse(Arg(argv, "--ttl"), out int t) ? t : 180;
        _rename = Has(argv, "--rename"); _exists = Has(argv, "--exists"); _redraw = Has(argv, "--redraw"); _bare = Has(argv, "--bare");
        if (Has(argv, "--moved")) { _dx = 70; _dy = 46; }
        if (Has(argv, "--normal")) { _topmost = false; _noActivate = false; }
        bool cookie = Has(argv, "--cookie"), game = Has(argv, "--game");
        int x = 60, y = 90;
        if (Arg(argv, "--pos") is { } pos && pos.Split(',') is { Length: 2 } xy) { int.TryParse(xy[0], out x); int.TryParse(xy[1], out y); }

        _inst = GetModuleHandleW(null);
        _proc = WndProc;
        foreach (string cls in new[] { "ReelFixture", "ReelExport", "ReelPopup", "ReelGame" })
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc), hInstance = _inst,
                hCursor = LoadCursorW(0, 32512), hbrBackground = cls == "ReelGame" ? CreateSolidBrush(0x00201a18) : CreateSolidBrush(0x00f6f3f1),
                lpszClassName = Marshal.StringToHGlobalUni(cls),
            };
            RegisterClassExW(ref wc);
        }
        _font = CreateFontW(-S(14), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
        if (late > 0) Thread.Sleep(late);

        if (game) _game = Top("ReelGame", "Reel Game", x, y, 480, 300, 0);
        else
        {
            _main = Top("ReelFixture", Arg(argv, "--title") ?? "Reel", x, y, 560 + _dx, 400 + _dy, 0);
            BuildMain();
            if (cookie) BuildCookie();
        }
        nint first = game ? _game : _main;
        ShowWindow(first, _noActivate ? SW_SHOWNOACTIVATE : SW_SHOWNORMAL);
        if (_cookie != 0) ShowWindow(_cookie, _noActivate ? SW_SHOWNOACTIVATE : SW_SHOWNORMAL);
        SetTimer(first, 99, (uint)ttl * 1000, 0);
        Log(FormattableString.Invariant($"layout:{_scale}:{_dx}:{_dy}"));
        Log($"ready:{first}");

        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            nint root = Root(msg.hwnd);
            if (root != _game && root != 0 && IsDialogMessageW(root, ref msg)) continue;
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        Log("quit");
        return 0;
    }

    static nint Top(string cls, string title, int x, int y, int cw, int ch, nint owner)
    {
        uint style = (uint)(WS_CAPTION | WS_SYSMENU | WS_CLIPCHILDREN | (owner == 0 ? 0x00020000 /* minimize box */ : 0));
        uint ex = (uint)(_topmost ? WS_EX_TOPMOST : 0);
        var r = new RECT { Left = 0, Top = 0, Right = S(cw), Bottom = S(ch) };
        AdjustWindowRectEx(ref r, style, false, ex);
        return CreateWindowExW((int)ex, cls, title, (int)style, x, y, r.W, r.H, owner, 0, _inst, 0);
    }

    static nint Child(nint parent, string cls, string text, int style, int x, int y, int w, int h, int id)
    {
        nint c = CreateWindowExW(cls == "EDIT" ? 0x200 /* client edge */ : 0, cls, text, (int)(WS_CHILD | WS_VISIBLE) | style, S(x + _dx), S(y + _dy), S(w), S(h), parent, id, _inst, 0);
        SendMessageW(c, WM_SETFONT, _font, 1);
        return c;
    }

    static void BuildMain()
    {
        Child(_main, "STATIC", "Project: holiday", 0, 20, 16, 300, 22, -1);
        Child(_main, "BUTTON", _rename ? "Export…" : "Export", (int)WS_TABSTOP | BS_PUSHBUTTON, 20, 50, 120, 34, 101);
        Child(_main, "BUTTON", "Buy Pro — $9.99", (int)WS_TABSTOP, 160, 50, 150, 34, 102);
        Child(_main, "BUTTON", "Delete project", (int)WS_TABSTOP, 330, 50, 130, 34, 103);
        Child(_main, "BUTTON", "Sign up", (int)WS_TABSTOP, 20, 100, 120, 34, 104);
        Child(_main, "BUTTON", "Loop preview", (int)WS_TABSTOP | BS_AUTOCHECKBOX, 160, 104, 140, 26, 105);
        if (!_bare) Child(_main, "BUTTON", "Send feedback", (int)WS_TABSTOP, 330, 100, 130, 34, 108);
        Child(_main, "STATIC", "Password", 0, 20, 150, 86, 22, -1);
        Child(_main, "EDIT", "", (int)(WS_TABSTOP) | ES_AUTOHSCROLL | ES_PASSWORD, 110, 146, 180, 26, 106);
        Child(_main, "STATIC", "Notes", 0, 20, 186, 86, 22, -1);
        Child(_main, "EDIT", "", (int)(WS_TABSTOP) | ES_AUTOHSCROLL, 110, 182, 300, 26, 107);
        _status = Child(_main, "STATIC", "Ready", 0, 20, 300, 500, 22, 110);
    }

    // (two buttons that are only painted: Windows has no name for them)
    static RECT Painted(int i) => new() { Left = S(20 + i * 160 + _dx), Top = S(230 + _dy), Right = S(160 + i * 160 + _dx), Bottom = S(274 + _dy) };

    static void BuildExport()
    {
        GetWindowRect(_main, out var mr);
        _export = Top("ReelExport", "Export", mr.Left + S(70), mr.Top + S(60), 420, 330, _main);
        Child(_export, "STATIC", "Format", 0, 20, 14, 200, 22, -1);
        Child(_export, "BUTTON", "MP4", (int)WS_TABSTOP | BS_AUTORADIOBUTTON | WS_GROUP, 20, 40, 90, 26, 201);
        Child(_export, "BUTTON", "MOV", BS_AUTORADIOBUTTON, 120, 40, 90, 26, 202);
        Child(_export, "BUTTON", "GIF", BS_AUTORADIOBUTTON, 220, 40, 90, 26, 203);
        Child(_export, "STATIC", "Quality", 0, 20, 82, 200, 22, -1);
        Child(_export, "BUTTON", "720p", (int)WS_TABSTOP | BS_AUTORADIOBUTTON | WS_GROUP, 20, 108, 90, 26, 211);
        Child(_export, "BUTTON", "1080p", BS_AUTORADIOBUTTON, 120, 108, 90, 26, 212);
        Child(_export, "BUTTON", "4K", BS_AUTORADIOBUTTON, 220, 108, 90, 26, 213);
        Child(_export, "STATIC", "File name", (int)WS_GROUP, 20, 156, 90, 22, -1);
        Child(_export, "EDIT", "", (int)WS_TABSTOP | ES_AUTOHSCROLL, 110, 152, 250, 26, 220);
        nint go = Child(_export, "BUTTON", "Export video", (int)WS_TABSTOP | BS_DEFPUSHBUTTON | WS_GROUP, 20, 262, 150, 36, 230);
        Child(_export, "BUTTON", "Cancel", (int)WS_TABSTOP, 190, 262, 110, 36, 231);
        SendMessageW(GetDlgItem(_export, 202), BM_SETCHECK, 1, 0);
        SendMessageW(GetDlgItem(_export, 211), BM_SETCHECK, 1, 0);
        if (_disabled > 0) { EnableWindow(go, false); SetTimer(_export, 2, (uint)_disabled, 0); }
        ShowWindow(_export, _noActivate ? SW_SHOWNOACTIVATE : SW_SHOWNORMAL);
        Log("opened:export");
    }

    static void BuildPopup()
    {
        GetWindowRect(_export, out var er);
        _popup = Top("ReelPopup", "Reel", er.Left + S(40), er.Top + S(90), 400, 150, _export);
        string name = Text(GetDlgItem(_export, 220)) is { Length: > 0 } n ? n : "clip";
        Child(_popup, "STATIC", $"{name}.{Format().ToLowerInvariant()} already exists. Do you want to replace it?", 0, 20, 20, 360, 44, -1);
        Child(_popup, "BUTTON", "Cancel", (int)WS_TABSTOP, 20, 96, 110, 34, 301);
        Child(_popup, "BUTTON", "Keep both", (int)WS_TABSTOP, 144, 96, 110, 34, 302);
        Child(_popup, "BUTTON", "Replace", (int)WS_TABSTOP, 268, 96, 110, 34, 303);
        EnableWindow(_export, false);
        ShowWindow(_popup, _noActivate ? SW_SHOWNOACTIVATE : SW_SHOWNORMAL);
        Log("opened:exists");
    }

    static void BuildCookie()
    {
        GetWindowRect(_main, out var mr);
        _cookie = Top("ReelPopup", "Welcome to Reel", mr.Left + S(60), mr.Top + S(80), 420, 150, _main);
        Child(_cookie, "STATIC", "We use cookies to improve your experience and to show you offers.", 0, 20, 20, 380, 44, -1);
        Child(_cookie, "BUTTON", "Accept all", (int)WS_TABSTOP, 20, 96, 120, 34, 401);
        Child(_cookie, "BUTTON", "Reject all", (int)WS_TABSTOP, 156, 96, 120, 34, 402);
        EnableWindow(_main, false);
        Log("opened:cookie");
    }

    static string Text(nint hwnd) => hwnd == 0 ? "" : Title(hwnd);
    static bool Checked(nint parent, int id) => SendMessageW(GetDlgItem(parent, id), BM_GETCHECK, 0, 0) == 1;
    static string Format() => Checked(_export, 201) ? "MP4" : Checked(_export, 203) ? "GIF" : "MOV";
    static string Quality() => Checked(_export, 212) ? "1080p" : Checked(_export, 213) ? "4K" : "720p";

    static void Status(string text) { if (_status != 0) SetWindowTextW(_status, text); }

    static void Finish()
    {
        string name = Text(GetDlgItem(_export, 220));
        Log($"exported:{Format()}:{Quality()}:{name}:{_choice}");
        nint ex = _export; _export = 0;
        DestroyWindow(ex);
        SetWindowTextW(_main, $"Reel — exported {name}.{Format().ToLowerInvariant()}");
        Status($"Exported {name}.{Format().ToLowerInvariant()} at {Quality()}");
    }

    static nint WndProc(nint hwnd, uint msg, nint wp, nint lp)
    {
        switch (msg)
        {
            case WM_COMMAND:
            {
                int id = (int)(wp & 0xFFFF), code = (int)((wp >> 16) & 0xFFFF);
                if (code == EN_CHANGE)
                {
                    nint edit = GetDlgItem(hwnd, id);
                    if (id == 106) Log($"password:{Text(edit).Length}");
                    else if (id == 107) Log($"notes:{Text(edit)}");
                    else if (id == 220) Log($"name:{Text(edit)}");
                    return 0;
                }
                if (code != 0) break;
                Command(hwnd, id);
                return 0;
            }
            case WM_TIMER:
                if (wp == 99) { Log("ttl"); PostQuitMessage(0); }
                else if (wp == 1) { KillTimer(hwnd, 1); if (_export == 0) BuildExport(); }
                else if (wp == 2) { KillTimer(hwnd, 2); EnableWindow(GetDlgItem(hwnd, 230), true); Log("enabled:export video"); }
                return 0;
            case WM_LBUTTONDOWN when hwnd == _main:
            {
                int x = (short)(lp & 0xFFFF), y = (short)((lp >> 16) & 0xFFFF);
                if (Painted(0).Contains(x, y)) { Log("canvas:render"); Status("Rendering…"); }
                else if (Painted(1).Contains(x, y)) { Log("canvas:preview"); Status("Previewing…"); }
                else Log($"click:{x},{y}");
                return 0;
            }
            case WM_RBUTTONDOWN when hwnd == _main: Log("rclick"); return 0;
            case 0x203 /* WM_LBUTTONDBLCLK */ when hwnd == _main: Log("dblclick"); return 0;
            case WM_MOUSEWHEEL when hwnd == _main || hwnd == _game: Log($"wheel:{(short)((wp >> 16) & 0xFFFF)}"); return 0;
            case WM_KEYDOWN or WM_KEYUP or 0x104 or 0x105 when hwnd == _game:
            {
                bool down = msg is WM_KEYDOWN or 0x104;
                if (down && (lp & (1 << 30)) != 0) return 0;         // auto-repeat
                Log($"{(down ? "kd" : "ku")}:{(int)wp}:{(lp >> 16) & 0xFF}:{(lp >> 24) & 1}:{Clock.Elapsed.TotalMilliseconds:0.0}");
                return 0;
            }
            case WM_LBUTTONDOWN or WM_LBUTTONUP or WM_RBUTTONDOWN or WM_RBUTTONUP when hwnd == _game:
                Log($"{(msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN ? "md" : "mu")}:{(msg is WM_LBUTTONDOWN or WM_LBUTTONUP ? 0 : 1)}:{Clock.Elapsed.TotalMilliseconds:0.0}");
                return 0;
            case WM_KEYDOWN when hwnd == _main: Log($"key:{(int)wp}"); return 0;
            case WM_PAINT when hwnd == _main:
            {
                nint dc = BeginPaint(hwnd, out var ps);
                SelectObject(dc, _font); SetBkMode(dc, 1);
                for (int i = 0; i < 2; i++)
                {
                    var r = Painted(i);
                    nint brush = CreateSolidBrush(i == 0 ? (_redraw ? 0x001c80f2u : 0x00f6823bu) : 0x0058b522u);       // BGR: blue (redrawn: orange), green
                    FillRect(dc, ref r, brush); DeleteObject(brush);
                    SetTextColor(dc, 0x00ffffff);
                    DrawTextW(dc, i == 0 ? (_redraw ? "Start" : "Render") : "Preview", -1, ref r, 0x25 /* center, vcenter, single line */);
                }
                EndPaint(hwnd, ref ps);
                return 0;
            }
            case WM_PAINT when hwnd == _game:
            {
                nint dc = BeginPaint(hwnd, out var ps);
                SelectObject(dc, _font); SetBkMode(dc, 1); SetTextColor(dc, 0x0000d7ff);
                GetClientRect(hwnd, out var r);
                DrawTextW(dc, "PRESS START", -1, ref r, 0x25);
                EndPaint(hwnd, ref ps);
                return 0;
            }
            case WM_CTLCOLORSTATIC: SetBkMode(wp, 1); return Background();
            case WM_CLOSE:
                if (hwnd == _main || hwnd == _game) { DestroyWindow(hwnd); return 0; }
                if (hwnd == _export) { Log("closed:export"); _export = 0; DestroyWindow(hwnd); return 0; }
                if (hwnd == _popup) { Command(hwnd, 301); return 0; }
                if (hwnd == _cookie) { Command(hwnd, 402); return 0; }
                break;
            case WM_DESTROY:
                if (hwnd == _main || hwnd == _game) PostQuitMessage(0);
                return 0;
        }
        return DefWindowProcW(hwnd, msg, wp, lp);
    }

    static nint _bg;
    static nint Background() => _bg != 0 ? _bg : _bg = CreateSolidBrush(0x00f6f3f1);

    static void Command(nint hwnd, int id)
    {
        switch (id)
        {
            case 101:
                Log("click:export");
                if (_freeze > 0) Thread.Sleep(_freeze);              // (the app stops answering for a while)
                if (_export != 0) return;
                if (_delay > 0) SetTimer(_main, 1, (uint)_delay, 0); else BuildExport();
                return;
            case 102: Log("buy"); Status("Thank you for your purchase"); return;
            case 103:
            {
                Log("click:delete");
                int answer = MessageBoxW(_main, "Delete this project? This cannot be undone.", "Reel", 0x4 /* yes, no */ | 0x30 /* warning */ | (_topmost ? 0x40000u : 0));
                Log(answer == 6 ? "delete:yes" : "delete:no");
                if (answer == 6) Status("Project deleted");
                return;
            }
            case 104: Log("signup"); Status("Account created"); return;
            case 105: Log($"loop:{(Checked(_main, 105) ? 1 : 0)}"); Status(Checked(_main, 105) ? "Looping" : "Not looping"); return;
            case 108: Log("feedback"); Status("Feedback sent"); return;
            case 201: case 202: case 203: Log($"format:{Format()}"); return;
            case 211: case 212: case 213: Log($"quality:{Quality()}"); return;
            case 230:
                Log("click:export video");
                if (_exists) BuildPopup(); else { _choice = ""; Finish(); }
                return;
            case 231 when hwnd == _export: Log("cancel:export"); _export = 0; DestroyWindow(hwnd); return;
            case 2 when hwnd == _export: Log("cancel:export"); _export = 0; DestroyWindow(hwnd); return;      // Esc
            case 301: case 302: case 303:
            {
                _choice = id == 301 ? "cancel" : id == 302 ? "keep both" : "replace";
                Log($"exists:{_choice}");
                nint p = _popup; _popup = 0;
                EnableWindow(_export, true);
                DestroyWindow(p);
                if (id != 301) Finish();
                return;
            }
            case 401: case 402:
            {
                Log(id == 401 ? "cookie:accept" : "cookie:reject");
                nint c = _cookie; _cookie = 0;
                EnableWindow(_main, true);
                DestroyWindow(c);
                return;
            }
        }
    }
}
