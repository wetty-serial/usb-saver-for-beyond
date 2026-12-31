using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json;
using UsbSaverForBeyond;

namespace UsbSaverForBeyond.Tests;

public sealed class VrClientTests
{
    private static readonly UTF8Encoding Utf8Bom = new(true);

    /// <summary>A fake worker for the client. It is PowerShell so the tests need no extra executable.</summary>
    private const string FakeChild = """
        param([string]$Mode = 'roundtrip', [string]$Log = '', [string]$Flag = '')
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Core
        [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        $utf8 = New-Object System.Text.UTF8Encoding($false)

        function Send([string]$text) {
            [Console]::Out.WriteLine($text)
            [Console]::Out.Flush()
        }

        function LogLine([string]$text) {
            [System.IO.File]::AppendAllText($Log, $text + "`n", $utf8)
        }

        if ($Mode -eq 'fast') {
            Send '{"ev":"hello","hmd_serial":null,"sranipatch":false}'
            exit 0
        }
        if ($Mode -eq 'ignore') {
            Send '{"ev":"hello","hmd_serial":null,"sranipatch":false}'
            Start-Sleep -Seconds 60
            exit 0
        }
        if ($Mode -eq 'wait') {
            Send '{"ev":"hello","hmd_serial":null,"sranipatch":false}'
            while (-not (Test-Path -LiteralPath $Flag)) { Start-Sleep -Milliseconds 10 }
            exit 0
        }

        Send '{"ev":"hello","hmd_serial":"LHR-テスト","sranipatch":true}'
        [Console]::Out.WriteLine('not json at all')
        [Console]::Out.WriteLine('')
        [Console]::Out.WriteLine('[1, 2]')
        [Console]::Out.WriteLine('{"no_ev": true}')
        [Console]::Out.Flush()
        Send '{"ev":"visible","on":true}'
        Send '{"ev":"stats","frame_drop":null,"face_on":true,"note":"Beyond 2e テスト"}'

        while ($true) {
            $line = [Console]::In.ReadLine()
            if ($null -eq $line) { break }
            $line = $line.Trim()
            if ($line.Length -eq 0) { continue }
            $command = $null
            try { $command = $line | ConvertFrom-Json } catch { continue }
            $kind = $command.cmd
            if ($kind -eq 'face') {
                $on = if ($command.on) { 'true' } else { 'false' }
                LogLine ('{"ev":"face","on":' + $on + '}')
            }
            elseif ($kind -eq 'icon') {
                LogLine ('{"ev":"icon","path":"' + [string]$command.path + '"}')
            }
            elseif ($kind -eq 'frame') {
                $frameName = [string]$command.name
                $width = [int]$command.width
                $height = [int]$command.height
                $slot = [int]$command.slot
                $size = $width * $height * 4
                $mapping = [System.IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting($frameName)
                try {
                    $view = $mapping.CreateViewStream(0, 0, [System.IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
                    try {
                        $buffer = New-Object byte[] $size
                        $null = $view.Seek([long]$slot * $size, [System.IO.SeekOrigin]::Begin)
                        $read = 0
                        while ($read -lt $size) {
                            $n = $view.Read($buffer, $read, $size - $read)
                            if ($n -le 0) { break }
                            $read += $n
                        }
                        $first = ($buffer[0..3] -join ',')
                        $last = ($buffer[($size - 4)..($size - 1)] -join ',')
                        LogLine ('{"ev":"frame","name":"' + $frameName + '","width":' + $width + ',"height":' + $height +
                            ',"slot":' + $slot + ',"length":' + $read + ',"first":[' + $first + '],"last":[' + $last + ']}')
                    }
                    finally { $view.Dispose() }
                }
                finally { $mapping.Dispose() }
            }
            elseif ($kind -eq 'quit') { break }
        }
        exit 0
        """;

    private sealed class FakeClock(double value = 0.0)
    {
        private double _value = value;

