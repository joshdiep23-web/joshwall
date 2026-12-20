// JoshWall — live web pages as interactive wallpapers (one per monitor) plus an idle screen saver.
// Sign in once; session cookies are made persistent so the sign-in survives restarts and reboots.
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace JoshWall;

public class Config
{
    public List<string> Wallpapers { get; set; } = new()
    {
        "https://sofa.joshtools.com/spec-sheets.html#wallpaper",
        "https://sofa.joshtools.com/sump-monster/#autoplay",
    };
    public string SignInUrl { get; set; } = "https://sofa.joshtools.com/signin";
    public bool ScreenSaverOn { get; set; } = true;
    public string ScreenSaverUrl { get; set; } = "https://sofa.joshtools.com/spec-sheets.html#screensaver-pc";
    public int IdleMinutes { get; set; } = 10;
    public bool Muted { get; set; } = true;
    public int KeepSignedInDays { get; set; } = 30;

    // Showcase (Josh 12/19/26: "I want to highlight our best work on the wallpaper"): every monitor rotates through these
    // pages, one at a time, each monitor on a different one. Off = the fixed Wallpapers list above.
    public bool ShowcaseOn { get; set; } = true;
    public int ShowcaseMinutes { get; set; } = 3;
    // A wide monitor (2.1:1 or wider, his 3440 ultrawide) is split (Josh 12/19/26 1:50 PM: "I want the river to be on the main
    // screen split with another showcase since the screen is so big"): the rotation on the left, SplitPinnedUrl kept on the right.
    public bool SplitWide { get; set; } = true;
    // Josh 12/19/26 2:02 PM: "Main screen can rotate on both sides too". "rotate" = both halves rotate (river is just one of the
    // pieces); "pin" = SplitPinnedUrl stays on the right as in v1.0.9.
    public string SplitMode { get; set; } = "rotate";
    public double SplitPinnedShare { get; set; } = 0.4;
    public string SplitPinnedUrl { get; set; } = "https://assets.joshtools.com/river";
    public List<string> Showcase { get; set; } = new()
    {
        "https://sofa.joshtools.com/sump-monster/#autoplay",       // Sump Monster
        "https://assets.joshtools.com/river",                      // the lazy river float
        "https://home.joshtools.com/#team",                        // Penguin House
        "https://joshmaps.com/3d?view=accounts&tv=1",              // 3D accounts map
        "https://home.joshtools.com/?screensaver",                 // The World Crawl
        "https://projects.joshtools.com/snhd",                     // Arena
    };

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JoshWall");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    public static Config Load()
    {
        Directory.CreateDirectory(Dir);
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
        }
        catch { /* bad file: fall back to defaults, keep the file for him to fix */ return new Config(); }
        var c = new Config(); c.Save(); return c;
    }
    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opts)); } catch { }
    }
}

static class Native
{
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const uint SWP_NOZORDER = 0x0004;
    public static readonly IntPtr HWND_BOTTOM = new(1);

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    public static uint LastInputTick()
    {
        var i = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref i) ? i.dwTime : 0;
    }
    public static long IdleMs() => unchecked((uint)Environment.TickCount - LastInputTick());

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    /// <summary>True when the mouse is over this window itself (not over another app's window on the same monitor).</summary>
    public static bool PointerOver(Form f)
    {
        try
        {
            var c = Cursor.Position;
            var h = WindowFromPoint(new POINT { X = c.X, Y = c.Y });
            return h != IntPtr.Zero && GetAncestor(h, 2 /* GA_ROOT */) == f.Handle;
        }
        catch { return false; }
    }

    // QUNS_BUSY=2, RUNNING_D3D_FULL_SCREEN=3, PRESENTATION_MODE=4 -> don't start the screen saver.
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    public static bool SomethingFullScreen()
    {
        try { return SHQueryUserNotificationState(out var s) == 0 && (s == 2 || s == 3 || s == 4); } catch { return false; }
    }
}

/// <summary>Owns the one shared browser profile so every window shares the same sign-in.</summary>
static class Web
{
    public static CoreWebView2Environment Env;
    public static async Task Init()
    {
        var data = Path.Combine(Config.Dir, "WebData");
        var opts = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
        Env = await CoreWebView2Environment.CreateAsync(null, data, opts);
    }

    /// <summary>Session cookies die when the app closes; give them an expiry so the sign-in sticks.</summary>
    public static async Task KeepSignedIn(CoreWebView2 core, IEnumerable<string> urls, int days)
    {
        try
        {
            foreach (var host in urls.Select(u => Uri.TryCreate(u, UriKind.Absolute, out var x) ? x : null)
                                     .Where(x => x != null).Select(x => $"{x.Scheme}://{x.Host}").Distinct())
            {
                var cookies = await core.CookieManager.GetCookiesAsync(host);
                foreach (var c in cookies)
                {
                    if (!c.IsSession) continue;
                    c.Expires = DateTime.Now.AddDays(days);
                    core.CookieManager.AddOrUpdateCookie(c);
                }
            }
        }
        catch { }
    }
}

class WebForm : Form
{
    protected readonly WebView2 View = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
    public event Action<string> NeedsSignIn;
    string _url;
    public string Url => _url;
    public DateTime Since = DateTime.Now;

