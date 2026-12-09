// Spooner Systems - the dashboard as a Windows app, for the Xeneon Edge.
//
// A borderless window that fills the 32:9 screen and shows the dashboard
// (app\ - the same screen as before) through WebView2, the web engine built
// into Windows 11. No browser: no tabs, no address bar, no sign-in, no sync,
// no extensions. Its own data folder in %LOCALAPPDATA%\SpoonerSystems\app.
//
// It never takes the keyboard from Star Citizen. The window cannot be
// activated (WS_EX_NOACTIVATE, WM_MOUSEACTIVATE / WM_POINTERACTIVATE answered
// "no"), and - the part that matters - the web engine does not get a window
// of its own on top: it draws into this one through DirectComposition, and
// this window hands it every mouse move, click, wheel and touch. A first
// version used the ordinary WebView2 control; its child window belongs to the
// engine's process, and clicking it took focus away from the program in front
// (tested 27 Nov with a stand-in window). It is left out of Alt+Tab. By default screen capture cannot see it either (OBS shows nothing
// there), because it can show where you are; the tray menu turns that off.
//
// It starts the dashboard service (server\dash_server.py) if nothing is
// answering on 127.0.0.1:7820, and stops it again on Quit.
//
// Cockpit lock: while the page is locked, the cursor is fenced off the
// dashboard's screen (ClipCursor to the other screens), so the mouse cannot
// drift onto it from the game. Only when nothing else is holding the cursor:
// a game that confines the cursor itself is left alone, and the fence comes
// back when it lets go. Touch still reaches the screen.
//
// Keybind buttons: a tap on a dash button can
// press that action's keybind, the way a Stream Deck Hotkey or Game Glass
// does. Guard rails: only the actions in Keys.Allowed; only when Star
// Citizen is the window in front (so nothing ever types into anything else);
// one key press per tap, never a sequence; at most one every 120 ms; every
// press is written to data\app.log. The page says which keys (your binds,
// from the service); this checks them.
//
// Window mode (data\window.json "mode": "window", 28 Nov, for testers without
// an Edge): a floating window instead of a whole screen. Resize from any edge,
// between 16:9 and 32:9 and from 960 x 540 to 2560 x 1080; move it by dragging
// an empty part of the dash's top bar; pin keeps it on top; the cockpit lock
// also stops it being moved or resized. No cursor fence in this mode. Its place
// and size are remembered. "port" and "name" let a second copy run beside this
// one (its own service, settings and web engine data).
//
// Tray icon: cockpit lock, which screen, hide from capture, reload, quit.
// Build (the C# compiler that ships with Windows, C# 5), from the app folder:
//   %WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /platform:x64 /optimize+
//     /reference:System.Web.Extensions.dll /reference:bin\Microsoft.Web.WebView2.Core.dll
//     /out:bin\SpoonerSystems.exe src\SpoonerSystems.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

static class Native
{
    [DllImport("user32.dll")] public static extern IntPtr SetProcessDpiAwarenessContext(IntPtr v);
    [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int v);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] public static extern IntPtr SetCursor(IntPtr c);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll", EntryPoint = "ReleaseCapture")] public static extern bool ReleaseMouse();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool QueryFullProcessImageName(IntPtr h, uint flags, System.Text.StringBuilder name, ref uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

    [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] public struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public INPUTUNION u; }
    [DllImport("user32.dll")] public static extern bool ClipCursor(ref RECT r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", EntryPoint = "ClipCursor")] public static extern bool ReleaseCursor(IntPtr none);
    [DllImport("user32.dll")] public static extern bool GetClipCursor(out RECT r);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [DllImport("user32.dll")] public static extern bool GetPointerType(uint id, out uint type);
    [DllImport("user32.dll")] public static extern bool GetPointerTouchInfo(uint id, out POINTER_TOUCH_INFO info);
    [DllImport("user32.dll")] public static extern bool GetPointerDeviceRects(IntPtr device, out RECT pointerDevice, out RECT display);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("dcomp.dll")] public static extern int DCompositionCreateDevice2(IntPtr renderingDevice, [In] ref Guid iid,
        [MarshalAs(UnmanagedType.IUnknown)] out object device);

    // the game overlay (1 Dec): one see-through bitmap, drawn by this app
    [DllImport("user32.dll", SetLastError = true)] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public IntPtr hwnd; public uint dwHoverTime; }
    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_INFO
    {
        public uint pointerType, pointerId, frameId, pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public POINT ptPixelLocation, ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw;
        public uint dwTime, historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }
    [StructLayout(LayoutKind.Sequential)]
    public struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags, touchMask;
        public RECT rcContact, rcContactRaw;
        public uint orientation, pressure;
    }
}

static class Keys
{
    // the only actions the dash may press
    public static readonly HashSet<string> Allowed = new HashSet<string> {
        "v_power_toggle", "v_power_toggle_thrusters", "v_power_toggle_shields", "v_power_toggle_weapons",
        "v_engineering_assignment_weapons_increase", "v_engineering_assignment_weapons_decrease",
        "v_engineering_assignment_engine_increase", "v_engineering_assignment_engine_decrease",
        "v_engineering_assignment_shields_increase", "v_engineering_assignment_shields_decrease",
        "v_engineering_assignment_reset",
        "v_toggle_landing_system", "v_vtol_toggle", "v_ifcs_vector_decoupling_toggle", "v_lights", "v_flightready",
        "v_weapon_countermeasure_decoy_launch", "v_weapon_countermeasure_noise_launch" };

    // Star Citizen's key names -> keyboard scan codes (set 1). 0x100 = extended key.
    static readonly Dictionary<string, int> Scan = Build();
    static Dictionary<string, int> Build()
    {
        var d = new Dictionary<string, int>();
        string row1 = "qwertyuiop", row2 = "asdfghjkl", row3 = "zxcvbnm";
        for (int i = 0; i < row1.Length; i++) d[row1[i].ToString()] = 0x10 + i;
        for (int i = 0; i < row2.Length; i++) d[row2[i].ToString()] = 0x1E + i;
        for (int i = 0; i < row3.Length; i++) d[row3[i].ToString()] = 0x2C + i;
        for (int i = 1; i <= 9; i++) d[i.ToString()] = 0x01 + i;
        d["0"] = 0x0B;
        for (int i = 1; i <= 10; i++) d["f" + i] = 0x3A + i;
        d["f11"] = 0x57; d["f12"] = 0x58;
        d["escape"] = 0x01; d["minus"] = 0x0C; d["equals"] = 0x0D; d["backspace"] = 0x0E; d["tab"] = 0x0F;
        d["lbracket"] = 0x1A; d["rbracket"] = 0x1B; d["enter"] = 0x1C; d["semicolon"] = 0x27; d["apostrophe"] = 0x28;
        d["grave"] = 0x29; d["backslash"] = 0x2B; d["comma"] = 0x33; d["period"] = 0x34; d["slash"] = 0x35;
        d["space"] = 0x39; d["capslock"] = 0x3A;
        d["lctrl"] = 0x1D; d["lshift"] = 0x2A; d["rshift"] = 0x36; d["lalt"] = 0x38;
        d["rctrl"] = 0x11D; d["ralt"] = 0x138;
        d["np_0"] = 0x52; d["np_1"] = 0x4F; d["np_2"] = 0x50; d["np_3"] = 0x51; d["np_4"] = 0x4B; d["np_5"] = 0x4C;
        d["np_6"] = 0x4D; d["np_7"] = 0x47; d["np_8"] = 0x48; d["np_9"] = 0x49; d["np_period"] = 0x53;
        d["np_add"] = 0x4E; d["np_subtract"] = 0x4A; d["np_multiply"] = 0x37; d["np_divide"] = 0x135; d["np_enter"] = 0x11C;
        d["home"] = 0x147; d["up"] = 0x148; d["pgup"] = 0x149; d["left"] = 0x14B; d["right"] = 0x14D;
        d["end"] = 0x14F; d["down"] = 0x150; d["pgdn"] = 0x151; d["insert"] = 0x152; d["delete"] = 0x153;
        return d;
    }

    static readonly object gate = new object();
    // A stopwatch, not Environment.TickCount: that goes negative once Windows has been up for
    // ~25 days, and "now - 0 < 120" then refused every press as "too quick".
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static long lastPress = -10000;
    public const int PRESSED = 0, TOO_QUICK = 1, BLOCKED = 2;
    public static int lastError;

    // "lalt+f5" -> scan codes, modifiers first. null if anything is unknown.
    public static List<int> Parse(string keys)
    {
        if (string.IsNullOrEmpty(keys)) return null;
        var list = new List<int>();
        foreach (string part in keys.ToLowerInvariant().Split('+'))
        {
            int sc;
            if (!Scan.TryGetValue(part.Trim(), out sc)) return null;
            list.Add(sc);
        }
        return list.Count >= 1 && list.Count <= 3 ? list : null;
    }

    // which game is in front: "LIVE", "PTU" ... or null if it is not Star Citizen
    // (whyNot then says what is in front, for the log)
    public static string whyNot = "";
    public static bool guessed;                    // the build is a guess: the window was known, the program could not be read
    public static IntPtr lastGame = IntPtr.Zero;   // Star Citizen's window, the last time it was in front
    public static Action<string> Say;              // the app log
    static string lastBuild;
    static bool saidGuess;
    public static string GameInFront()
    {
        IntPtr h = Native.GetForegroundWindow();
        guessed = false;
        if (h == IntPtr.Zero) { whyNot = "no window is in front"; return null; }
        uint pid;
        Native.GetWindowThreadProcessId(h, out pid);
        IntPtr ph = Native.OpenProcess(0x1000, false, pid);          // PROCESS_QUERY_LIMITED_INFORMATION
        int err = ph == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        if (ph != IntPtr.Zero)
        {
            try
            {
                var sb = new System.Text.StringBuilder(1024);
                uint n = (uint)sb.Capacity;
                if (Native.QueryFullProcessImageName(ph, 0, sb, ref n))
                {
                    string path = sb.ToString();
                    if (!string.Equals(Path.GetFileName(path), "StarCitizen.exe", StringComparison.OrdinalIgnoreCase))
                    { whyNot = "the window in front is " + Path.GetFileName(path); return null; }
                    // ...\StarCitizen\LIVE\Bin64\StarCitizen.exe -> LIVE
                    string bin = Path.GetDirectoryName(path);
                    lastBuild = Path.GetFileName(Path.GetDirectoryName(bin)).ToUpperInvariant();
                    lastGame = h;
                    return lastBuild;
                }
                err = Marshal.GetLastWin32Error();
            }
            finally { Native.CloseHandle(ph); }
        }
        // Windows would not say which program it is.
        // Know Star Citizen by its window instead: its window class, or its exact title. A browser
        // tab about the game is never just "Star Citizen", so nothing else can pass for it.
        var t = new System.Text.StringBuilder(256); Native.GetWindowText(h, t, t.Capacity);
        var c = new System.Text.StringBuilder(256); Native.GetClassName(h, c, c.Capacity);
        string title = t.ToString().Trim(), cls = c.ToString();
        if (cls == "CryENGINE" || title == "Star Citizen")
        {
            guessed = lastBuild == null;
            lastGame = h;
            if (!saidGuess && Say != null)
            {
                saidGuess = true;
                Say("game check: Windows would not name the program in front (error " + err + "), so Star Citizen was known by its window ('" +
                    title + "', " + cls + ")" + (guessed ? ", build taken as LIVE" : ", build taken as " + lastBuild));
            }
            return lastBuild ?? "LIVE";
        }
        whyNot = "Windows would not name the program in front (error " + err + "), and its window ('" + title + "', " + cls + ") is not Star Citizen's";
        return null;
    }

    // Press and release, with modifiers held around the key. Blocks for holdMs.
    // PRESSED, TOO_QUICK (another press under 120 ms ago) or BLOCKED (Windows refused it).
    public static int Press(List<int> codes, int holdMs)
    {
        lock (gate)
        {
            long now = clock.ElapsedMilliseconds;
            if (now - lastPress < 120) return TOO_QUICK;
            lastPress = now;
            var down = new List<Native.INPUT>();
            var up = new List<Native.INPUT>();
            foreach (int sc in codes) down.Add(Key(sc, false));
            for (int i = codes.Count - 1; i >= 0; i--) up.Add(Key(codes[i], true));
            int size = Marshal.SizeOf(typeof(Native.INPUT));
            // modifiers a moment before the key, as a hand would
            for (int i = 0; i < down.Count; i++)
            {
                if (Native.SendInput(1, new[] { down[i] }, size) != 1)
                {
                    // Windows said no: usually Star Citizen runs as administrator and this doesn't
                    lastError = Marshal.GetLastWin32Error();
                    for (int j = i - 1; j >= 0; j--) Native.SendInput(1, new[] { Key(codes[j], true) }, size);   // let go of what went down
                    return BLOCKED;
                }
                if (i < down.Count - 1) Thread.Sleep(25);
            }
            Thread.Sleep(Math.Max(30, Math.Min(holdMs, 600)));
            for (int i = 0; i < up.Count; i++)
            {
                Native.SendInput(1, new[] { up[i] }, size);
                if (i < up.Count - 1) Thread.Sleep(15);
            }
            return PRESSED;
        }
    }

    static Native.INPUT Key(int sc, bool release)
    {
        var inp = new Native.INPUT();
        inp.type = 1;                                                  // INPUT_KEYBOARD
        inp.u.ki.wScan = (ushort)(sc & 0xFF);
        inp.u.ki.dwFlags = 0x0008 | (release ? 0x0002u : 0) | ((sc & 0x100) != 0 ? 0x0001u : 0);   // SCANCODE, KEYUP, EXTENDED
        return inp;
    }
}

// DirectComposition, just the parts needed to give the web engine a surface
// in this window. Interface IDs checked against dcomp.dll itself (27 Nov).
[ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDCompositionDevice
{
    void Commit();
    void WaitForCommitCompletion();
    void GetFrameStatistics(IntPtr statistics);
    IDCompositionTarget CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost);
    [return: MarshalAs(UnmanagedType.IUnknown)] object CreateVisual();
}

[ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDCompositionTarget
{
    void SetRoot([MarshalAs(UnmanagedType.IUnknown)] object visual);
}

// ------------------------------------------------------------ the game overlay
// Invites, friend requests and beacons over the game, so you know to answer in the app: a
// see-through banner at the top of the screen Star Citizen is on, only while the game is the
// window in front. Clicks go straight through it and it never takes focus, so the game keeps
// the mouse and keyboard. It's a window of this app's own - nothing touches the game - so it
// shows over Borderless or Windowed, never exclusive Fullscreen (there it says so, once).
// It mirrors the app's own pop-up: the page says when one shows and when it goes.
// Hidden from OBS and screenshots (friends' names stay off stream). On unless switched off: the
// first-start agreement asks, and tray > Game overlay changes it.
// SPOONER_OVERLAY_TEST=1 shows it over any window, with a sample (for testing without the game).
// IDENTIFY: a screen's number in its middle for a few seconds; never takes the focus
sealed class ScreenNumber : Form
{
    public ScreenNumber(int n, Screen s)
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        int size = Math.Max(140, Math.Min(280, s.Bounds.Height / 3));
        Bounds = new Rectangle(s.Bounds.Left + (s.Bounds.Width - size) / 2, s.Bounds.Top + (s.Bounds.Height - size) / 2, size, size);
        BackColor = Color.FromArgb(95, 216, 245); Padding = new Padding(3);
        var l = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = n.ToString(), BackColor = Color.FromArgb(4, 8, 13), ForeColor = Color.FromArgb(95, 216, 245),
            Font = new Font("Bahnschrift", size * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel) };
        Controls.Add(l);
        var t = new System.Windows.Forms.Timer { Interval = 3000 };
        t.Tick += delegate { t.Stop(); t.Dispose(); Close(); };
        t.Start();
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x80; return p; } }   // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
}

