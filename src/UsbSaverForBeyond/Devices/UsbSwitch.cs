using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UsbSaverForBeyond.Devices;

/// <summary>What the app does outside its own process to run and install the helper. Tests replace it.</summary>
internal interface IUsbHost
{
    bool TaskInstalled();
    void RunTask();
    bool RunElevated(string[] arguments);
    string CurrentUser();
}

internal sealed class UsbHost : IUsbHost
{
    public bool TaskInstalled()
    {
        try
        {
            var (code, xml) = Run(UsbTask.SchTasks, 10_000, ["/query", "/tn", UsbTask.Name, "/xml"]);
            return code == 0 && File.Exists(UsbTask.ExePath)
                && xml.Contains(UsbTask.Escape(UsbTask.ExePath), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or TimeoutException or IOException)
        {
            Trace.TraceWarning($"usb task query: {e.Message}");
            return false;
        }
    }

    public void RunTask()
    {
        var (code, _) = Run(UsbTask.SchTasks, 10_000, ["/run", "/tn", UsbTask.Name]);
        if (code != 0) throw new InvalidOperationException("schtasks /run failed");
    }

    public bool RunElevated(string[] arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = arguments[0],
            Arguments = UsbSwitch.Quote([.. arguments.Skip(1)]),
            Verb = "runas",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var process = Process.Start(info);
            if (process is null) return false;
            if (!process.WaitForExit(60_000)) return false;
            return process.ExitCode == 0;
        }
        catch (Win32Exception e)
        {
            Trace.TraceWarning($"usb elevated start: {e.Message}");
            return false;
        }
    }

    public string CurrentUser()
    {
        using var user = WindowsIdentity.GetCurrent();
        return user.User!.Value;
    }

    [DllImport("kernel32.dll")]
    private static extern int GetOEMCP();

    private static (int Code, string Output) Run(string file, int timeoutMs, string[] arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = file,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = CodePagesEncodingProvider.Instance.GetEncoding(GetOEMCP()) ?? Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{file} did not start");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException($"{Path.GetFileName(file)} timed out");
        }
        _ = error.GetAwaiter().GetResult();
        return (process.ExitCode, output.GetAwaiter().GetResult());
    }
}

/// <summary>App side: keeps one helper alive, coalesces requests, and gives every camera back on close.</summary>
internal sealed class UsbSwitch : IUsbSwitch
{
    private const int ConnectTimeoutMs = 10_000;
    private const int CloseTimeoutMs = 3_000;

    private readonly IUsbHost _host;
    private readonly string _pipeName;
    private readonly string _journal;
    private readonly object _lock = new();
    private readonly HashSet<string> _used = [];
    private readonly Dictionary<string, bool> _pending = [];
    private readonly Dictionary<string, CameraState> _state = [];
    private readonly Dictionary<string, string> _errors = [];
    private readonly CancellationTokenSource _closingSignal = new();
    private readonly Task _worker;
    private NamedPipeServerStream? _conn;
    private volatile bool _closing;
    private bool _closed;
    private bool _workerDone;

    internal UsbSwitch() : this(new UsbHost(), UsbHelper.PipeName, UsbHelper.JournalPath)
    {
    }

    internal UsbSwitch(IUsbHost host, string pipeName, string journal)
    {
        _host = host;
        _pipeName = pipeName;
        _journal = journal;
        _worker = Task.Run(WorkerAsync);
    }

    /// <summary>The copy that came with the app. It installs itself into the protected folder.</summary>
    internal static string SetupPath => Path.Combine(AppContext.BaseDirectory, UsbTask.ExeName);

    public bool Installed() => _host.TaskInstalled();

    public bool Install() => _host.RunElevated([SetupPath, "--install", _host.CurrentUser()]);

    public bool Uninstall() => _host.RunElevated([SetupPath, "--uninstall"]);

    public bool HasLeftovers() => File.Exists(_journal);

    public void Request(string usbId, bool on)
    {
        lock (_lock)
        {
            if (_closing) return;
            _used.Add(usbId);
            _pending[usbId] = on;
            _state[usbId] = CameraState.Pending;
            _errors[usbId] = "";
            if (_workerDone)
            {
                _pending.Remove(usbId);
                _state[usbId] = CameraState.Error;
                _errors[usbId] = "usb control unavailable";
            }
            Monitor.PulseAll(_lock);
        }
    }