    /// <summary>A sign-in page: ours (/signin, 401), Google's (JoshMaps) or Cloudflare Access's.</summary>
    public static bool IsSignInPage(string src, int status)
    {
        if (status == 401 || (src ?? "").Contains("/signin", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(src, UriKind.Absolute, out var u)) return false;
        return u.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".cloudflareaccess.com", StringComparison.OrdinalIgnoreCase);
    }
    public bool OnSignIn => IsSignInPage(View.CoreWebView2?.Source, 0);

    /// <summary>Showcase: move this window to another page (the same window, so nothing new stays in memory).</summary>
    public void Go(string url)
    {
        _url = url; _sawSignIn = false; Since = DateTime.Now; _retry.Stop();
        try { View.CoreWebView2?.Navigate(url); } catch { }
    }
    readonly System.Windows.Forms.Timer _retry = new() { Interval = 30000 };

    public WebForm()
    {
        BackColor = Color.Black;
        Controls.Add(View);
        _retry.Tick += (_, _) => { _retry.Stop(); Reload(); };
    }

    public async Task Open(string url, bool muted)
    {
        _url = url;
        await View.EnsureCoreWebView2Async(Web.Env);
        var core = View.CoreWebView2;
        core.IsMuted = muted;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.NewWindowRequested += (_, e) => { e.Handled = true; try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { } };
        core.NavigationCompleted += async (_, e) =>
        {
            var src = core.Source ?? "";
            if (IsSignInPage(src, e.HttpStatusCode))
            {
                _sawSignIn = true;
                NeedsSignIn?.Invoke(_url);
            }
            else if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                _retry.Start(); // offline / server hiccup: try again in 30 s
            else if (StayOnUrl && e.IsSuccess && !SameUrl(src, _url))
            {
                // Signed in inside the window, or the site dropped the #wallpaper ending: go back to the
                // configured page with a full reload so the page reads its mode from the address.
                if (_sawSignIn) { _sawSignIn = false; await Web.KeepSignedIn(core, new[] { _url }, 30); }
                await GoHome();
            }
        };
        OnCoreReady(core);
        core.Navigate(url);
    }

    protected virtual void OnCoreReady(CoreWebView2 core) { }

    /// <summary>Wallpapers and the screen saver always come back to their own page; the sign-in window does not.</summary>
    protected bool StayOnUrl = true;
    bool _sawSignIn;
    DateTime _lastHome = DateTime.MinValue;

    static bool SameUrl(string a, string b) =>
        string.Equals(a?.TrimEnd('/'), b?.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    async Task GoHome()
    {
        var core = View.CoreWebView2;
        if (core == null || (DateTime.Now - _lastHome).TotalSeconds < 5) return; // never loop
        _lastHome = DateTime.Now;
        try
        {
            var cur = new Uri(core.Source);
            var want = new Uri(_url);
            if (cur.GetLeftPart(UriPartial.Path).Equals(want.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase))
            {
                // Only the #ending differs: a plain navigate would not reload, so swap the address and reload.
                await core.ExecuteScriptAsync($"history.replaceState(null,'',{JsonSerializer.Serialize(_url)});location.reload();");
                return;
            }
        }
        catch { }
        core.Navigate(_url);
    }

    public void Reload()
    {
        try
        {
            var core = View.CoreWebView2;
            if (core == null) return;
            if (SameUrl(core.Source, _url)) core.Reload(); else _ = GoHome();
        }
        catch { }
    }
    public void SetMuted(bool m) { if (View.CoreWebView2 != null) View.CoreWebView2.IsMuted = m; }
}

/// <summary>Borderless window that fills one monitor and always stays under every other window.</summary>
class WallWindow : WebForm
{
    readonly Rectangle _area;
    /// <summary>Kept on one page (the river half of a split screen): the showcase never moves it.</summary>
    public bool Pinned;
    /// <summary>Screen saver: the wallpaper itself comes over every window (Josh 12/19/26: "Change the screensaver to match wall").</summary>
    public bool OnTop { get; private set; }
    public void Raise(bool on)
    {
        if (IsDisposed || OnTop == on) return;
        OnTop = on;
        TopMost = on;
        if (!on) SendToBack();
    }
    public WallWindow(Screen s, Rectangle? area = null)
    {
        _area = area ?? s.Bounds;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = _area;
        Text = "JoshWall";
    }
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x00000080; /* WS_EX_TOOLWINDOW: no Alt+Tab */ return cp; }
    }
    // Win+D, "Show desktop" or another app can minimize us: pop straight back to full screen.
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
            BeginInvoke(async () => { await Task.Delay(1500); if (!IsDisposed) { WindowState = FormWindowState.Normal; Bounds = _area; } });
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_WINDOWPOSCHANGING)
        {
            var p = Marshal.PtrToStructure<Native.WINDOWPOS>(m.LParam);
            if (!OnTop)
            {
                p.hwndInsertAfter = Native.HWND_BOTTOM;
                p.flags &= ~Native.SWP_NOZORDER;
            }
            Marshal.StructureToPtr(p, m.LParam, false);
        }
        base.WndProc(ref m);
    }
}

class SaverWindow : WebForm
{
    public SaverWindow(Screen s)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = s.Bounds;
        TopMost = true;
        Cursor.Hide();
        FormClosed += (_, _) => Cursor.Show();
    }
}