sealed class GameOverlay : Form
{
    public static readonly bool AnyWindow = Environment.GetEnvironmentVariable("SPOONER_OVERLAY_TEST") == "1";
    public float BannerScale = 1f;                        // Settings > ON-SCREEN NOTIFICATIONS: small 0.8, medium 1, large 1.3
    bool testing;                                   // TEST in Settings: a sample over whatever is in front, for 6 s
    public void Test()
    {
        id = "test"; kind = "invite"; title = "PARTY INVITE"; name = "CitizenSpooner"; what = "invites you to their party"; place = "";
        start = DateTime.Now; until = start.AddSeconds(6); testing = true; Forget();
    }
    public void Rescale(float f) { BannerScale = f; Forget(); }
    public bool On = true;
    string id = "", kind = "", title = "", name = "", what = "", place = "";
    DateTime start, until;
    float alpha, drawnAlpha = -1f;
    int drawnStep = -1, lastTop, gameSeen = int.MinValue;
    Rectangle drawnScreen = Rectangle.Empty;
    Bitmap face;                                   // the banner as last drawn; only redrawn when it changes
    Point at;
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 50 };
    readonly Action<string> log;
    readonly Action blocked;
    static string condFont;

    public GameOverlay(Action<string> log, Action blocked)
    {
        this.log = log; this.blocked = blocked;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(-32000, -32000, 10, 10);
        tick.Tick += delegate { Step(); };
        tick.Start();
        if (AnyWindow) Sample();
    }
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8; return cp; }   // layered, click-through, no focus, no taskbar, on top
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (Environment.GetEnvironmentVariable("SPOONER_OVERLAY_CAPTURE") != "1") Native.SetWindowDisplayAffinity(Handle, 0x11);   // not on stream
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }   // WM_NCHITTEST: HTTRANSPARENT - clicks go to the game
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }      // WM_MOUSEACTIVATE: never take focus
        base.WndProc(ref m);
    }

    public static string Field(string json, string key)
    {
        try { var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); object o; return d.TryGetValue(key, out o) && o != null ? o.ToString() : ""; }
        catch { return ""; }
    }
    // { type:'overlay', id, kind: request | invite | medical | fight, title, name, what, place, secs }
    public void ShowNote(string json)
    {
        int secs; int.TryParse(Field(json, "secs"), out secs);
        id = Field(json, "id"); kind = Field(json, "kind");
        title = Cut(Field(json, "title"), 40); name = Cut(Field(json, "name"), 32);
        what = Cut(Field(json, "what"), 80); place = Cut(Field(json, "place"), 90);
        if (name == "" && what == "") what = Cut(Field(json, "text"), 120);      // an older page
        start = DateTime.Now; until = start.AddSeconds(Math.Max(3, Math.Min(60, secs <= 0 ? 20 : secs)));
        testing = false; Forget();
    }
    public void Done(string which) { if (which == id) until = DateTime.Now; }
    static string Cut(string s, int n) { s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length > n ? s.Substring(0, n) : s; }
    void Forget() { drawnStep = -1; drawnScreen = Rectangle.Empty; }
    void Sample()
    {
        id = "test"; kind = "medical"; title = "MEDICAL BEACON"; name = "xX_AltFours_The_Longest_Xx"; what = "needs medical assistance";
        place = "Stanton - ArcCorp Mining Area 141, near the Lyria orbital station";
        start = DateTime.Now; until = start.AddSeconds(20); Forget();
    }

    // the game's window, if it's in front (and the overlay can show over it)
    IntPtr Game()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle) return IntPtr.Zero;
        if (!AnyWindow && !testing && Keys.GameInFront() == null) return IntPtr.Zero;
        int st;
        if (Native.SHQueryUserNotificationState(out st) == 0 && st == 3) { blocked(); return IntPtr.Zero; }   // exclusive fullscreen
        return fg;
    }

    // Still: the picture is
    // drawn once per note and then left alone; it fades in, sits still, and fades out over its
    // last 3 seconds - the fade is the countdown. It's put back on top only now and then, and a
    // moment where the game check misses (alt-tab, a loading screen) doesn't hide it.
    IntPtr lastGame = IntPtr.Zero;
    void Step()
    {
        DateTime now = DateTime.Now;
        if (AnyWindow && now > until.AddSeconds(4)) Sample();
        if (testing && now >= until) testing = false;
        bool live = On && id != "" && now < until;
        IntPtr game = live ? Game() : IntPtr.Zero;
        if (game != IntPtr.Zero) { gameSeen = Environment.TickCount; lastGame = game; }
        bool show = live && Environment.TickCount - gameSeen < 700;             // brief misses don't count
        double secsLeft = (until - now).TotalSeconds;
        float target = show ? (float)Math.Min(1.0, Math.Max(0.0, secsLeft / 3.0)) : 0f;   // the last 3 s: fading out
        if (target > alpha) alpha = Math.Min(target, alpha + 0.15f);
        else if (show) alpha = target;                                          // fading with the time left
        else alpha = Math.Max(0f, alpha - 0.10f);
        alpha = (float)Math.Round(alpha * 64) / 64f;                            // no redraw for changes too small to see
        if (alpha <= 0f) { if (Visible) { Hide(); drawnAlpha = -1f; } return; }
        Rectangle scr = Screen.FromHandle(lastGame != IntPtr.Zero ? lastGame : Native.GetForegroundWindow()).Bounds;
        if (face == null || drawnStep != 0 || scr != drawnScreen) { Render(scr); drawnStep = 0; drawnScreen = scr; Push(true); }   // once per note
        else if (Math.Abs(alpha - drawnAlpha) > 0.001f) Push(true);            // fading: the same picture, a new see-through level
        if (!Visible) { Native.ShowWindow(Handle, 4); lastTop = Environment.TickCount; Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }
        else if (Environment.TickCount - lastTop > 5000)
        {
            lastTop = Environment.TickCount;
            Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);   // stay on top; don't move, size or activate
        }
    }

    internal static string Cond()
    {
        if (condFont != null) return condFont;
        foreach (string f in new[] { "Bahnschrift SemiBold SemiConden", "Bahnschrift SemiCondensed", "Bahnschrift", "Segoe UI Semibold", "Segoe UI" })
        {
            try { using (var t = new Font(f, 10f)) if (string.Equals(t.Name, f, StringComparison.OrdinalIgnoreCase)) return condFont = f; } catch { }
        }
        return condFont = "Segoe UI";
    }

    // Laid out in lines:
    //   MEDICAL BEACON                         ANSWER IN SPOONER SYSTEMS
    //   xX_AltFours_The_Longest_Xx
    //   needs medical assistance
    //   LOCATION  Stanton - ArcCorp Mining Area 141 ... (wraps to two lines)
    void Render(Rectangle b)
    {
        float s = Math.Max(0.8f, Math.Min(2.5f, b.Height / 1080f)) * BannerScale;
        int w = (int)(680 * s);
        Color acc = kind == "medical" ? Color.FromArgb(31, 157, 99) : kind == "fight" ? Color.FromArgb(208, 87, 63) : kind == "mining" ? Color.FromArgb(215, 154, 43) : Color.FromArgb(43, 212, 240);
        using (var fTitle = new Font(Cond(), 13f * s, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fHint = new Font(Cond(), 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fName = new Font(Cond(), 28f * s, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fWhat = new Font(Cond(), 19f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var fLabel = new Font(Cond(), 11.5f * s, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fPlace = new Font(Cond(), 17f * s, FontStyle.Regular, GraphicsUnit.Pixel))
        {
            float padX = 24 * s, padT = 14 * s, tw = w - padX - 18 * s;
            float labelW = 0, placeH = 0;
            var wrap = new StringFormat() { Trimming = StringTrimming.EllipsisWord };
            using (var probe = new Bitmap(1, 1)) using (var pg = Graphics.FromImage(probe))
            {
                pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                if (place != "")
                {
                    labelW = pg.MeasureString(Spaced("LOCATION"), fLabel).Width + 8 * s;
                    placeH = Math.Min(pg.MeasureString(place, fPlace, (int)(tw - labelW), wrap).Height, fPlace.GetHeight(pg) * 2 + 1);
                }
            }
            float yTitle = padT, yName = yTitle + 20 * s, yWhat = yName + 33 * s, yPlace = yWhat + (what != "" ? 26 * s : 0);
            int h = (int)(yPlace + (place != "" ? placeH + 6 * s : 0) + 16 * s);
            if (face != null) face.Dispose();
            face = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            at = new Point(b.Left + (b.Width - w) / 2, b.Top + (int)(36 * s));
            using (var g = Graphics.FromImage(face))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float r = 10 * s, pad = 2 * s;
                var box = new RectangleF(pad, pad, w - 2 * pad, h - 2 * pad);
                using (var path = Round(box, r))
                {
                    using (var fill = new SolidBrush(Color.FromArgb(238, 9, 20, 27))) g.FillPath(fill, path);
                    var clip = g.Clip; g.SetClip(path);
                    using (var stripe = new SolidBrush(acc)) g.FillRectangle(stripe, box.Left, box.Top, 7 * s, box.Height);
                    g.Clip = clip;
                    using (var pen = new Pen(Color.FromArgb(230, acc), 1.6f * s)) g.DrawPath(pen, path);
                }
                var one = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                var right = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };
                using (var cTitle = new SolidBrush(kind == "medical" || kind == "fight" || kind == "mining" ? acc : Color.FromArgb(255, 182, 63)))
                    g.DrawString(Spaced(title), fTitle, cTitle, new RectangleF(padX, yTitle, tw * 0.55f, 18 * s), one);
                using (var cHint = new SolidBrush(Color.FromArgb(143, 190, 205)))
                    g.DrawString(Spaced("ANSWER IN SPOONER SYSTEMS"), fHint, cHint, new RectangleF(padX + tw * 0.45f, yTitle + 1 * s, tw * 0.55f, 18 * s), right);
                using (var cName = new SolidBrush(Color.FromArgb(246, 250, 252)))
                    g.DrawString(name != "" ? name : what, fName, cName, new RectangleF(padX, yName, tw, 34 * s), one);
                if (name != "" && what != "")
                    using (var cWhat = new SolidBrush(Color.FromArgb(205, 225, 233)))
                        g.DrawString(what, fWhat, cWhat, new RectangleF(padX, yWhat, tw, 24 * s), one);
                if (place != "")
                {
                    using (var cLabel = new SolidBrush(Color.FromArgb(143, 190, 205)))
                        g.DrawString(Spaced("LOCATION"), fLabel, cLabel, new RectangleF(padX, yPlace + 4 * s, labelW, 16 * s), one);
                    using (var cPlace = new SolidBrush(Color.FromArgb(246, 250, 252)))
                        g.DrawString(place, fPlace, cPlace, new RectangleF(padX + labelW, yPlace, tw - labelW, placeH + 2 * s), wrap);
                }
            }
        }
    }
    internal static string Spaced(string t) { return string.Join(" ", (t ?? "").ToUpperInvariant().ToCharArray()); }
    static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF b, float r)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath(); float d = r * 2;
        p.AddArc(b.Left, b.Top, d, d, 180, 90); p.AddArc(b.Right - d, b.Top, d, d, 270, 90);
        p.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90); p.AddArc(b.Left, b.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
    // per-pixel see-through: the picture goes straight to the window
    void Push(bool fresh)
    {
        byte a = (byte)(alpha * 255);
        var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = a, AlphaFormat = 1 };
        var dst = new Native.POINT { X = at.X, Y = at.Y };
        var size = new Native.SIZE { cx = face.Width, cy = face.Height };
        var src = new Native.POINT { X = 0, Y = 0 };
        drawnAlpha = alpha;
        IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hb = face.GetHbitmap(Color.FromArgb(0));
            old = Native.SelectObject(mem, hb);
            Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);   // ULW_ALPHA
        }
        finally
        {
            if (old != IntPtr.Zero) Native.SelectObject(mem, old);
            if (hb != IntPtr.Zero) Native.DeleteObject(hb);
            Native.DeleteDC(mem); Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}

// ------------------------------------------------------------ stick inputs
// Every stick, throttle and pedal set, read through Raw Input: it arrives with the game in front
// (proven 7 Dec in flight; winmm's joystick calls said a plugged-in stick was unplugged).
// Only listens while the strip is showing. Each device's newest report is kept as it arrives and
// read through the HID parser only when the strip draws (30 a second), not per report (up to 1000 a second).
sealed class StickReader : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] struct RAWINPUTDEVICE { public ushort page, usage; public int flags; public IntPtr target; }
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, int n, int size);
    [DllImport("user32.dll")] static extern int GetRawInputData(IntPtr h, int cmd, IntPtr data, ref int size, int hdr);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetRawInputDeviceInfo(IntPtr dev, int cmd, IntPtr data, ref int size);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr pp, byte[] caps);
    [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort len, IntPtr pp);
    [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out int value, IntPtr pp, byte[] report, int len);
    [DllImport("hid.dll")] static extern int HidP_GetUsages(int type, ushort page, ushort link, ushort[] list, ref int len, IntPtr pp, byte[] report, int rlen);
    [DllImport("hid.dll")] static extern int HidP_MaxUsageListLength(int type, ushort page, IntPtr pp);
    const int OK = 0x00110000;

    class Axis { public ushort usage, link; public int lo, hi, nth; }
    class Dev { public string pid = "", name = ""; public IntPtr pp; public bool ids; public int maxBtn; public List<Axis> axes = new List<Axis>(); public Dictionary<int, byte[]> reports = new Dictionary<int, byte[]>(); }
    readonly Dictionary<IntPtr, Dev> devs = new Dictionary<IntPtr, Dev>();
    readonly Action<string> log;
    IntPtr buf = IntPtr.Zero; int bufSize;
    bool on;
    public int Changes;                            // goes up with every report: the strip redraws only when something moved

    public StickReader(Action<string> log) { this.log = log; CreateHandle(new CreateParams()); }   // a hidden window that's never shown

    public void Listen(bool want)
    {
        if (want == on) return;
        on = want;
        var list = new RAWINPUTDEVICE[3];
        ushort[] kinds = { 4, 5, 8 };                                  // joystick, gamepad, multi-axis (some pedals and throttles)
        for (int i = 0; i < 3; i++) list[i] = new RAWINPUTDEVICE { page = 1, usage = kinds[i], flags = want ? 0x100 : 0x1, target = want ? Handle : IntPtr.Zero };   // INPUTSINK: in the background too / REMOVE
        if (!RegisterRawInputDevices(list, 3, Marshal.SizeOf(typeof(RAWINPUTDEVICE)))) log("stick inputs: could not " + (want ? "listen to" : "stop listening to") + " the sticks (" + Marshal.GetLastWin32Error() + ")");
        if (!want) foreach (var d in devs.Values) if (d != null) d.reports.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF) { try { Take(m.LParam); } catch { } }      // WM_INPUT
        base.WndProc(ref m);
    }
    void Take(IntPtr h)
    {
        int hdr = IntPtr.Size == 8 ? 24 : 16, size = 0;
        GetRawInputData(h, 0x10000003, IntPtr.Zero, ref size, hdr);
        if (size <= 0) return;
        if (size > bufSize) { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); buf = Marshal.AllocHGlobal(size); bufSize = size; }
        if (GetRawInputData(h, 0x10000003, buf, ref size, hdr) != size || Marshal.ReadInt32(buf) != 2) return;   // RIM_TYPEHID
        IntPtr dev = Marshal.ReadIntPtr(buf, 8);
        Dev d;
        if (!devs.TryGetValue(dev, out d)) { d = Learn(dev); devs[dev] = d; }
        if (d == null) return;
        int each = Marshal.ReadInt32(buf, hdr), count = Marshal.ReadInt32(buf, hdr + 4);
        if (each <= 0 || each > 4096) return;
        for (int r = 0; r < count; r++)
        {
            int key = 0;
            if (d.ids) key = Marshal.ReadByte(buf, hdr + 8 + r * each);
            byte[] rep;
            if (!d.reports.TryGetValue(key, out rep) || rep.Length != each) d.reports[key] = rep = new byte[each];
            Marshal.Copy(buf + hdr + 8 + r * each, rep, 0, each);
        }
        Changes++;
    }
    Dev Learn(IntPtr h)
    {
        try
        {
            var d = new Dev();
            int n = 0; GetRawInputDeviceInfo(h, 0x20000007, IntPtr.Zero, ref n);          // RIDI_DEVICENAME
            IntPtr nb = Marshal.AllocHGlobal(n * 2 + 2);
            try { GetRawInputDeviceInfo(h, 0x20000007, nb, ref n); d.name = Marshal.PtrToStringUni(nb) ?? ""; } finally { Marshal.FreeHGlobal(nb); }
            var pm = System.Text.RegularExpressions.Regex.Match(d.name, "PID_([0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            d.pid = pm.Success ? pm.Groups[1].Value.ToLowerInvariant() : "";
            int ps = 0; GetRawInputDeviceInfo(h, 0x20000005, IntPtr.Zero, ref ps);       // RIDI_PREPARSEDDATA
            if (ps <= 0) return null;
            d.pp = Marshal.AllocHGlobal(ps); GetRawInputDeviceInfo(h, 0x20000005, d.pp, ref ps);
            var caps = new byte[64]; HidP_GetCaps(d.pp, caps);
            ushort nv = BitConverter.ToUInt16(caps, 48);                                    // NumberInputValueCaps
            if (nv > 0)
            {
                var vc = new byte[72 * nv]; ushort len = nv;
                if (HidP_GetValueCaps(0, vc, ref len, d.pp) == OK)
                    for (int i = 0; i < len; i++)
                    {
                        int o = i * 72;
                        if (BitConverter.ToUInt16(vc, o) != 1) continue;                     // generic desktop only
                        if (vc[o + 2] != 0) d.ids = true;                                   // reports carry an id byte
                        bool range = vc[o + 12] != 0; ushort bits = BitConverter.ToUInt16(vc, o + 18);
                        int lo = BitConverter.ToInt32(vc, o + 40), hi = BitConverter.ToInt32(vc, o + 44);
                        if (hi < lo && bits > 0 && bits < 32) { lo &= (1 << bits) - 1; hi &= (1 << bits) - 1; }
                        ushort u0 = BitConverter.ToUInt16(vc, o + 56), u1 = range ? BitConverter.ToUInt16(vc, o + 58) : u0;
                        for (int u = u0; u <= u1 && u < 0x40; u++)
                        {
                            int nth = 0; foreach (var a in d.axes) if (a.usage == u) nth++;
                            d.axes.Add(new Axis { usage = (ushort)u, link = BitConverter.ToUInt16(vc, o + 6), lo = lo, hi = hi, nth = nth });
                        }
                    }
            }
            d.maxBtn = Math.Max(0, HidP_MaxUsageListLength(0, 9, d.pp));
            log("stick inputs: found " + (d.pid != "" ? "PID " + d.pid.ToUpperInvariant() : "a device") + " - " + d.axes.Count + " axes, up to " + d.maxBtn + " buttons");
            return d;
        }
        catch (Exception e) { log("stick inputs: could not read a device: " + e.Message); return null; }
    }

    // -1..1 (right / back positive, as the stick sends it); NaN when that stick or axis isn't there
    public double Value(string pid, int usage, int nth)
    {
        foreach (var d in devs.Values)
        {
            if (d == null || d.pid != pid) continue;
            foreach (var a in d.axes)
            {
                if (a.usage != usage || a.nth != nth) continue;
                foreach (var rep in d.reports.Values)
                {
                    int v;
                    if (HidP_GetUsageValue(0, 1, a.link, a.usage, out v, d.pp, rep, rep.Length) != OK) continue;
                    return a.hi > a.lo ? Math.Max(-1.0, Math.Min(1.0, (v - a.lo) * 2.0 / (a.hi - a.lo) - 1)) : 0;
                }
            }
        }
        return double.NaN;
    }
    public bool Button(string pid, int n)
    {
        foreach (var d in devs.Values)
        {
            if (d == null || d.pid != pid || d.maxBtn <= 0) continue;
            var list = new ushort[d.maxBtn];
            foreach (var rep in d.reports.Values)
            {
                int len = d.maxBtn;
                if (HidP_GetUsages(0, 9, 0, list, ref len, d.pp, rep, rep.Length) != OK) continue;
                for (int i = 0; i < len; i++) if (list[i] == n) return true;
            }
        }
        return false;
    }
}

