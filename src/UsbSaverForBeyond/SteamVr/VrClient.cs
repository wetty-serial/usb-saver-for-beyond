using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace UsbSaverForBeyond;

/// <summary>Keeps the --vr-worker child alive while SteamVR runs and talks JSON lines to it.</summary>
public sealed class VrClient : IVrClient
{
    public const double CloseWaitSeconds = 5.0;
    private const double FastExitSeconds = 60.0;
    private const double CloseAfterKillSeconds = 2.0;
    private static readonly double[] BackoffS = [3.0, 6.0, 12.0, 24.0, 30.0];
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly string[] _command;
    private readonly Func<double> _clock;
    private readonly Lock _lock = new();
    private readonly List<Thread> _threads = [];
    private Process? _proc;
    private double _startedAt;
    private int _backoff;
    private double? _retryAt;
    private bool _closing;
    private readonly List<MemoryMappedFile> _retiredFrames = [];
    private MemoryMappedFile? _frameFile;
    private long _frameSize;
    private string? _frameName;
    private int _frameSlot;

    public VrClient() : this([Environment.ProcessPath ?? throw new InvalidOperationException("no process path"), "--vr-worker"])
    {
    }

    public VrClient(string[] command, Func<double>? clock = null)
    {
        _command = command;
        _clock = clock ?? (() => Monotonic.Now);
    }

    public event Action<VrEvent>? EventReceived;

    /// <summary>For the tests.</summary>
    internal bool HasFrameMemory => _frameFile is not null;

    /// <summary>For the tests.</summary>
    internal bool HasChild => _proc is not null;

    /// <summary>Call every second. Starts the child when SteamVR runs, no child is alive and any backoff has passed.</summary>
    public void EnsureRunning(bool steamVrRunning, double now)
    {
        if (!steamVrRunning) return;
        lock (_lock)
        {
            if (_closing || _proc is not null) return;
            if (_retryAt is { } retryAt && now < retryAt) return;
            _retryAt = null;
        }
        Start(now);
    }

    /// <summary>Ask the child to set runServer; does nothing when the child is not running.</summary>
    public void SetFace(bool on) => SendIfAlive(new VrCommand.Face(on));

    public void SetIcon(string pngPath) => SendIfAlive(new VrCommand.Icon(pngPath));