        public double Value
        {
            get => Volatile.Read(ref _value);
            set => Volatile.Write(ref _value, value);
        }
    }

    private sealed record LoggedEvent(
        string Ev, bool? On, string? Name, string? Path, int Width, int Height, int Slot, int Length, int[] First, int[] Last);

    private static string WriteScript(TempFolder tmp)
    {
        var path = Path.Combine(tmp.Path, "fake-child.ps1");
        File.WriteAllText(path, FakeChild, Utf8Bom);
        return path;
    }

    private static string[] ChildCommand(string script, params string[] scriptArguments)
    {
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return [shell, "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, .. scriptArguments];
    }

    private static byte[] Pattern(byte b0, byte b1, byte b2, byte b3, int pixels)
    {
        var data = new byte[pixels * 4];
        for (var i = 0; i < pixels; i++)
        {
            data[i * 4] = b0;
            data[i * 4 + 1] = b1;
            data[i * 4 + 2] = b2;
            data[i * 4 + 3] = b3;
        }
        return data;
    }

    private static bool WaitFor(Func<bool> condition, double timeoutSeconds = 20.0)  // a busy PC starts PowerShell slowly
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(timeoutSeconds * Stopwatch.Frequency);
        while (Stopwatch.GetTimestamp() < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    private static T[] EventsOf<T>(ConcurrentQueue<VrEvent> events) where T : VrEvent => events.OfType<T>().ToArray();

    private static string EventName(VrEvent ev) => ev switch
    {
        VrEvent.Hello => "hello",
        VrEvent.Visible => "visible",
        VrEvent.Stats => "stats",
        VrEvent.Laser => "mouse",
        VrEvent.Quit => "quit",
        VrEvent.Gone => "gone",
        _ => "?",
    };

    private static List<LoggedEvent> ReadLog(string path)
    {
        var result = new List<LoggedEvent>();
        string[] lines;
        try
        {
            if (!File.Exists(path)) return result;
            lines = File.ReadAllLines(path, Encoding.UTF8);
        }
        catch (IOException)
        {
            return result;  // the child is writing; the next poll sees the whole line
        }
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                var ev = root.GetProperty("ev").GetString() ?? "";
                if (ev == "face")
                {
                    result.Add(new LoggedEvent(ev, root.GetProperty("on").GetBoolean(), null, null, 0, 0, 0, 0, [], []));
                }
                else if (ev == "icon")
                {
                    result.Add(new LoggedEvent(ev, null, null, root.GetProperty("path").GetString(), 0, 0, 0, 0, [], []));
                }
                else if (ev == "frame")
                {
                    result.Add(new LoggedEvent(
                        ev, null, root.GetProperty("name").GetString(), null,
                        root.GetProperty("width").GetInt32(), root.GetProperty("height").GetInt32(),
                        root.GetProperty("slot").GetInt32(), root.GetProperty("length").GetInt32(),
                        root.GetProperty("first").EnumerateArray().Select(v => v.GetInt32()).ToArray(),
                        root.GetProperty("last").EnumerateArray().Select(v => v.GetInt32()).ToArray()));
                }
            }
            catch (JsonException)
            {
                break;  // the child is still writing this line
            }
        }
        return result;
    }

    private static List<LoggedEvent> Frames(string log) => ReadLog(log).Where(e => e.Ev == "frame").ToList();

