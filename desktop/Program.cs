// ASCII Bloom desktop host: shows wallpaper/index.html behind the desktop icons on every screen.
// Tray menu is the whole UI: Scene, Flower, Time, Regrow, on/off, Pause, Start with Windows, Exit. Suspends itself when a maximised/fullscreen app covers a screen
// or the session is locked, so it costs ~nothing while you're working.
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

static partial class Program
{
    const string Url = "https://bloom.local/index.html?hud=0&fps=auto&themes=love"; // fps=auto: 30 while something moves fast, 15 once it just sways // themes=love: auto or love (tray > Theme) only // ponytail: 30 fps halves CPU vs the page's 60; raise here if you want it smoother
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsciiBloom");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", AppKey = @"Software\AsciiBloom";

    static CoreWebView2Environment env;
    static readonly List<Wall> walls = new();
    static bool userPaused, locked;
    static NotifyIcon tray;

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        // WebView2 throws "invalid state" (0x8007139F) when a call overlaps a suspend/resume; from an async void that reached
        // the user as .NET's crash dialog. Every UI-thread error lands here: log it and carry on (what "Continue" did).
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log(e.Exception); // only logged: these are mostly harmless overlaps; real breakage is caught by Watchdog, which notifies
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log(e.ExceptionObject as Exception);
            if (e.IsTerminating) MessageBox.Show("ASCII Bloom stopped because of an error.\n\nDetails: " + LogText, "ASCII Bloom", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        using var mutex = new Mutex(true, "AsciiBloom.SingleInstance", out bool first);
        if (!first)
        {
            // already running (started again from Explorer, a shortcut, a newer exe...): ask, then this copy takes over
            if (MessageBox.Show("ASCII Bloom is already running.\n\nClose it and reload?", "ASCII Bloom",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("AsciiBloom"))
                if (p.Id != Environment.ProcessId) try { p.Kill(); p.WaitForExit(3000); } catch { }
            try { if (!mutex.WaitOne(3000)) return; } catch (AbandonedMutexException) { } // the killed copy never released it: ours now
        }
        // We hold the single-instance lock, so any other AsciiBloom.exe still running is a stuck one: older builds hung in
        // .NET's shutdown after Exit and stayed in memory, invisible, locking their exe file. End them, so the old file
        // can be deleted or replaced.
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("AsciiBloom"))
            if (p.Id != Environment.ProcessId) try { p.Kill(); } catch { }

        // anything failing before the tray exists would otherwise end the process with no sign at all
        try { Setup(); }
        catch (Exception e)
        {
            Log(e);
            if (tray != null) tray.Visible = false;
            MessageBox.Show($"ASCII Bloom couldn't start:\n\n{e.Message}\n\nDetails: {LogText}", "ASCII Bloom", MessageBoxButtons.OK, MessageBoxIcon.Error);
            TerminateProcess(GetCurrentProcess(), 1);
        }
        Application.Run();
        // Everything is already cleaned up in ApplicationExit (webviews, hooks, tray icon, wallpaper). .NET's own shutdown
        // after Main (ProcessExit handlers) was seen to hang, leaving a windowless AsciiBloom.exe behind after Exit:
        // end the process here instead. Handles (the single-instance mutex too) are released by Windows.
        mutex.Dispose();
        TerminateProcess(GetCurrentProcess(), 0);
    }

