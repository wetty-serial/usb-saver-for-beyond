using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace UsbSaverForBeyond.Devices;

/// <summary>The IPv4 loopback ports a process listens on.</summary>
internal static unsafe partial class TcpPorts
{
    private const uint AfInet = 2;
    private const int TcpTableOwnerPidListener = 3; // TCP_TABLE_OWNER_PID_LISTENER
    private const int ErrorInsufficientBuffer = 122;
    private const uint Loopback = 0x0100007F; // 127.0.0.1 as stored in a network-order DWORD

    public static IReadOnlyList<int> Listening(int processId)
    {
        uint size = 0;
        var result = GetExtendedTcpTable(nint.Zero, &size, 0, AfInet, TcpTableOwnerPidListener, 0);
        if (result != ErrorInsufficientBuffer && result != 0) return [];
        var buffer = Marshal.AllocHGlobal((int)Math.Max(size, 4));
        try
        {
            result = GetExtendedTcpTable(buffer, &size, 0, AfInet, TcpTableOwnerPidListener, 0);
            if (result != 0) return [];
            var count = (uint)Marshal.ReadInt32(buffer);
            var ports = new List<int>();
            var row = buffer + sizeof(uint);
            for (var i = 0u; i < count; i++, row += 24)
            {
                var address = (uint)Marshal.ReadInt32(row + 4);
                var port = (uint)Marshal.ReadInt32(row + 8);
                var owner = (uint)Marshal.ReadInt32(row + 20);
                if (owner == (uint)processId && address == Loopback)
                    ports.Add((ushort)IPAddress.NetworkToHostOrder((short)(port & 0xFFFF)));
            }
            return ports;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [LibraryImport("iphlpapi.dll", EntryPoint = "GetExtendedTcpTable")]
    private static partial uint GetExtendedTcpTable(nint table, uint* size, int order, uint addressFamily, int tableClass, uint reserved);
}

/// <summary>VRChat's MuteSelf and AFK through its own OSCQuery server on 127.0.0.1.</summary>
internal sealed class VrchatParams : IVrchatParams
{
    private const int PollMs = 250;
    private const double LookupAgainS = 3.0;
    private static readonly string[] Names = ["MuteSelf", "AFK"];

    private readonly Func<int, IReadOnlyList<int>> _lookup;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly object _lock = new();
    private int _processId; // 0 = VRChat does not run
    private int _port;
    private double _lookupAt;
    private bool? _muted;
    private bool? _afk;

    internal VrchatParams(Func<int, IReadOnlyList<int>>? lookup = null)
    {
        _lookup = lookup ?? TcpPorts.Listening;
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(1),
        };
        _loop = Task.Run(LoopAsync);
    }

    public bool? Muted
    {
        get
        {
            lock (_lock) return _muted;
        }
    }

    public bool? Afk
    {
        get
        {
            lock (_lock) return _afk;
        }
    }

    /// <summary>processId is null while VRChat does not run; then both values are null.</summary>
    public void Follow(int? processId)
    {
        lock (_lock)
        {
            var id = processId ?? 0;
            if (_processId == id) return;
            _processId = id;
            _port = 0;
            _lookupAt = 0;
            _muted = null;
            _afk = null;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _loop.Wait(1000);
        }
        catch (AggregateException e)
        {
            // The loop catches its own errors; this only guards shutdown.
            Trace.TraceWarning($"vrchat params loop: {e.Message}");
        }
        _http.Dispose();
        _stop.Dispose();
    }

    private static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

    private async Task LoopAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(PollMs, _stop.Token).ConfigureAwait(false);
                try
                {
                    await PollAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception e)
                {
                    Trace.TraceWarning($"vrchat params: {e.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Dispose cancelled the loop.
        }
    }

    private async Task PollAsync(CancellationToken token)
    {
        int processId, port;
        lock (_lock)
        {
            processId = _processId;
            port = _port;
        }
        if (processId == 0) return;
        if (port == 0)
        {
            lock (_lock)
            {
                if (Now < _lookupAt) return;
            }
            port = await FindPortAsync(processId, token).ConfigureAwait(false);
            lock (_lock)
            {
                if (_processId != processId) return;
                if (port == 0)
                {
                    Fail();
                    return;
                }
                _port = port;
                _lookupAt = 0;
            }
        }
        var (mutedOk, muted) = await ParameterAsync(port, Names[0], token).ConfigureAwait(false);
        var (afkOk, afk) = await ParameterAsync(port, Names[1], token).ConfigureAwait(false);
        lock (_lock)
        {
            if (_processId != processId) return;
            if (!mutedOk || !afkOk)
            {
                Fail();
                return;
            }
            _muted = muted;
            _afk = afk;
        }
    }

    /// <summary>Forget the port and allow the next lookup only after 3 seconds.</summary>
    private void Fail()
    {
        _port = 0;
        _lookupAt = Now + LookupAgainS;
        _muted = null;
        _afk = null;
    }

    private async Task<int> FindPortAsync(int processId, CancellationToken token)
    {
        IReadOnlyList<int> candidates;
        try
        {
            candidates = _lookup(processId);
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"vrchat port lookup: {e.Message}");
            return 0;
        }
        foreach (var port in candidates)
            if (await HostInfoAsync(port, token).ConfigureAwait(false)) return port;
        return 0;
    }

    private async Task<bool> HostInfoAsync(int port, CancellationToken token)
    {
        try
        {
            using var response = await _http.GetAsync($"http://127.0.0.1:{port}/?HOST_INFO", token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("NAME", out var name)
                   && name.ValueKind == JsonValueKind.String
                   && name.GetString()!.StartsWith("VRChat-Client", StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or JsonException
                                      or InvalidOperationException)
        {
            Trace.TraceWarning($"vrchat host info on {port}: {e.Message}");
            return false;
        }
    }

    private async Task<(bool Ok, bool? Value)> ParameterAsync(int port, string name, CancellationToken token)
    {
        try
        {
            using var response = await _http
                .GetAsync($"http://127.0.0.1:{port}/avatar/parameters/{name}", token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return (true, null);
            if (!response.IsSuccessStatusCode) return (false, null);
            var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("VALUE", out var value)
                || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0) return (true, null);
            var first = value[0];
            return first.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? (true, first.GetBoolean())
                : (true, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or JsonException
                                      or InvalidOperationException)
        {
            Trace.TraceWarning($"vrchat parameter {name}: {e.Message}");
            return (false, null);
        }
    }
}
