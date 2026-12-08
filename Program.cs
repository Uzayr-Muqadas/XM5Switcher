using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using Windows.Media.Control;

namespace XM5Switcher;

internal enum Target { Pc, Phone }

internal sealed class Config
{
    public string DeviceName { get; set; } = "WH-1000XM5";
    public double IdleSecondsToRelease { get; set; } = 0;    // PC idle this long -> hand to phone (0 = off, AirPods-style)
    public double ActiveSecondsToClaim { get; set; } = 3;    // this many seconds of PC input...
    public double ActiveWindowSeconds { get; set; } = 5;     // ...within this window -> take back
    public bool CountMouseClicks { get; set; } = true;       // clicks/scroll count as activity (movement never does)
    public double CooldownSeconds { get; set; } = 8;         // minimum gap between auto switches
    public double ManualHoldMinutes { get; set; } = 10;      // auto mode pauses after a manual (hotkey/tray) switch
    public double PhoneGraceSeconds { get; set; } = 5;       // after the iPhone asks, ignore PC input this long
    public bool SwitchOnLock { get; set; } = true;           // Win+L -> phone, unlock -> PC
    public bool ShowNotifications { get; set; } = true;
    public int PhonePort { get; set; } = 5137;               // iPhone Shortcuts talk to this port
    public string Token { get; set; } = "";                  // generated on first run

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "config.json");

    public static Config Load()
    {
        Config cfg;
        try
        {
            cfg = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config()
                : new Config();
        }
        catch { cfg = new Config(); }

        if (string.IsNullOrWhiteSpace(cfg.Token))
        {
            cfg.Token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true })); } catch { }
        }
        return cfg;
    }
}

internal static class Program
{
    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, "XM5Switcher_SingleInstance", out bool first);
        if (!first) return;

        ApplicationConfiguration.Initialize();
        Log.Write("XM5 Switcher started");
        Application.Run(new TrayApp());
    }
}

internal sealed class TrayApp : ApplicationContext
{
    readonly Config _cfg = Config.Load();
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _autoItem, _statusItem;
    readonly System.Windows.Forms.Timer _timer;
    readonly HotkeyWindow _hotkey;
    readonly SynchronizationContext _ui;
    readonly PhoneServer _phone;
    readonly ActivityMonitor _activity;
    readonly Queue<bool> _activeTicks = new();
    readonly Icon _iconPc = LoadIcon("pc.ico");
    readonly Icon _iconPhone = LoadIcon("phone.ico");

    static Icon LoadIcon(string name)
    {
        try
        {
            using var s = typeof(TrayApp).Assembly.GetManifestResourceStream(name);
            if (s != null) return new Icon(s, SystemInformation.SmallIconSize);
        }
        catch { }
        return SystemIcons.Application;
    }

    GlobalSystemMediaTransportControlsSessionManager? _media;
    Target _state = Target.Pc;
    DateTime _lastSwitch = DateTime.MinValue;
    DateTime _holdUntil = DateTime.MinValue;
    double _activeStreak;
    bool _locked;
    Task _switchChain = Task.CompletedTask;
    bool _loggedAudioHold;
    long _tickCount;

    const double TickSeconds = 0.5;