// The strip: what your ship is being told to do, from any stick, pedal, button or key -
//        [ BOOST ]     [  ROLL  ]
//   [U/D][STRAFE ]     [PITCH·YAW]
// The page works out from your keybinds what feeds each movement (sticks with the game's own invert,
// buttons, keys) and sends it (inputs-set); this draws it over the game, where you placed it. Keys are
// read as held / not held (GetAsyncKeyState) for the bound keys only: nothing is kept or written down.
// Unlike the notifications it isn't hidden from capture: a streamer may want it on stream.
sealed class InputStrip : Form
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    class Src { public string d = ""; public int u, n, b; public float s = 1, c; }     // a stick axis (u, n) or button (b); game value = calibrated raw * s
    class Hold { public float v = 1; public int[] k = new int[0]; public Src btn; }     // keys held together, or a stick button: pushes v (+1 / -1)
    class Role { public List<Src> ax = new List<Src>(); public List<Hold> hold = new List<Hold>(); public bool Any { get { return ax.Count + hold.Count > 0; } } }
    class Dot { public float x, y; public int t; }
    readonly StickReader sticks;
    readonly Action<string> log, reply;
    Dictionary<string, Role> roles = new Dictionary<string, Role>();
    readonly Dictionary<string, List<Dot>> trails = new Dictionary<string, List<Dot>>();
    public bool On; public bool Seated;
    bool always; float size = 1f; int bg = 55; float px = 50, py = 88;
    DateTime testUntil = DateTime.MinValue, calAt = DateTime.MinValue;
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 33 };
    Bitmap face; Point at;
    int drawnChanges = -1, drawnKeys = -1, gameSeen = int.MinValue, lastTop, fgChecked;
    bool dirty = true, fading;
    Rectangle drawnScreen = Rectangle.Empty;
    IntPtr lastGame = IntPtr.Zero, fgSeen = IntPtr.Zero; bool fgIsGame;
    string said = "";

    public InputStrip(Action<string> log, Action<string> reply)
    {
        this.log = log; this.reply = reply;
        sticks = new StickReader(log);
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(-32000, -32000, 10, 10);
        tick.Tick += delegate { try { Step(); } catch (Exception e) { log("stick inputs: " + e.Message); tick.Interval = 1000; } };
        tick.Start();
    }
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8; return cp; }   // layered, click-through, no focus, no taskbar, on top
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }   // clicks go to the game
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }      // never take focus
        base.WndProc(ref m);
    }

    // { type:'inputs-set', on, when:'seat'|'always', size:'s'|'m'|'l', bg:0-90, x, y (% of the screen),
    //   roles: { lat|lon|vert|pitch|yaw|roll|boost: { ax:[{d,u,n,s}], hold:[{v, k:[vk..]} | {v, d, b}] } },
    //   cal: { "pid:usage:n": centre } }
    // d: the stick's USB product number; u: the HID axis (0x30 X ... 0x36 slider); n: which of that kind; b: a button number
    public void Set(string json)
    {
        Dictionary<string, object> m;
        try { m = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); } catch { return; }
        On = Bool(m, "on"); always = Str(m, "when") == "always";
        string sz = Str(m, "size"); size = sz == "s" ? 0.8f : sz == "l" ? 1.3f : 1f;
        bg = Math.Max(0, Math.Min(90, (int)Num(m, "bg", 55)));
        px = (float)Math.Max(0, Math.Min(100, Num(m, "x", 50))); py = (float)Math.Max(0, Math.Min(100, Num(m, "y", 88)));
        var cal = Obj(m, "cal");
        var rs = new Dictionary<string, Role>();
        var ro = Obj(m, "roles");
        if (ro != null)
            foreach (string name in new[] { "lat", "lon", "vert", "pitch", "yaw", "roll", "boost" })
            {
                var rd = Obj(ro, name); if (rd == null) continue;
                var r = new Role();
                foreach (var a in List(rd, "ax"))
                {
                    var s = new Src { d = Str(a, "d").ToLowerInvariant(), u = (int)Num(a, "u", 0), n = (int)Num(a, "n", 0), s = Num(a, "s", 1) < 0 ? -1f : 1f };
                    object c; if (cal != null && cal.TryGetValue(s.d + ":" + s.u + ":" + s.n, out c)) { double cv; if (double.TryParse(Convert.ToString(c, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out cv)) s.c = (float)Math.Max(-0.5, Math.Min(0.5, cv)); }
                    if (s.d != "" && r.ax.Count < 4) r.ax.Add(s);
                }
                foreach (var h in List(rd, "hold"))
                {
                    var hd = new Hold { v = Num(h, "v", 1) < 0 ? -1f : 1f };
                    object ko; var kl = h.TryGetValue("k", out ko) ? ko as System.Collections.ArrayList : null;
                    if (kl != null) { var ks = new List<int>(); foreach (object k in kl) { int vk; if (int.TryParse(Convert.ToString(k), out vk) && vk > 0 && vk < 256) ks.Add(vk); } hd.k = ks.ToArray(); }
                    if (Str(h, "d") != "") hd.btn = new Src { d = Str(h, "d").ToLowerInvariant(), b = (int)Num(h, "b", 0) };
                    if ((hd.k.Length > 0 && hd.k.Length <= 3 || hd.btn != null) && r.hold.Count < 8) r.hold.Add(hd);
                }
                if (r.Any) rs[name] = r;
            }
        roles = rs; dirty = true;
        string now = (On ? "on" : "off") + (always ? ", always" : ", in a seat") + ", " + string.Join(" ", new List<string>(rs.Keys).ToArray());
        if (now != said) { said = now; log("stick inputs " + now); }
    }
    public void Test() { testUntil = DateTime.Now.AddSeconds(10); dirty = true; }
    // CALIBRATE: hands off the sticks; a second and a half later, where each stick rests becomes its centre
    public void Calibrate() { calAt = DateTime.Now.AddMilliseconds(1500); sticks.Listen(true); }
    void FinishCalibrate()
    {
        calAt = DateTime.MinValue;
        var parts = new List<string>(); var seen = new HashSet<string>();
        foreach (var r in roles.Values)
            foreach (var a in r.ax)
            {
                string key = a.d + ":" + a.u + ":" + a.n; if (!seen.Add(key)) continue;
                double raw = sticks.Value(a.d, a.u, a.n); if (double.IsNaN(raw) || Math.Abs(raw) > 0.5) continue;   // not heard from, or held over
                parts.Add("\"" + key + "\":" + raw.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture));
            }
        log("stick inputs: calibrated " + parts.Count + " axes");
        reply("{\"type\":\"inputs-cal\",\"cal\":{" + string.Join(",", parts.ToArray()) + "}}");
    }
    static Dictionary<string, object> Obj(Dictionary<string, object> m, string k) { object o; return m.TryGetValue(k, out o) ? o as Dictionary<string, object> : null; }
    static List<Dictionary<string, object>> List(Dictionary<string, object> m, string k)
    {
        var r = new List<Dictionary<string, object>>(); object o;
        if (m.TryGetValue(k, out o) && o is System.Collections.ArrayList) foreach (object x in (System.Collections.ArrayList)o) { var d = x as Dictionary<string, object>; if (d != null) r.Add(d); }
        return r;
    }
    static string Str(Dictionary<string, object> m, string k) { object o; return m.TryGetValue(k, out o) && o != null ? o.ToString() : ""; }
    static bool Bool(Dictionary<string, object> m, string k) { object o; return m.TryGetValue(k, out o) && o is bool && (bool)o; }
    static double Num(Dictionary<string, object> m, string k, double def) { object o; double v; return m.TryGetValue(k, out o) && o != null && double.TryParse(Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : def; }

    // ------------------------------------------------ values
    static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
    bool Held(Hold h)
    {
        if (h.btn != null) return sticks.Button(h.btn.d, h.btn.b);
        foreach (int k in h.k) if (!Down(k)) return false;
        return h.k.Length > 0;
    }
    static double Cal(double v, float c) { return v >= c ? (c >= 1 ? 0 : (v - c) / (1 - c)) : (c <= -1 ? 0 : (v - c) / (1 + c)); }
    // the movement asked for, -1..1 (+ = right / forward / up / nose up / roll right); NaN = nothing heard
    double Get(string name)
    {
        Role r; if (!roles.TryGetValue(name, out r)) return double.NaN;
        double v = 0; bool any = false;
        foreach (var a in r.ax) { double raw = sticks.Value(a.d, a.u, a.n); if (double.IsNaN(raw)) continue; any = true; v += Cal(raw, a.c) * a.s; }
        foreach (var h in r.hold) { any = true; if (Held(h)) v += h.v; }
        return any ? Math.Max(-1, Math.Min(1, v)) : double.NaN;
    }
    bool Lit(string name) { Role r; if (!roles.TryGetValue(name, out r)) return false; foreach (var h in r.hold) if (Held(h)) return true; return false; }
    bool Has(string name) { return roles.ContainsKey(name); }
    // which bound keys are down, as one number: the strip redraws when it changes
    int KeySig()
    {
        int sig = 17;
        foreach (var r in roles.Values) foreach (var h in r.hold) if (h.btn == null) sig = sig * 31 + (Held(h) ? 1 : 0);
        return sig;
    }

    // the game's window, when it's in front (asked of Windows at most every half second per window)
    IntPtr Game(bool test)
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle) return IntPtr.Zero;
        if (test || GameOverlay.AnyWindow) return fg;
        if (fg != fgSeen || Environment.TickCount - fgChecked > 500) { fgSeen = fg; fgChecked = Environment.TickCount; fgIsGame = Keys.GameInFront() != null; }
        if (!fgIsGame) return IntPtr.Zero;
        int st;
        if (Native.SHQueryUserNotificationState(out st) == 0 && st == 3) return IntPtr.Zero;   // exclusive fullscreen: nothing shows over it
        return fg;
    }

    void Step()
    {
        if (calAt != DateTime.MinValue && DateTime.Now >= calAt) FinishCalibrate();
        bool test = DateTime.Now < testUntil;
        bool want = roles.Count > 0 && (On && (always || Seated) || test);
        IntPtr game = want ? Game(test) : IntPtr.Zero;
        if (game != IntPtr.Zero) { gameSeen = Environment.TickCount; lastGame = game; }
        bool show = want && Environment.TickCount - gameSeen < 700;
        sticks.Listen(show || calAt != DateTime.MinValue);
        if (!show) { if (Visible) Hide(); return; }
        Rectangle scr = Screen.FromHandle(lastGame != IntPtr.Zero ? lastGame : Native.GetForegroundWindow()).Bounds;
        int keys = KeySig();
        if (dirty || fading || sticks.Changes != drawnChanges || keys != drawnKeys || scr != drawnScreen)
        {
            drawnChanges = sticks.Changes; drawnKeys = keys; dirty = false; drawnScreen = scr;
            Render(scr); Push();
        }
        if (!Visible) { Native.ShowWindow(Handle, 4); lastTop = Environment.TickCount; Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }
        else if (Environment.TickCount - lastTop > 5000)
        {
            lastTop = Environment.TickCount;
            Native.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0200);
        }
    }

    // ------------------------------------------------ drawing (sizes at 1080p, medium)
    // [U/D][STRAFE]  [BOOST over ROLL, in the middle]  [PITCH · YAW]  
    const float BASE = 1.25f;                                                            // medium at 1080p: bigger than the first cut
    const float BOX = 120, BAR = 14, MIDW = 100, MIDH = 22, MGAP = 10, SGAP = 8, GAP = 16, LAB = 18, PADX = 16, PADT = 12, PADB = 6;
    static readonly Color Cyan = Color.FromArgb(95, 216, 245), Bright = Color.FromArgb(155, 232, 250), Amber = Color.FromArgb(255, 182, 63), Muted = Color.FromArgb(143, 169, 182);

    void Render(Rectangle scr)
    {
        float s = Math.Max(0.8f, Math.Min(2.5f, scr.Height / 1080f)) * size * BASE;
        bool ud = Has("vert"), strafe = Has("lat") || Has("lon"), fly = Has("pitch") || Has("yaw"), roll = Has("roll"), boost = Has("boost");
        var cols = new List<string>();
        if (ud) cols.Add("ud");
        if (strafe) cols.Add("strafe");
        if (roll || boost) cols.Add("mid");
        if (fly) cols.Add("fly");
        if (cols.Count == 0) return;
        float udW = BAR + 14;
        float W = PADX * 2, H = PADT + BOX + LAB + PADB;
        for (int i = 0; i < cols.Count; i++) { W += cols[i] == "ud" ? udW : cols[i] == "mid" ? MIDW : BOX; if (i > 0) W += cols[i - 1] == "ud" ? SGAP : GAP; }
        int bw = (int)Math.Ceiling(W * s), bh = (int)Math.Ceiling(H * s);
        if (face == null || face.Width != bw || face.Height != bh) { if (face != null) face.Dispose(); face = new Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppArgb); }
        int cx = scr.Left + (int)(px / 100f * scr.Width) - bw / 2, cy = scr.Top + (int)(py / 100f * scr.Height) - bh / 2;
        at = new Point(Math.Max(scr.Left, Math.Min(scr.Right - bw, cx)), Math.Max(scr.Top, Math.Min(scr.Bottom - bh, cy)));
        fading = false;
        using (var fLab = new Font(GameOverlay.Cond(), 10.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var fIn = new Font(GameOverlay.Cond(), 11f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var g = Graphics.FromImage(face))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(s, s);
            int fillA = (int)(bg * 2.55f);
            using (var path = Round(new RectangleF(1, 1, W - 2, H - 2), 6))
            {
                if (fillA > 0) using (var b = new SolidBrush(Color.FromArgb(fillA, 5, 12, 19))) g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(56, Cyan), 1)) g.DrawPath(pen, path);
            }
            var centre = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float yBox = PADT, x = PADX;
            for (int i = 0; i < cols.Count; i++)
            {
                string c = cols[i];
                if (c == "ud")
                {
                    DrawVBar(g, Get("vert"), x + (udW - BAR) / 2, yBox, fillA);
                    Label(g, "U/D", fLab, x, yBox + BOX, udW, centre);
                    x += udW + SGAP; continue;
                }
                if (c == "mid")
                {
                    // level with the middle of the boxes: boost on top, roll under (or whichever one there is, centred)
                    float mid = yBox + BOX / 2, yb = roll && boost ? mid - MGAP / 2 - MIDH : mid - MIDH / 2;
                    if (boost) DrawBoost(g, Lit("boost"), x, yb, MIDW, MIDH, fIn, centre);
                    if (roll) DrawHBar(g, "ROLL", Get("roll"), x, boost ? mid + MGAP / 2 : yb, MIDW, MIDH, fIn, centre);
                    x += MIDW + GAP; continue;
                }
                bool isStrafe = c == "strafe";
                double vx = isStrafe ? Get("lat") : Get("yaw"), vy = isStrafe ? Get("lon") : -Get("pitch");   // the flying box: nose down (stick forward) at the top
                DrawBox(g, c, vx, vy, x, yBox, fillA);
                Label(g, isStrafe ? "STRAFE" : Has("pitch") && Has("yaw") ? "PITCH · YAW" : Has("pitch") ? "PITCH" : "YAW", fLab, x, yBox + BOX, BOX, centre);
                x += BOX + GAP;
            }
        }
    }
    static void Label(Graphics g, string t, Font f, float x, float y, float w, StringFormat centre)
    {
        using (var lb = new SolidBrush(Muted)) g.DrawString(GameOverlay.Spaced(t), f, lb, new RectangleF(x - 10, y + 2, w + 20, LAB), centre);
    }

    void DrawBox(Graphics g, string key, double vx, double vy, float x, float y, int fillA)
    {
        bool missing = double.IsNaN(vx) && double.IsNaN(vy);
        float dx = double.IsNaN(vx) ? 0 : (float)vx, dy = double.IsNaN(vy) ? 0 : (float)vy;
        using (var b = new SolidBrush(Color.FromArgb(Math.Max(110, fillA), 5, 12, 19))) g.FillRectangle(b, x, y, BOX, BOX);
        using (var pen = new Pen(Color.FromArgb(40, Cyan), 1)) { g.DrawLine(pen, x + BOX / 2, y, x + BOX / 2, y + BOX); g.DrawLine(pen, x, y + BOX / 2, x + BOX, y + BOX / 2); }
        using (var pen = new Pen(Color.FromArgb(90, Cyan), 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash }) g.DrawEllipse(pen, x + BOX / 2 - 8, y + BOX / 2 - 8, 16, 16);
        using (var pen = new Pen(Color.FromArgb(115, Cyan), 1)) g.DrawRectangle(pen, x, y, BOX, BOX);
        // full travel: that edge lights up
        Action<bool, float, float, float, float> edge = (lit, x1, y1, x2, y2) => { if (lit) using (var pen = new Pen(Bright, 2.5f)) g.DrawLine(pen, x1, y1, x2, y2); };
        edge(dy > 0.95f, x, y, x + BOX, y); edge(dy < -0.95f, x, y + BOX, x + BOX, y + BOX);
        edge(dx < -0.95f, x, y, x, y + BOX); edge(dx > 0.95f, x + BOX, y, x + BOX, y + BOX);
        float r = BOX / 2 * 0.88f, cx = x + BOX / 2 + dx * r, cy = y + BOX / 2 - dy * r;
        // a short fading trail: where it was over the last quarter second
        List<Dot> trail; if (!trails.TryGetValue(key, out trail)) trails[key] = trail = new List<Dot>();
        int now = Environment.TickCount;
        var last = trail.Count > 0 ? trail[trail.Count - 1] : null;
        if (!missing && (last == null || Math.Abs(last.x - dx) + Math.Abs(last.y - dy) > 0.02f)) trail.Add(new Dot { x = dx, y = dy, t = now });
        trail.RemoveAll(t => now - t.t > 250);
        if (trail.Count > 1) fading = true;
        for (int i = 0; i < trail.Count - 1; i++)
        {
            var t = trail[i]; int a = (int)(80 * (1 - (now - t.t) / 250f));
            if (a > 0) using (var b = new SolidBrush(Color.FromArgb(a, Cyan))) g.FillEllipse(b, x + BOX / 2 + t.x * r - 3.5f, y + BOX / 2 - t.y * r - 3.5f, 7, 7);
        }
        Color dot = missing ? Muted : Cyan;
        using (var b = new SolidBrush(Color.FromArgb(missing ? 0 : 70, dot))) g.FillEllipse(b, cx - 11, cy - 11, 22, 22);
        using (var b = new SolidBrush(dot)) g.FillEllipse(b, cx - 6, cy - 6, 12, 12);
    }
    void DrawVBar(Graphics g, double v, float x, float y, int fillA)
    {
        float f = double.IsNaN(v) ? 0 : (float)v;                                       // up = up
        using (var b = new SolidBrush(Color.FromArgb(Math.Max(110, fillA), 5, 12, 19))) g.FillRectangle(b, x, y, BAR, BOX);
        using (var pen = new Pen(Color.FromArgb(105, Cyan), 1)) g.DrawRectangle(pen, x, y, BAR, BOX);
        using (var pen = new Pen(Color.FromArgb(130, Cyan), 1)) g.DrawLine(pen, x - 3, y + BOX / 2, x + BAR + 3, y + BOX / 2);
        float h = Math.Abs(f) * (BOX / 2 - 2);
        using (var b = new SolidBrush(Math.Abs(f) > 0.95f ? Bright : Cyan)) g.FillRectangle(b, x + 2, f >= 0 ? y + BOX / 2 - h : y + BOX / 2, BAR - 4, h);
    }
    // a bar with its name inside: centre-zero, filling the way it's pushed
    void DrawHBar(Graphics g, string name, double v, float x, float y, float w, float TOP, Font f, StringFormat centre)
    {
        float fv = double.IsNaN(v) ? 0 : (float)v;
        using (var b = new SolidBrush(Color.FromArgb(150, 5, 12, 19))) g.FillRectangle(b, x, y, w, TOP);
        float fw = Math.Abs(fv) * (w / 2 - 2);
        using (var b = new SolidBrush(Color.FromArgb(Math.Abs(fv) > 0.95f ? 255 : 200, Math.Abs(fv) > 0.95f ? Bright : Cyan))) g.FillRectangle(b, fv >= 0 ? x + w / 2 : x + w / 2 - fw, y + 2, fw, TOP - 4);
        using (var pen = new Pen(Color.FromArgb(105, Cyan), 1)) g.DrawRectangle(pen, x, y, w, TOP);
        using (var pen = new Pen(Color.FromArgb(130, Cyan), 1)) g.DrawLine(pen, x + w / 2, y - 2, x + w / 2, y + TOP + 2);
        using (var t = new SolidBrush(Color.FromArgb(230, 234, 246, 251))) g.DrawString(GameOverlay.Spaced(name), f, t, new RectangleF(x, y + 1, w, TOP), centre);
    }
    static void DrawBoost(Graphics g, bool held, float x, float y, float w, float TOP, Font f, StringFormat centre)
    {
        var r = new RectangleF(x, y, w, TOP);
        using (var path = Round(r, 3))
        {
            if (held) using (var b = new SolidBrush(Amber)) g.FillPath(b, path);
            using (var pen = new Pen(Color.FromArgb(held ? 255 : 90, Amber), 1)) g.DrawPath(pen, path);
        }
        using (var t = new SolidBrush(held ? Color.FromArgb(4, 18, 27) : Color.FromArgb(150, Amber))) g.DrawString(GameOverlay.Spaced("BOOST"), f, t, new RectangleF(x, y + 1, w, TOP), centre);
    }

    static System.Drawing.Drawing2D.GraphicsPath Round(RectangleF b, float r)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath(); float d = r * 2;
        p.AddArc(b.Left, b.Top, d, d, 180, 90); p.AddArc(b.Right - d, b.Top, d, d, 270, 90);
        p.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90); p.AddArc(b.Left, b.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
    void Push()
    {
        var blend = new Native.BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        var dst = new Native.POINT { X = at.X, Y = at.Y };
        var size = new Native.SIZE { cx = face.Width, cy = face.Height };
        var src = new Native.POINT { X = 0, Y = 0 };
        IntPtr screen = Native.GetDC(IntPtr.Zero), mem = Native.CreateCompatibleDC(screen), hb = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hb = face.GetHbitmap(Color.FromArgb(0));
            old = Native.SelectObject(mem, hb);
            Native.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally
        {
            if (old != IntPtr.Zero) Native.SelectObject(mem, old);
            if (hb != IntPtr.Zero) Native.DeleteObject(hb);
            Native.DeleteDC(mem); Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}

static class Program
{
    [STAThread]
    static void Main()
    {
        // real pixels on every screen, so the window lands exactly on the Edge
        try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
        catch { try { Native.SetProcessDpiAwareness(2); } catch { } }
        bool first;
        string me = Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath)) ?? "";
        var one = new Mutex(true, "SpoonerSystems_" + me.Replace('\\', '_').Replace(':', '_').Replace(' ', '_'), out first);
        if (!first) return;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // never leave the cursor fenced in, however the app ends
        Application.ApplicationExit += delegate { DashForm.FreeCursor(); };
        // a crash leaves a file behind (data\crash-*.txt) for testers to send (29 Nov)
        AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e) { Crash("the app stopped", e.ExceptionObject); DashForm.FreeCursor(); };
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Crash("an error the app carried on from", e.Exception); };
        Application.Run(new DashForm());
        GC.KeepAlive(one);
    }

    // what went wrong, the version, Windows and the screens: one file per crash, a line in app.log
    public static void Crash(string what, object ex)
    {
        try
        {
            string root = Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath)) ?? "";
            string data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            string ver = "dev";
            try { ver = File.ReadAllText(Path.Combine(root, "VERSION")).Trim(); } catch { }
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Spooner Systems " + ver + " - " + what + " - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Windows " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " 64-bit" : ""));
            try { foreach (var sc in Screen.AllScreens) sb.AppendLine("screen " + sc.DeviceName + " " + sc.Bounds + (sc.Primary ? " primary" : "")); } catch { }
            sb.AppendLine();
            sb.AppendLine(ex == null ? "(no details)" : ex.ToString());
            string name = "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt";
            File.WriteAllText(Path.Combine(data, name), sb.ToString());
            string first = ex == null ? "" : ex.ToString().Split('\n')[0].Trim();
            File.AppendAllText(Path.Combine(data, "app.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + "CRASH: " + what + ": " + first + " (see " + name + ")\r\n");
        }
        catch { }
    }
}