class SignInWindow : WebForm
{
    public event Action SignedIn;
    public SignInWindow()
    {
        Text = "JoshWall - sign in once";
        StayOnUrl = false;
        Size = new Size(1000, 780);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = App.MakeIcon();
    }

    protected override void OnCoreReady(CoreWebView2 core)
    {
        // Once the page leaves /signin, the session cookie is set: hand back to the app.
        core.NavigationCompleted += async (_, e) =>
        {
            var src = core.Source ?? "";
            if (e.IsSuccess && src.StartsWith("http") && !IsSignInPage(src, e.HttpStatusCode))
            {
                await Task.Delay(1500);
                SignedIn?.Invoke();
            }
        };
    }
}

class App : ApplicationContext
{
    Config _cfg = Config.Load();
    readonly List<WallWindow> _walls = new();
    readonly List<SaverWindow> _savers = new();
    readonly NotifyIcon _tray;
    readonly System.Windows.Forms.Timer _idle = new() { Interval = 2000 };
    readonly System.Windows.Forms.Timer _keep = new() { Interval = 60000 };
    readonly System.Windows.Forms.Timer _updates = new() { Interval = 15 * 60 * 1000 }; // Josh 12/19/26: "push updates automatically"; was 6 h
    readonly System.Windows.Forms.Timer _show = new() { Interval = 15000 };
    readonly Random _rnd = new();
    SignInWindow _signIn;
    bool _paused, _signInPrompted;
    uint _saverStartInput;
    ToolStripMenuItem _miPause, _miMute, _miSaver, _miStartup, _miShow;

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public App()
    {
        _tray = new NotifyIcon { Icon = MakeIcon(), Text = "JoshWall", Visible = true, ContextMenuStrip = BuildMenu() };
        _tray.DoubleClick += (_, _) => ReloadAll();
        _idle.Tick += (_, _) => IdleTick();
        _keep.Tick += async (_, _) => await KeepSignedIn();
        _show.Tick += (_, _) => ShowcaseTick(false);
        _saverRotate.Tick += (_, _) => { _saverOffset++; SaverApply(); };
        SystemEvents.DisplaySettingsChanged += (_, _) => _ = BuildWalls();
        _ = Start();
    }

    async Task Start()
    {
        try { await Web.Init(); }
        catch
        {
            MessageBox.Show("JoshWall needs the Microsoft Edge WebView2 Runtime (built into Windows 11). Install it from Microsoft, then start JoshWall again.", "JoshWall");
            ExitThread(); return;
        }
        // First run, or an older copy registered from Downloads: start with Windows from the installed copy.
        var run = Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("JoshWall") as string;
        if (run == null || !run.Contains(Environment.ProcessPath ?? "", StringComparison.OrdinalIgnoreCase)) SetStartup(true);
        _miStartup.Checked = IsStartup();
        await BuildWalls();
        _idle.Start(); _keep.Start(); _show.Start();
        _updates.Tick += async (_, _) => await Updater.CheckAndApply(false);
        _updates.Start();
        await Task.Delay(20000);
        await Updater.CheckAndApply(false);
    }

    IEnumerable<string> AllUrls() => _cfg.Wallpapers.Concat(_cfg.Showcase ?? new()).Append(_cfg.ScreenSaverUrl).Append(_cfg.SignInUrl).Append(_cfg.SplitPinnedUrl ?? "");

    List<string> Pieces() => (_cfg.Showcase ?? new()).Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
    bool Showcasing => _cfg.ShowcaseOn && Pieces().Count > 0;

