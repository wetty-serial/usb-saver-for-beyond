using System.Diagnostics;
using System.IO;

namespace UsbSaverForBeyond;

/// <summary>Writes Trace messages to a file that never grows beyond two times MaxBytes.</summary>
internal sealed class AppLog(string path) : TraceListener
{
    private const long MaxBytes = 300_000;
    private readonly Lock _lock = new();

    public static void Start()
    {
        Directory.CreateDirectory(Settings.Folder);
        Trace.Listeners.Clear();  // the default one only slows things down without a debugger
        Trace.Listeners.Add(new AppLog(Path.Combine(Settings.Folder, "app.log")));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Trace.TraceError("unhandled: {0}", e.ExceptionObject);
    }

    public override bool IsThreadSafe => true;

    public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? format,
        params object?[]? args) =>
        TraceEvent(cache, source, type, id, args is null ? format : string.Format(format ?? "", args));

    public override void TraceEvent(TraceEventCache? cache, string source, TraceEventType type, int id, string? message) =>
        WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {type}: {message}");

    public override void Write(string? message)
    {
        lock (_lock)
        {
            try
            {
                if (new FileInfo(path) is { Exists: true, Length: > MaxBytes }) File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, message);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Losing a log line must not disturb the app.
            }
        }
    }

    public override void WriteLine(string? message) => Write(message + Environment.NewLine);
}