class Settings
{
    public string monitor = "";            // \\.\DISPLAY5; empty = the 32:9 one
    public bool hideFromCapture = true;
    public string python = "";             // pythonw.exe; empty = found on PATH
    public bool devTools = false;
    public int port = 7820;                // the service's port; a second copy uses another
    public string name = "Spooner Systems";
    public string mode = "edge";           // "edge": fills a screen; "window": a floating window
    public int winX = 0, winY = 0, winW = 0, winH = 0;   // window mode: where it was left (0 = not yet)
    public bool pinned = false;            // window mode: kept on top
    public bool overlay = true;            // the game overlay: invites and beacons over the game (1 Dec); asked on first start, tray to change
    public string overlaySize = "m";       // s / m / l (Settings > ON-SCREEN NOTIFICATIONS)
    public string bind = "";               // the service's address: "127.0.0.1" keeps it to this PC; empty = its own default
}

class DashForm : Form
{
    const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
    const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    const int WM_POINTERACTIVATE = 0x024B, PA_NOACTIVATE = 3;
    const int WM_DISPLAYCHANGE = 0x007E, WM_DPICHANGED = 0x02E0;
    static string URL = "http://127.0.0.1:7820/";
    const int MIN_W = 960, MIN_H = 540, MAX_W = 2560, MAX_H = 1080;
    const double A_MIN = 16.0 / 9, A_MAX = 32.0 / 9;
    bool windowed;                           // decided once at start: "window", or "auto" with no 32:9 screen
    bool Windowed { get { return windowed; } }
    static bool HasWideScreen()
    {
        foreach (var s in Screen.AllScreens) if (IsWide(s)) return true;
        return false;
    }

    readonly string root, data, settingsPath, logPath;
    Settings cfg = new Settings();
    CoreWebView2Environment env;
    CoreWebView2Controller ctl;               // the composition controller, or a plain one if that failed
    CoreWebView2CompositionController comp;
    CoreWebView2 core;
    IDCompositionDevice dcomp; IDCompositionTarget dtarget; object dvisual;
    bool tracking;
    bool locked;                              // the page says the cockpit is locked
    bool fenced; Native.RECT fence;           // our ClipCursor is in force
    System.Windows.Forms.Timer lockTimer;
    NotifyIcon tray;
    Process server;
    System.Windows.Forms.Timer keeper;

    // One tab in its own window: the same window class, showing ?solo=<tab>
    // with no tab bar. The main window opens them (right-click a tab), shares its web engine
    // with them, and tells its page which tabs are out, so they leave its bar until closed.
    readonly string solo = "";
    readonly DashForm owner;
    readonly Dictionary<string, DashForm> pops = new Dictionary<string, DashForm>();
    bool closingSolo;                          // closed by the person (not by the app quitting)
    bool Solo { get { return solo.Length > 0; } }
    static readonly string[] TABS = { "suit", "flight", "ground", "mfd", "fleet", "org", "keys" };
    // one org's page in its own window (5 Dec): solo "org:<id>", opened by a right-click on an org anywhere
    static bool IsOrgWin(string s) { return s != null && s.StartsWith("org:"); }
    // one panel or one MFD page in its own small window: solo "panel:<id>" or "mfd:<page>".
    // The page sends the box's size (panelsize); the window keeps that shape, from half to twice the size.
    static readonly System.Text.RegularExpressions.Regex PANEL_KEY = new System.Text.RegularExpressions.Regex("^(panel|mfd):[a-z0-9_]{1,20}$");
    static bool IsPanelWin(string s) { return s != null && PANEL_KEY.IsMatch(s); }
    const double PANEL_MIN = 0.5, PANEL_MAX = 2.0;
    double natW, natH;                         // the box's size in screen pixels, at 1x
    static string SoloQuery(string s)
    {
        if (IsOrgWin(s)) return "org&org=" + Uri.EscapeDataString(s.Substring(4));
        if (IsPanelWin(s)) return s.StartsWith("mfd:") ? "panel&mfd=" + s.Substring(4) : "panel&panel=" + s.Substring(6);
        return s;
    }

    public DashForm() : this("", null, null) { }

    public DashForm(string soloTab, DashForm main, CoreWebView2Environment sharedEnv)
    {
        solo = soloTab ?? "";
        owner = main;
        env = sharedEnv;
        if (Keys.Say == null) Keys.Say = Log;
        root = Path.GetDirectoryName(Path.GetDirectoryName(Application.ExecutablePath));   // bin\ -> app folder
        data = Path.Combine(root, "data");
        Directory.CreateDirectory(data);
        settingsPath = Path.Combine(data, "window.json");
        logPath = Path.Combine(data, "app.log");
        LoadSettings();
        if (Solo) LoadPop();
        // the setup, for crash reports: version, mode and every screen
        try
        {
            string ver = "dev";
            try { ver = File.ReadAllText(Path.Combine(root, "VERSION")).Trim(); } catch { }
            var scr = new List<string>();
            foreach (var sc in Screen.AllScreens) scr.Add(sc.DeviceName.Replace(@"\\.\", "") + " " + sc.Bounds.Width + "x" + sc.Bounds.Height + "@" + sc.Bounds.X + "," + sc.Bounds.Y + (sc.Primary ? " primary" : ""));
            Log("version " + ver + ", mode " + cfg.mode + ", Windows " + Environment.OSVersion.Version + ", screens: " + string.Join(" | ", scr.ToArray()));
        }
        catch { }
        URL = "http://127.0.0.1:" + cfg.port + "/";
        windowed = Solo || cfg.mode == "window" || (cfg.mode == "auto" && !HasWideScreen());

        Text = Solo ? cfg.name + " - " + TabName(solo) : cfg.name;
        if (Windowed)
        {
            MinimumSize = IsPanelWin(solo) ? new Size(60, 40) : Solo ? new Size(SOLO_MIN_W, SOLO_MIN_H) : new Size(MIN_W, MIN_H);
            TopMost = cfg.pinned;
        }
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = Windowed;
        BackColor = Color.FromArgb(4, 8, 13);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Place();

        if (!Solo) BuildTray();
        keeper = new System.Windows.Forms.Timer();
        keeper.Interval = 3000;
        keeper.Tick += delegate { Place(); };
        keeper.Start();
        lockTimer = new System.Windows.Forms.Timer();
        lockTimer.Interval = 200;
        lockTimer.Tick += delegate { PinCheck(); Fence(); Home(); };
        lockTimer.Start();
        Load += async delegate { await Start(); };
    }

    // ------------------------------------------------------------ never take focus
    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Windowed ? WS_EX_NOACTIVATE | 0x00040000 : WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;   // window: WS_EX_APPWINDOW
            // a floating window can be minimised and filled from the taskbar. No WS_SYSMENU: with one,
            // Windows checks its Size item, which a borderless window has switched off, and refuses to
            // resize from the edges. Close from the taskbar is handled in WndProc instead.
            if (Windowed) cp.Style |= 0x00020000 | (IsPanelWin(solo) ? 0 : 0x00010000);   // WS_MINIMIZEBOX | WS_MAXIMIZEBOX (a panel's window never fills the screen)
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (Windowed)
        {
            if (m.Msg == 0x0084 && !locked)                                 // WM_NCHITTEST: the edges resize
            {
                Point c = PointToClient(new Point(Lo(m.LParam), Hi(m.LParam)));
                int e = 8, w = ClientSize.Width, h = ClientSize.Height;
                bool l = c.X < e, r = c.X >= w - e, t = c.Y < e, b = c.Y >= h - e;
                int hit = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 0;
                if (hit != 0) { m.Result = new IntPtr(hit); return; }
            }
            if (m.Msg == 0x0214) { Sizing(m); m.Result = new IntPtr(1); return; }   // WM_SIZING: keep the shape
            // the taskbar's Close window and Alt+F4 (WM_SYSCOMMAND SC_CLOSE): a proper Quit
            if (m.Msg == 0x0112 && ((long)m.WParam & 0xFFF0) == 0xF060) { BeginInvoke((Action)(Solo ? (Action)CloseSolo : Quit)); m.Result = IntPtr.Zero; return; }
            if (m.Msg == 0x0024)                                                   // WM_GETMINMAXINFO: filled = the whole screen
            {
                base.WndProc(ref m);
                var s = Screen.FromHandle(Handle);
                var mm = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                mm.ptMaxPosition.X = s.WorkingArea.Left - s.Bounds.Left; mm.ptMaxPosition.Y = s.WorkingArea.Top - s.Bounds.Top;
                mm.ptMaxSize.X = s.WorkingArea.Width; mm.ptMaxSize.Y = s.WorkingArea.Height;
                mm.ptMaxTrackSize.X = Math.Max(MAX_W, s.WorkingArea.Width); mm.ptMaxTrackSize.Y = Math.Max(MAX_H, s.WorkingArea.Height);
                Marshal.StructureToPtr(mm, m.LParam, false);
                return;
            }
            if (m.Msg == 0x0232) { Remember(); }                                    // WM_EXITSIZEMOVE
        }
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = new IntPtr(MA_NOACTIVATE); return; }
        if (m.Msg == WM_POINTERACTIVATE) { m.Result = new IntPtr(PA_NOACTIVATE); return; }
        if (comp != null)
        {
            if (m.Msg == 0x0020 && ((long)m.LParam & 0xFFFF) == 1)            // WM_SETCURSOR over the page
            {
                Native.SetCursor(PageCursor()); m.Result = new IntPtr(1); return;
            }
            if ((m.Msg >= 0x0200 && m.Msg <= 0x020E) || m.Msg == 0x02A3)     // mouse, and WM_MOUSELEAVE
            {
                ForwardMouse(m); m.Result = IntPtr.Zero; return;
            }
            if (m.Msg == 0x024C && touching) TouchEnded();                   // WM_POINTERCAPTURECHANGED: the touch was taken away
            if (m.Msg >= 0x0245 && m.Msg <= 0x024A && ForwardPointer(m)) { m.Result = IntPtr.Zero; return; }
        }
        base.WndProc(ref m);
        if (m.Msg == WM_DISPLAYCHANGE || m.Msg == WM_DPICHANGED) { Place(); if (m.Msg == WM_DISPLAYCHANGE) TellHost(); }
    }