    /// <summary>Monitor 1 = main display, then the rest left to right.</summary>
    static List<Screen> OrderedScreens() =>
        Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.Left).ThenBy(s => s.Bounds.Top).ToList();

    async Task BuildWalls()
    {
        if (_wallSaver) StopSaver(); // rebuilding ends a wallpaper screen saver (cursor back, nothing left on top)
        foreach (var w in _walls) w.Close();
        _walls.Clear();
        if (_paused) return;
        var screens = OrderedScreens();
        var pieces = Pieces();
        int n = Showcasing ? screens.Count : Math.Min(screens.Count, _cfg.Wallpapers.Count);
        // With a split screen showing the pinned page, no monitor starts on that page as well (Codex PR #4).
        bool pinMode = string.Equals(_cfg.SplitMode, "pin", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_cfg.SplitPinnedUrl);
        bool anySplit = Showcasing && _cfg.SplitWide && pinMode
            && screens.Any(sc => sc.Bounds.Width >= sc.Bounds.Height * 2.1);
        if (anySplit)
        {
            var rest = pieces.Where(u => !string.Equals(u, _cfg.SplitPinnedUrl, StringComparison.OrdinalIgnoreCase)).ToList();
            if (rest.Count > 0) pieces = rest;
        }
        for (int i = 0; i < n; i++)
        {
            // Showcase: each monitor starts on a different piece, and they switch half a turn apart.
            var url = Showcasing ? pieces[i % pieces.Count] : _cfg.Wallpapers[i];
            if (string.IsNullOrWhiteSpace(url)) continue;
            Rectangle? area = null;
            var b = screens[i].Bounds;
            if (Showcasing && _cfg.SplitWide && !pinMode && b.Width >= b.Height * 2.1)
            {
                // Wide screen, both halves rotate: the right half is its own wall showing the next piece.
                int half = b.Width / 2;
                var rp = pieces.Count > 1 ? pieces[(i + n) % pieces.Count] : url;
                if (string.Equals(rp, url, StringComparison.OrdinalIgnoreCase) && pieces.Count > 1)
                    rp = pieces[(pieces.IndexOf(url) + 1) % pieces.Count];
                var right = new WallWindow(screens[i], new Rectangle(b.Left + half, b.Top, b.Width - half, b.Height));
                right.Since = DateTime.Now.AddSeconds(-(i + n) * Math.Max(1, _cfg.ShowcaseMinutes) * 30 / 2.0);
                right.NeedsSignIn += asked => WallNeedsSignIn(right, asked);
                _walls.Add(right);
                right.Show();
                await right.Open(rp, _cfg.Muted);
                area = new Rectangle(b.Left, b.Top, half, b.Height);
            }
            else if (Showcasing && _cfg.SplitWide && pinMode && b.Width >= b.Height * 2.1)
            {
                // Wide screen: the pinned page on the right, the rotation on the left.
                var share = Math.Clamp(_cfg.SplitPinnedShare, 0.2, 0.8);
                int pw = (int)Math.Round(b.Width * share);
                var pin = new WallWindow(screens[i], new Rectangle(b.Right - pw, b.Top, pw, b.Height)) { Pinned = true };
                pin.NeedsSignIn += asked => WallNeedsSignIn(pin, asked);
                _walls.Add(pin);
                pin.Show();
                await pin.Open(_cfg.SplitPinnedUrl, _cfg.Muted);
                area = new Rectangle(b.Left, b.Top, b.Width - pw, b.Height);
            }
            var w = new WallWindow(screens[i], area);
            w.Since = DateTime.Now.AddSeconds(-i * Math.Max(1, _cfg.ShowcaseMinutes) * 30);
            w.NeedsSignIn += asked => WallNeedsSignIn(w, asked);
            _walls.Add(w);
            w.Show();
            await w.Open(url, _cfg.Muted);
        }
    }

    // ---------- showcase ----------
    /// <summary>Every monitor whose piece has had its minutes moves on to the next one nobody else is showing.
    /// A monitor the mouse is on, used in the last 2 minutes, waits (he may be playing Sump Monster).</summary>
    void ShowcaseTick(bool now)
    {
        // An open sign-in window pauses rotation while he's here, but never the wallpaper screen saver (Codex PR #7).
        if (!Showcasing || _paused || _savers.Count > 0 || (_signIn != null && !_wallSaver)) return;
        var pieces = Pieces();
        var mins = Math.Max(1, _cfg.ShowcaseMinutes);
        foreach (var w in _walls.ToList())
        {
            if (w.IsDisposed || w.Pinned) continue;
            if (!now && (DateTime.Now - w.Since).TotalMinutes < mins) continue;
            // Hold only while he is using the wallpaper itself (playing Sump Monster): the mouse on the main screen over
            // Outlook or Chrome kept that screen on one piece all day (Josh 12/19/26 1:32 PM).
            if (!now && Native.PointerOver(w) && Native.IdleMs() < 120_000) continue;
            Advance(w, pieces);
        }
    }

    void Advance(WallWindow w, List<string> pieces)
    {
        if (w.Pinned) return; // the split screen's pinned page stays put
        {
            var others = _walls.Where(o => o != w).Select(o => o.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
            int at = pieces.FindIndex(u => string.Equals(u, w.Url, StringComparison.OrdinalIgnoreCase));
            string next = null;
            for (int k = 1; k <= pieces.Count; k++)
            {
                var c = pieces[((at < 0 ? -1 : at) + k + pieces.Count) % pieces.Count];
                // A site known to be signed out is left out, so a monitor never races through sign-in pages (Codex PR #2).
                if (Uri.TryCreate(c, UriKind.Absolute, out var cu) && _askedHosts.Contains(cu.Host)) continue;
                if (!others.Contains(c) && !string.Equals(c, w.Url, StringComparison.OrdinalIgnoreCase)) { next = c; break; }
            }
            if (next == null && pieces.Count > 1)
            {
                // Every other piece is already on another wall (short list, split screen): rather than freeze, step to the
                // next signed-in piece even if another wall shows it too (Codex PR #5).
                for (int k = 1; k < pieces.Count && next == null; k++)
                {
                    var c = pieces[((at < 0 ? -1 : at) + k + pieces.Count) % pieces.Count];
                    if (Uri.TryCreate(c, UriKind.Absolute, out var cu2) && _askedHosts.Contains(cu2.Host)) continue;
                    if (!string.Equals(c, w.Url, StringComparison.OrdinalIgnoreCase)) next = c;
                }
            }
            if (next == null) { w.Since = DateTime.Now; return; } // one piece only, or the rest are signed out: stay put
            w.Go(next);
        }
    }

    bool _mapsTold;
    /// <summary>A showcase piece that wants a Google sign-in (JoshMaps) never pops a window by itself: it is skipped and
    /// he is told once where to sign in. Everything else asks for the SOFA sign-in as before.</summary>
    // Each app has its own sign-in (SOFA, Assets, the Access apps, JoshMaps' Google). In the showcase each site asks once per run;
    // after that a page still signed out is skipped, never asked again (12/19/26: the old window always opened SOFA's sign-in,
    // so a signed-out Assets or Home page asked again after every sign-in, round and round).
    readonly HashSet<string> _askedHosts = new(StringComparer.OrdinalIgnoreCase);   // signed out: left out of the rotation
    readonly HashSet<string> _offered = new(StringComparer.OrdinalIgnoreCase);      // its sign-in window has been shown
    readonly Queue<string> _waiting = new();                                         // asked while another sign-in was open
    void WallNeedsSignIn(WallWindow w, string asked)
    {
        if (!Showcasing) { PromptSignIn(asked); return; }
        Uri.TryCreate(asked, UriKind.Absolute, out var u);
        var host = u?.Host ?? "";
        if (_wallSaver)
        {
            // Wallpaper screen saver: nobody is at the desk, so no sign-in window (it would sit hidden under the wallpaper and
            // stop the rotation). That site is left out until he signs in from the tray (Codex PR #7).
            _askedHosts.Add(host);
            w.BeginInvoke(() =>
            {
                if (w.IsDisposed) return;
                var was = w.Url;
                Advance(w, Pieces());
                // Could not move on (pinned half, or nothing signed in left): blank, never a sign-in page (Codex PR #7).
                if (string.Equals(was, w.Url, StringComparison.OrdinalIgnoreCase)) w.Go("about:blank");
            });
            return;
        }
        if (host.Equals("joshmaps.com", StringComparison.OrdinalIgnoreCase))
        {
            if (!_mapsTold)
            {
                _mapsTold = true;
                _tray.ShowBalloonTip(8000, "JoshWall", "The 3D accounts map needs one Google sign-in: JW menu > Sign in to JoshMaps.", ToolTipIcon.Info);
            }
            _askedHosts.Add(host);
            w.BeginInvoke(() => { if (!w.IsDisposed) Advance(w, Pieces()); });
            return;
        }
        if (_signIn != null || _askedHosts.Contains(host))
        {
            // Another site's sign-in is open: this one waits its turn (offered when that window closes), never dropped (Codex PR #2).
            if (!_offered.Contains(host) && !_waiting.Contains(asked)) _waiting.Enqueue(asked);
            _askedHosts.Add(host);
            w.BeginInvoke(() => { if (!w.IsDisposed) Advance(w, Pieces()); });
            return;
        }
        _askedHosts.Add(host);
        _offered.Add(host);
        PromptSignIn(asked);
    }

    /// <summary>After a sign-in window closes, the next site that asked meanwhile gets its own window.</summary>
    void NextWaiting()
    {
        if (_signIn != null || _signInPrompted) return; // another window is up: keep the queue for when it closes (Codex PR #2)
        while (_waiting.Count > 0)
        {
            var url = _waiting.Dequeue();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || _offered.Contains(u.Host)) continue;
            if (u.Host.Equals("joshmaps.com", StringComparison.OrdinalIgnoreCase)) continue; // Google: from the tray only
            _offered.Add(u.Host);
            PromptSignIn(url);
            return;
        }
    }

    void PromptSignIn(string url)
    {
        if (_signInPrompted || _signIn != null) return;
        _signInPrompted = true;
        _tray.ShowBalloonTip(5000, "JoshWall", "Sign in once and the wallpapers will remember it.", ToolTipIcon.Info);
        OpenSignIn(url);
    }

    async void OpenSignIn(string url = null)
    {
        if (_signIn != null) { _signIn.Activate(); return; }
        _signIn = new SignInWindow();
        _signIn.FormClosed += (_, _) => { _signIn = null; _signInPrompted = false; if (Showcasing) { var t = new System.Windows.Forms.Timer { Interval = 800 }; t.Tick += (_, _) => { t.Stop(); t.Dispose(); NextWaiting(); }; t.Start(); } };
        var start = string.IsNullOrWhiteSpace(url) ? _cfg.SignInUrl : url;
        var win = _signIn;
        _signIn.SignedIn += async () =>
        {
            // Only this window's own completion counts: a late callback from a closed window never closes the next one (Codex PR #2).
            if (win != _signIn || win.IsDisposed || win.Tag != null) return;
            win.Tag = "done";
            if (Uri.TryCreate(start, UriKind.Absolute, out var done)) _askedHosts.Remove(done.Host); // signed in: back in the rotation
            await KeepSignedIn();
            if (!win.IsDisposed) win.Close();
            ReloadAll();
        };
        // Open the page that asked, so its own site's sign-in is the one he does (Assets, Home, JoshMaps...); the menu's
        // plain Sign in opens SOFA's and lets every site ask again.
        if (string.IsNullOrWhiteSpace(url)) { _askedHosts.Clear(); _offered.Clear(); _waiting.Clear(); }
        if (Uri.TryCreate(start, UriKind.Absolute, out var su)) _signIn.Text = "JoshWall - sign in to " + su.Host;
        _signIn.Show();
        await _signIn.Open(start, true);
    }

    async Task KeepSignedIn()
    {
        var core = _walls.FirstOrDefault(w => w.IsHandleCreated)?.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2
                   ?? _signIn?.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2;
        if (core != null) await Web.KeepSignedIn(core, AllUrls(), _cfg.KeepSignedInDays);
    }

    void ReloadAll() { _signInPrompted = false; foreach (var w in _walls) w.Reload(); }

    // ---------- screen saver ----------
    void IdleTick()
    {
        if (_savers.Count > 0 || _wallSaver)
        {
            if (Native.LastInputTick() != _saverStartInput) StopSaver();
            return;
        }
        if (!_cfg.ScreenSaverOn || _cfg.IdleMinutes <= 0) return;
        if (Native.IdleMs() >= _cfg.IdleMinutes * 60_000L && !Native.SomethingFullScreen()) _ = StartSaver();
    }

    // Josh 12/19/26 2:12 PM, "Let's make it rotate": with the showcase on, the screen saver rotates the same pieces (each screen on
    // a different one, every ShowcaseMinutes) instead of the spec sheets on every screen. Nobody is at the desk, so a piece that
    // wants a sign-in is skipped, never asked.
    readonly System.Windows.Forms.Timer _saverRotate = new();
    int _saverOffset;
    List<string> SaverPieces() => Pieces().Where(u => !(Uri.TryCreate(u, UriKind.Absolute, out var x) && _askedHosts.Contains(x.Host))).ToList();
    /// <summary>Screen j shows piece (offset + j): every screen different, and one step moves them all (Codex PR #6).
    /// The list is worked out again each time, so a site that drops out never leaves two screens on the same page.</summary>
    void SaverApply()
    {
        var pieces = SaverPieces();
        if (pieces.Count == 0)
        {
            // Nothing left that is signed in: blank screens, never a sign-in page left up (Codex PR #6).
            foreach (var w in _savers) if (!w.IsDisposed && w.Url != "about:blank") w.Go("about:blank");
            return;
        }
        for (int j = 0; j < _savers.Count; j++)
        {
            var w = _savers[j];
            if (w.IsDisposed) continue;
            var url = pieces[(_saverOffset + j) % pieces.Count];
            if (!string.Equals(url, w.Url, StringComparison.OrdinalIgnoreCase)) w.Go(url);
        }
    }

    bool _wallSaver;
    async Task StartSaver()
    {
        if (_savers.Count > 0 || _wallSaver) return;
        if (Showcasing && _walls.Any(w => !w.IsDisposed))
        {
            // The screen saver is the wallpaper itself brought over every window: same pieces, same split, still rotating.
            _wallSaver = true;
            _saverStartInput = Native.LastInputTick();
            foreach (var w in _walls)
            {
                // A pane already sitting on a sign-in page moves on (or goes blank) before it is raised (Codex PR #7).
                if (!w.IsDisposed && w.OnSignIn)
                {
                    if (Uri.TryCreate(w.Url, UriKind.Absolute, out var su)) _askedHosts.Add(su.Host);
                    var was = w.Url;
                    Advance(w, Pieces());
                    if (string.Equals(was, w.Url, StringComparison.OrdinalIgnoreCase)) w.Go("about:blank");
                }
                w.Raise(true);
            }
            Cursor.Hide();
            await Task.Delay(800); // "Start now" from the menu: ignore the click that started it
            _saverStartInput = Native.LastInputTick();
            return;
        }
        _saverStartInput = Native.LastInputTick();
        // Showcase on: rotate the pieces, never ask anyone to sign in (nobody is at the desk), even when no piece is left.
        bool showcase = Showcasing;
        _saverOffset = 1; // one on from the wallpaper so it looks new
        var pieces = SaverPieces();
        int i = 0;
        foreach (var s in OrderedScreens())
        {
            var w = new SaverWindow(s);
            if (showcase) w.NeedsSignIn += asked =>
            {
                if (Uri.TryCreate(asked, UriKind.Absolute, out var au)) _askedHosts.Add(au.Host);
                w.BeginInvoke(() => { if (_savers.Contains(w)) SaverApply(); });
            };
            else w.NeedsSignIn += PromptSignIn;
            _savers.Add(w);
            w.Show();
            var url = showcase ? (pieces.Count > 0 ? pieces[(_saverOffset + i) % pieces.Count] : "about:blank") : _cfg.ScreenSaverUrl;
            await w.Open(url, true);
            i++;
        }
        if (showcase)
        {
            _saverRotate.Interval = Math.Max(1, _cfg.ShowcaseMinutes) * 60_000;
            _saverRotate.Start();
        }
        // "Start now" from the menu: ignore the click that started it.
        await Task.Delay(800);
        _saverStartInput = Native.LastInputTick();
    }

    void StopSaver()
    {
        if (_wallSaver)
        {
            _wallSaver = false;
            foreach (var w in _walls)
            {
                w.Raise(false);
                // A pane blanked during the saver comes back: the pinned half to its page, the others to the next piece.
                if (!w.IsDisposed && w.Url == "about:blank")
                {
                    if (w.Pinned) w.Go(_cfg.SplitPinnedUrl);
                    else Advance(w, Pieces());
                }
            }
            Cursor.Show();
        }
        _saverRotate.Stop();
        foreach (var w in _savers) w.Close();
        _savers.Clear();
    }

    // ---------- tray menu ----------
    ContextMenuStrip BuildMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add("Sign in", null, (_, _) => OpenSignIn());
        m.Items.Add("Sign in to JoshMaps (Google)", null, (_, _) => { _askedHosts.Remove("joshmaps.com"); OpenSignIn("https://joshmaps.com/3d?view=accounts&tv=1"); });
        _miShow = new ToolStripMenuItem("Showcase our best work", null, async (_, _) =>
        {
            _cfg.ShowcaseOn = !_cfg.ShowcaseOn; _miShow.Checked = _cfg.ShowcaseOn; _cfg.Save(); await BuildWalls();
        }) { Checked = _cfg.ShowcaseOn };
        m.Items.Add(_miShow);
        m.Items.Add("Next piece", null, (_, _) => ShowcaseTick(true));
        m.Items.Add("Reload wallpapers", null, (_, _) => ReloadAll());
        m.Items.Add("Swap monitors", null, async (_, _) =>
        {
            if (_cfg.Wallpapers.Count >= 2) { (_cfg.Wallpapers[0], _cfg.Wallpapers[1]) = (_cfg.Wallpapers[1], _cfg.Wallpapers[0]); _cfg.Save(); await BuildWalls(); }
        });
        _miPause = new ToolStripMenuItem("Hide wallpapers", null, async (_, _) =>
        {
            _paused = !_paused; _miPause.Checked = _paused; await BuildWalls();
        });
        m.Items.Add(_miPause);
        _miMute = new ToolStripMenuItem("Mute sound", null, (_, _) =>
        {
            _cfg.Muted = !_cfg.Muted; _miMute.Checked = _cfg.Muted; _cfg.Save();
            foreach (var w in _walls) w.SetMuted(_cfg.Muted);
        }) { Checked = _cfg.Muted };
        m.Items.Add(_miMute);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Start screen saver now", null, (_, _) => _ = StartSaver());
        _miSaver = new ToolStripMenuItem($"Screen saver after {_cfg.IdleMinutes} min", null, (_, _) =>
        {
            _cfg.ScreenSaverOn = !_cfg.ScreenSaverOn; _miSaver.Checked = _cfg.ScreenSaverOn; _cfg.Save();
        }) { Checked = _cfg.ScreenSaverOn };
        m.Items.Add(_miSaver);
        _miStartup = new ToolStripMenuItem("Start with Windows", null, (_, _) =>
        {
            SetStartup(!IsStartup()); _miStartup.Checked = IsStartup();
        });
        m.Items.Add(_miStartup);
        m.Items.Add($"Check for updates (v{Updater.Current.ToString(3)})", null, async (_, _) => await Updater.CheckAndApply(true));
        m.Items.Add("Edit pages (settings file)", null, (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{Config.FilePath}\"") { UseShellExecute = true }); } catch { }
        });
        m.Items.Add("Apply settings", null, async (_, _) =>
        {
            _cfg = Config.Load(); _miSaver.Text = $"Screen saver after {_cfg.IdleMinutes} min";
            _miSaver.Checked = _cfg.ScreenSaverOn; _miMute.Checked = _cfg.Muted; _miShow.Checked = _cfg.ShowcaseOn; await BuildWalls();
        });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Exit", null, async (_, _) =>
        {
            await KeepSignedIn();
            StopSaver(); foreach (var w in _walls) w.Close();
            _tray.Visible = false; ExitThread();
        });
        return m;
    }

    static bool IsStartup() => Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("JoshWall") != null;
    static void SetStartup(bool on)
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
        if (k == null) return;
        if (on) k.SetValue("JoshWall", $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue("JoshWall", false);
    }

    /// <summary>Electric-blue rounded tile with a white "JW".</summary>
    public static Icon MakeIcon()
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var path = new GraphicsPath();
            int r = 8; var rc = new Rectangle(0, 0, 31, 31);
            path.AddArc(rc.X, rc.Y, r, r, 180, 90); path.AddArc(rc.Right - r, rc.Y, r, r, 270, 90);
            path.AddArc(rc.Right - r, rc.Bottom - r, r, r, 0, 90); path.AddArc(rc.X, rc.Bottom - r, r, r, 90, 90);
            path.CloseFigure();
            using var brush = new LinearGradientBrush(rc, Color.FromArgb(0x1E, 0x5B, 0xFF), Color.FromArgb(0x2F, 0x9B, 0xFF), 45f);
            g.FillPath(brush, path);
            using var f = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
            var sz = g.MeasureString("JW", f);
            g.DrawString("JW", f, Brushes.White, (32 - sz.Width) / 2, (32 - sz.Height) / 2);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Self-update hand-off: JoshWall.exe --replace <target> <pid>
        if (args.Length == 3 && args[0] == "--replace") { Updater.FinishReplace(args[1], int.Parse(args[2])); return; }

        // Run from Downloads (or anywhere else): copy into its own folder and run from there.
        if (Updater.InstallIfNeeded()) return;

        var single = new Mutex(true, "JoshWall.SingleInstance", out bool first);
        if (!first)
        {
            // An older copy is running: close it and take over.
            Updater.CloseOtherCopies();
            try { if (!single.WaitOne(10000)) return; } catch (AbandonedMutexException) { }
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new App());
        GC.KeepAlive(single);
    }
}

