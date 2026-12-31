using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UsbSaverForBeyond.Devices;

namespace UsbSaverForBeyond.Tests;

/// <summary>A small HTTP server that answers the OSCQuery requests VrchatParams sends.</summary>
internal sealed class FakeVrchatServer : IDisposable
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (int Status, string Body)> _responses = new();
    private readonly List<string> _requests = [];
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _accept;

    public FakeVrchatServer()
    {
        _responses["/"] = (200, """{"NAME":"VRChat-Client-Test","OSC_PORT":9000}""");
        _responses["/?HOST_INFO"] = (200, """{"NAME":"VRChat-Client-Test","OSC_PORT":9000}""");
        _responses["/avatar/parameters/MuteSelf"] = (200, """{"VALUE":[true],"TYPE":"T"}""");
        _responses["/avatar/parameters/AFK"] = (200, """{"VALUE":[false],"TYPE":"T"}""");
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accept = Task.Run(AcceptAsync);
    }

    public int Port { get; }

    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_lock) return [.. _requests];
        }
    }

    public void Set(string path, int status, string body)
    {
        lock (_lock) _responses[path] = (status, body);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        _accept.Wait(1000);
        _stop.Dispose();
    }

    private (int Status, string Body) Respond(string path)
    {
        lock (_lock)
        {
            _requests.Add(path);
            return _responses.TryGetValue(path, out var response) ? response : (404, "{}");
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = Task.Run(() => HandleAsync(client));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Shutdown closes the listener.
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (line is null) return;
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false)))
                {
                }
                var target = line.Split(' ')[1];
                var (status, body) = Respond(target);
                var payload = Encoding.UTF8.GetBytes(body);
                var reason = status switch { 200 => "OK", 404 => "Not Found", _ => "Error" };
                var head = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(head).ConfigureAwait(false);
                await stream.WriteAsync(payload).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // The client may drop the connection; the test only needs the answers it got.
            }
        }
    }
}

public sealed class VrchatParamsTests
{
    [Fact]
    public void Port_lookup_finds_this_processes_loopback_listeners()
    {
        var loopback = new TcpListener(IPAddress.Loopback, 0);
        loopback.Start();
        try
        {
            var port = ((IPEndPoint)loopback.LocalEndpoint).Port;
            Assert.Contains(port, TcpPorts.Listening(Environment.ProcessId));
        }
        finally
        {
            loopback.Stop();
        }
    }

    [Fact]
    public void Port_lookup_ignores_listeners_on_other_addresses()
    {
        var any = new TcpListener(IPAddress.Any, 0);
        any.Start();
        try
        {
            var port = ((IPEndPoint)any.LocalEndpoint).Port;
            Assert.DoesNotContain(port, TcpPorts.Listening(Environment.ProcessId));
        }
        finally
        {
            any.Stop();
        }
    }

    [Fact]
    public void Reads_both_values_from_the_vrchat_port()
    {
        using var server = new FakeVrchatServer();
        var lookups = 0;
        var foundPid = 0;
        using var parameters = new VrchatParams(processId =>
        {
            Interlocked.Increment(ref lookups);
            foundPid = processId;
            return new[] { server.Port };
        });
        Assert.Null(parameters.Muted);
        Assert.Null(parameters.Afk);
        parameters.Follow(4321);
        TestUtil.WaitFor(() => parameters.Muted == true && parameters.Afk == false, 4000);
        Assert.Equal(1, Volatile.Read(ref lookups));
        Assert.Equal(4321, foundPid);
        Assert.Contains("/?HOST_INFO", server.Requests);
        Assert.Contains("/avatar/parameters/MuteSelf", server.Requests);
        Assert.Contains("/avatar/parameters/AFK", server.Requests);
    }

    [Fact]
    public void Rejects_a_port_that_is_not_vrchat()
    {
        using var other = new FakeVrchatServer();
        other.Set("/?HOST_INFO", 200, """{"NAME":"Other-Client"}""");
        var lookups = 0;
        using var parameters = new VrchatParams(_ =>
        {
            Interlocked.Increment(ref lookups);
            return new[] { other.Port };
        });
        parameters.Follow(10);
        TestUtil.WaitFor(() => Volatile.Read(ref lookups) == 1, 3000);
        Thread.Sleep(600);
        Assert.Equal(1, Volatile.Read(ref lookups));
        Assert.Null(parameters.Muted);
        Assert.Null(parameters.Afk);
        Assert.DoesNotContain("/avatar/parameters/MuteSelf", other.Requests);
    }