    public CameraState State(string usbId)
    {
        lock (_lock)
        {
            if (_pending.ContainsKey(usbId)) return CameraState.Pending;
            return _state.TryGetValue(usbId, out var state) ? state : CameraState.On;
        }
    }

    internal string Error(string usbId)
    {
        lock (_lock) return _errors.TryGetValue(usbId, out var error) ? error : "";
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_closed) return;
            if (!_closing)
            {
                _closing = true;
                foreach (var usbId in _used)
                {
                    _pending[usbId] = true;
                    _state[usbId] = CameraState.Pending;
                    _errors[usbId] = "";
                }
            }
            Monitor.PulseAll(_lock);
        }
        _closingSignal.Cancel();
        if (!_worker.Wait(CloseTimeoutMs))
        {
            NamedPipeServerStream? connection;
            lock (_lock) connection = _conn;
            try
            {
                connection?.Dispose();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                Trace.TraceWarning($"usb pipe close: {e.Message}");
            }
            _worker.Wait(500);
        }
        lock (_lock)
        {
            _closed = true;
            if (_workerDone)
            {
                foreach (var usbId in _pending.Keys.ToList())
                {
                    _pending.Remove(usbId);
                    _state[usbId] = CameraState.Error;
                    _errors[usbId] = "usb control stopped";
                }
            }
        }
    }

    private async Task WorkerAsync()
    {
        NamedPipeServerStream? connection = null;
        var hadConnection = false;
        var retried = false;
        try
        {
            while (true)
            {
                string usbId;
                lock (_lock)
                {
                    while (_pending.Count == 0 && !_closing) Monitor.Wait(_lock);
                    if (_pending.Count == 0) break;
                    usbId = _pending.Keys.First();
                    if (_closing && connection is null) break;
                }
                if (connection is null)
                {
                    connection = await AcquireAsync().ConfigureAwait(false);
                    if (connection is null)
                    {
                        lock (_lock) retried = false;
                        continue;
                    }
                    hadConnection = true;
                    lock (_lock) _conn = connection;
                }
                bool target;
                lock (_lock)
                {
                    if (!_pending.TryGetValue(usbId, out target)) continue;
                }
                var reply = await ExchangeAsync(connection, usbId, target).ConfigureAwait(false);
                if (reply is null)
                {
                    CloseConnection(connection);
                    connection = null;
                    lock (_lock) _conn = null;
                    if (_closing) break;
                    if (retried)
                    {
                        FailRequest(usbId, target, "helper disconnected");
                        retried = false;
                    }
                    else
                    {
                        retried = true;
                    }
                    continue;
                }
                retried = false;
                ApplyReply(usbId, target, reply.Value.On, reply.Value.Error);
            }
        }
        catch (Exception e)
        {
            Trace.TraceError($"usb switch: {e}");
            FailAll("usb control failed");
        }
        finally
        {
            Finish(connection, hadConnection);
            lock (_lock)
            {
                _workerDone = true;
                Monitor.PulseAll(_lock);
            }
        }
    }

    private async Task<NamedPipeServerStream?> AcquireAsync()
    {
        NamedPipeServerStream server;
        try
        {
            server = CreateServer();
        }
        catch (Exception e)
        {
            Trace.TraceError($"usb pipe: {e}");
            FailAll("usb control unavailable");
            return null;
        }
        try
        {
            _host.RunTask();
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"usb helper start: {e.Message}");
            server.Dispose();
            FailAll("could not start helper");
            return null;
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_closingSignal.Token);
        timeout.CancelAfter(ConnectTimeoutMs);
        try
        {
            await server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            return server;
        }
        catch (OperationCanceledException)
        {
            server.Dispose();
            if (!_closingSignal.IsCancellationRequested) FailAll("helper did not connect");
            return null;
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"usb helper connect: {e.Message}");
            server.Dispose();
            FailAll("helper did not connect");
            return null;
        }
    }

    /// <summary>The pipe lets the elevated helper of the same user connect and refuses other users.</summary>
    private NamedPipeServerStream CreateServer()
    {
        var security = new PipeSecurity();
        using var user = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
    }

    private static async Task<(bool On, string Error)?> ExchangeAsync(Stream stream, string usbId, bool on)
    {
        try
        {
            var request = new JsonObject { ["usb_id"] = usbId, ["on"] = on }.ToJsonString();
            await UsbPipe.WriteLineAsync(stream, Encoding.UTF8.GetBytes(request), CancellationToken.None).ConfigureAwait(false);
            var raw = await UsbPipe.ReadLineAsync(stream, CancellationToken.None).ConfigureAwait(false);
            if (raw is null) return null;
            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(raw);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
            using var document = JsonDocument.Parse(text);
            var reply = document.RootElement;
            if (reply.ValueKind != JsonValueKind.Object) return null;
            if (!reply.TryGetProperty("on", out var onElement)
                || onElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            if (!reply.TryGetProperty("error", out var errorElement)
                || errorElement.ValueKind != JsonValueKind.String) return null;
            return (onElement.GetBoolean(), errorElement.GetString()!);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or JsonException or InvalidOperationException
                                      or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ApplyReply(string usbId, bool target, bool actual, string error)
    {
        lock (_lock)
        {
            if (_pending.TryGetValue(usbId, out var pending) && pending == target) _pending.Remove(usbId);
            if (_pending.ContainsKey(usbId)) return;
            if (error.Length > 0)
            {
                _state[usbId] = CameraState.Error;
                _errors[usbId] = error;
                Trace.TraceWarning($"usb {usbId}: {error}");
            }
            else
            {
                _state[usbId] = actual ? CameraState.On : CameraState.Off;
                _errors[usbId] = "";
            }
        }
    }

    private void FailRequest(string usbId, bool target, string error)
    {
        lock (_lock)
        {
            if (!_pending.TryGetValue(usbId, out var pending) || pending != target) return;
            _pending.Remove(usbId);
            _state[usbId] = CameraState.Error;
            _errors[usbId] = error;
            Trace.TraceWarning($"usb {usbId}: {error}");
        }
    }

    private void FailAll(string error)
    {
        lock (_lock)
        {
            foreach (var usbId in _pending.Keys.ToList())
            {
                _pending.Remove(usbId);
                _state[usbId] = CameraState.Error;
                _errors[usbId] = error;
            }
            Trace.TraceWarning($"usb switch: {error}");
        }
    }

    private void Finish(NamedPipeServerStream? connection, bool hadConnection)
    {
        if (connection is not null) CloseConnection(connection);
        lock (_lock)
        {
            _conn = null;
            var closing = _closing;
            foreach (var usbId in _pending.Keys.ToList())
            {
                _pending.Remove(usbId);
                if (closing && !hadConnection)
                {
                    _state[usbId] = CameraState.On;
                    _errors[usbId] = "";
                }
                else
                {
                    _state[usbId] = CameraState.Error;
                    _errors[usbId] = hadConnection ? "helper disconnected" : "usb control stopped";
                }
            }
            Monitor.PulseAll(_lock);
        }
    }

    private static void CloseConnection(Stream connection)
    {
        try
        {
            connection.Dispose();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The helper is gone; the pipe close is best effort.
            Trace.TraceWarning($"usb pipe close: {e.Message}");
        }
    }

    /// <summary>Quote arguments as Windows command lines do.</summary>
    internal static string Quote(IReadOnlyList<string> arguments)
    {
        var result = new StringBuilder();
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (index > 0) result.Append(' ');
            var backslashes = 0;
            var needQuote = argument.Contains(' ') || argument.Contains('\t') || argument.Length == 0;
            if (needQuote) result.Append('"');
            foreach (var c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    result.Append('\\', backslashes * 2 + 1);
                    backslashes = 0;
                    result.Append('"');
                    continue;
                }
                if (backslashes > 0)
                {
                    result.Append('\\', backslashes);
                    backslashes = 0;
                }
                result.Append(c);
            }
            if (needQuote)
            {
                result.Append('\\', backslashes * 2);
                result.Append('"');
            }
            else if (backslashes > 0)
            {
                result.Append('\\', backslashes);
            }
        }
        return result.ToString();
    }
}