    // The page's cursor, or the arrow once its web view has gone. A window whose web
    // view had been shut down still asked it on every mouse move, and each ask threw:
    // hundreds of errors a second in app.log (Tomo_CC, report #25, 3 Dec). The first
    // failure lets the web view go, so the window stops sending it the mouse too.
    IntPtr PageCursor()
    {
        var c = comp;
        if (c != null && !IsDisposed && !Disposing)
        {
            try { return c.Cursor; }
            catch (InvalidOperationException) { comp = null; Log("web view gone, mouse no longer sent to it"); }
            catch (Exception) { }
        }
        return Cursors.Default.Handle;
    }

    // while dragging an edge: between 16:9 and 32:9, and inside the size limits
    const int SOLO_MIN_W = 640, SOLO_MIN_H = 400;
    void Sizing(Message m)
    {
        var r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
        int edge = (int)m.WParam;
        if (IsPanelWin(solo) && natW > 0 && natH > 0)  // a panel's window: the box's shape, half to twice its size
        {
            double a = natW / natH, pw = r.Right - r.Left, ph = r.Bottom - r.Top;
            if (edge == 3 || edge == 6) pw = ph * a;    // top or bottom: the height leads
            pw = Clamp(pw, natW * PANEL_MIN, natW * PANEL_MAX);
            int pwi = (int)Math.Round(pw), phi = (int)Math.Round(pw / a);
            if (edge == 1 || edge == 4 || edge == 7) r.Left = r.Right - pwi; else r.Right = r.Left + pwi;
            if (edge == 3 || edge == 4 || edge == 5) r.Top = r.Bottom - phi; else r.Bottom = r.Top + phi;
            Marshal.StructureToPtr(r, m.LParam, false);
            return;
        }
        if (Solo)                                       // a solo window: any shape, not too small
        {
            if (r.Right - r.Left < SOLO_MIN_W) { if (edge == 1 || edge == 4 || edge == 7) r.Left = r.Right - SOLO_MIN_W; else r.Right = r.Left + SOLO_MIN_W; }
            if (r.Bottom - r.Top < SOLO_MIN_H) { if (edge == 3 || edge == 4 || edge == 5) r.Top = r.Bottom - SOLO_MIN_H; else r.Bottom = r.Top + SOLO_MIN_H; }
            Marshal.StructureToPtr(r, m.LParam, false);
            return;
        }
        double w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (edge == 3 || edge == 6)                     // top or bottom: the height leads
        {
            h = Clamp(h, MIN_H, MAX_H);
            w = Clamp(Clamp(w, h * A_MIN, h * A_MAX), MIN_W, MAX_W);
            h = Clamp(h, w / A_MAX, w / A_MIN);
        }
        else                                            // sides and corners: the width leads
        {
            w = Clamp(w, MIN_W, MAX_W);
            h = Clamp(Clamp(h, w / A_MAX, w / A_MIN), MIN_H, MAX_H);
            w = Clamp(w, h * A_MIN, h * A_MAX);
        }
        int iw = (int)Math.Round(w), ih = (int)Math.Round(h);
        if (edge == 1 || edge == 4 || edge == 7) r.Left = r.Right - iw; else r.Right = r.Left + iw;
        if (edge == 3 || edge == 4 || edge == 5) r.Top = r.Bottom - ih; else r.Bottom = r.Top + ih;
        Marshal.StructureToPtr(r, m.LParam, false);
    }