/// <summary>Installs to %LOCALAPPDATA%\JoshWall\app and keeps itself current from the GitHub releases.</summary>
static class Updater
{
    const string Repo = "joshdiep23-web/joshwall";
    public static Version Current => typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0);
    static string AppDir => Path.Combine(Config.Dir, "app");
    public static string InstalledExe => Path.Combine(AppDir, "JoshWall.exe");
    static string KeyFile => Path.Combine(Config.Dir, "update.key");
    static bool _busy;

    /// <summary>Writes a fresh copy (bytes only, so it carries no download mark) and starts it.</summary>
    public static bool InstallIfNeeded()
    {
        var me = Environment.ProcessPath;
        if (me == null || string.Equals(Path.GetFullPath(me), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            CloseOtherCopies();
            Directory.CreateDirectory(AppDir);
            if (File.Exists(InstalledExe))
            {
                var have = System.Diagnostics.FileVersionInfo.GetVersionInfo(InstalledExe).FileVersion;
                if (Version.TryParse(have, out var hv) && hv > Current) { Start(InstalledExe); return true; } // keep the newer one
            }
            CopyBytes(me, InstalledExe);
            Start(InstalledExe);
            return true;
        }
        catch { return false; } // can't install: just run from here
    }

    static void CopyBytes(string from, string to)
    {
        var tmp = to + ".tmp";
        File.WriteAllBytes(tmp, File.ReadAllBytes(from));
        File.Move(tmp, to, true);
    }

    static void Start(string exe, string args = "") =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });

    public static void CloseOtherCopies()
    {
        var myId = Environment.ProcessId;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("JoshWall"))
        {
            if (p.Id == myId) continue;
            try { p.Kill(); p.WaitForExit(5000); } catch { }
        }
    }

    public static void FinishReplace(string target, int pid)
    {
        try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(15000); } catch { }
        for (int i = 0; i < 20; i++)
        {
            try { CopyBytes(Environment.ProcessPath, target); break; } catch { Thread.Sleep(500); }
        }
        Start(target);
    }

    // ---- update key (read-only GitHub token), stored encrypted for this Windows user only ----
    static string ReadKey()
    {
        try { return File.Exists(KeyFile) ? System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), null, System.Security.Cryptography.DataProtectionScope.CurrentUser)) : null; }
        catch { return null; }
    }

    public static void AskForKey()
    {
        using var f = new Form { Text = "JoshWall - update key", Size = new Size(560, 210), StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Icon = App.MakeIcon() };
        var lbl = new Label { Text = "Paste a GitHub fine-grained token with read-only Contents access to joshdiep23-web/joshwall. It is stored encrypted on this PC only.", Left = 14, Top = 12, Width = 520, Height = 40 };
        var box = new TextBox { Left = 14, Top = 58, Width = 516, UseSystemPasswordChar = true };
        var ok = new Button { Text = "Save", Left = 374, Top = 100, Width = 75, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 455, Top = 100, Width = 75, DialogResult = DialogResult.Cancel };
        f.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        if (f.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(box.Text)) return;
        Directory.CreateDirectory(Config.Dir);
        File.WriteAllBytes(KeyFile, System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(box.Text.Trim()), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
        _ = CheckAndApply(true);
    }

    /// <summary>Checks the latest release; if newer, downloads it and hands off to it.</summary>
    public static async Task CheckAndApply(bool tellMe)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            // The repo is public (Josh 12/19/26), so no key is needed; an old key on file is still sent if present.
            var key = ReadKey();
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("JoshWall/" + Current.ToString(3));
            if (key != null) http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
            var latestResp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            if (key != null && (latestResp.StatusCode == System.Net.HttpStatusCode.Unauthorized || latestResp.StatusCode == System.Net.HttpStatusCode.Forbidden))
            {
                // An old key that expired or was revoked: drop it and ask anonymously (Codex review PR #2).
                try { File.Delete(KeyFile); } catch { }
                http.DefaultRequestHeaders.Authorization = null;
                latestResp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            }
            if (!latestResp.IsSuccessStatusCode)
            {
                if (tellMe) MessageBox.Show($"Couldn't reach the JoshWall releases (GitHub said {(int)latestResp.StatusCode}). Try again later.", "JoshWall");
                return;
            }
            using var doc = JsonDocument.Parse(await latestResp.Content.ReadAsStringAsync());
            var tag = doc.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v') ?? "0";
            if (!Version.TryParse(tag, out var latest) || latest <= Current)
            {
                if (tellMe) MessageBox.Show($"JoshWall is up to date (v{Current.ToString(3)}).", "JoshWall");
                return;
            }
            var asset = doc.RootElement.GetProperty("assets").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString() == "JoshWall.exe");
            if (asset.ValueKind != JsonValueKind.Object) return;
            var req = new HttpRequestMessage(HttpMethod.Get, asset.GetProperty("url").GetString());
            req.Headers.Accept.ParseAdd("application/octet-stream");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            var next = Path.Combine(AppDir, "JoshWall.next.exe");
            Directory.CreateDirectory(AppDir);
            await using (var fs = File.Create(next)) await resp.Content.CopyToAsync(fs);
            var target = Environment.ProcessPath ?? InstalledExe;
            Start(next, $"--replace \"{target}\" {Environment.ProcessId}");
            Application.Exit();
        }
        catch (Exception ex) { if (tellMe) MessageBox.Show("Update check failed: " + ex.Message, "JoshWall"); }
        finally { _busy = false; }
    }
}