    static MsgWindow msgWin;
    static void Setup()
    {
        off = Registry.CurrentUser.OpenSubKey(AppKey)?.GetValue("Off") is 1;
        // the page is embedded in the exe; write it out so it gets a real origin (location.search works).
        // Not fatal: if antivirus or a closing copy holds the file, last run's copy still works (no copy at all: the page fails to load and Watchdog says so)
        try
        {
            Directory.CreateDirectory(Path.Combine(Dir, "web"));
            using var s = typeof(Program).Assembly.GetManifestResourceStream("index.html");
            using var f = File.Create(Path.Combine(Dir, "web", "index.html")); s.CopyTo(f);
        }
        catch (Exception e) { Log(e); }

        bool firstRun = FirstRunAutostart();

        // ---- tray: the whole UI. Scene / Flower / Time submenus; ticks come from the saved params ----
        var menu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = false };
        var scene = Pick("Scene", "mode", "garden", Scenes, v => $"setMode('{v}')");
        var flower = Pick("Flower", "flower", "bougainvillea", Flowers, v => $"setFlower('{v}')");
        var time = Pick("Time of day", "time", "auto", Times, v => $"unpin();setTime('{v}')");
        var theme = Pick("Theme", "theme", "auto", new[] { ("Auto", "auto"), ("Love", "love") }, v => $"setTheme('{v}')");
        // Store install: the manifest's startup task does it, switched on/off in Windows' Startup apps page
        var auto = new ToolStripMenuItem(Packaged ? "Start with Windows..." : "Start with Windows") { CheckOnClick = !Packaged };
        auto.Click += (_, _) => { if (Packaged) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); else SetAutostart(auto.Checked); };
        var onItem = new ToolStripMenuItem("Wallpaper on") { CheckOnClick = true };
        onItem.Click += (_, _) => SetOff(!onItem.Checked);
        var pause = new ToolStripMenuItem("Pause") { CheckOnClick = true };
        pause.Click += (_, _) => { userPaused = pause.Checked; UpdatePause(); };
        var regrow = new ToolStripMenuItem("Regrow", null, (_, _) => RunAll("newScene()"));
        menu.Items.AddRange(new ToolStripItem[] { scene, flower, time, theme, regrow, new ToolStripSeparator(), onItem, pause, auto, new ToolStripSeparator(),
                                                  new ToolStripMenuItem("Exit", null, (_, _) => Application.Exit()) });
        menu.Opening += (_, _) =>
        {
            onItem.Checked = !off; pause.Checked = userPaused; auto.Checked = !Packaged && AutostartOn();
            scene.Enabled = flower.Enabled = time.Enabled = theme.Enabled = pause.Enabled = regrow.Enabled = !off;
            if (Sceneries.Contains(Cur("mode", "garden"))) flower.Enabled = false; // aurora / koi / space have no flower
        };
        tray = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath), Text = "ASCII Bloom", ContextMenuStrip = menu, Visible = true };
        // left click opens the same menu (NotifyIcon only does that on right click; ShowContextMenu is private)
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(tray, null); };
        if (firstRun)
            tray.ShowBalloonTip(6000, "ASCII Bloom is running",
                "Click the flower icon in the tray to pick a scene, flower or time of day.", ToolTipIcon.None);
        if (pendingWarn != null) Warn(pendingWarn, true); // raised before the tray existed (autostart setup)

        msgWin = new MsgWindow(); // Explorer restart / display change -> rebuild
        // display changes: Windows fires several while it settles after login (resolution, scaling). Wait for them to stop,
        // and rebuild only if the screens really changed; otherwise every one restarted the flowers.
        var displayTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        displayTimer.Tick += (_, _) => { displayTimer.Stop(); if (ScreensKey() != builtFor) Rebuild("display change"); };
        SystemEvents.DisplaySettingsChanged += (_, _) => { displayTimer.Stop(); displayTimer.Start(); };
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) locked = true;
            if (e.Reason == SessionSwitchReason.SessionUnlock) locked = false;
            UpdatePause();
        };
        var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) => { Watchdog(); UpdatePause(); SaveSettings(); };
        timer.Start();
        // react at once when you switch windows, minimise/restore or finish moving one; the timer above stays as the backstop.
        // Debounced: at MINIMIZESTART the window is still animating away, and one Alt+Tab fires several events.
        soon.Tick += (_, _) => { soon.Stop(); UpdatePause(); };
        foreach (var (a, b) in new[] { (0x0003u, 0x0003u) /*FOREGROUND*/, (0x000Bu, 0x000Bu) /*MOVESIZEEND*/, (0x0016u, 0x0017u) /*MINIMIZESTART..END*/ })
            SetWinEventHook(a, b, IntPtr.Zero, windowProc, 0, 0, 0 /*out of context: delivered on this thread*/);

        Application.ApplicationExit += (_, _) => { tray.Visible = false; Clear(); RestoreWallpaper(); };
        Rebuild("start");
    }

    // ---- errors the user must see: a tray notification, and the tray tooltip says it until things work again ----
    const string LogText = @"%LOCALAPPDATA%\AsciiBloom\log.txt";
    static string pendingWarn, lastWarn; static long lastWarnAt;
    static readonly System.Windows.Forms.Timer replay = NewReplay();
    // a balloon sent while the taskbar is being (re)made is lost: TaskbarCreated shows it again once the icon is back
    static System.Windows.Forms.Timer NewReplay() { var t = new System.Windows.Forms.Timer { Interval = 3000 }; t.Tick += (_, _) => { t.Stop(); if (pendingWarn != null) Warn(pendingWarn, true); }; return t; }
    static void Warn(string text, bool again = false)
    {
        if (!again && text == lastWarn && Environment.TickCount64 - lastWarnAt < 600_000) return; // the same notice at most every 10 min
        if (!again) Log(null, "warn: " + text);
        pendingWarn = text;
        if (tray == null) return; // shown as soon as the tray exists
        lastWarn = text; lastWarnAt = Environment.TickCount64;
        string tip = "ASCII Bloom: " + text; tray.Text = tip.Length > 63 ? tip[..63] : tip;
        tray.ShowBalloonTip(10000, "ASCII Bloom", text, ToolTipIcon.Warning);
    }
    static void WarnOver() { if (pendingWarn == null) return; pendingWarn = null; lastWarn = null; if (tray != null) tray.Text = "ASCII Bloom"; }

    // ---- watchdog (every 1.5 s): a wall that broke is rebuilt without waiting for an event that may never come ----
    // Explorer re-making the desktop at logon (it takes our window down with it), a start that aborted, a WebView2 crash,
    // a page that never loaded: all of these used to leave the tray running and the desktop empty.
    static IntPtr builtHost; static bool onFallback; static int failStreak; static long lastFix, lastProbe;
    static void Watchdog()
    {
        if (off || walls.Count == 0) return; // nothing built: Rebuild's own retries (waiting for Explorer / WebView2) handle that
        long now = Environment.TickCount64;
        string why = !IsWindow(builtHost) ? "desktop window gone" : string.Join(", ", walls.Select(w => w.Why).Where(s => s != null));
        // on the Progman fallback (slow logon): move to the proper wallpaper layer once Explorer has made it
        if (why == "" && onFallback && !ForceFallback && now - lastProbe > 10000)
        {
            lastProbe = now;
            if (FindWallpaperHost(0, out _) != IntPtr.Zero) why = "wallpaper layer appeared";
        }
        if (why == "") return;
        if (failStreak >= 3 && now - lastFix < 30000) return; // keeps failing: retry every 30 s, not every tick
        lastFix = now;
        if (++failStreak >= 3) Warn("The wallpaper keeps failing to load; still retrying. Details: " + LogText);
        Rebuild("watchdog: " + why);
    }
    static void WallLoaded() { failStreak = 0; WarnOver(); }

    // "Show original wallpaper": no walls at all (webviews closed, ~0 cost), Windows' own wallpaper repainted
    static bool off;
    static void SetOff(bool on)
    {
        off = on;
        using (var k = Registry.CurrentUser.CreateSubKey(AppKey)) k.SetValue("Off", on ? 1 : 0);
        if (on) { Clear(); RestoreWallpaper(); } else Rebuild("switched on");
    }

    // a local page needs none of Chromium's background services: fewer processes, less memory
    const string Lean = "--renderer-process-limit=1 --in-process-gpu --enable-features=NetworkServiceInProcess2 " +
        "--disable-background-networking --disable-component-update --disable-extensions --disable-sync --no-pings " +
        "--disable-features=msSmartScreenProtection,SpareRendererForSitePerProcess,AutofillServerCommunication,msEdgeShoppingAssistant,OptimizationHints";

    static string builtFor; static long builtAt;
    static string ScreensKey() => string.Join(";", Screen.AllScreens.Select(s => s.Bounds.ToString()));
    static int rebuildGen;
    static readonly System.Windows.Forms.Timer retryHost = NewRetry();
    static System.Windows.Forms.Timer NewRetry() { var t = new System.Windows.Forms.Timer { Interval = 1000 }; t.Tick += (_, _) => { t.Stop(); if (walls.Count == 0) Rebuild("retry"); }; return t; }
    static int hostTries, envFails; static long waitingSince;
    // test switch: AsciiBloom.exe --fallback skips the WorkerW search and attaches to Progman
    static readonly bool ForceFallback = Environment.GetCommandLineArgs().Contains("--fallback");
    static Task<CoreWebView2Environment> envTask; // shared: two overlapping Rebuilds must not create two environments
    static async void Rebuild(string why = "")
    {
        int gen = ++rebuildGen; // first: any Rebuild, even one that stops early, cancels older ones still waiting
        builtFor = ScreensKey(); builtAt = Environment.TickCount64;
        retryHost.Stop();
        Clear();
        if (off) return;
        IntPtr host = FindWallpaperHost(hostTries, out string how);
        // at logon the task can start us before Explorer has made the desktop: try again every second until it exists
        if (host == IntPtr.Zero)
        {
            if (how != "no Explorer") hostTries++; // count only tries with Explorer up: a slow logon mustn't push us onto the fallback early
            if (waitingSince == 0) { waitingSince = Environment.TickCount64; Log(null, $"start ({why}): {Environment.OSVersion.Version}, screens {builtFor}, no desktop layer yet ({how}), retrying"); }
            else if (Environment.TickCount64 - waitingSince > 60000) Warn("Waiting for the Windows desktop to appear (is Explorer running?). Details: " + LogText);
            retryHost.Interval = 1000; retryHost.Start(); return;
        }
        hostTries = 0; waitingSince = 0;
        builtHost = host; onFallback = how.StartsWith("Progman");
        Log(null, $"start ({why}): {Environment.OSVersion.Version}, screens {builtFor}, host {host} ({how})");
        if (how.Contains("no icons")) Warn("Couldn't find the desktop's wallpaper layer, so the wallpaper may stay hidden. Details: " + LogText);
        try { envTask ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(Dir, "data"), new CoreWebView2EnvironmentOptions(Lean)); env = await envTask; }
        catch (Exception e)
        {
            envTask = null;
            if (gen != rebuildGen) return; // a newer Rebuild is already retrying
            if (envFails < 3) Log(e); // not every minute forever
            // often passing: WebView2 updating at logon, or a closed copy's browser still holding the data folder.
            // Retry quietly a few times; then say so, and keep retrying every minute (it starts working once WebView2 is installed)
            if (++envFails >= 3) Warn(e is WebView2RuntimeNotFoundException
                ? "The wallpaper needs \"Microsoft Edge WebView2 Runtime\", which isn't installed. Install it from microsoft.com; ASCII Bloom will start by itself."
                : "WebView2 couldn't start, so the wallpaper can't show. Repair \"Microsoft Edge WebView2 Runtime\" in Settings > Apps. Details: " + LogText);
            retryHost.Interval = envFails >= 3 ? 60000 : 5000; retryHost.Start();
            return;
        }
        envFails = 0;
        if (gen != rebuildGen || off) return; // a newer Rebuild (or Off) ran while we waited: it owns the walls
        foreach (var scr in Screen.AllScreens) walls.Add(new Wall(scr, host));
    }

    static void Clear() { Hooks(false); dirty = null; foreach (var w in walls) w.Dispose(); walls.Clear(); }

    // ---- settings survive restarts: after input, read S from the page once and keep it as URL params ----
    static Wall dirty;
    const string ReadS = "(()=>{const p=new URLSearchParams({mode:S.mode,flower:S.flower,variety:S.variety,time:S.time,font:S.font});" +
                         "if(!S.follow)p.set('theme',S.theme);if(S.edges)p.set('edges',1);if(S.caption)p.set('caption',1);" +
                         "if(!NOPANEL)p.set('panel',1);if(S.speed!==3)p.set('speed',S.speed);if(S.fps!==30)p.set('maxfps',S.fps);if(!S.sparkles)p.set('sparkles',0);return p.toString()})()";
    static string SavedParams() { using var k = Registry.CurrentUser.OpenSubKey(AppKey); return k?.GetValue("Params") as string ?? ""; }
    static async void SaveSettings()
    {
        var w = dirty; dirty = null;
        if (w == null) return;
        try
        {
            string p = System.Text.Json.JsonSerializer.Deserialize<string>(await w.Eval(ReadS));
            using var k = Registry.CurrentUser.CreateSubKey(AppKey);
            k.SetValue("Params", p);
        }
        catch { }
    }

    static HashSet<Wall> wasHidden = new();
    static void UpdatePause()
    {
        var hidden = HiddenWalls();
        foreach (var w in hidden) if (!wasHidden.Contains(w)) LogCover(w);
        wasHidden = hidden;
        foreach (var w in walls) w.SetPaused(userPaused || locked || hidden.Contains(w));
        Hooks(walls.Exists(w => !w.Paused)); // no hooks at all while nothing is visible
    }

    // ---- input: Explorer's icon view sits on top and takes all input, so forward it to the page ----
    static IntPtr mouseHook;
    static readonly HookProc mouseProc = MouseHook; // a field keeps the delegate alive
    static readonly System.Windows.Forms.Timer soon = new() { Interval = 80 };
    static readonly WinEventProc windowProc = (_, _, _, _, _, _, _) => { soon.Stop(); soon.Start(); };
    static Wall hovered;
    static bool leftDown;

    static void Hooks(bool on)
    {
        if (on == (mouseHook != IntPtr.Zero)) return;
        if (on)
        {
            IntPtr mod = GetModuleHandle(null);
            mouseHook = SetWindowsHookEx(14 /*WH_MOUSE_LL*/, mouseProc, mod, 0);
        }
        else
        {
            UnhookWindowsHookEx(mouseHook);
            mouseHook = IntPtr.Zero;
            hovered?.Leave(); hovered = null;
        }
    }

    static bool IsDesktop(IntPtr h)
    {
        var cls = new StringBuilder(32); GetClassName(GetAncestor(h, 2 /*GA_ROOT*/), cls, 32);
        return cls.ToString() is "Progman" or "WorkerW";
    }

    // Runs inside every mouse event system-wide: must stay cheap and never throw. Nothing is swallowed.
    static IntPtr MouseHook(int code, IntPtr msg, IntPtr data)
    {
        try
        {
            var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(data);
            int id = (int)msg;
            if (id == 0x0202) leftDown = false;
            Wall w = IsDesktop(WindowFromPoint(m.pt)) ? walls.Find(x => !x.Paused && x.Screen.Bounds.Contains(m.pt.X, m.pt.Y)) : null;
            if (w != hovered) { hovered?.Leave(); hovered = w; }
            if (w != null)
            {
                if (id == 0x0200) w.Move(m.pt, leftDown);
                else if (id == 0x0201) { leftDown = true; w.Button("mousePressed", m.pt); }
                else if (id == 0x0202) { w.Button("mouseReleased", m.pt); dirty = w; } // may have been a panel click
            }
        }
        catch { }
        return CallNextHookEx(IntPtr.Zero, code, msg, data);
    }


    // A screen's wall is hidden when app windows together cover all of it: start from the screen's rectangle,
    // subtract every visible window's real frame, and see if anything is left. Maximised/fullscreen is just one case.
    static HashSet<Wall> HiddenWalls()
    {
        var left = walls.ToDictionary(w => w, w => CreateRectRgn(w.Screen.Bounds.Left, w.Screen.Bounds.Top, w.Screen.Bounds.Right, w.Screen.Bounds.Bottom));
        EnumWindows((h, _) =>
        {
            if (!Opaque(h)) return true;
            if (DwmGetWindowAttribute(h, 9 /*EXTENDED_FRAME_BOUNDS: without the invisible resize border*/, out RECT r, 16) != 0) GetWindowRect(h, out r);
            IntPtr win = CreateRectRgn(r.L, r.T, r.R, r.B);
            foreach (var rg in left.Values) CombineRgn(rg, rg, win, 4 /*RGN_DIFF*/);
            DeleteObject(win);
            return true;
        }, IntPtr.Zero);
        var hidden = new HashSet<Wall>();
        foreach (var (w, rg) in left) { if (GetRgnBox(rg, out _) == 1 /*NULLREGION*/) hidden.Add(w); DeleteObject(rg); }
        return hidden;
    }

    // Which windows paused a screen, once per distinct set: when it "never moves" on someone's PC, the log names the
    // overlay (game bar, recorder...) that Opaque() mistook for a real window.
    static readonly HashSet<string> coverLogged = new();
    static void LogCover(Wall w)
    {
        var b = w.Screen.Bounds; var names = new List<string>();
        EnumWindows((h, _) =>
        {
            if (Opaque(h) && GetWindowRect(h, out RECT r) && r.L < b.Right && r.R > b.Left && r.T < b.Bottom && r.B > b.Top)
            {
                var c = new StringBuilder(64); GetClassName(h, c, 64); GetWindowThreadProcessId(h, out uint pid);
                string exe; try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); exe = p.ProcessName; } catch { exe = "?"; }
                names.Add($"{exe}/{c}");
            }
            return names.Count < 6; // topmost few are enough
        }, IntPtr.Zero);
        string s = string.Join(", ", names);
        if (coverLogged.Add(s)) Log(null, $"screen {b} paused, covered by: {s}");
    }

    // windows that really block the view: visible, not minimised, not cloaked (hidden UWP/virtual-desktop windows),
    // not the desktop or our own walls, and not click-through overlays (GPU/recording overlays are layered + transparent/tool windows)
    static bool Opaque(IntPtr h)
    {
        if (!IsWindowVisible(h) || IsIconic(h) || IsDesktop(h)) return false;
        if (DwmGetWindowAttribute(h, 14 /*CLOAKED*/, out int cloaked, 4) == 0 && cloaked != 0) return false;
        long ex = GetWindowLongPtr(h, -20 /*GWL_EXSTYLE*/).ToInt64();
        if ((ex & 0x20) != 0) return false;                                          // WS_EX_TRANSPARENT
        if ((ex & 0x80000) != 0 && (ex & (0x80 | 0x08000000)) != 0) return false;   // LAYERED + TOOLWINDOW/NOACTIVATE
        return true;
    }

    // Ask Progman for the WorkerW that sits between the wallpaper and the icons.
    // Some Windows builds only split the layer off for one form of 0x052C, so send both (the same pair Lively/Wallpaper Engine send).
    // fallback: after a few failed tries, attach to Progman itself (Wall puts us at the bottom, under the icons).
    static IntPtr FindWallpaperHost(int tries, out string how)
    {
        how = "none";
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) { how = "no Explorer"; return IntPtr.Zero; } // Explorer not up yet
        SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);
        SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)1, 0, 1000, out _);
        if (ForceFallback) { how = "Progman fallback, forced"; return progman; }
        // Windows 11 24H2+: icons (SHELLDLL_DefView) live in Progman, the WorkerW is Progman's child
        IntPtr w = FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        if (w != IntPtr.Zero && FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) { how = "24H2 WorkerW"; return w; }
        // older: the WorkerW is the top-level window right after the one holding SHELLDLL_DefView
        IntPtr found = IntPtr.Zero;
        EnumWindows((top, _) =>
        {
            if (FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                found = FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            return true;
        }, IntPtr.Zero);
        if (found != IntPtr.Zero) { how = "classic WorkerW"; return found; }
        // Progman itself, but only once it holds the icons: the wall goes right under them. Before that it would land behind
        // the wallpaper Explorer makes next. After 30 s take it anyway (and warn); Watchdog moves us if the real layer turns up.
        bool icons = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
        if (tries >= 5 && icons) { how = "Progman fallback"; return progman; }
        if (tries >= 30) { how = "Progman fallback, no icons found"; return progman; }
        return IntPtr.Zero;
    }

    sealed class Wall : IDisposable
    {
        public readonly Screen Screen;
        readonly Form form;
        readonly WebView2 wv;
        bool paused;
        public bool Paused => paused || wv.CoreWebView2 == null;
        public bool Ready => wv.CoreWebView2 != null;
        // our window's raw handle: form.Handle would quietly re-create a destroyed window as a top-level one
        readonly IntPtr hwnd, host; readonly long born = Environment.TickCount64;
        bool failed, loaded;
        // why this wall needs rebuilding, or null while it's fine (Watchdog)
        public string Why => failed ? "start or webview failed" : !IsWindow(hwnd) ? "window destroyed" : GetAncestor(hwnd, 1 /*GA_PARENT*/) != host ? "detached from desktop"
                           : !loaded && Environment.TickCount64 - born > 60000 ? "page didn't load in 60 s" : null;

        // CDP Input.* takes CSS pixels relative to the page
        string Pos(POINT p)
        {
            double s = GetDpiForWindow(hwnd) / 96.0;
            return $"\"x\":{(p.X - Screen.Bounds.Left) / s:0.#},\"y\":{(p.Y - Screen.Bounds.Top) / s:0.#}";
        }
        void Cdp(string method, string json) { try { _ = wv.CoreWebView2?.CallDevToolsProtocolMethodAsync(method, json); } catch { } }

        // moves are coalesced: at most one in flight, the latest position wins
        string pendingMove; bool sending;
        public async void Move(POINT p, bool drag)
        {
            pendingMove = $"{{\"type\":\"mouseMoved\",{Pos(p)},\"button\":\"{(drag ? "left" : "none")}\",\"buttons\":{(drag ? 1 : 0)}}}";
            if (sending) return;
            sending = true;
            try
            {
                while (pendingMove != null && wv.CoreWebView2 != null)
                {
                    string j = pendingMove; pendingMove = null;
                    await wv.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", j);
                }
            }
            catch { }
            sending = false;
        }
        public void Button(string type, POINT p) =>
            Cdp("Input.dispatchMouseEvent", $"{{\"type\":\"{type}\",{Pos(p)},\"button\":\"left\",\"buttons\":{(type == "mousePressed" ? 1 : 0)},\"clickCount\":1}}");
        // a paused (suspended) webview runs no script, so wake it for the call and put it back to sleep
        public async Task<string> Eval(string js)
        {
            var c = wv.CoreWebView2;
            if (c.IsSuspended) try { c.Resume(); } catch { }
            try { return await c.ExecuteScriptAsync(js); }
            finally { try { if (paused && !c.IsSuspended) await c.TrySuspendAsync(); } catch { } }
        }
        // pointer went onto an app window or another screen: let the panel fade and drop any drag
        public void Leave()
        {
            pendingMove = null;
            try { _ = wv.CoreWebView2?.ExecuteScriptAsync("document.documentElement.dispatchEvent(new MouseEvent('mouseleave'))"); } catch { }
        }

        public Wall(Screen scr, IntPtr host)
        {
            Screen = scr;
            form = new QuietForm { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, BackColor = Color.Black,
                              StartPosition = FormStartPosition.Manual, BackgroundImageLayout = ImageLayout.Stretch };
            wv = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
            form.Controls.Add(wv);
            form.Show();
            hwnd = form.Handle; this.host = host;
            // host died between finding it and now: don't leave a full-screen window over the apps; Watchdog rebuilds
            if (SetParent(hwnd, host) == IntPtr.Zero) { failed = true; form.Hide(); return; }
            var p = new POINT { X = scr.Bounds.Left, Y = scr.Bounds.Top };
            ScreenToClient(host, ref p);
            // host is Progman itself (fallback): sit right under the icons (SHELLDLL_DefView), above Progman's own wallpaper WorkerW
            IntPtr icons = FindWindowEx(host, IntPtr.Zero, "SHELLDLL_DefView", null);
            SetWindowPos(hwnd, icons, p.X, p.Y, scr.Bounds.Width, scr.Bounds.Height,
                         icons == IntPtr.Zero ? 0x0014 /*NOZORDER|NOACTIVATE*/ : 0x0010 /*NOACTIVATE*/);
            Init();
        }

        async void Init()
        {
            // e.g. E_ABORT when Explorer re-makes the desktop mid-start (seen at logon on 24H2), or a Rebuild disposed this wall
            try { await Start(); }
            catch (Exception e) { failed = true; Log(e); }
        }
        async Task Start()
        {
            await wv.EnsureCoreWebView2Async(env);
            var c = wv.CoreWebView2;
            c.SetVirtualHostNameToFolderMapping("bloom.local", Path.Combine(Dir, "web"), CoreWebView2HostResourceAccessKind.Deny);
            c.Settings.AreDefaultContextMenusEnabled = false;
            c.Settings.AreDevToolsEnabled = false;
            c.Settings.IsStatusBarEnabled = false;
            c.Settings.IsZoomControlEnabled = false;
            c.Settings.AreBrowserAcceleratorKeysEnabled = false;
            // the page draws its own pointer dot (it hides the system cursor); on the desktop Windows' cursor always shows,
            // so clear mouse.on right after the page's own pointermove handler sets it
            await c.AddScriptToExecuteOnDocumentCreatedAsync(
                "addEventListener('DOMContentLoaded',()=>addEventListener('pointermove',()=>{mouse.on=false}))");
            c.ProcessFailed += (_, e) =>
            {
                Log(null, $"webview process failed: {e.ProcessFailedKind}, {e.Reason}, exit {e.ExitCode}");
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) envTask = null; // the shared environment died with it
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or CoreWebView2ProcessFailedKind.GpuProcessExited) failed = true; // Watchdog rebuilds
            };
            c.NavigationCompleted += (_, e) =>
            {
                if (e.IsSuccess) { loaded = true; WallLoaded(); }
                else { failed = true; Log(null, $"page didn't load: {e.WebErrorStatus}"); }
            };
            // the page reports its renderer and any script error (wallpaper/index.html, toHost)
            c.WebMessageReceived += (_, e) =>
            {
                string m; try { m = e.TryGetWebMessageAsString(); } catch { return; }
                Log(null, "page: " + m);
                if (m.StartsWith("error")) Warn("The wallpaper hit an error and may not show properly. Details: " + LogText);
            };
            string saved = SavedParams();
            c.Navigate(Url + (saved == "" ? "" : "&" + saved) + (saved.Contains("panel=1") ? "" : "&panel=0"));   // top-right menu: off unless switched on
        }

        // Pausing/resuming a WebView2 can fail with "invalid state" (0x8007139F) when calls overlap (cover/uncover quickly, a
        // capture while it's mid-suspend). That is harmless: the next UpdatePause tick retries, so never let it reach the user.
        public async void SetPaused(bool on)
        {
            // not before the page has loaded (its frozen frame would be black), and never on a broken wall (Watchdog replaces it)
            if (on == paused || wv.CoreWebView2 == null || !loaded || Why != null) return;
            paused = on;
            var c = wv.CoreWebView2;
            try
            {
                if (on)
                {
                    // keep the last frame on screen (matters for tray Pause, where the desktop is visible)
                    var ms = new MemoryStream();
                    await c.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
                    if (!paused) return;
                    form.BackgroundImage?.Dispose();
                    form.BackgroundImage = Image.FromStream(ms);
                    wv.Visible = false; // suspension requires a hidden webview
                    c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                    await c.TrySuspendAsync();
                }
                else
                {
                    c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                    wv.Visible = true;
                    if (c.IsSuspended) c.Resume();
                }
            }
            catch (Exception) when (!on) { wv.Visible = true; try { if (c.IsSuspended) c.Resume(); } catch { } } // never leave the wall hidden
            catch { paused = false; wv.Visible = true; try { c.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; if (c.IsSuspended) c.Resume(); } catch { } } // pause failed: stay running and visible; UpdatePause tries again
        }

        // a wall whose window Explorer already destroyed may throw here; that must not stop Clear() from emptying the list
        public void Dispose()
        {
            try { wv.Dispose(); } catch (Exception e) { Log(e); }
            try { form.BackgroundImage?.Dispose(); form.Dispose(); } catch (Exception e) { Log(e); }
        }
    }

    // showing the wall must not steal focus from whatever app you're in
    sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
        // WS_EX_NOACTIVATE: ShowWithoutActivation alone isn't enough, the WebView2 still activated the form on launch
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000; return p; } }
    }

    sealed class MsgWindow : NativeWindow
    {
        static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");
        public MsgWindow() => CreateHandle(new CreateParams());
        protected override void WndProc(ref Message m)
        {
            // Explorer restarted: Watchdog rebuilds if our host died (usually already done by its own tick); any notice shown meanwhile was lost
            if (m.Msg == TaskbarCreated) { Watchdog(); replay.Start(); }
            base.WndProc(ref m);
        }
    }

    // --- autostart: on by default the first time; after that the tray toggle decides ---
    static bool FirstRunAutostart()
    {
        using var k = Registry.CurrentUser.CreateSubKey(AppKey);
        if (Packaged) { if (k.GetValue("AutostartInit") != null) return false; k.SetValue("AutostartInit", 1); return true; } // no scheduled task: its path would break on every Store update
        if (k.GetValue("AutostartInit") != null) { if (AutostartOn() || Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("AsciiBloom") != null) SetAutostart(true); return false; } // migrates the old Run entry; refreshes the path if the exe moved
        SetAutostart(true);
        k.SetValue("AutostartInit", 1);
        return true;
    }

    // %LOCALAPPDATA%\AsciiBloom\log.txt: what to ask for when it misbehaves on someone's PC. Starts over past 256 KB.
    static void Log(Exception e, string msg = null)
    {
        try
        {
            var f = Path.Combine(Dir, "log.txt"); Directory.CreateDirectory(Dir);
            if (File.Exists(f) && new FileInfo(f).Length > 256 * 1024) File.Delete(f);
            File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg ?? e?.ToString()}\r\n");
        }
        catch { }
    }

    // run a page function on every screen, then save the result like any other change
    static void RunAll(string js)
    {
        foreach (var w in walls) if (w.Ready) _ = w.Eval(js); // paused walls too: the tray is mostly used with an app covering the desktop
        dirty = walls.FirstOrDefault(x => x.Ready);
    }

    static readonly (string text, string val)[] Scenes = { ("Single plant", "lily"), ("Bouquet", "bouquet"), ("Garden", "garden"), ("Aurora", "aurora"),
        ("Koi pond", "koi"), ("Space", "space") };
    static readonly (string text, string val)[] Flowers = { ("Bougainvillea", "bougainvillea"), ("Rose", "rose"), ("Lily", "lily"),
        ("Tulip", "tulip"), ("Sunflower", "sunflower"), ("Daisy", "daisy"), ("Cherry blossom", "blossom"), ("Bonsai", "bonsai"), ("Mixed", "mixed") };
    static readonly (string text, string val)[] Times = { ("Auto (clock)", "auto"), ("Day", "day"), ("Sunset", "sunset"), ("Night", "night") };
    static readonly string[] Sceneries = { "aurora", "koi", "space" };

    // the current choice: the saved params (re-read from the page 1.5 s after any change), else the page default
    static string Cur(string key, string def) => System.Web.HttpUtility.ParseQueryString(SavedParams())[key] ?? def;
    static ToolStripMenuItem Pick(string text, string key, string def, (string text, string val)[] opts, Func<string, string> js)
    {
        var m = new ToolStripMenuItem(text);
        foreach (var (t, v) in opts) m.DropDownItems.Add(new ToolStripMenuItem(t, null, (_, _) => RunAll(js(v))) { Tag = v });
        m.DropDownOpening += (_, _) => { string cur = Cur(key, def); foreach (ToolStripMenuItem i in m.DropDownItems) i.Checked = (string)i.Tag == cur; };
        return m;
    }
    // Autostart is a logon scheduled task, not a Run-key entry: Run entries are queued behind every other startup app
    // and Windows' startup delay (ours began 3m46s after Explorer, last of 7); a logon task starts at once. Per-user, no admin.
    const string TaskName = "AsciiBloom";
    static bool AutostartOn() => Schtasks($"/query /tn {TaskName}") == 0;
    static void SetAutostart(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue("AsciiBloom", false); // old builds used the Run key
        if (!on) { Schtasks($"/delete /tn {TaskName} /f"); return; }
        // the SID, not DOMAIN\name: Microsoft (Entra ID) and renamed accounts don't always map back from the name
        string u = System.Security.Principal.WindowsIdentity.GetCurrent().User.Value, exe = System.Security.SecurityElement.Escape(Environment.ProcessPath);
        // Delay: start once the logon rush (other startup apps, Explorer, updates) has settled, not in the middle of it
        string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?><Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">" +
            $"<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{u}</UserId><Delay>PT45S</Delay></LogonTrigger></Triggers>" +
            $"<Principals><Principal id=\"A\"><UserId>{u}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
            "<Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
            "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>4</Priority><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy></Settings>" +
            $"<Actions Context=\"A\"><Exec><Command>{exe}</Command></Exec></Actions></Task>";
        string f = Path.Combine(Dir, "task.xml");
        File.WriteAllText(f, xml, Encoding.Unicode);
        if (Schtasks($"/create /tn {TaskName} /xml \"{f}\" /f") != 0) Warn("Couldn't set up Start with Windows; start ASCII Bloom yourself after signing in. Details: " + LogText);
    }
    static int Schtasks(string args)
    {
        // waiting here blocks the UI thread, and Windows silently drops a low-level mouse hook that stalls: unhook meanwhile
        bool hooked = mouseHook != IntPtr.Zero;
        if (hooked) Hooks(false);
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("schtasks", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true });
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return -1; }
            if (p.ExitCode != 0 && args.StartsWith("/create")) Log(null, $"schtasks {args}: exit {p.ExitCode} {p.StandardError.ReadToEnd().Trim()}");
            return p.ExitCode;
        }
        catch (Exception e) { Log(e); return -1; }
        finally { if (hooked) Hooks(true); }
    }

    static void RestoreWallpaper()
    {
        // re-applying the user's own wallpaper repaints the WorkerW we drew over
        var path = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop")?.GetValue("WallPaper") as string ?? "";
        SystemParametersInfo(0x0014, 0, path, 0x01 | 0x02);
    }

    // --- Win32 ---
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public int data, flags, time; public IntPtr extra; }
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    // installed from the Store (MSIX)? Unpackaged processes get APPMODEL_ERROR_NO_PACKAGE (15700)
    static readonly bool Packaged = GetCurrentPackageFullName(ref pkgLen, null) != 15700;
    static int pkgLen;
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref int len, StringBuilder name);
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc f, uint pid, uint tid, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern IntPtr SetWindowsHookEx(int id, HookProc f, IntPtr mod, int thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h, int flags);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] static extern int GetDpiForWindow(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32")] static extern IntPtr FindWindow(string c, string n);
    [DllImport("user32")] static extern IntPtr FindWindowEx(IntPtr p, IntPtr after, string c, string n);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32")] static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, IntPtr l, int flags, int ms, out IntPtr res);
    [DllImport("user32")] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, int flags);
    [DllImport("user32")] static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("gdi32")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("gdi32")] static extern int CombineRgn(IntPtr dst, IntPtr a, IntPtr b, int mode);
    [DllImport("gdi32")] static extern int GetRgnBox(IntPtr rgn, out RECT r);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
    [DllImport("user32")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool SystemParametersInfo(int a, int b, string p, int f);
}
