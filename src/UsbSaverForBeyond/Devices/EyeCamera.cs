using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace UsbSaverForBeyond.Devices;

/// <summary>Processes, registry, starts and stops: the outside world of the eye camera. Tests replace it.</summary>
internal interface IEyeHost
{
    IReadOnlySet<string> Running();
    void StartMarker();
    void StartUtility(string folder);
    void StartGuard();
    bool GuardRunning { get; }
    void KillGuard();
    void Stop(string executable);
    void SetLogonEntry();
    void DeleteLogonEntry();
    void Sleep(int milliseconds);
}

internal sealed class EyeHost : IEyeHost
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "UsbSaverForBeyondEye";
    private Process? _guard;

    internal static string MarkerPath
    {
        get
        {
            var folder = Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? AppContext.BaseDirectory;
            return Path.Combine(folder, EyeCamera.MarkerName);
        }
    }

    public IReadOnlySet<string> Running() => Processes.Running().Keys.ToHashSet(StringComparer.Ordinal);

    public void StartMarker() => Start(new ProcessStartInfo { FileName = MarkerPath });

    public void StartUtility(string folder) => Start(new ProcessStartInfo
    {
        FileName = Path.Combine(folder, EyeCamera.UtilityName),
        WorkingDirectory = folder,
        ArgumentList = { "-startupLaunch" },
    });

    public void StartGuard()
    {
        _guard?.Dispose();
        _guard = Process.Start(new ProcessStartInfo
        {
            FileName = Environment.ProcessPath!,
            ArgumentList = { "--eye-guard" },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true, // held open while this process lives; EOF gives the camera back
        });
    }

    public bool GuardRunning
    {
        get
        {
            try
            {
                return _guard is { HasExited: false };
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception)
            {
                return false;
            }
        }
    }

    public void KillGuard()
    {
        var guard = _guard;
        _guard = null;
        if (guard is null) return;
        try
        {
            if (!guard.HasExited) guard.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            Trace.TraceWarning($"eye guard kill: {e.Message}");
        }
        finally
        {
            guard.Dispose();
        }
    }

    public void Stop(string executable)
    {
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "/F", "/IM", executable }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("taskkill did not start");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("taskkill timed out");
        }
        _ = output.GetAwaiter().GetResult();
        _ = error.GetAwaiter().GetResult();
    }

    public void SetLogonEntry()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        key.SetValue(RunValue, UsbSwitch.Quote([MarkerPath]), RegistryValueKind.String);
    }

    public void DeleteLogonEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);

    private static void Start(ProcessStartInfo info)
    {
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        Process.Start(info)?.Dispose();
    }
}

/// <summary>Switches the eye camera through the official utility by showing or hiding the marker process.</summary>
internal sealed class EyeCamera : IEyeCamera
{
    internal const string MarkerName = "BeyondEye.exe";
    internal const string UtilityName = "BeyondHID.exe";
    private const string MarkerLower = "beyondeye.exe";
    private const string UtilityLower = "beyondhid.exe";
    internal const string SideFile = "et_selected_apps.usbsaverforbeyond.json";

    private readonly string _folder;
    private readonly string _settings;
    private readonly IEyeHost _host;
    private readonly object _gate = new(); // one switch or registration at a time
    private readonly object _state = new();
    private Task _pending = Task.CompletedTask;
    private bool? _wanted; // null = not touched yet
    private bool _guard;
    private bool _registering;
    private bool _registered;
    private bool _closed;

    internal EyeCamera(string utilityFolder, IEyeHost? host = null)
    {
        _folder = utilityFolder;
        _settings = Path.Combine(utilityFolder, "beyond_settings.json");
        _host = host ?? new EyeHost();
    }

    public bool Registered
    {
        get
        {
            lock (_state) return _registered;
        }
    }

    internal bool? Wanted
    {
        get
        {
            lock (_state) return _wanted;
        }
    }

    public Registration Registration
    {
        get
        {
            lock (_state)
            {
                if (_registering) return Registration.Pending;
                return _registered ? Registration.On : Registration.Unregistered;
            }
        }
    }

    public void Refresh()
    {
        var registered = IsRegistered(_settings);
        lock (_state) _registered = registered;
    }

    public void UpdateLogonEntry()
    {
        bool registered;
        lock (_state) registered = _registered;
        if (registered) _host.SetLogonEntry();
    }

    /// <summary>Takes about 10 seconds in the background.</summary>
    public void Register(bool on)
    {
        lock (_state)
        {
            if (_registering) return;
            _registering = true;
        }
        ScheduleRegister(on);
    }

    public void Apply(bool on)
    {
        lock (_state)
        {
            if (_closed || !_registered || _registering || on == _wanted) return;
            _wanted = on;
        }
        ScheduleSwitch();
    }

    /// <summary>Follows the marker; the camera itself needs 2 to 8 seconds more.</summary>
    public CameraState State(bool connected, bool markerRunning)
    {
        lock (_state)
        {
            if (!connected) return CameraState.Missing;
            if (_registering) return CameraState.Pending;
            if (!_registered) return CameraState.Unregistered;
            if (_wanted is { } wanted && markerRunning != wanted) return CameraState.Pending;
            return markerRunning ? CameraState.On : CameraState.Off;
        }
    }

    public void Dispose()
    {
        lock (_state)
        {
            if (_closed) return;
            _closed = true;
        }
        lock (_gate)
        {
            bool registered;
            lock (_state)
            {
                registered = _registered;
                if (registered) _wanted = true;
            }
            if (!registered) return;
            try
            {
                Switch();
            }
            catch (Exception e)
            {
                Trace.TraceError($"eye camera close: {e}");
            }
        }
    }