    [Fact]
    public void Client_and_child_round_trip()
    {
        using var tmp = new TempFolder();
        var script = WriteScript(tmp);
        var log = Path.Combine(tmp.Path, "roundtrip.log");
        var clock = new FakeClock(0.0);
        var events = new ConcurrentQueue<VrEvent>();
        var client = new VrClient(ChildCommand(script, "roundtrip", log), () => clock.Value);
        client.EventReceived += events.Enqueue;
        try
        {
            client.EnsureRunning(true, clock.Value);
            Assert.True(WaitFor(() => EventsOf<VrEvent.Hello>(events).Length == 1 && EventsOf<VrEvent.Stats>(events).Length == 1));
            var received = events.ToArray();
            Assert.Equal(["hello", "visible", "stats"], received.Select(EventName));
            Assert.Equal(new VrEvent.Hello("LHR-テスト", true), received[0]);
            Assert.Equal(new VrEvent.Visible(true), received[1]);
            Assert.Equal(new VrEvent.Stats(null, true), received[2]);

            client.SetFace(false);
            Assert.True(WaitFor(() => ReadLog(log).Count(e => e.Ev == "face") == 1));
            Assert.False(ReadLog(log).Single(e => e.Ev == "face").On);

            client.SetIcon("icon.png");
            Assert.True(WaitFor(() => ReadLog(log).Count(e => e.Ev == "icon") == 1));
            Assert.Equal("icon.png", ReadLog(log).Single(e => e.Ev == "icon").Path);

            const int width = 4, height = 3;
            var frame1 = Pattern(10, 20, 30, 255, width)
                .Concat(Pattern(40, 50, 60, 255, width * (height - 1))).ToArray();
            client.SendFrame(frame1, width, height);
            Assert.True(WaitFor(() => Frames(log).Count == 1));
            var first = Frames(log)[0];
            Assert.Equal((width, height, 48, 0), (first.Width, first.Height, first.Length, first.Slot));
            Assert.Equal([10, 20, 30, 255], first.First);
            Assert.Equal([40, 50, 60, 255], first.Last);

            var frame2 = Pattern(99, 98, 97, 255, width * height);
            client.SendFrame(frame2, width, height);
            Assert.True(WaitFor(() => Frames(log).Count == 2));
            var second = Frames(log)[1];
            Assert.Equal(first.Name, second.Name);  // same size reuses the shared memory block
            Assert.Equal(1, second.Slot);  // the other slot, so a frame is never torn
            Assert.Equal([99, 98, 97, 255], second.First);
            Assert.Equal([99, 98, 97, 255], second.Last);

            var frame3 = Pattern(1, 2, 3, 4, 2 * 2);
            client.SendFrame(frame3, 2, 2);
            Assert.True(WaitFor(() => Frames(log).Count == 3));
            var third = Frames(log)[2];
            Assert.NotEqual(first.Name, third.Name);  // a new size gets a new block
            Assert.Equal((2, 2, 16, 0), (third.Width, third.Height, third.Length, third.Slot));
            Assert.Equal([1, 2, 3, 4], third.First);

            client.SendFrame([1, 2, 3], 2, 2);  // "short"
            Thread.Sleep(100);
            Assert.Equal(3, Frames(log).Count);

            client.Close();
            Assert.Equal(new[] { new VrEvent.Gone() }, EventsOf<VrEvent.Gone>(events));
            Assert.False(client.HasFrameMemory);
            Assert.Throws<FileNotFoundException>(() => MemoryMappedFile.OpenExisting(first.Name!));
        }
        finally
        {
            client.Close();
        }
    }

    [Fact]
    public void Backoff_grows_and_caps_after_fast_exits()
    {
        using var tmp = new TempFolder();
        var script = WriteScript(tmp);
        var clock = new FakeClock(0.0);
        var events = new ConcurrentQueue<VrEvent>();
        var client = new VrClient(ChildCommand(script, "fast"), () => clock.Value);
        client.EventReceived += events.Enqueue;
        double[] starts = [0.0, 3.0, 9.0, 21.0, 45.0, 75.0, 105.0];  // delays 3, 6, 12, 24, 30, 30
        try
        {
            for (var i = 0; i < starts.Length; i++)
            {
                var count = i + 1;
                if (count > 1)
                {
                    clock.Value = starts[i] - 0.1;
                    client.EnsureRunning(true, starts[i] - 0.1);
                    Thread.Sleep(50);
                    Assert.Equal(count - 1, EventsOf<VrEvent.Hello>(events).Length);
                }
                clock.Value = starts[i];
                client.EnsureRunning(true, starts[i]);
                Assert.True(WaitFor(() => EventsOf<VrEvent.Hello>(events).Length == count
                    && EventsOf<VrEvent.Gone>(events).Length == count), $"start {count} at {starts[i]}");
            }
        }
        finally
        {
            client.Close();
        }
        Assert.Equal(starts.Length, EventsOf<VrEvent.Hello>(events).Length);
    }