    /// <summary>Copy BGRA pixels into shared memory, then tell the child to show them.</summary>
    public void SendFrame(ReadOnlySpan<byte> pixels, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            Trace.TraceWarning("send_frame: invalid size {0} x {1}", width, height);
            return;
        }
        var size = (long)width * height * 4;
        if (pixels.Length != size)
        {
            Trace.TraceWarning("send_frame: expected {0} bytes, got {1}", size, pixels.Length);
            return;
        }
        lock (_lock)
        {
            var proc = _proc;
            if (proc is null || !IsAlive(proc)) return;
            if (_frameFile is null || _frameSize != size)
            {
                RetireFrameLocked();
                var name = $"UsbSaverForBeyondFrame-{Guid.NewGuid():N}";
                try
                {
                    _frameFile = MemoryMappedFile.CreateNew(name, size * 2);  // two slots, so a frame is never torn
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                              or NotSupportedException or System.Security.SecurityException)
                {
                    Trace.TraceWarning("cannot create shared memory for a frame: {0}", e.Message);
                    return;
                }
                _frameSize = size;
                _frameName = name;
                _frameSlot = 0;
            }
            var slot = _frameSlot;
            try
            {
                using var view = _frameFile.CreateViewStream(0, 0, MemoryMappedFileAccess.ReadWrite);
                view.Seek(slot * size, SeekOrigin.Begin);
                view.Write(pixels);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Trace.TraceWarning("cannot copy the frame into shared memory: {0}: {1}", e.GetType().Name, e.Message);
                return;
            }
            SendLocked(proc, new VrCommand.Frame(_frameName, width, height, slot));
            _frameSlot ^= 1;
        }
    }

    /// <summary>Close stdin, wait up to timeout for a clean exit, then terminate the child; free memory.</summary>
    public void Close(double timeout = CloseWaitSeconds)
    {
        Process? proc;
        Thread[] threads;
        lock (_lock)
        {
            _closing = true;
            proc = _proc;
            threads = [.. _threads];
        }
        if (proc is not null)
        {
            try
            {
                proc.StandardInput.Close();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException)
            {
                // Nothing is left to close when the child has already closed its input or ended.
            }
            if (!WaitForExit(proc, timeout))
            {
                Trace.TraceWarning("VR worker did not exit in {0:0.0} s; terminating it", timeout);
                Kill(proc);
                if (!WaitForExit(proc, CloseAfterKillSeconds)) Trace.TraceError("VR worker is still running after kill");
            }
        }
        foreach (var thread in threads)
        {
            if (thread != Thread.CurrentThread && thread.IsAlive) thread.Join(TimeSpan.FromSeconds(2.0));
        }
        if (proc is not null)
        {
            lock (_lock)
            {
                if (_proc == proc) _proc = null;
            }
            proc.Dispose();
        }
        lock (_lock) ReleaseFramesLocked();
    }

    public void Dispose() => Close();

    private static bool IsAlive(Process proc)
    {
        try
        {
            return !proc.HasExited;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static bool WaitForExit(Process proc, double seconds)
    {
        try
        {
            return proc.WaitForExit((int)Math.Max(0, seconds * 1000));
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            return true;
        }
    }

    private static void Kill(Process proc)
    {
        try
        {
            proc.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // It has exited already.
        }
    }

    private void SendIfAlive(VrCommand command)
    {
        lock (_lock)
        {
            var proc = _proc;
            if (proc is null || !IsAlive(proc)) return;
            SendLocked(proc, command);
        }
    }

    private static void SendLocked(Process proc, VrCommand command)
    {
        try
        {
            var input = proc.StandardInput;
            input.NewLine = "\n";
            input.AutoFlush = true;
            input.WriteLine(VrProtocol.Encode(command));
            input.Flush();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException
                                      or System.Security.SecurityException)
        {
            Trace.TraceWarning("sending a VR command failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }

    /// <summary>The child may still be opening the previous block, so it stays alive until Close.</summary>
    private void RetireFrameLocked()
    {
        var file = _frameFile;
        _frameFile = null;
        _frameSize = 0;
        _frameName = null;
        _frameSlot = 0;
        if (file is not null) _retiredFrames.Add(file);
    }

    private void ReleaseFramesLocked()
    {
        var files = new List<MemoryMappedFile>(_retiredFrames);
        if (_frameFile is not null) files.Add(_frameFile);
        _retiredFrames.Clear();
        _frameFile = null;
        _frameSize = 0;
        _frameName = null;
        _frameSlot = 0;
        foreach (var file in files)
        {
            try
            {
                file.Dispose();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                Trace.TraceWarning("cannot release shared memory: {0}", e.Message);
            }
        }
    }

    private void Start(double now)
    {
        Process proc;
        try
        {
            var info = new ProcessStartInfo(_command[0])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
            };
            foreach (var argument in _command.Skip(1)) info.ArgumentList.Add(argument);
            proc = new Process { StartInfo = info };
            if (!proc.Start()) throw new InvalidOperationException("the process did not start");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException
                                      or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Trace.TraceError("cannot start the VR worker: {0}", e.Message);
            lock (_lock)
            {
                var delay = BackoffS[Math.Min(_backoff, BackoffS.Length - 1)];
                _backoff++;
                _retryAt = now + delay;
            }
            return;
        }
        var stderr = new Thread(() => DrainStderr(proc)) { IsBackground = true, Name = "vr-worker-stderr" };
        var reader = new Thread(() => ReadStdout(proc, stderr)) { IsBackground = true, Name = "vr-worker-stdout" };
        bool closing;
        lock (_lock)
        {
            closing = _closing;
            if (!closing)
            {
                _proc = proc;
                _startedAt = now;
                _retryAt = null;
                _threads.Clear();
                _threads.Add(reader);
                _threads.Add(stderr);
            }
        }
        if (closing)
        {
            Kill(proc);
            proc.Dispose();
            return;
        }
        reader.Start();
        stderr.Start();
    }

    private void ReadStdout(Process proc, Thread stderr)
    {
        try
        {
            var stream = proc.StandardOutput;
            string? line;
            while ((line = stream.ReadLine()) is not null)
            {
                if (!VrProtocol.TryParseEvent(line, out var ev))
                {
                    if (!string.IsNullOrWhiteSpace(line))
                        Trace.TraceWarning("ignoring malformed VR event line: {0}", line.Length > 160 ? line[..160] : line);
                    continue;
                }
                Notify(ev!);
            }
        }
        catch (Exception e)
        {
            Trace.TraceWarning("reading VR worker stdout failed: {0}: {1}", e.GetType().Name, e.Message);
        }
        finally
        {
            try
            {
                proc.WaitForExit();
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception)
            {
                // It has ended already.
            }
            var endedAt = _clock();
            lock (_lock)
            {
                if (_proc == proc)
                {
                    if (endedAt - _startedAt < FastExitSeconds)
                    {
                        var delay = BackoffS[Math.Min(_backoff, BackoffS.Length - 1)];
                        _backoff++;
                        _retryAt = endedAt + delay;
                    }
                    else
                    {
                        _backoff = 0;
                        _retryAt = null;
                    }
                }
            }
            // Keep _proc set while gone is delivered so a new child cannot start before it.
            Notify(new VrEvent.Gone());
            if (stderr != Thread.CurrentThread && stderr.IsAlive) stderr.Join(TimeSpan.FromSeconds(2.0));
            bool dispose;
            lock (_lock)
            {
                if (_proc == proc)
                {
                    _proc = null;
                    ReleaseFramesLocked();
                }
                dispose = !_closing;
            }
            if (dispose) proc.Dispose();
        }
    }

    private static void DrainStderr(Process proc)
    {
        try
        {
            var stream = proc.StandardError;
            string? line;
            while ((line = stream.ReadLine()) is not null)
            {
                var text = line.TrimEnd();
                if (text.Length > 0) Trace.TraceWarning("vr_worker: {0}", text);
            }
        }
        catch (Exception e)
        {
            Trace.TraceWarning("reading VR worker stderr failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }

    private void Notify(VrEvent ev)
    {
        try
        {
            EventReceived?.Invoke(ev);
        }
        catch (Exception e)
        {
            Trace.TraceError("VR event handler failed: {0}: {1}", e.GetType().Name, e.Message);
        }
    }
}
