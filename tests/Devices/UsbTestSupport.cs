using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

internal static class TestUtil
{
    public static string UniquePipe() => $"UsbSaverForBeyondTest_{Guid.NewGuid():N}";

    public static string NewJournal(string folder) => Path.Combine(folder, $"journal_{Guid.NewGuid():N}.json");

    public static (string Top, string Interface) CameraNodes(string usbId, string suffix)
    {
        var parts = usbId.Split(':');
        return ($@"USB\VID_{parts[0]}&PID_{parts[1]}\{suffix}", $@"USB\VID_{parts[0]}&PID_{parts[1]}&MI_00\{suffix}");
    }

    public static void WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return;
            Thread.Sleep(10);
        }
        Assert.Fail("condition was not met in time");
    }
}

internal sealed class FakePnp : IPnp
{
    private readonly object _lock = new();
    private readonly List<string> _ids = [];
    private readonly Dictionary<string, string> _services = new(StringComparer.Ordinal);
    private readonly HashSet<string> _disabled = new(StringComparer.Ordinal);
    private readonly List<string> _disableCalls = [];
    private readonly List<string> _enableCalls = [];
    private readonly Dictionary<string, int> _disableResults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _enableResults = new(StringComparer.Ordinal);

    public IReadOnlyList<string> DeviceIds()
    {
        lock (_lock) return [.. _ids];
    }

    public string Service(string deviceId)
    {
        lock (_lock) return _services.TryGetValue(deviceId, out var service) ? service : "";
    }

    public int Disable(string deviceId)
    {
        lock (_lock)
        {
            _disableCalls.Add(deviceId);
            var result = _disableResults.TryGetValue(deviceId, out var value) ? value : 0;
            if (result == 0) _disabled.Add(deviceId);
            return result;
        }
    }

    public int Enable(string deviceId)
    {
        lock (_lock)
        {
            _enableCalls.Add(deviceId);
            var result = _enableResults.TryGetValue(deviceId, out var value) ? value : 0;
            if (result == 0) _disabled.Remove(deviceId);
            return result;
        }
    }

    public string AddDevice(string usbId, string suffix = "INSTANCE", string topService = "usbccgp",
        string interfaceService = "usbvideo")
    {
        var (top, iface) = TestUtil.CameraNodes(usbId, suffix);
        lock (_lock)
        {
            _ids.Add(top);
            _ids.Add(iface);
            _services[top] = topService;
            _services[iface] = interfaceService;
        }
        return top;
    }

    public bool IsOn(string deviceId)
    {
        lock (_lock) return !_disabled.Contains(deviceId);
    }

    public IReadOnlyList<string> DisableCalls
    {
        get
        {
            lock (_lock) return [.. _disableCalls];
        }
    }

    public IReadOnlyList<string> EnableCalls
    {
        get
        {
            lock (_lock) return [.. _enableCalls];
        }
    }

    public HashSet<string> Disabled
    {
        get
        {
            lock (_lock) return [.. _disabled];
        }
    }

    public void SetDisableResult(string deviceId, int result)
    {
        lock (_lock) _disableResults[deviceId] = result;
    }

    public void SetEnableResult(string deviceId, int result)
    {
        lock (_lock) _enableResults[deviceId] = result;
    }

    public void ForceDisabled(string deviceId)
    {
        lock (_lock) _disabled.Add(deviceId);
    }
}

/// <summary>Runs UsbHelper.Run against a real local pipe with a fake PnP object.</summary>
internal sealed class HelperSession : IDisposable
{
    private readonly FakePnp _pnp;
    private readonly string _pipe = TestUtil.UniquePipe();
    private readonly string _journal;
    private NamedPipeServerStream? _server;
    private Task<int>? _helper;
    private Stream? _connection;
    private bool _closed;

    public HelperSession(FakePnp pnp, string journal)
    {
        _pnp = pnp;
        _journal = journal;
    }

    public string Journal => _journal;

    public HelperSession Open()
    {
        _server = new NamedPipeServerStream(_pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None);
        var accept = Task.Run(() => _server.WaitForConnection());
        _helper = Task.Run(() => UsbHelper.Run(_pipe, _pnp, _journal));
        if (!accept.Wait(5000))
        {
            Close();
            Assert.Fail("helper did not connect");
        }
        _connection = _server;
        return this;
    }

    public JsonObject Send(string usbId, bool on) =>
        SendRaw(JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["usb_id"] = usbId, ["on"] = on }));

    public JsonObject SendRaw(byte[] raw)
    {
        Assert.NotNull(_connection);
        UsbPipe.WriteLine(_connection!, raw);
        var line = UsbPipe.ReadLine(_connection!) ?? throw new InvalidOperationException("helper closed the pipe");
        return JsonNode.Parse(line) as JsonObject ?? throw new InvalidOperationException("reply is not an object");
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        if (_connection is not null)
        {
            try
            {
                _connection.Dispose();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // The pipe is being closed anyway.
            }
        }
        _server?.Dispose();
        if (_helper is not null)
        {
            _helper.Wait(3000);
            Assert.True(_helper.IsCompleted, "helper did not exit");
            Assert.Equal(0, _helper.GetAwaiter().GetResult());
        }
    }

    public void Dispose() => Close();
}

