using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using UsbSaverForBeyond.Devices;
using Forms = System.Windows.Forms;
using static UsbSaverForBeyond.Words;

namespace UsbSaverForBeyond;

/// <summary>The app: connects the engine, the page, the dashboard and the tray icon, all on the main thread.</summary>
internal sealed class AppHost
{
    private const double TickS = 1;
    private const double MuteHoldS = 1.05; // a little longer than the rules wait before they believe a change
    private static readonly TimeSpan UpdateCheck = TimeSpan.FromHours(24);

    private readonly SingleInstance _instance;
    private readonly Application _application = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
    private readonly Settings _settings = Settings.Load(Settings.DefaultPath);
    private readonly VrchatParams _params = new();
    private readonly VrClient _vr = new();
    private readonly Engine _engine;
    private readonly MainPage _page;
    private readonly MainWindow _window;
    private readonly Dashboard _dashboard;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Forms.NotifyIcon _tray;
    private readonly Updater _updater =
        new(Updater.CreateClient(), typeof(AppHost).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new());
    private double _nextTick;
    private (bool? Muted, bool? Afk) _mic;
    private bool _quitting;

    public AppHost(SingleInstance instance)
    {
        _instance = instance;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var beyond = OpenVrPaths.BeyondFolder(local);
        _engine = new Engine(new EngineParts(
            _settings, new BeyondFan(), _vr, new UsbSwitch(), new EyeCamera(beyond), _params,
            Processes.Running, UsbCameras.List, () => OpenVrPaths.HasDriver("sranipatch", local), SetAutostart,
            beyond, OpenVrPaths.VrServerLog(local),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "VRChat", "VRChat")));
        _page = new MainPage(_engine, Save);
        _window = new MainWindow(_page);
        _dashboard = new Dashboard(_page, (pixels, width, height) => _vr.SendFrame(pixels, width, height));
        _tray = CreateTray();
    }

    public int Run(bool inTray)
    {
        _application.DispatcherUnhandledException += (_, e) =>
        {
            Trace.TraceError("unhandled: {0}", e.Exception);
            e.Handled = true; // the fan and the cameras still need the app
        };
        _application.SessionEnding += (_, _) => Quit();
        AppIcon.SavePng(SteamVrAddon.IconPath);
        _vr.EventReceived += e => _application.Dispatcher.BeginInvoke(() => OnVrEvent(e));
        _instance.Listen(message => _application.Dispatcher.BeginInvoke(() =>
        {
            if (message == SingleInstance.Quit) Quit();
            else if (message == SingleInstance.Show) ShowWindow();
        }));
        _engine.Start();
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
        _ = CheckForUpdates();
        if (!inTray && !_settings.StartInTray) ShowWindow();
        return _application.Run();
    }

    private void Tick()
    {
        var now = Monotonic.Now;
        var mic = (_params.Muted, _params.Afk);
        if (mic != _mic)
        {
            _mic = mic;
            _page.Refresh(now);
            _dashboard.Refresh();
            _nextTick = now + MuteHoldS;
        }
        else if (now >= _nextTick)
        {
            _nextTick = now + TickS;
            _page.Refresh(now);
            _dashboard.Refresh();
        }
    }

    private void OnVrEvent(VrEvent vrEvent)
    {
        if (_quitting) return;
        switch (vrEvent)
        {
            case VrEvent.Hello:
                _vr.SetIcon(SteamVrAddon.IconPath);
                break;
            case VrEvent.Visible visible:
                _dashboard.SetVisible(visible.On);
                break;
            case VrEvent.Laser laser:
                _dashboard.Mouse(laser.Kind, laser.X, laser.Y);
                break;
            case VrEvent.Gone:
                _dashboard.SetVisible(false);
                break;
        }
    }

    private async Task CheckForUpdates()
    {
        while (!_quitting)
        {
            Updater.DeleteOldSetups();
            if (await _updater.FindAsync() is { } release && !_quitting)
                _page.ShowUpdate(release.Version.ToString(), () => Update(release));
            await Task.Delay(UpdateCheck);
        }
    }

    private async Task Update(Updater.Release release)
    {
        try
        {
            await Updater.InstallAsync(await _updater.DownloadAsync(release));
        }
        catch (Exception e)
        {
            Trace.TraceError("update: {0}", e);
        }
    }

    private void Save()
    {
        try
        {
            _settings.Save(Settings.DefaultPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError("settings are not saved: {0}", e.Message);
        }
    }

    /// <summary>In a process of its own: this one must not hold a connection to SteamVR.</summary>
    private static void SetAutostart(bool on)
    {
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "--steamvr", on ? "on" : "off" },
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (process?.WaitForExit(30_000) == false) process.Kill();
    }

    private Forms.NotifyIcon CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("表示"), null, (_, _) => ShowWindow());
        menu.Items.Add(T("終了"), null, (_, _) => Quit());
        var tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "USB Saver for Beyond",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) ShowWindow();
        };
        return tray;
    }

    private void ShowWindow()
    {
        _window.Show();
        _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _timer.Stop();
        _window.Hide();
        _tray.Dispose();
        try
        {
            _engine.Dispose();
        }
        finally
        {
            _application.Shutdown();
        }
    }
}