    internal void WaitIdle(int milliseconds = 5000)
    {
        Task pending;
        lock (_state) pending = _pending;
        pending.Wait(milliseconds);
    }

    /// <summary>Ends with this app, for whatever reason: then give the camera back.</summary>
    public static int RunGuard()
    {
        Console.In.ReadToEnd();
        StartMarker(new EyeHost());
        return 0;
    }

    internal static bool IsRegistered(string settingsPath)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(settingsPath)) is not JsonObject data
                || data["eyetracking"] is not JsonObject tracking
                || tracking["et_selected_apps"] is not JsonArray apps) return false;
            return apps.Any(app => app is JsonObject entry
                                   && entry["processName"] is JsonValue value
                                   && value.TryGetValue<string>(out var name)
                                   && name.Equals(MarkerName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Only while the utility is closed: it reads the file at start and writes it back.</summary>
    internal static void SelectMarker(string settingsPath, bool on)
    {
        if (JsonNode.Parse(File.ReadAllText(settingsPath)) is not JsonObject data)
            throw new InvalidOperationException("beyond_settings.json is not an object");
        if (data["eyetracking"] is not JsonObject tracking)
            throw new InvalidOperationException("eyetracking is missing");
        var side = Path.Combine(Path.GetDirectoryName(settingsPath) ?? "", SideFile);
        if (on)
        {
            if (tracking["et_selected_apps"] is JsonArray { Count: > 0 } previous && !IsRegistered(settingsPath))
                File.WriteAllText(side, previous.ToJsonString(), new UTF8Encoding(false));
            tracking["et_selected_apps"] = new JsonArray(new JsonObject
            {
                ["processName"] = MarkerName,
                ["windowTitle"] = "USB Saver for Beyond",
            });
        }
        else
        {
            tracking["et_selected_apps"] = SavedApps(side);
        }
        var temporary = settingsPath + ".new";
        File.WriteAllText(temporary, data.ToJsonString(), new UTF8Encoding(false));
        File.Move(temporary, settingsPath, overwrite: true);
        if (!on) File.Delete(side); // only now: a failed write must not lose the user's own list
    }

    private static JsonArray SavedApps(string side)
    {
        try
        {
            return File.Exists(side) && JsonNode.Parse(File.ReadAllText(side)) is JsonArray apps ? apps : [];
        }
        catch (JsonException e)
        {
            Trace.TraceWarning($"eye camera, saved app list: {e.Message}");
            return [];
        }
    }

    /// <summary>Restarts the utility if it is running. Eye tracking stops for about 10 seconds.</summary>
    internal static void RegisterUtility(string utilityFolder, bool on, IEyeHost host)
    {
        var settings = Path.Combine(utilityFolder, "beyond_settings.json");
        var wasRunning = host.Running().Contains(UtilityLower);
        if (on) StartMarker(host);
        if (wasRunning)
        {
            host.Stop(UtilityName);
            host.Sleep(1000);
            if (host.Running().Contains(UtilityLower)) throw new IOException($"{UtilityName} did not end");
        }
        try
        {
            SelectMarker(settings, on);
        }
        finally
        {
            if (wasRunning) host.StartUtility(utilityFolder);
        }
        StartAtLogon(host, on);
        if (!on) host.Stop(MarkerName);
    }

    private void ScheduleSwitch()
    {
        lock (_state)
        {
            var previous = _pending;
            _pending = Task.Run(() =>
            {
                previous.Wait();
                try
                {
                    lock (_gate)
                    {
                        lock (_state)
                        {
                            if (_closed) return;
                        }
                        Switch();
                    }
                }
                catch (Exception e)
                {
                    Trace.TraceError($"eye camera switch: {e}");
                    lock (_state) _wanted = null; // try again
                }
            });
        }
    }

    private void ScheduleRegister(bool on)
    {
        lock (_state)
        {
            var previous = _pending;
            _pending = Task.Run(() =>
            {
                previous.Wait();
                try
                {
                    lock (_gate)
                    {
                        try
                        {
                            RegisterUtility(_folder, on, _host);
                            DropGuard();
                            lock (_state) _wanted = null;
                            Refresh();
                        }
                        finally
                        {
                            lock (_state) _registering = false;
                        }
                    }
                }
                catch (Exception e)
                {
                    Trace.TraceError($"eye camera register: {e}");
                    lock (_state)
                    {
                        _wanted = null;
                        _registering = false;
                    }
                }
            });
        }
    }

    private void Switch()
    {
        bool? wanted;
        lock (_state) wanted = _wanted;
        if (wanted == true)
        {
            StartMarker();
            DropGuard();
        }
        else
        {
            bool needGuard;
            lock (_state) needGuard = !_guard || !_host.GuardRunning;
            if (needGuard)
            {
                _host.StartGuard();
                lock (_state) _guard = true;
            }
            _host.Stop(MarkerName);
        }
    }

    private void DropGuard()
    {
        bool guard;
        lock (_state)
        {
            guard = _guard;
            _guard = false;
        }
        if (guard) _host.KillGuard();
    }

    private void StartMarker()
    {
        if (!_host.Running().Contains(MarkerLower)) _host.StartMarker();
    }

    private static void StartMarker(IEyeHost host)
    {
        if (!host.Running().Contains(MarkerLower)) host.StartMarker();
    }

    private static void StartAtLogon(IEyeHost host, bool on)
    {
        if (on) host.SetLogonEntry();
        else host.DeleteLogonEntry();
    }
}