    public TrayApp()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _statusItem = new ToolStripMenuItem("Using: PC") { Enabled = false };
        _autoItem = new ToolStripMenuItem("Auto switching") { Checked = true, CheckOnClick = true };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Switch to PC", null, (_, _) => SwitchTo(Target.Pc, "manual", manual: true));
        menu.Items.Add("Switch to phone", null, (_, _) => SwitchTo(Target.Phone, "manual", manual: true));
        menu.Items.Add(_autoItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Show detected devices", null, (_, _) => ShowDevices());
        menu.Items.Add("iPhone Shortcut URLs", null, (_, _) => ShowPhoneUrls());
        menu.Items.Add("Open config", null, (_, _) => OpenConfig());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = _iconPc,
            Text = "XM5 Switcher: PC",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => Toggle();

        // Ctrl+Alt+H toggles
        _hotkey = new HotkeyWindow(HotkeyWindow.MOD_CONTROL | HotkeyWindow.MOD_ALT, (uint)Keys.H);
        _hotkey.Pressed += Toggle;
        if (!_hotkey.Registered) Notify("Ctrl+Alt+H is already taken by another app. Use the tray menu.");

        SystemEvents.SessionSwitch += OnSessionSwitch;

        _ = InitMediaAsync();

        _activity = new ActivityMonitor(_cfg.CountMouseClicks);

        _phone = new PhoneServer(_cfg.PhonePort, _cfg.Token, RunPhoneCommandAsync, () => _state);
        try { _phone.Start(); }
        catch (Exception ex) { Notify($"iPhone listener failed on port {_cfg.PhonePort}: {ex.Message}"); }

        _timer = new System.Windows.Forms.Timer { Interval = (int)(TickSeconds * 1000) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    async Task InitMediaAsync()
    {
        try { _media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch { _media = null; }
    }

    // ---------- intent detection ----------

    void Tick()
    {
        if (++_tickCount % 4 == 0) SyncWithReality();

        double idle = Idle.Seconds();

        // Deliberate input (keys, clicks, scroll; never plain mouse movement) in each tick,
        // over a sliding window. Typing has natural gaps, so we need "enough" activity, not unbroken.
        bool activeThisTick = _activity.MsSinceInput <= TickSeconds * 1000 + 50;
        _activeTicks.Enqueue(activeThisTick);
        while (_activeTicks.Count > (int)Math.Ceiling(_cfg.ActiveWindowSeconds / TickSeconds)) _activeTicks.Dequeue();
        _activeStreak = _activeTicks.Count(a => a) * TickSeconds;

        if (!_autoItem.Checked || _locked) return;
        if (DateTime.UtcNow < _holdUntil) return;
        if ((DateTime.UtcNow - _lastSwitch).TotalSeconds < _cfg.CooldownSeconds) return;

        bool pcPlaying = PcMediaPlaying();

        if (_state == Target.Phone)
        {
            // You started playing something on the PC while at it
            if (pcPlaying && _activity.MsSinceInput < 10_000)
                SwitchTo(Target.Pc, "media started on PC");
            // You've been actively using the PC (typing/clicking), not just a bumped mouse
            else if (_activeStreak >= _cfg.ActiveSecondsToClaim)
                SwitchTo(Target.Pc, "you're using the PC");
        }
        else
        {
            // Optional: walked away and the PC is completely silent. Off by default; never fires while
            // any app is using audio (Discord call, paused-but-open stream, game, mic in use).
            if (_cfg.IdleSecondsToRelease > 0 && idle >= _cfg.IdleSecondsToRelease && !pcPlaying)
            {
                if (BtAudio.AnyAudioActive(out string where))
                {
                    if (!_loggedAudioHold) { Log.Write($"Idle {idle:0}s but audio active on '{where}', keeping PC"); _loggedAudioHold = true; }
                }
                else
                {
                    SwitchTo(Target.Phone, $"PC idle {idle:0}s");
                }
            }
            else _loggedAudioHold = false;
        }
    }

    bool PcMediaPlaying()
    {
        if (_media is null) return false;
        try
        {
            foreach (var s in _media.GetSessions())
                if (s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    return true;
        }
        catch { }
        return false;
    }

    void OnSessionSwitch(object? sender, SessionSwitchEventArgs e) => _ui.Post(_ => HandleSessionSwitch(e), null);

    void HandleSessionSwitch(SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _locked = true;
            if (_cfg.SwitchOnLock && _autoItem.Checked && DateTime.UtcNow >= _holdUntil)
                SwitchTo(Target.Phone, "PC locked");
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _locked = false;
            if (_cfg.SwitchOnLock && _autoItem.Checked && DateTime.UtcNow >= _holdUntil)
                SwitchTo(Target.Pc, "PC unlocked");
        }
    }

    // ---------- iPhone Shortcuts ----------

    /// <summary>Runs the command on the UI thread and completes once any resulting switch has finished.</summary>
    Task RunPhoneCommandAsync(string cmd)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(_ =>
        {
            try { OnPhoneCommand(cmd); }
            finally { _switchChain.ContinueWith(t => done.TrySetResult(), TaskScheduler.Default); }
        }, null);
        return done.Task;
    }

    void OnPhoneCommand(string cmd)
    {
        Log.Write($"iPhone command: {cmd} (state={_state}, idle={Idle.Seconds():0}s, locked={_locked})");
        switch (cmd)
        {
            case "phone":
                // You opened a media app on the iPhone. Short grace so the input you made just before
                // picking up the phone doesn't immediately snatch the headphones back.
                SwitchTo(Target.Phone, "iPhone asked");
                _holdUntil = DateTime.UtcNow.AddSeconds(_cfg.PhoneGraceSeconds);
                _activeStreak = 0;
                _activeTicks.Clear();
                break;
            case "pc":
                // Leaving the app (incl. pulling down notifications) doesn't switch by itself.
                // It ends a long hotkey hold so PC use can take the headphones back, but keeps
                // the short phone grace (hopping straight from one media app to another sends
                // "closed" then "opened" together).
                if (_holdUntil > DateTime.UtcNow.AddSeconds(_cfg.PhoneGraceSeconds))
                    _holdUntil = DateTime.MinValue;
                break;
            case "toggle":
                Toggle();
                break;
        }
    }

    // ---------- switching ----------

    void Toggle() => SwitchTo(_state == Target.Pc ? Target.Phone : Target.Pc, "manual", manual: true);

    void SwitchTo(Target target, string reason, bool manual = false)
    {
        if (target == _state && !manual) return;
        Log.Write($"Switch -> {target} ({reason}{(manual ? ", manual" : "")})");

        _state = target;
        _lastSwitch = DateTime.UtcNow;
        _activeStreak = 0;
        _activeTicks.Clear();
        if (manual) _holdUntil = DateTime.UtcNow.AddMinutes(_cfg.ManualHoldMinutes);

        string label = target == Target.Pc ? "PC" : "phone";
        UpdateUi(target);

        string name = _cfg.DeviceName;
        // Chain switches so they run strictly in order; the last request always wins.
        _switchChain = _switchChain.ContinueWith(prev =>
        {
            try
            {
                int n = target == Target.Pc ? BtAudio.Connect(name) : BtAudio.Disconnect(name);
                _ui.Post(_ => Notify(n > 0
                    ? $"Headphones → {label} ({reason})"
                    : $"No Bluetooth audio device matching \"{name}\" responded. Check 'Show detected devices'."), null);
            }
            catch (Exception ex)
            {
                Log.Write($"Switch failed: {ex}");
                _ui.Post(_ => Notify($"Switch failed: {ex.Message}"), null);
            }
        }, TaskScheduler.Default);
    }

    // ---------- UI helpers ----------

    void UpdateUi(Target target)
    {
        string label = target == Target.Pc ? "PC" : "phone";
        _statusItem.Text = $"Using: {label}";
        _tray.Text = $"XM5 Switcher: {label}";
        _tray.Icon = target == Target.Pc ? _iconPc : _iconPhone;
    }

    /// <summary>
    /// Keeps the app's idea of who has the headphones in line with reality, e.g. after startup, after
    /// connecting/disconnecting from Windows' own Bluetooth or Sound settings, or if the headphones drop.
    /// Only looks at the PC's audio link; it doesn't send any commands.
    /// </summary>
    void SyncWithReality()
    {
        if ((DateTime.UtcNow - _lastSwitch).TotalSeconds < 6) return;   // let our own switches settle
        bool? pcLink = BtAudio.PcHasAudioLink(_cfg.DeviceName);
        if (pcLink is null) return;
        var actual = pcLink.Value ? Target.Pc : Target.Phone;
        if (actual == _state) return;

        Log.Write($"Sync: PC audio link is {(pcLink.Value ? "up" : "down")}, app thought {_state}; now {actual}");
        _state = actual;
        UpdateUi(actual);
    }

    void Notify(string msg)
    {
        if (!_cfg.ShowNotifications && !msg.StartsWith("No ") && !msg.StartsWith("Switch failed")) return;
        _tray.ShowBalloonTip(2500, "XM5 Switcher", msg, ToolTipIcon.None);
    }

    void ShowDevices()
    {
        try
        {
            var endpoints = BtAudio.EndpointNames().Where(n => n.Contains(_cfg.DeviceName, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            Log.Write("Matching audio endpoints: " + string.Join(" | ", endpoints));
            var all = BtAudio.Find("");
            string text = all.Count == 0
                ? "No Bluetooth audio endpoints found. Are the headphones paired and connected?"
                : string.Join("\n", all.Select(d => "• " + d.Name).Distinct());
            text += "\n\nMatching audio endpoints:\n" + (endpoints.Count == 0 ? "(none)" : string.Join("\n", endpoints.Select(e => "• " + e)));
            MessageBox.Show(text + $"\n\nConfig DeviceName: \"{_cfg.DeviceName}\"", "Detected Bluetooth audio devices");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Error"); }
    }

    void ShowPhoneUrls()
    {
        var ips = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                     && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .ToList();

        string ip = ips.FirstOrDefault(i => i.StartsWith("192.168.") || i.StartsWith("10.")) ?? ips.FirstOrDefault() ?? "<pc-ip>";
        string Url(string cmd) => $"http://{ip}:{_cfg.PhonePort}/{cmd}?token={_cfg.Token}";

        string text = $"{Url("phone")}\n{Url("pc")}\n{Url("toggle")}\n{Url("status")}";
        Clipboard.SetText(text);
        MessageBox.Show(text + "\n\n(Copied to clipboard. Other IPs on this PC: " + string.Join(", ", ips) + ")",
                        "iPhone Shortcut URLs");
    }

    void OpenConfig()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Config.FilePath) { UseShellExecute = true });
            Notify("Restart the app after editing the config.");
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Error"); }
    }

    protected override void ExitThreadCore()
    {
        _timer.Stop();
        _phone.Stop();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _hotkey.Dispose();
        _activity.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        base.ExitThreadCore();
    }
}

internal static class Idle
{
    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    public static double Seconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii)) return 0;
        uint ms = unchecked((uint)Environment.TickCount - lii.dwTime);
        return ms / 1000.0;
    }
}

internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;
    const int WM_HOTKEY = 0x0312, ID = 1;

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public event Action? Pressed;
    public bool Registered { get; }

    public HotkeyWindow(uint mods, uint vk)
    {
        CreateHandle(new CreateParams());
        Registered = RegisterHotKey(Handle, ID, mods | MOD_NOREPEAT, vk);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && (int)m.WParam == ID) Pressed?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Registered) UnregisterHotKey(Handle, ID);
        DestroyHandle();
    }
}