    static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }

    void Remember()
    {
        if (!Windowed || WindowState != FormWindowState.Normal) return;
        cfg.winX = Left; cfg.winY = Top; cfg.winW = Width; cfg.winH = Height;
        SaveSettings();
    }

    [StructLayout(LayoutKind.Sequential)] struct MINMAXINFO { public Native.POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    // double-click on the top bar: fill the screen it's on, or back to its own size
    void ToggleFill()
    {
        if (!Windowed || locked) return;
        WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        Log(WindowState == FormWindowState.Maximized ? "window fills its screen" : "window back to its own size");
    }

    // Filled, it is never kept on top (testers, 30 Nov: filled over the game, they lost the mouse
    // and couldn't get back). On top and filled, it hid the whole game screen while the game, still
    // in front underneath, held the mouse. Not on top, Alt+Tab or a click brings the game back over it.
    // Called whenever the size changes, so the taskbar's restore counts too.
    bool wasFilled;
    void FillChanged()
    {
        if (!Windowed) return;
        bool filled = WindowState == FormWindowState.Maximized;
        bool top = cfg.pinned && !filled;
        if (TopMost != top) TopMost = top;
        if (filled != wasFilled) { wasFilled = filled; TellHost(); }
    }

    void Unfill()
    {
        if (!Windowed || WindowState != FormWindowState.Maximized) return;
        WindowState = FormWindowState.Normal;
        Log("window back to its own size (tray)");
    }

    // the page asks to move the window: an empty part of its top bar was pressed
    void BeginMove()
    {
        if (!Windowed || locked) return;
        // dragging a filled window: back to its own size first, under the cursor, as
        // other apps do (moved while still "maximised", it couldn't be resized)
        // Only once the mouse really moves: a press that's only a click may be the
        // first of a double-click that puts it back (a restore on every press
        // turned that double-click into fill again, and left it stuck filled).
        if (WindowState == FormWindowState.Maximized)
        {
            Native.POINT c0; Native.GetCursorPos(out c0);
            var t = new System.Windows.Forms.Timer { Interval = 15 };
            t.Tick += delegate
            {
                if ((Control.MouseButtons & MouseButtons.Left) == 0) { t.Stop(); t.Dispose(); return; }   // just a click
                Native.POINT c; Native.GetCursorPos(out c);
                if (Math.Abs(c.X - c0.X) + Math.Abs(c.Y - c0.Y) < 8) return;
                t.Stop(); t.Dispose();
                double fx = Width > 0 ? (double)(c0.X - Left) / Width : 0.5;
                WindowState = FormWindowState.Normal;
                Location = new Point(c.X - (int)(Width * fx), c.Y - 20);
                Capture = false;
                Native.ReleaseMouse();
                Native.SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);   // and on with the move
            };
            t.Start();
            return;
        }
        Capture = false;
        Native.ReleaseMouse();
        Native.SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero);   // WM_NCLBUTTONDOWN on the caption
    }

    void SetPin(bool on)
    {
        cfg.pinned = on; TopMost = on && WindowState != FormWindowState.Maximized; SaveSettings();
        Log(on ? "window kept on top" : "window no longer kept on top");
        TellHost();
    }

    // the page's top bar shows pin and window controls only in window mode
    void TellHost()
    {
        if (core == null) return;
        string mode = Windowed ? "window" : "edge";
        // "mirror": this app passes the page's stream-view state on to the service (below);
        // "browser": it opens sign-in pages in the person's own browser (openurl, 1 Dec)
        bool filled = Windowed && WindowState == FormWindowState.Maximized;
        try { core.PostWebMessageAsString("{\"type\":\"host\",\"mode\":\"" + mode + "\",\"pinned\":" + (cfg.pinned ? "true" : "false") + ",\"filled\":" + (filled ? "true" : "false") + ",\"mirror\":true,\"browser\":true,\"copy\":true,\"overlay\":" + (cfg.overlay ? "true" : "false") + ",\"ovsize\":\"" + cfg.overlaySize + "\",\"inputs\":true" + (Solo ? "" : "," + ScreensJson()) + "}"); } catch { }
    }

    // ------------------------------------------------------------ choosing the screen
    // First start and Settings > SCREEN draw these as a map; the tray has the same choices.
    // "screens": each screen; "monitor": the one picked ("" = automatic); "auto": where automatic
    // puts it; "on": where it is now
    string ScreensJson()
    {
        var list = new List<object>();
        foreach (var s in Screen.AllScreens)
            list.Add(new Dictionary<string, object> { { "id", s.DeviceName }, { "n", ScreenNo(s) }, { "x", s.Bounds.X }, { "y", s.Bounds.Y }, { "w", s.Bounds.Width }, { "h", s.Bounds.Height }, { "main", s.Primary } });
        Screen on = Windowed ? Screen.FromControl(this) : Target();
        string j = new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
            { "screens", list }, { "monitor", cfg.monitor }, { "cfgmode", cfg.mode }, { "auto", AutoScreen().DeviceName }, { "on", on.DeviceName } });
        return j.Substring(1, j.Length - 2);
    }

    // monitor: a screen's DeviceName, or "" for automatic; mode: "edge" (fill it), "window" (floating) or "auto".
    // Filling and floating are decided at start, so switching between them restarts the app.
    void SetScreen(string monitor, string mode)
    {
        if (Solo) return;
        bool known = monitor == "";
        foreach (var s in Screen.AllScreens) if (string.Equals(s.DeviceName, monitor, StringComparison.OrdinalIgnoreCase)) known = true;
        if (!known) return;
        if (mode != "auto" && mode != "edge" && mode != "window") mode = cfg.mode;
        cfg.monitor = monitor; cfg.mode = mode;
        bool wantWin = mode == "window" || (mode == "auto" && !HasWideScreen());
        string where = (monitor == "" ? "automatic" : monitor) + ", " + (wantWin ? "floating window" : "filling the screen");
        if (wantWin != Windowed)
        {
            if (wantWin) cfg.winW = 0;                     // the floating window starts in the middle of the screen picked
            SaveSettings();
            Log("screen: " + where + " - restarting to switch");
            Relaunch();
            return;
        }
        SaveSettings();
        Log("screen: " + where);
        if (!Windowed) Place();
        else if (monitor != "")
        {
            Screen to = Target();
            if (Screen.FromControl(this).DeviceName != to.DeviceName)
            {
                if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
                Rectangle a = to.WorkingArea; int w = Math.Min(Width, a.Width), h = Math.Min(Height, a.Height);
                Bounds = new Rectangle(a.Left + (a.Width - w) / 2, a.Top + (a.Height - h) / 2, w, h);
                Remember();
            }
        }
        TellHost();
    }

    // IDENTIFY: each screen's number on it for a few seconds, as Windows' display settings do
    void Identify()
    {
        foreach (var s in Screen.AllScreens) { try { new ScreenNumber(ScreenNo(s), s).Show(); } catch { } }
    }

    // ------------------------------------------------------------ the stream view's state
    // While OBS watches, the page sends its state up to 15 times a second. Sent by the page
    // itself (fetch), the web engine kept something of every request: the page grew ~33 MB a
    // minute and died every ~27 minutes for the whole stream. So the page
    // hands it here and this sends it: latest wins, one at a time, on a thread of its own.
    static readonly object mirrorGate = new object();
    static string mirrorNext;
    static readonly AutoResetEvent mirrorWake = new AutoResetEvent(false);
    static Thread mirrorThread;
    static bool mirrorSaidFail;

    void Mirror(string body)
    {
        lock (mirrorGate)
        {
            mirrorNext = body;
            if (mirrorThread == null)
            {
                mirrorThread = new Thread(MirrorLoop) { IsBackground = true, Name = "mirror" };
                mirrorThread.Start();
            }
        }
        mirrorWake.Set();
    }

    void MirrorLoop()
    {
        while (true)
        {
            mirrorWake.WaitOne();
            string body;
            lock (mirrorGate) { body = mirrorNext; mirrorNext = null; }
            if (body == null) continue;
            try
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(body);
                var rq = (HttpWebRequest)WebRequest.Create(URL + "api/mirror");
                rq.Method = "PUT";
                rq.ContentType = "application/json";
                rq.Proxy = null;
                rq.Timeout = 2000;
                rq.ContentLength = bytes.Length;
                using (var s = rq.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                using (var r = (HttpWebResponse)rq.GetResponse()) { }
                mirrorSaidFail = false;
            }
            catch (Exception e)
            {
                if (!mirrorSaidFail) { mirrorSaidFail = true; Log("stream view state not sent: " + e.Message); }
            }
        }
    }

    static int Lo(IntPtr v) { return (short)((long)v & 0xFFFF); }
    static int Hi(IntPtr v) { return (short)(((long)v >> 16) & 0xFFFF); }

    void ForwardMouse(Message m)
    {
        var kind = (CoreWebView2MouseEventKind)m.Msg;
        var keys = (CoreWebView2MouseEventVirtualKeys)((long)m.WParam & 0xFFFF);
        uint data = 0;
        Point p;
        if (m.Msg == 0x020A || m.Msg == 0x020E)                     // wheels come in screen coordinates
        {
            data = unchecked((uint)Hi(m.WParam));
            p = PointToClient(new Point(Lo(m.LParam), Hi(m.LParam)));
        }
        else if (m.Msg == 0x02A3) { p = Point.Empty; tracking = false; }
        else
        {
            if (m.Msg >= 0x020B && m.Msg <= 0x020D) data = (uint)Hi(m.WParam);   // which X button
            p = new Point(Lo(m.LParam), Hi(m.LParam));
        }
        if (m.Msg == 0x0200 && !tracking)
        {
            var t = new Native.TRACKMOUSEEVENT();
            t.cbSize = (uint)Marshal.SizeOf(t); t.dwFlags = 0x2; t.hwnd = Handle;   // TME_LEAVE
            tracking = Native.TrackMouseEvent(ref t);
        }
        if (m.Msg == 0x0201 || m.Msg == 0x0204 || m.Msg == 0x0207) Capture = true;     // keep a drag going off the edge
        if (m.Msg == 0x0202 || m.Msg == 0x0205 || m.Msg == 0x0208) Capture = false;
        try { comp.SendMouseInput(kind, keys, data, p); } catch { }
    }

    // Touch goes to the page as touch, so it can tell a finger from the
    // mouse - the cockpit lock depends on that.
    bool ForwardPointer(Message m)
    {
        uint id = (uint)((long)m.WParam & 0xFFFF), type;
        if (!Native.GetPointerType(id, out type) || type != 2) return false;        // PT_TOUCH only
        // a touch while flying: Windows moves its pointer to the finger, off the
        // game's screen, and Star Citizen drops into its free cursor (as if F were
        // pressed). When the finger lifts, the pointer and the game's mouse lock
        // go back where they were.
        if (m.Msg == 0x0246)                                                                                   // WM_POINTERDOWN
        {
            touching = true;
            string g = Keys.GameInFront();
            touchInGame = haveHome && g != null;
            if (touchInGame) Pin();
            else SayTouch(g);
        }
        else if (m.Msg == 0x0247) TouchEnded();                                                                // WM_POINTERUP
        Native.POINTER_TOUCH_INFO ti;
        if (!Native.GetPointerTouchInfo(id, out ti)) return false;
        var pi = ti.pointerInfo;
        var info = env.CreateCoreWebView2PointerInfo();
        info.PointerKind = pi.pointerType;
        info.PointerId = pi.pointerId;
        info.FrameId = pi.frameId;
        info.PointerFlags = pi.pointerFlags;
        Native.RECT dev, disp;
        if (Native.GetPointerDeviceRects(pi.sourceDevice, out dev, out disp))
        {
            info.PointerDeviceRect = Rectangle.FromLTRB(dev.Left, dev.Top, dev.Right, dev.Bottom);
            info.DisplayRect = Rectangle.FromLTRB(disp.Left, disp.Top, disp.Right, disp.Bottom);
        }
        info.PixelLocation = Client(pi.ptPixelLocation);
        info.HimetricLocation = new Point(pi.ptHimetricLocation.X, pi.ptHimetricLocation.Y);
        info.PixelLocationRaw = Client(pi.ptPixelLocationRaw);
        info.HimetricLocationRaw = new Point(pi.ptHimetricLocationRaw.X, pi.ptHimetricLocationRaw.Y);
        info.Time = pi.dwTime;
        info.HistoryCount = pi.historyCount;
        info.InputData = pi.InputData;
        info.KeyStates = pi.dwKeyStates;
        info.PerformanceCount = pi.PerformanceCount;
        info.ButtonChangeKind = pi.ButtonChangeType;
        info.TouchFlags = ti.touchFlags;
        info.TouchMask = ti.touchMask;
        info.TouchContact = ClientRect(ti.rcContact);
        info.TouchContactRaw = ClientRect(ti.rcContactRaw);
        info.TouchOrientation = ti.orientation;
        info.TouchPressure = ti.pressure;
        try { comp.SendPointerInput((CoreWebView2PointerEventKind)m.Msg, info); } catch { return false; }
        return true;
    }

    Point Client(Native.POINT p) { Native.ScreenToClient(Handle, ref p); return new Point(p.X, p.Y); }
    Rectangle ClientRect(Native.RECT r)
    {
        var a = new Native.POINT(); a.X = r.Left; a.Y = r.Top;
        var b = new Native.POINT(); b.X = r.Right; b.Y = r.Bottom;
        Point pa = Client(a), pb = Client(b);
        return Rectangle.FromLTRB(pa.X, pa.Y, pb.X, pb.Y);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (ctl != null) ctl.Bounds = ClientRectangle;
        FillChanged();
    }

    // ------------------------------------------------------------ where it goes
    Screen Target() { return Picked() ?? AutoScreen(); }
    // the screen picked in the tray, Settings > SCREEN or at first start; null = automatic, or it's unplugged
    Screen Picked()
    {
        if (cfg.monitor.Length > 0)
            foreach (var s in Screen.AllScreens) if (string.Equals(s.DeviceName, cfg.monitor, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }
    static Screen AutoScreen()
    {
        Screen best = null;
        foreach (var s in Screen.AllScreens)
            if (IsWide(s) && (best == null || WideRank(s) < WideRank(best))) best = s;
        return best ?? Screen.PrimaryScreen;
    }
    // the number the page, the tray and IDENTIFY all show: Windows' own (\\.\DISPLAY2 is 2)
    static int ScreenNo(Screen s)
    {
        string d = s.DeviceName ?? ""; int i = d.Length;
        while (i > 0 && char.IsDigit(d[i - 1])) i--;
        int n; return int.TryParse(d.Substring(i), out n) ? n : 0;
    }
    static bool IsWide(Screen s)
    {
        double r = s.Bounds.Height > 0 ? (double)s.Bounds.Width / s.Bounds.Height : 0;
        return r >= 3.3 && r <= 3.8;
    }
    // more than one 32:9 screen: the Edge's own size first,
    // then one that isn't the main screen, then the smallest
    static long WideRank(Screen s)
    {
        bool edge = s.Bounds.Width == 2560 && s.Bounds.Height == 720;
        return (edge ? 0L : 2L << 40) + (s.Primary ? 1L << 40 : 0L) + (long)s.Bounds.Width * s.Bounds.Height;
    }

    bool placed;
    void Place()
    {
        if (Windowed) { PlaceWindow(); return; }
        Rectangle b = Target().Bounds;
        if (Bounds != b) Bounds = b;
    }

    // window mode: where it was left, or 16:9 in the middle of the main screen;
    // brought back if no screen shows it any more
    void PlaceWindow()
    {
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        if (!placed && IsPanelWin(solo) && !(cfg.winW > 0 && cfg.winH > 0))
        {
            placed = true;                              // its real size comes with the page's panelsize
            int w = natW > 0 ? (int)natW : 360, h = natH > 0 ? (int)natH : 200, n = owner != null ? owner.pops.Count % 8 : 0;
            Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2 + 30 * n, wa.Top + (wa.Height - h) / 2 + 30 * n, w, h);
        }
        if (!placed && Solo && !(cfg.winW > 0 && cfg.winH > 0))
        {
            placed = true;
            int w = Math.Min(IsOrgWin(solo) ? 1440 : 1280, wa.Width - 80), h = Math.Min(IsOrgWin(solo) ? 860 : 720, wa.Height - 80), n = IsOrgWin(solo) ? TABS.Length + (owner != null ? owner.pops.Count % 5 : 0) : Array.IndexOf(TABS, solo);
            Bounds = new Rectangle(wa.Left + (wa.Width - w) / 2 + 30 * n, wa.Top + (wa.Height - h) / 2 + 30 * n, w, h);
            Remember();
        }
        if (!placed)
        {
            placed = true;
            if (cfg.winW > 0 && cfg.winH > 0) Bounds = new Rectangle(cfg.winX, cfg.winY, cfg.winW, cfg.winH);
            else
            {
                Screen other = Picked();
                if (other == null)
                    foreach (var s in Screen.AllScreens)
                        if (!s.Primary && (other == null || s.WorkingArea.Width * s.WorkingArea.Height > other.WorkingArea.Width * other.WorkingArea.Height)) other = s;
                Rectangle a = other != null ? other.WorkingArea : wa;
                double w = Math.Min(a.Width * 0.95, Math.Min(MAX_H, Math.Max(MIN_H, a.Height * 0.8)) * A_MIN);
                double h = w / A_MIN;
                Bounds = new Rectangle(a.Left + (a.Width - (int)w) / 2, a.Top + (a.Height - (int)h) / 2, (int)w, (int)h);
                if (other == null && !cfg.pinned) { cfg.pinned = true; TopMost = true; }    // one screen: over the game
                Remember();
            }
        }
        bool seen = false;
        foreach (var s in Screen.AllScreens)
        {
            var i = Rectangle.Intersect(s.WorkingArea, Bounds);
            if (i.Width >= 120 && i.Height >= 60) { seen = true; break; }
        }
        if (!seen) Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + Math.Max(0, (wa.Height - Height) / 2));
    }

    void ApplyCapture()
    {
        // 0x11 = WDA_EXCLUDEFROMCAPTURE: OBS and screenshots see nothing there
        Native.SetWindowDisplayAffinity(Handle, cfg.hideFromCapture ? 0x11u : 0u);
    }

    // ------------------------------------------------------------ the game's pointer, after a touch
    bool touching, touchInGame, haveHome, haveClip, saidGiveBack;
    Native.POINT home; Native.RECT homeClip;

    // where the game keeps the pointer (and its mouse lock), noted while
    // Star Citizen is in front and the pointer is on its side
    void Home()
    {
        if (Keys.GameInFront() == null) { haveHome = false; haveClip = false; return; }
        if (touching || pinned) return;
        Native.POINT c; if (!Native.GetCursorPos(out c)) return;
        if (Bounds.Contains(c.X, c.Y)) return;                  // on the dash: not where the game left it
        home = c; haveHome = true;
        Native.RECT r;
        if (!fenced && Native.GetClipCursor(out r)) { homeClip = r; haveClip = true; }
    }

    void GiveBackSoon()
    {
        // a moment later, once Windows has finished moving its pointer to the finger
        var t = new System.Windows.Forms.Timer(); t.Interval = 40;
        t.Tick += delegate { t.Stop(); t.Dispose(); GiveBack(); };
        t.Start();
    }

    void GiveBack()
    {
        if (!haveHome || Keys.GameInFront() == null) return;
        Native.SetCursorPos(home.X, home.Y);
        if (haveClip) { var r = homeClip; Native.ClipCursor(ref r); }
        if (!saidGiveBack) { saidGiveBack = true; Log("touch: pointer and the game's mouse lock put back after a tap"); }
    }

    void TouchEnded()
    {
        touching = false;
        Unpin();
        if (touchInGame) { touchInGame = false; GiveBackSoon(); }
    }

    // Held still for the whole touch (Gufflenut, report #36, 7 Dec: "made ship aim down/look down
    // (cursor being dragged to the xeneon edge)"). Windows walks its pointer towards the finger;
    // with the game's mouse lock that stops at the bottom of the game's screen, and the ship
    // pitches down for as long as the finger stays on. Putting it back after the tap was too late:
    // now it goes straight back where the game had it, and a one-pixel lock keeps it there
    // until the finger lifts. The game's own lock comes back after.
    bool pinned, saidPin;
    long pinAt;
    static bool pinAny; static Native.RECT pinRect;
    void Pin()
    {
        if (pinned) return;                                     // a second finger: already held
        Native.SetCursorPos(home.X, home.Y);
        var r = new Native.RECT(); r.Left = home.X; r.Top = home.Y; r.Right = home.X + 1; r.Bottom = home.Y + 1;
        if (!Native.ClipCursor(ref r)) return;
        pinned = true; pinAny = true; pinRect = r; pinAt = Environment.TickCount;
        if (!saidPin) { saidPin = true; Log("touch: game pointer held still while a finger is on the dash"); }
    }

    void Unpin()
    {
        if (!pinned) return;
        pinned = false;
        Native.RECT now; Native.GetClipCursor(out now);
        if (!Same(now, pinRect)) return;                        // someone else has set one since: leave theirs
        if (haveClip) { var r = homeClip; Native.ClipCursor(ref r); } else Native.ReleaseCursor(IntPtr.Zero);
    }

    // never left on: not once the finger is off, and never past 5 seconds of one touch
    void PinCheck()
    {
        if (pinned && (!touching || Environment.TickCount - pinAt > 5000)) { Unpin(); if (touchInGame) { touchInGame = false; GiveBackSoon(); } }
    }

    // why a touch was not treated as one over the game (once per run each, for reports)
    bool saidNoGame, saidNoHome;
    void SayTouch(string game)
    {
        if (game == null) { if (!saidNoGame) { saidNoGame = true; Log("touch: not over the game - " + Keys.whyNot); } }
        else if (!saidNoHome) { saidNoHome = true; Log("touch: Star Citizen is in front but the app has not seen where it keeps the pointer yet"); }
    }

    // ------------------------------------------------------------ the cursor fence
    // The other screens' outer box, if the dashboard's screen lies outside it
    // (true here: the Edge is below everything else). Otherwise the screen the
    // cursor is on now.
    Native.RECT FenceRect()
    {
        Rectangle me = Bounds, box = Rectangle.Empty;
        foreach (var s in Screen.AllScreens)
        {
            if (s.Bounds == me) continue;
            box = box.IsEmpty ? s.Bounds : Rectangle.Union(box, s.Bounds);
        }
        if (box.IsEmpty || box.IntersectsWith(me))
        {
            Native.POINT c; Native.GetCursorPos(out c);
            box = Screen.FromPoint(new Point(c.X, c.Y)).Bounds;
            if (box == me) box = Screen.PrimaryScreen.Bounds;
        }
        var r = new Native.RECT();
        r.Left = box.Left; r.Top = box.Top; r.Right = box.Right; r.Bottom = box.Bottom;
        return r;
    }

    static bool Same(Native.RECT a, Native.RECT b)
    {
        return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
    }

    void Fence()
    {
        Native.RECT now;
        Native.GetClipCursor(out now);
        Rectangle v = SystemInformation.VirtualScreen;
        bool free = now.Left <= v.Left && now.Top <= v.Top && now.Right >= v.Right && now.Bottom >= v.Bottom;
        Native.RECT mine = FenceRect();
        // window mode never fences the cursor, so it never touches one: there,
        // "ours" works out to the whole screen the cursor is on - exactly the
        // game's own clip - and the test copy released it five times a second
        //
        if (Windowed) { if (fenced && Same(now, fence)) Native.ReleaseCursor(IntPtr.Zero); fenced = false; return; }
        // a fence exactly like ours is ours, even if an earlier run of this app
        // left it behind (it was force-closed while locked) - but never while
        // Star Citizen is in front: the game clips the cursor to its own screen,
        // and where that matches ours, taking it for ours released the game's
        // hold on the mouse
        if (!fenced && Same(now, mine) && Keys.GameInFront() == null) { fenced = true; fence = now; lastFence = now; anyFence = true; }
        if (locked && !Windowed)
        {
            Native.RECT want = mine;
            if (fenced && Same(now, fence) && Same(want, fence)) return;
            // somebody else (the game) is holding the cursor: theirs wins, ours returns when they let go
            if (!free && !(fenced && Same(now, fence))) { return; }
            if (Native.ClipCursor(ref want)) { fenced = true; fence = want; lastFence = want; anyFence = true; }
        }
        else if (fenced)
        {
            if (Same(now, fence)) Native.ReleaseCursor(IntPtr.Zero);
            fenced = false;
        }
    }

    static Native.RECT lastFence; static bool anyFence;
    public static void FreeCursor()
    {
        if (!anyFence && !pinAny) return;
        Native.RECT now; Native.GetClipCursor(out now);
        if ((anyFence && Same(now, lastFence)) || (pinAny && Same(now, pinRect))) Native.ReleaseCursor(IntPtr.Zero);   // never leave the pointer held by a one-pixel lock
    }

    // one of this app's own windows is in front
    static bool OursInFront()
    {
        uint pid; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
        return pid == (uint)Process.GetCurrentProcess().Id;
    }

    void OnPress(string msg)
    {
        string action = "", why = null, game = null, keys = null;
        int hold = 60;
        bool handedBack = false;
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(msg);
            action = (d["action"] ?? "").ToString();
            object h;
            if (d.TryGetValue("hold", out h) && h != null) hold = Convert.ToInt32(h);
            if (!MayPress(action)) why = "not an action the dash may press";
            else
            {
                game = Keys.GameInFront();
                if (game == null && OursInFront() && Keys.lastGame != IntPtr.Zero && Native.IsWindow(Keys.lastGame))
                {
                    // The dash itself is in front - a text box still holding the keyboard, or a
                    // click that brought the window forward. This window is the one in front, so Windows lets it
                    // hand the front back to the game; then press.
                    Native.SetForegroundWindow(Keys.lastGame);
                    game = Keys.GameInFront();
                    if (game != null) { handedBack = true; Log("press: the dash was the window in front - gave it back to Star Citizen first"); }
                }
                if (game == null) why = "Star Citizen is not the window in front" + (OursInFront() ? " - the dash is: click into the game once" : " (" + Keys.whyNot + ")");
                else
                {
                    var binds = d["binds"] as Dictionary<string, object>;
                    object k;
                    // the build is a guess (Windows would not say which program it is): with keys for one build only, that's the one
                    if (binds != null && Keys.guessed && !binds.ContainsKey(game) && binds.Count == 1) foreach (var b in binds.Keys) game = b;
                    if (binds == null || !binds.TryGetValue(game, out k) || k == null) why = "no keyboard key for it in " + game;
                    else keys = k.ToString();
                }
            }
        }
        catch (Exception e) { why = "bad request: " + e.Message; }
        List<int> codes = why == null ? Keys.Parse(keys) : null;
        if (why == null && codes == null) why = "the key '" + keys + "' is not one the dash knows how to press";
        string act = action, g = game, k2 = keys, w = why;
        bool wait = handedBack;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            if (wait) System.Threading.Thread.Sleep(80);          // let the game take the keyboard before the key goes in
            int res = w == null ? Keys.Press(codes, hold) : Keys.BLOCKED;
            bool ok = w == null && res == Keys.PRESSED;
            if (w == null && res == Keys.TOO_QUICK) w = "too quick - one press at a time";
            if (w == null && res == Keys.BLOCKED)
                w = "Windows blocked the key (error " + Keys.lastError + ") - if Star Citizen runs as administrator, run Spooner Systems as administrator too";
            Log((ok ? "pressed " : "did not press ") + act + (k2 != null ? " (" + k2 + ")" : "") + (g != null ? " in " + g : "") + (ok ? "" : " - " + w));
            string reply = "{\"type\":\"pressed\",\"action\":\"" + act + "\",\"ok\":" + (ok ? "true" : "false") +
                           ",\"why\":" + new JavaScriptSerializer().Serialize(w ?? "") + "}";
            try { BeginInvoke((Action)delegate { if (core != null) core.PostWebMessageAsString(reply); }); } catch { }
        });
    }

    // Settings > GAME FOLDER > BROWSE: the page cannot be typed into (the window
    // never takes the keyboard from the game), so the app asks with a folder picker.
    void Browse(string msg)
    {
        string start = "", chosen = null;
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(msg);
            object o;
            if (d != null && d.TryGetValue("start", out o) && o != null) start = o.ToString();
        }
        catch { }
        using (var dlg = new FolderBrowserDialog())
        {
            dlg.Description = "Pick your Star Citizen folder - the one that holds LIVE and PTU";
            dlg.ShowNewFolderButton = false;
            try { if (Directory.Exists(start)) dlg.SelectedPath = start; } catch { }
            if (dlg.ShowDialog(this) == DialogResult.OK) chosen = dlg.SelectedPath;
        }
        Log(chosen != null ? "game folder picked: " + chosen : "game folder picker cancelled");
        if (chosen != null && core != null)
            core.PostWebMessageAsString("{\"type\":\"browsed\",\"path\":" + new JavaScriptSerializer().Serialize(chosen) + "}");
    }

    // the allow-list is server\pressable.json, shared with the service and re-read
    // on every press, so adding an action needs no rebuild. Unreadable: the
    // built-in list in Keys.Allowed.
    bool MayPress(string action)
    {
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                File.ReadAllText(Path.Combine(root, "server", "pressable.json")));
            var list = d["actions"] as System.Collections.IEnumerable;
            if (list == null) return Keys.Allowed.Contains(action);
            foreach (var x in list) if (x as string == action) return true;
            return false;
        }
        catch { return Keys.Allowed.Contains(action); }
    }

    // A text box on the page has focus: take the keyboard (the window may be
    // activated for now), and hand it back to the window you were in - the game -
    // when you're done. The click that started it went to this window, so
    // Windows lets it come to the front.
    IntPtr typingFrom = IntPtr.Zero;
    void TakeKeys(bool on)
    {
        long ex = (long)Native.GetWindowLongPtr(Handle, -20);
        if (on)
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg != Handle) typingFrom = fg;
            Native.SetWindowLongPtr(Handle, -20, new IntPtr(ex & ~(long)WS_EX_NOACTIVATE));
            Native.SetForegroundWindow(Handle);
            try { ctl.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); } catch { }
            Log("typing: keyboard taken from the game for a text box");
        }
        else
        {
            Native.SetWindowLongPtr(Handle, -20, new IntPtr(ex | WS_EX_NOACTIVATE));
            if (Native.GetForegroundWindow() == Handle && typingFrom != IntPtr.Zero && Native.IsWindow(typingFrom))
                Native.SetForegroundWindow(typingFrom);
            typingFrom = IntPtr.Zero;
            Log("typing: keyboard handed back");
        }
    }

    void SetPageLock(bool on)
    {
        if (core == null) return;
        core.ExecuteScriptAsync("window.spoonerSetLock && window.spoonerSetLock(" + (on ? "true" : "false") + ")");
        locked = on; Fence();
    }

    // ------------------------------------------------------------ start up
    async Task Start()
    {
        ApplyCapture();
        Log("start on " + Target().DeviceName + " " + Target().Bounds);
        try { await MakeView(); }
        catch (Exception e)
        {
            Log("WebView2 failed: " + e);
            MessageBox.Show("Spooner Systems could not start Windows' web engine (WebView2).\n\n" + e.Message, "Spooner Systems");
            Quit();
            return;
        }
        core.NavigateToString(Waiting("STARTING"));
        if (!Solo) await Task.Run(() => StartService());
        Go();
        // the tabs that were in their own windows when the app last closed come back out
        if (!Solo) foreach (var t in OpenPops()) PopOut(t);
    }

    // the web engine, this window's view of it and the page's hooks: at the start, and again
    // after the engine itself has closed (see Rebuild)
    async Task MakeView()
    {
        {
            if (env == null)
            {
                string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpoonerSystems", cfg.port == 7820 ? "app" : "app-" + cfg.port);
                var opts = new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection,msEdgeTranslate --autoplay-policy=no-user-gesture-required");
                env = await CoreWebView2Environment.CreateAsync(null, userData, opts);
            }
            try
            {
                comp = await env.CreateCoreWebView2CompositionControllerAsync(Handle);
                if (dcomp == null)
                {
                    object dev;
                    Guid iid = typeof(IDCompositionDevice).GUID;
                    int hr = Native.DCompositionCreateDevice2(IntPtr.Zero, ref iid, out dev);
                    if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                    dcomp = (IDCompositionDevice)dev;
                    dtarget = dcomp.CreateTargetForHwnd(Handle, true);   // once per window
                }
                dvisual = dcomp.CreateVisual();                          // a new one for each engine
                dtarget.SetRoot(dvisual);
                comp.RootVisualTarget = dvisual;
                dcomp.Commit();
                // Only while the mouse is over the dash. Setting it anyway left the dash's
                // hand cursor stuck over the game: Star Citizen hides its
                // cursor in a way that never redraws it.
                comp.CursorChanged += delegate
                {
                    Native.POINT c;
                    if (Native.GetCursorPos(out c) && Bounds.Contains(c.X, c.Y)) Native.SetCursor(PageCursor());
                };
                ctl = comp;
                Log("drawing through DirectComposition - the page cannot take focus");
            }
            catch (Exception e)
            {
                // still works, but a click may then take focus from the game
                Log("composition hosting failed, using a plain web view: " + e.Message);
                comp = null;
            }
            if (comp == null) ctl = await env.CreateCoreWebView2ControllerAsync(Handle);
            ctl.DefaultBackgroundColor = BackColor;
            ctl.Bounds = ClientRectangle;
            ctl.IsVisible = true;
            core = ctl.CoreWebView2;
        }
        var st = core.Settings;
        st.AreDefaultContextMenusEnabled = false;
        st.AreDevToolsEnabled = cfg.devTools;
        st.IsZoomControlEnabled = false;
        st.IsPinchZoomEnabled = false;            // pinch belongs to the ship viewer
        st.IsSwipeNavigationEnabled = false;
        st.IsStatusBarEnabled = false;
        st.AreBrowserAcceleratorKeysEnabled = false;
        st.IsGeneralAutofillEnabled = false;
        st.IsPasswordAutosaveEnabled = false;
        core.ProcessFailed += delegate (object s, CoreWebView2ProcessFailedEventArgs e)
        {
            // which part of the web engine, why, and its exit code: what a crash report needs
            string why = "";
            try { why = " (" + e.Reason + ", exit code " + e.ExitCode + (string.IsNullOrEmpty(e.ProcessDescription) ? "" : ", " + e.ProcessDescription) + ")"; } catch { }
            // the engine itself closed (report #37, 8 Dec): this view is dead and a reload can't work. The
            // main window starts a new engine; pop-outs share the engine, so they leave it to the main window.
            bool whole = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
            Log("web engine process failed: " + e.ProcessFailedKind + why + (!whole ? " - reloading" : Solo ? " - the main window starts a new one" : " - starting a new one"));
            if (whole && Solo) return;
            Program.Crash("the web engine failed: " + e.ProcessFailedKind + why, null);   // so it can be sent as a report
            BeginInvoke((Action)delegate
            {
                if (whole) { Rebuild(); return; }
                try { Go(); }
                catch (Exception ex) { Log("reload failed (" + ex.Message + ")" + (Solo ? "" : " - starting a new web engine")); if (!Solo) Rebuild(); }
            });
        };
        core.WebMessageReceived += delegate (object s, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg = "";
            try { msg = e.TryGetWebMessageAsString() ?? ""; } catch { }
            // first, and by its prefix: the state is page data, which must never be read as an order below
            if (msg.StartsWith("mirror:", StringComparison.Ordinal)) { if (!Solo) Mirror(msg.Substring(7)); return; }
            if (msg.Contains("\"type\":\"lock\""))
            {
                bool on = msg.Contains("\"on\":true");
                if (on != locked) Log(on ? "cockpit locked - cursor kept off this screen" : "cockpit unlocked");
                locked = on;
                Fence();
            }
            else if (msg.Contains("\"type\":\"debug\"")) Log("page: " + msg);
            else if (msg.Contains("\"type\":\"overlay-set\""))
            {
                string m5 = msg;
                if (!Solo) BeginInvoke((Action)delegate
                {
                    string on5 = GameOverlay.Field(m5, "on"), sz = GameOverlay.Field(m5, "size");
                    if (on5 == "True" || on5 == "False") cfg.overlay = on5 == "True";
                    if (sz == "s" || sz == "m" || sz == "l") cfg.overlaySize = sz;
                    SaveSettings();
                    if (overlay != null) { overlay.On = cfg.overlay; overlay.Rescale(SizeOf(cfg.overlaySize)); }
                    Log("game overlay " + (cfg.overlay ? "on" : "off") + ", size " + cfg.overlaySize + " (chosen in the app)");
                    TellHost();
                });
            }
            else if (msg.Contains("\"type\":\"screen-set\"")) { string m6 = msg; if (!Solo) BeginInvoke((Action)delegate { SetScreen(GameOverlay.Field(m6, "monitor"), GameOverlay.Field(m6, "mode")); }); }
            else if (msg.Contains("\"type\":\"identify\"")) { if (!Solo) BeginInvoke((Action)Identify); }
            else if (msg.Contains("\"type\":\"inputs-set\"")) { string m7 = msg; if (!Solo) BeginInvoke((Action)delegate { if (inputs != null) inputs.Set(m7); }); }
            else if (msg.Contains("\"type\":\"inputs-seat\"")) { bool seatOn = msg.Contains("\"on\":true"); if (!Solo) BeginInvoke((Action)delegate { if (inputs != null) inputs.Seated = seatOn; }); }
            else if (msg.Contains("\"type\":\"inputs-test\"")) { if (!Solo) BeginInvoke((Action)delegate { if (inputs != null) inputs.Test(); }); }
            else if (msg.Contains("\"type\":\"inputs-cal\"")) { if (!Solo) BeginInvoke((Action)delegate { if (inputs != null) inputs.Calibrate(); }); }
            else if (msg.Contains("\"type\":\"overlay-test\"")) { if (!Solo) BeginInvoke((Action)delegate { if (overlay != null) overlay.Test(); }); }
            else if (msg.Contains("\"type\":\"overlay-done\"")) { string m4 = msg; if (!Solo) BeginInvoke((Action)delegate { if (overlay != null) overlay.Done(GameOverlay.Field(m4, "id")); }); }
            else if (msg.Contains("\"type\":\"overlay\"")) { string m4 = msg; if (!Solo) BeginInvoke((Action)delegate { if (overlay != null) overlay.ShowNote(m4); }); }
            else if (msg.Contains("\"type\":\"openurl\"")) { string u = UrlFrom(msg); if (u != null) BeginInvoke((Action)delegate { OpenInBrowser(u); }); }
            // COPY (1 Dec): the page can't take focus, so the browser's own clipboard won't work - the app does it
            else if (msg.Contains("\"type\":\"copy\"")) { string t = CopyText(msg); if (t != null) BeginInvoke((Action)delegate { try { Clipboard.SetText(t); } catch { } }); }
            else if (msg.Contains("\"type\":\"byedone\"")) { if (Solo) { if (owner != null && !owner.IsDisposed) owner.BeginInvoke((Action)owner.ByeDone); } else BeginInvoke((Action)ByeDone); }
            else if (msg.Contains("\"type\":\"quit\"")) { if (Solo) BeginInvoke((Action)CloseSolo); else { Log("closed from the X"); BeginInvoke((Action)Quit); } }
            else if (msg.Contains("\"type\":\"popout\"") && !Solo) { string m3 = msg; BeginInvoke((Action)delegate { PopOut(TabFrom(m3)); }); }
            // an org window asked for from a solo window (the ORG tab popped out, SOCIAL's cards): the main window opens it
            else if (msg.Contains("\"type\":\"popout\"") && Solo) { string m3 = msg; if (owner != null && !owner.IsDisposed) owner.BeginInvoke((Action)delegate { string t = TabFrom(m3); if (IsOrgWin(t) || IsPanelWin(t)) owner.PopOut(t); }); }
            else if (msg.Contains("\"type\":\"keys\"")) { bool on = msg.Contains("\"on\":true"); BeginInvoke((Action)delegate { TakeKeys(on); }); }
            else if (msg.Contains("\"type\":\"drag\"")) BeginInvoke((Action)BeginMove);
            else if (msg.Contains("\"type\":\"panelsize\"")) { string m5 = msg; BeginInvoke((Action)delegate { PanelSize(m5); }); }
            else if (msg.Contains("\"type\":\"fill\"")) BeginInvoke((Action)ToggleFill);
            else if (msg.Contains("\"type\":\"update-apply\"")) BeginInvoke((Action)ApplyUpdate);
            else if (msg.Contains("\"type\":\"pin\"")) { bool on = msg.Contains("\"on\":true"); BeginInvoke((Action)delegate { SetPin(on); }); }
            else if (msg.Contains("\"type\":\"press\"")) OnPress(msg);
            else if (msg.Contains("\"type\":\"browse\"")) { string m2 = msg; BeginInvoke((Action)delegate { Browse(m2); }); }
        };
        // links never open a browser window
        core.NewWindowRequested += delegate (object s, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; };
        // a page load that failed (the page reloaded itself while the service was
        // restarting, 28 Nov) would leave an error page on the Edge: try again
        // A pop-out loaded twice: its STARTING screen was cut short by the real page at once,
        // reported as a failure (ConnectionAborted), and the retry loaded the page again 2 s later
        core.NavigationStarting += delegate (object s, CoreWebView2NavigationStartingEventArgs e) { lastNav = e.NavigationId; if ((e.Uri ?? "").StartsWith("data:")) waitNavs.Add(e.NavigationId); };
        core.NavigationCompleted += delegate (object s, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess) { TellHost(); if (!Solo) TellPopped(); return; }
            if (waitNavs.Remove(e.NavigationId) || e.NavigationId != lastNav) return;   // a STARTING / waiting screen, or replaced by a newer load: not a failure
            Log("page did not load (" + e.WebErrorStatus + ") - trying again in 2 s");
            StopRetry();
            var t = retry = new System.Windows.Forms.Timer { Interval = 2000 };
            // a pop-out put back on the bar inside those 2 s has no web view left to load into
            // (crash report #20, 1 Dec): skip the retry then, never throw
            t.Tick += delegate
            {
                t.Stop(); t.Dispose(); if (retry == t) retry = null;
                if (IsDisposed || Disposing) return;
                try { Go(); }
                catch (InvalidOperationException) { Log("page retry skipped: the window had closed"); }
            };
            t.Start();
        };
    }

    // A NEW WEB ENGINE (report #37, 8 Dec): the engine's own process closed (exit code 259), the
    // reload after it threw on the dead view, and the dash stayed blank until the app was started
    // again. Now the main window lets the dead view go and starts a new engine in the same window.
    // Pop-outs run on the same engine, so they close and open again on the new one, where they were.
    bool rebuilding;
    async void Rebuild()
    {
        if (rebuilding || Solo || IsDisposed || Disposing) return;
        rebuilding = true;
        StopRetry();
        var reopen = new List<string>();
        foreach (var kv in new List<KeyValuePair<string, DashForm>>(pops))
            if (!kv.Value.IsDisposed) { reopen.Add(kv.Key); try { kv.Value.Close(); } catch { } }
        var old = ctl;
        comp = null; ctl = null; core = null; env = null;           // nothing sends to the dead view meanwhile
        try { if (old != null) old.Close(); } catch { }
        try
        {
            await MakeView();
            if (ctl != null) ctl.Bounds = ClientRectangle;
            Go();
            foreach (var t in reopen) PopOut(t);
            Log("web engine started again" + (reopen.Count > 0 ? " (" + reopen.Count + " pop-out window(s) opened again)" : ""));
        }
        catch (Exception e)
        {
            Log("could not start the web engine again: " + e.Message);
            Program.Crash("the web engine could not start again: " + e.Message, null);
        }
        finally { rebuilding = false; }
    }

    void Go()
    {
        if (core == null) return;                                  // between engines (see Rebuild)
        if (Solo && ServiceUp()) { core.Navigate(URL + "?solo=" + SoloQuery(solo) + "&host=window"); return; }
        if (ServiceUp()) { core.Navigate(URL + (Windowed ? "?host=window" : "")); return; }
        core.NavigateToString(Waiting("THE DASHBOARD SERVICE IS NOT RUNNING - SEE data" + (char)92 + "app.log"));
        // keep looking: the page comes back by itself once the service is up again
        var t = new System.Windows.Forms.Timer { Interval = 3000 };
        t.Tick += delegate { t.Stop(); t.Dispose(); Go(); };
        t.Start();
    }

    static string Waiting(string what)
    {
        return "<html><body style='margin:0;background:#04080d;color:#5fd8f5;font:22px Bahnschrift,sans-serif;letter-spacing:.2em;" +
               "display:grid;place-items:center;height:100vh'>SPOONER // SYSTEMS &nbsp; <span style='color:#86a2b3'>" + what + "</span></body></html>";
    }

    static bool ServiceUp()
    {
        try
        {
            var rq = (HttpWebRequest)WebRequest.Create(URL + "api/config");
            rq.Timeout = 800;
            rq.Proxy = null;
            using (var r = (HttpWebResponse)rq.GetResponse()) return r.StatusCode == HttpStatusCode.OK;
        }
        catch { return false; }
    }

    void StartService()
    {
        if (ServiceUp()) { Log("service already running"); return; }
        string py = FindPython();
        if (py == null) { Log("no Python found - set \"python\" in data\\window.json"); return; }
        try
        {
            string script = Path.Combine(root, "server", "dash_server.py");
            if (!File.Exists(script)) script = Path.Combine(root, "server", "dash_server.pyc");
            var psi = new ProcessStartInfo(py, "\"" + script + "\"");
            psi.WorkingDirectory = root;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.EnvironmentVariables["SPOONER_PORT"] = cfg.port.ToString();
            if (cfg.bind.Length > 0) psi.EnvironmentVariables["SPOONER_BIND"] = cfg.bind;
            server = Process.Start(psi);
            Log("service started with " + py);
        }
        catch (Exception e) { Log("service did not start: " + e.Message); return; }
        for (int i = 0; i < 60 && !ServiceUp(); i++) Thread.Sleep(250);
    }

    string FindPython()
    {
        if (cfg.python.Length > 0 && File.Exists(cfg.python)) return cfg.python;
        string bundled = Path.Combine(root, "runtime", "python", "python.exe");
        if (File.Exists(bundled)) return bundled;
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try
            {
                // python.exe, not pythonw.exe: started with no window anyway, and it is the one
                // Windows Firewall already lets on the network (for OBS on the streaming PC)
                string p = Path.Combine(dir.Trim(), "python.exe");
                if (dir.Trim().Length > 0 && File.Exists(p) && !p.Contains("WindowsApps")) return p;
            }
            catch { }
        }
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python");
        if (Directory.Exists(local))
            foreach (string d in Directory.GetDirectories(local))
                if (File.Exists(Path.Combine(d, "python.exe"))) return Path.Combine(d, "python.exe");
        return null;
    }

    // ------------------------------------------------------------ tray
    void BuildTray()
    {
        tray = new NotifyIcon();
        tray.Icon = Icon ?? SystemIcons.Application;
        tray.Text = cfg.name;
        tray.Visible = true;
        tray.DoubleClick += delegate { BringBack(); };
        var menu = new ContextMenuStrip();
        menu.Opening += delegate { FillMenu(menu); };
        FillMenu(menu);
        tray.ContextMenuStrip = menu;
        overlay = new GameOverlay(Log, OverlayBlocked) { On = cfg.overlay, BannerScale = SizeOf(cfg.overlaySize) };
        inputs = new InputStrip(Log, m => { try { if (core != null) core.PostWebMessageAsString(m); } catch { } });   // stick inputs: off until the page sends what to show
        Log("game overlay " + (cfg.overlay ? "on" : "off") + (GameOverlay.AnyWindow ? " (test: over any window)" : ""));
    }
    GameOverlay overlay;
    InputStrip inputs;
    bool overlayBlockedSaid;
    static float SizeOf(string s) { return s == "s" ? 0.8f : s == "l" ? 1.3f : 1f; }
    // Star Citizen in exclusive Fullscreen: nothing can show over it, so say so once
    void OverlayBlocked()
    {
        if (overlayBlockedSaid || core == null) return;
        overlayBlockedSaid = true;
        Log("game overlay: the game is in exclusive fullscreen - it needs Borderless");
        try { core.PostWebMessageAsString("{\"type\":\"overlay-blocked\"}"); } catch { }
    }

    void FillMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var head = new ToolStripMenuItem(cfg.name);
        head.Enabled = false;
        menu.Items.Add(head);
        menu.Items.Add(new ToolStripSeparator());
        var lk = new ToolStripMenuItem(locked ? "Unlock the cockpit" : "Lock the cockpit (keep the mouse off it)");
        lk.Checked = locked;
        lk.Click += delegate { SetPageLock(!locked); };
        menu.Items.Add(lk);
        if (Windowed)
        {
            var pin = new ToolStripMenuItem("Keep on top");
            pin.Checked = cfg.pinned;
            pin.Click += delegate { SetPin(!cfg.pinned); };
            menu.Items.Add(pin);
            if (WindowState == FormWindowState.Maximized)
            {
                var back = new ToolStripMenuItem("Back to its own size (stop filling the screen)");
                back.Click += delegate { Unfill(); };
                menu.Items.Add(back);
            }
            var reset =new ToolStripMenuItem("Reset the window (16:9, middle of the screen)");
            reset.Click += delegate { cfg.winW = 0; placed = false; PlaceWindow(); Remember(); };
            menu.Items.Add(reset);
        }
        // one Screen menu (7 Dec): the same choices as Settings > SCREEN, numbered as on its map
        var scr = new ToolStripMenuItem("Screen");
        var auto = new ToolStripMenuItem("Automatic (the Edge-sized screen, or a 32:9 one)");
        auto.Checked = cfg.monitor.Length == 0;
        auto.Click += delegate { SetScreen("", cfg.mode); };
        scr.DropDownItems.Add(auto);
        foreach (var s in Screen.AllScreens)
        {
            var it = new ToolStripMenuItem(ScreenNo(s) + "   " + s.Bounds.Width + " x " + s.Bounds.Height + (s.Primary ? "   (main)" : ""));
            string dev = s.DeviceName;
            it.Checked = string.Equals(cfg.monitor, dev, StringComparison.OrdinalIgnoreCase);
            it.Click += delegate { SetScreen(dev, cfg.mode); };
            scr.DropDownItems.Add(it);
        }
        scr.DropDownItems.Add(new ToolStripSeparator());
        var fill = new ToolStripMenuItem("Fill the screen");
        fill.Checked = !Windowed;
        fill.Click += delegate { if (Windowed) SetScreen(cfg.monitor, "edge"); };
        scr.DropDownItems.Add(fill);
        var flo = new ToolStripMenuItem("Floating window");
        flo.Checked = Windowed;
        flo.Click += delegate { if (!Windowed) SetScreen(cfg.monitor, "window"); };
        scr.DropDownItems.Add(flo);
        scr.DropDownItems.Add(new ToolStripSeparator());
        var idf = new ToolStripMenuItem("Identify screens");
        idf.Click += delegate { Identify(); };
        scr.DropDownItems.Add(idf);
        menu.Items.Add(scr);
        var ov = new ToolStripMenuItem("Game overlay (invites over the game - Borderless)");
        ov.Checked = cfg.overlay;
        ov.Click += delegate { cfg.overlay = !cfg.overlay; SaveSettings(); if (overlay != null) overlay.On = cfg.overlay; Log("game overlay " + (cfg.overlay ? "on" : "off")); TellHost(); };
        menu.Items.Add(ov);
        var cap = new ToolStripMenuItem("Hide from OBS and screenshots");
        cap.Checked = cfg.hideFromCapture;
        cap.Click += delegate { cfg.hideFromCapture = !cfg.hideFromCapture; SaveSettings(); ApplyCapture(); };
        menu.Items.Add(cap);
        var reload = new ToolStripMenuItem("Reload");
        reload.Click += delegate { if (core != null) Go(); };
        menu.Items.Add(reload);
        // for a bug report: the logs zipped onto the Desktop (the service does it), or the folder
        var report = new ToolStripMenuItem("Save a crash report");
        report.Click += delegate
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { using (var wc = new WebClient()) wc.UploadString(URL + "api/report", "POST", "{}"); }
                catch { try { Process.Start("explorer.exe", "\"" + data + "\""); } catch { } }
            });
        };
        menu.Items.Add(report);
        var folder = new ToolStripMenuItem("Open the app folder");
        folder.Click += delegate { Process.Start("explorer.exe", "\"" + root + "\""); };
        menu.Items.Add(folder);
        menu.Items.Add(new ToolStripSeparator());
        var quit = new ToolStripMenuItem("Quit");
        quit.Click += delegate { Quit(); };
        menu.Items.Add(quit);
    }

    // the tray icon, double-clicked: the window in front, on a screen
    void BringBack()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (Windowed) PlaceWindow();
        Show();
        bool top = TopMost; TopMost = true; TopMost = top;     // to the front without taking focus
    }

    // Settings > UPDATES > INSTALL: the service has unpacked the new version and
    // written data\update\apply.ps1, which waits for this app to close, copies the
    // new files over (never data\), and starts it again
    void ApplyUpdate()
    {
        string ps1 = Path.Combine(data, "update", "apply.ps1");
        if (!File.Exists(ps1)) { Log("update: nothing to install"); return; }
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + ps1 + "\" -AppPid " + Process.GetCurrentProcess().Id);
            psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.WorkingDirectory = root;
            Process.Start(psi);
            Log("update: installing, then starting again");
            Quit();
        }
        catch (Exception e) { Log("update: could not start the installer: " + e.Message); }
    }

    // start again a moment after this one has gone (one copy at a time)
    void Relaunch()
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c timeout /t 2 /nobreak >nul & start \"\" \"" + Application.ExecutablePath + "\"");
            psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.WorkingDirectory = root;
            Process.Start(psi);
        }
        catch (Exception e) { Log("could not restart: " + e.Message); }
        Quit();
    }

    // Quitting: first each window tells the party server it's going (window.spoonerBye),
    // so your party and friends see you offline at once rather than 20 s later. Each answers
    // "byedone"; after 1.5 s it quits anyway.
    bool quitting, gone;
    int byeWaiting;
    void Quit()
    {
        if (quitting) return;
        quitting = true;
        locked = false;
        try { Fence(); } catch { }
        var cores = new List<CoreWebView2>();
        if (core != null) cores.Add(core);
        foreach (var f in pops.Values) if (!f.IsDisposed && f.core != null) cores.Add(f.core);
        byeWaiting = cores.Count;
        foreach (var c in cores)
        {
            try { c.ExecuteScriptAsync("window.spoonerBye ? window.spoonerBye() : chrome.webview.postMessage('{\"type\":\"byedone\"}')"); }
            catch { byeWaiting--; }
        }
        if (byeWaiting <= 0) { Gone(); return; }
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += delegate { t.Stop(); Gone(); };
        t.Start();
    }
    void ByeDone() { if (--byeWaiting <= 0) Gone(); }

    // Signing in: the page asks for the sign-in page in the person's own browser.
    // Only these places, so a page can never make it open anything else.
    // what the page may put on the clipboard: a short line of text (a friend code), nothing else
    static string CopyText(string msg)
    {
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(msg);
            object o; if (!d.TryGetValue("text", out o) || o == null) return null;
            string t = o.ToString();
            if (t.Length == 0 || t.Length > 64) return null;
            foreach (char c in t) if (char.IsControl(c)) return null;
            return t;
        }
        catch { }
        return null;
    }
    static string UrlFrom(string msg)
    {
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(msg);
            object o; if (!d.TryGetValue("url", out o) || o == null) return null;
            Uri u; if (!Uri.TryCreate(o.ToString(), UriKind.Absolute, out u)) return null;
            string h = u.Host.ToLowerInvariant();
            // discord.com too (6 Dec): 0.1.47 dropped Discord sign-in links, so the party server sends them by way of itself
            if (u.Scheme == "https" && (h == "id.twitch.tv" || h == "discord.com" || h == "party.citizenspooner.com")) return u.AbsoluteUri;
            if (u.Scheme == "http" && (h == "127.0.0.1" || h == "localhost")) return u.AbsoluteUri;   // a test party server
        }
        catch { }
        return null;
    }
    void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); Log("sign-in page opened in the browser"); }
        catch (Exception e) { Log("could not open the browser: " + e.Message); }
    }
    void Gone()
    {
        if (gone) return;
        gone = true;
        try { tray.Visible = false; } catch { }
        try
        {
            if (server != null && !server.HasExited) { server.Kill(); Log("service stopped"); }
        }
        catch { }
        Log("quit");
        Application.Exit();
    }

    // ------------------------------------------------------------ tabs in their own windows
    static string TabName(string t)
    {
        switch (t) { case "suit": return "On Foot"; case "flight": return "Flight"; case "ground": return "Ground"; case "mfd": return "MFD"; case "fleet": return "Social"; case "org": return "Org"; case "keys": return "Keybinds"; }
        if (IsOrgWin(t)) return "Org";
        if (IsPanelWin(t)) return t.StartsWith("mfd:") ? "MFD" : "Panel";
        return t;
    }

    static string TabFrom(string msg)
    {
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(msg);
            object t;
            if (d.TryGetValue("tab", out t) && t != null && t.ToString() == "panel")      // a panel or an MFD page (6 Dec)
            {
                object o; string k = null;
                if (d.TryGetValue("mfd", out o) && o != null) k = "mfd:" + o; else if (d.TryGetValue("panel", out o) && o != null) k = "panel:" + o;
                return IsPanelWin(k) ? k : null;
            }
            if (d.TryGetValue("tab", out t) && t != null && Array.IndexOf(TABS, t.ToString()) >= 0)
            {
                object o;   // an org's own window: tab "org" with its id (letters, digits, - and _ only)
                if (t.ToString() == "org" && d.TryGetValue("org", out o) && o != null && System.Text.RegularExpressions.Regex.IsMatch(o.ToString(), "^[A-Za-z0-9_-]{1,40}$")) return "org:" + o;
                return t.ToString();
            }
        }
        catch { }
        return null;
    }

    // the main window: open a tab in its own window, or bring it forward if it's already out
    void PopOut(string tab)
    {
        if (tab == null || core == null) return;
        DashForm f;
        if (pops.TryGetValue(tab, out f) && !f.IsDisposed) { f.BringBack(); return; }
        f = new DashForm(tab, this, env);
        pops[tab] = f;
        f.Show();
        SetPopOpen(tab, true);
        Log("tab in its own window: " + tab);
        TellPopped();
    }

    // a solo window closed by the person: the tab goes back on the main bar
    void PopClosed(string tab)
    {
        pops.Remove(tab);
        SetPopOpen(tab, false);
        Log("tab back on the bar: " + tab);
        TellPopped();
    }

    void TellPopped()
    {
        if (core == null) return;
        var open = new List<string>();
        foreach (var kv in pops) if (!kv.Value.IsDisposed) open.Add(kv.Key);
        try { core.PostWebMessageAsString("{\"type\":\"popped\",\"tabs\":" + new JavaScriptSerializer().Serialize(open) + "}"); } catch { }
    }

    void CloseSolo() { closingSolo = true; Close(); }

    // a panel's window: the page says how big its box is (CSS pixels, and the screen's scale). The window
    // takes that shape at the same scale as before - 1x the first time - kept between half and twice.
    void PanelSize(string msg)
    {
        if (!IsPanelWin(solo) || IsDisposed) return;
        try
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(msg);
            double w = Convert.ToDouble(d["w"]), h = Convert.ToDouble(d["h"]), dpr = d.ContainsKey("dpr") ? Convert.ToDouble(d["dpr"]) : 1;
            if (w < 20 || h < 20 || w > 4000 || h > 3000) return;
            dpr = Clamp(dpr, 0.5, 4);
            double oldW = natW;
            bool saved = cfg.winW > 0 && cfg.winH > 0;
            natW = w * dpr; natH = h * dpr;
            object o;
            if (d.TryGetValue("name", out o) && o != null && o.ToString().Length > 0 && o.ToString().Length <= 40)
                Text = cfg.name + " - " + System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(o.ToString().ToLowerInvariant());
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            double k = oldW > 0 && saved ? Width / oldW : saved ? Width / natW : 1;          // the scale it was at
            k = Clamp(k, PANEL_MIN, PANEL_MAX);
            int iw = (int)Math.Round(natW * k), ih = (int)Math.Round(natH * k);
            if (iw != Width || ih != Height) Size = new Size(iw, ih);
            Remember();
            Log("panel window " + solo + ": " + iw + "x" + ih + " (" + k.ToString("0.00") + "x)");
        }
        catch { }
    }

    // where each tab's window was, whether it's kept on top, and whether it was open: data\popouts.json
    string PopsPath { get { return Path.Combine(data, "popouts.json"); } }
    Dictionary<string, object> ReadPops()
    {
        try { if (File.Exists(PopsPath)) return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(PopsPath)) ?? new Dictionary<string, object>(); }
        catch { }
        return new Dictionary<string, object>();
    }
    Dictionary<string, object> PopEntry(Dictionary<string, object> all, string tab)
    {
        object o; var e = all.TryGetValue(tab, out o) ? o as Dictionary<string, object> : null;
        if (e == null) { e = new Dictionary<string, object>(); e["pinned"] = true; all[tab] = e; }
        return e;
    }
    void WritePops(Dictionary<string, object> all) { try { File.WriteAllText(PopsPath, new JavaScriptSerializer().Serialize(all)); } catch { } }
    List<string> OpenPops()
    {
        var list = new List<string>();
        foreach (var kv in ReadPops())
        {
            var e = kv.Value as Dictionary<string, object>; object o;
            if (e != null && e.TryGetValue("open", out o) && o is bool && (bool)o && (Array.IndexOf(TABS, kv.Key) >= 0 || IsPanelWin(kv.Key))) list.Add(kv.Key);
        }
        return list;
    }
    void SetPopOpen(string tab, bool open) { var all = ReadPops(); PopEntry(all, tab)["open"] = open; WritePops(all); }
    void LoadPop()
    {
        var e = PopEntry(ReadPops(), solo); object o;
        cfg.winX = e.TryGetValue("x", out o) && o is int ? (int)o : 0; cfg.winY = e.TryGetValue("y", out o) && o is int ? (int)o : 0;
        cfg.winW = e.TryGetValue("w", out o) && o is int ? (int)o : 0; cfg.winH = e.TryGetValue("h", out o) && o is int ? (int)o : 0;
        cfg.pinned = !(e.TryGetValue("pinned", out o) && o is bool) || (bool)o;           // kept on top unless unpinned
        object o2;
        if (IsPanelWin(solo) && e.TryGetValue("nw", out o) && o is int && e.TryGetValue("nh", out o2) && o2 is int) { natW = (int)o; natH = (int)o2; }
    }
    void SavePop()
    {
        var all = ReadPops(); var e = PopEntry(all, solo);
        e["x"] = cfg.winX; e["y"] = cfg.winY; e["w"] = cfg.winW; e["h"] = cfg.winH; e["pinned"] = cfg.pinned;
        if (IsPanelWin(solo) && natW > 0) { e["nw"] = (int)Math.Round(natW); e["nh"] = (int)Math.Round(natH); }
        WritePops(all);
    }

    System.Windows.Forms.Timer retry;          // trying a failed page load again
    ulong lastNav;                             // the newest page load started: an older one cut short by it isn't a failure
    readonly HashSet<ulong> waitNavs = new HashSet<ulong>();   // the app's own waiting screens (NavigateToString)
    void StopRetry() { if (retry != null) { retry.Stop(); retry.Dispose(); retry = null; } }
    protected override void OnFormClosed(FormClosedEventArgs e) { StopRetry(); base.OnFormClosed(e); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        Unpin();                                                // never leave the game's pointer held
        if (Solo)
        {
            // the person closed it: back on the main bar. The app quitting: it opens again next time.
            if (closingSolo || e.CloseReason == CloseReason.UserClosing) { if (owner != null && !owner.IsDisposed) owner.PopClosed(solo); }
            base.OnFormClosing(e);
            return;
        }
        // On the Edge only Quit (tray) closes it. A floating window closes like any
        // app: the taskbar's Close window, or Alt+F4 - a proper Quit, service and all.
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; if (Windowed) BeginInvoke((Action)Quit); return; }
        base.OnFormClosing(e);
    }

    // ------------------------------------------------------------ settings and log
    void LoadSettings()
    {
        try
        {
            if (File.Exists(settingsPath))
            {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(settingsPath));
                object v;
                if (d.TryGetValue("monitor", out v) && v != null) cfg.monitor = v.ToString();
                if (d.TryGetValue("hideFromCapture", out v) && v is bool) cfg.hideFromCapture = (bool)v;
                if (d.TryGetValue("python", out v) && v != null) cfg.python = v.ToString();
                if (d.TryGetValue("devTools", out v) && v is bool) cfg.devTools = (bool)v;
                if (d.TryGetValue("port", out v) && v is int) cfg.port = (int)v;
                if (d.TryGetValue("name", out v) && v != null) cfg.name = v.ToString();
                if (d.TryGetValue("mode", out v) && v != null) cfg.mode = v.ToString();
                if (d.TryGetValue("winX", out v) && v is int) cfg.winX = (int)v;
                if (d.TryGetValue("winY", out v) && v is int) cfg.winY = (int)v;
                if (d.TryGetValue("winW", out v) && v is int) cfg.winW = (int)v;
                if (d.TryGetValue("winH", out v) && v is int) cfg.winH = (int)v;
                if (d.TryGetValue("pinned", out v) && v is bool) cfg.pinned = (bool)v;
                if (d.TryGetValue("overlay", out v) && v is bool) cfg.overlay = (bool)v;
                if (d.TryGetValue("overlaySize", out v) && v != null && "sml".Contains(v.ToString()) && v.ToString().Length == 1) cfg.overlaySize = v.ToString();
                if (d.TryGetValue("bind", out v) && v != null) cfg.bind = v.ToString();
            }
        }
        catch (Exception e) { Log("window.json unreadable, using defaults: " + e.Message); }
        if (!Solo) SaveSettings();          // a solo window keeps its own place (popouts.json)
    }

    void SaveSettings()
    {
        if (Solo) { SavePop(); return; }
        try
        {
            var d = new Dictionary<string, object>();
            d["monitor"] = cfg.monitor; d["hideFromCapture"] = cfg.hideFromCapture; d["python"] = cfg.python; d["devTools"] = cfg.devTools;
            d["port"] = cfg.port; d["name"] = cfg.name; d["mode"] = cfg.mode;
            d["winX"] = cfg.winX; d["winY"] = cfg.winY; d["winW"] = cfg.winW; d["winH"] = cfg.winH; d["pinned"] = cfg.pinned; d["bind"] = cfg.bind; d["overlay"] = cfg.overlay; d["overlaySize"] = cfg.overlaySize;
            File.WriteAllText(settingsPath, new JavaScriptSerializer().Serialize(d));
        }
        catch { }
    }

    void Log(string s)
    {
        try { File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + s + "\r\n"); } catch { }
    }
}