    [Fact]
    public void Backoff_resets_after_a_sixty_second_run()
    {
        using var tmp = new TempFolder();
        var script = WriteScript(tmp);
        var flag = Path.Combine(tmp.Path, "exit.flag");
        var clock = new FakeClock(0.0);
        var events = new ConcurrentQueue<VrEvent>();
        var client = new VrClient(ChildCommand(script, "wait", flag), () => clock.Value);
        client.EventReceived += events.Enqueue;
        try
        {
            client.EnsureRunning(true, 0.0);
            Assert.True(WaitFor(() => EventsOf<VrEvent.Hello>(events).Length == 1));
            clock.Value = 60.0;
            File.WriteAllText(flag, "go");
            Assert.True(WaitFor(() => EventsOf<VrEvent.Gone>(events).Length == 1));

            client.EnsureRunning(true, 60.0);  // ran exactly 60 s: restart without waiting
            Assert.True(WaitFor(() => EventsOf<VrEvent.Hello>(events).Length == 2));
            Assert.True(WaitFor(() => EventsOf<VrEvent.Gone>(events).Length == 2));

            clock.Value = 62.9;
            client.EnsureRunning(true, 62.9);
            Thread.Sleep(50);
            Assert.Equal(2, EventsOf<VrEvent.Hello>(events).Length);
            clock.Value = 63.0;
            client.EnsureRunning(true, 63.0);
            Assert.True(WaitFor(() => EventsOf<VrEvent.Hello>(events).Length == 3));
        }
        finally
        {
            client.Close();
        }
    }

    [Fact]
    public void Close_terminates_a_child_that_ignores_stdin()
    {
        using var tmp = new TempFolder();
        var script = WriteScript(tmp);
        var events = new ConcurrentQueue<VrEvent>();
        var client = new VrClient(ChildCommand(script, "ignore"), () => 0.0);
        client.EventReceived += events.Enqueue;
        var closeMethod = typeof(VrClient).GetMethod(nameof(VrClient.Close), [typeof(double)]);
        Assert.NotNull(closeMethod);
        Assert.Equal(5.0, (double)closeMethod!.GetParameters()[0].DefaultValue!);
        try
        {
            client.EnsureRunning(true, 0.0);
            Assert.True(WaitFor(() => EventsOf<VrEvent.Hello>(events).Length == 1));
            var started = Stopwatch.GetTimestamp();
            client.Close(timeout: 0.4);
            var elapsed = (Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency;
            Assert.InRange(elapsed, 0.35, 3.0);
            Assert.Equal(new[] { new VrEvent.Gone() }, EventsOf<VrEvent.Gone>(events));
            Assert.False(client.HasChild);
            client.EnsureRunning(true, 100.0);
            Thread.Sleep(200);
            Assert.Single(EventsOf<VrEvent.Hello>(events));
        }
        finally
        {
            client.Close();
        }
    }

    [Fact]
    public void Client_calls_are_safe_without_a_child()
    {
        var events = new ConcurrentQueue<VrEvent>();
        var client = new VrClient(
            [Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
             "-NoProfile", "-Command", "Start-Sleep -Seconds 60"], () => 0.0);
        client.EventReceived += events.Enqueue;
        client.SetFace(false);
        client.SendFrame(Pattern(1, 2, 3, 4, 2 * 2), 2, 2);
        client.EnsureRunning(false, 0.0);
        Assert.False(client.HasFrameMemory);
        client.Close();
        client.Close();
        Assert.Empty(events);
    }
}