    [Fact]
    public void Accepts_the_vrchat_port_among_candidates()
    {
        using var other = new FakeVrchatServer();
        other.Set("/?HOST_INFO", 200, """{"NAME":"Other-Client"}""");
        using var vrchat = new FakeVrchatServer();
        var lookups = 0;
        using var parameters = new VrchatParams(_ =>
        {
            Interlocked.Increment(ref lookups);
            return new[] { other.Port, vrchat.Port };
        });
        parameters.Follow(11);
        TestUtil.WaitFor(() => parameters.Muted == true && parameters.Afk == false, 4000);
        Assert.Equal(1, Volatile.Read(ref lookups));
        Assert.Contains("/?HOST_INFO", other.Requests);
        Assert.Contains("/?HOST_INFO", vrchat.Requests);
    }

    [Fact]
    public void A_404_means_null_for_that_one()
    {
        using var server = new FakeVrchatServer();
        server.Set("/avatar/parameters/MuteSelf", 404, "{}");
        server.Set("/avatar/parameters/AFK", 200, """{"VALUE":[true]}""");
        using var parameters = new VrchatParams(_ => new[] { server.Port });
        parameters.Follow(12);
        TestUtil.WaitFor(() => parameters.Afk == true, 4000);
        Thread.Sleep(400);
        Assert.Null(parameters.Muted);
        Assert.True(parameters.Afk);
    }

    [Fact]
    public void A_missing_value_means_null_for_that_one()
    {
        using var server = new FakeVrchatServer();
        server.Set("/avatar/parameters/MuteSelf", 200, """{"VALUE":[true]}""");
        server.Set("/avatar/parameters/AFK", 200, """{"TYPE":"T"}""");
        using var parameters = new VrchatParams(_ => new[] { server.Port });
        parameters.Follow(13);
        TestUtil.WaitFor(() => parameters.Muted == true, 4000);
        Thread.Sleep(400);
        Assert.True(parameters.Muted);
        Assert.Null(parameters.Afk);
    }

    [Fact]
    public void Follow_null_clears_values_and_stops_polling()
    {
        using var server = new FakeVrchatServer();
        using var parameters = new VrchatParams(_ => new[] { server.Port });
        parameters.Follow(14);
        TestUtil.WaitFor(() => parameters.Muted == true && parameters.Afk == false, 4000);
        parameters.Follow(null);
        Assert.Null(parameters.Muted);
        Assert.Null(parameters.Afk);
        Thread.Sleep(400);
        var count = server.Requests.Count;
        Thread.Sleep(600);
        Assert.Equal(count, server.Requests.Count);
    }

    [Fact]
    public void Port_is_looked_up_again_at_most_every_three_seconds()
    {
        using var server = new FakeVrchatServer();
        var lookups = 0;
        int? port = null;
        using var parameters = new VrchatParams(_ =>
        {
            Interlocked.Increment(ref lookups);
            return port is { } value ? new[] { value } : [];
        });
        parameters.Follow(123);
        TestUtil.WaitFor(() => Volatile.Read(ref lookups) == 1, 3000);
        Thread.Sleep(600);
        Assert.Equal(1, Volatile.Read(ref lookups));
        port = server.Port;
        TestUtil.WaitFor(() => parameters.Muted == true && parameters.Afk == false, 8000);
        Assert.Equal(2, Volatile.Read(ref lookups));
    }

    [Fact]
    public void Reconnects_after_the_server_restarts()
    {
        var first = new FakeVrchatServer();
        var port = first.Port;
        var lookups = 0;
        using var parameters = new VrchatParams(_ =>
        {
            Interlocked.Increment(ref lookups);
            return new[] { port };
        });
        parameters.Follow(321);
        TestUtil.WaitFor(() => parameters.Muted == true && parameters.Afk == false, 4000);
        first.Dispose();

        using var second = new FakeVrchatServer();
        second.Set("/avatar/parameters/MuteSelf", 200, """{"VALUE":[false]}""");
        second.Set("/avatar/parameters/AFK", 200, """{"VALUE":[true]}""");
        port = second.Port;
        TestUtil.WaitFor(() => parameters.Muted == false && parameters.Afk == true, 8000);
        Assert.True(Volatile.Read(ref lookups) >= 2);
    }
}