internal sealed class FakeUsbHost : IUsbHost
{
    private readonly object _lock = new();
    private readonly List<double> _starts = [];
    private readonly List<string[]> _elevatedCalls = [];
    private readonly Action _launch;

    public FakeUsbHost(Action launch) => _launch = launch;

    public bool Launch { get; set; } = true;
    public ManualResetEventSlim? Gate { get; set; }
    public ManualResetEventSlim Started { get; } = new();
    public bool InstalledResult { get; set; }
    public Func<string[], bool>? Elevated { get; set; }
    public string? User { get; set; } = "S-1-5-21-1";

    public bool TaskInstalled() => InstalledResult;

    public void RunTask()
    {
        lock (_lock) _starts.Add(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        Started.Set();
        if (!Launch) return;
        Gate?.Wait(5000);
        _launch();
    }

    public bool RunElevated(string[] arguments)
    {
        lock (_lock) _elevatedCalls.Add([.. arguments]);
        return Elevated?.Invoke(arguments) ?? false;
    }

    public string CurrentUser() => User ?? "S-1-5-21-1";

    public IReadOnlyList<double> Starts
    {
        get
        {
            lock (_lock) return [.. _starts];
        }
    }

    public IReadOnlyList<string[]> ElevatedCalls
    {
        get
        {
            lock (_lock) return [.. _elevatedCalls];
        }
    }
}

/// <summary>Runs the switch and the real helper threads against one pipe and a fake PC.</summary>
internal sealed class SwitchHarness : IDisposable
{
    private readonly object _lock = new();
    private readonly FakePnp _pnp;
    private readonly List<Task<int>> _helpers = [];
    private readonly List<Exception> _errors = [];
    private bool _closed;

    public SwitchHarness(FakePnp pnp, string folder, bool launch = true, ManualResetEventSlim? gate = null,
        string? journal = null, Action<FakeUsbHost>? configure = null)
    {
        _pnp = pnp;
        Journal = journal ?? TestUtil.NewJournal(folder);
        Host = new FakeUsbHost(LaunchHelper) { Launch = launch, Gate = gate };
        configure?.Invoke(Host);
        Switch = new UsbSwitch(Host, Pipe, Journal);
    }

    public string Pipe { get; } = TestUtil.UniquePipe();
    public string Journal { get; }
    public FakeUsbHost Host { get; }
    public UsbSwitch Switch { get; }

    /// <summary>Replaces the helper's connection, to make it fail after a reply.</summary>
    public Func<string, Stream>? Connector { get; set; }

    public Task<int> Helper(int index)
    {
        lock (_lock) return _helpers[index];
    }

    public void WaitState(string usbId, CameraState expected, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (Switch.State(usbId) == expected) return;
            Thread.Sleep(10);
        }
        Assert.Fail($"state {Switch.State(usbId)} != {expected}; error={Switch.Error(usbId)}");
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        Host.Gate?.Set();
        Switch.Dispose();
        List<Task<int>> helpers;
        lock (_lock) helpers = [.. _helpers];
        foreach (var helper in helpers) helper.Wait(3000);
        Exception[] errors;
        lock (_lock) errors = [.. _errors];
        if (errors.Length > 0) throw new InvalidOperationException($"helper failed: {errors[0]}");
        foreach (var helper in helpers)
        {
            Assert.True(helper.IsCompleted, "helper did not stop");
            Assert.Equal(0, helper.GetAwaiter().GetResult());
        }
    }

    public void Dispose() => Close();

    private void LaunchHelper()
    {
        var task = Task.Run(() =>
        {
            try
            {
                return UsbHelper.Run(Pipe, _pnp, Journal, Connector);
            }
            catch (Exception e)
            {
                lock (_lock) _errors.Add(e);
                return -1;
            }
        });
        lock (_lock) _helpers.Add(task);
    }
}

internal static class Pipes
{
    public static Stream Connect(string pipeName)
    {
        var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        client.Connect();
        return client;
    }
}

/// <summary>Acts like a helper that dies right after its first reply.</summary>
internal sealed class DyingStream(Stream inner) : Stream
{
    private bool _done;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => _done ? 0 : inner.Read(buffer, offset, count);

    public override void Write(byte[] buffer, int offset, int count)
    {
        inner.Write(buffer, offset, count);
        if (buffer.AsSpan(offset, count).IndexOf((byte)'\n') >= 0) _done = true;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
