using System.Diagnostics;
using System.IO;

namespace UsbSaverForBeyond;

/// <summary>Remembers when this app turned the SRanipatch face camera off, so it can be restored.</summary>
internal sealed class FaceGuard(string marker, Func<bool?> read, Func<bool, bool> write)
{
    private bool _turnedOff;

    /// <summary>The current runServer, or null when the setting cannot be read.</summary>
    public bool? Value { get; private set; }

    /// <summary>Restore runServer after a crash if a marker was left behind.</summary>
    public void Recover()
    {
        var value = Refresh();
        if (!File.Exists(marker) || value is null) return;
        if (value == true)
        {
            ClearMarker();
            return;
        }
        _turnedOff = true;
        if (write(true))
        {
            Value = true;
            _turnedOff = false;
            ClearMarker();
        }
        else
        {
            Trace.TraceWarning("could not restore runServer after a crash; keeping the marker");
        }
    }

    public bool? Refresh()
    {
        try
        {
            Value = read();
        }
        catch (Exception)
        {
            // The setting has no default until SteamVR has seen it.
            Value = null;
        }
        return Value;
    }

    public void Off()
    {
        var value = Refresh();
        if (value is null) return;
        if (value == false)
        {
            // Already off: a marker means we own it; without one the user set it.
            if (File.Exists(marker)) _turnedOff = true;
            return;
        }
        if (!MakeMarker()) return;
        if (write(false))
        {
            Value = false;
            _turnedOff = true;
        }
        else
        {
            ClearMarker();
            Trace.TraceWarning("could not turn runServer off; marker removed");
        }
    }

    public void On()
    {
        var value = Refresh();
        if (value is null) return;
        if (value == true)
        {
            if (File.Exists(marker)) ClearMarker();
            _turnedOff = false;
            return;
        }
        if (!(_turnedOff || File.Exists(marker))) return;  // the user had it off before us: leave it alone and never write true
        if (write(true))
        {
            Value = true;
            _turnedOff = false;
            ClearMarker();
        }
        else
        {
            Trace.TraceWarning("could not turn runServer on");
        }
    }

    /// <summary>Turn runServer back on when this app turned it off, on any exit path.</summary>
    public void Restore()
    {
        if (!_turnedOff) return;
        if (write(true))
        {
            Value = true;
            _turnedOff = false;
            ClearMarker();
        }
        else
        {
            Trace.TraceWarning("could not turn runServer back on at exit; keeping the marker");
        }
    }

    private bool MakeMarker()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, "");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace.TraceWarning("cannot write face camera marker {0}: {1}", marker, e.Message);
            return false;
        }
    }

    private void ClearMarker()
    {
        try
        {
            File.Delete(marker);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace.TraceWarning("cannot remove face camera marker {0}: {1}", marker, e.Message);
        }
    }
}
