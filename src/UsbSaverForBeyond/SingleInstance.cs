using System.Diagnostics;
using System.IO;
using System.IO.Pipes;

namespace UsbSaverForBeyond;

/// <summary>Only one app runs per user. A later start sends it a message: show the window, or quit.</summary>
internal sealed class SingleInstance : IDisposable
{
    public const string Show = "show", Quit = "quit";
    /// <summary>The mutex is per session too, while pipes are shared by the whole PC.</summary>
    private static readonly string PipeName = $"UsbSaverForBeyond-{Process.GetCurrentProcess().SessionId}";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>null when the app is running already.</summary>
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: false, "serial.UsbSaverForBeyond.SingleInstance", out var created);
        if (created) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    public static bool Send(string message)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(500);
            using var writer = new StreamWriter(pipe);
            writer.Write(message);
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>onMessage runs on a background thread.</summary>
    public async void Listen(Action<string> onMessage)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var reader = new StreamReader(pipe);
                onMessage(await reader.ReadToEndAsync(_stop.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("message from a later start: {0}", e.Message);
                await Task.Delay(1000).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }
}
