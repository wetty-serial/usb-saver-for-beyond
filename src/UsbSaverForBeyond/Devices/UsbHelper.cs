using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UsbSaverForBeyond.Devices;

/// <summary>The PnP calls that the USB helper uses. Tests replace this with a fake.</summary>
internal interface IPnp
{
    IReadOnlyList<string> DeviceIds();
    string Service(string deviceId);
    int Disable(string deviceId);
    int Enable(string deviceId);
}

internal sealed class WindowsPnp : IPnp
{
    private const int NoSuchDeviceNode = 0x0D;
    private const uint ServiceProperty = 0x5; // CM_DRP_SERVICE
    private readonly Cm _cm;

    internal WindowsPnp(Cm? cm = null) => _cm = cm ?? Cm.Instance;

    public IReadOnlyList<string> DeviceIds() => _cm.UsbDeviceIds();

    public string Service(string deviceId) =>
        _cm.Locate(deviceId, 0) is uint node ? _cm.Property(node, ServiceProperty) : "";

    public int Disable(string deviceId) =>
        _cm.Locate(deviceId, 0) is uint node ? _cm.Disable(node) : NoSuchDeviceNode;

    public int Enable(string deviceId) =>
        _cm.Locate(deviceId, 1) is uint node ? _cm.Enable(node) : NoSuchDeviceNode; // a disabled node may be phantom
}

/// <summary>Elevated side: validates requests, performs the PnP calls, and keeps the crash journal.</summary>
internal sealed class UsbHelper
{
    internal const string PipeName = "UsbSaverForBeyondUsb";
    private const int ConnectTimeoutMs = 15_000;
    private const string ServiceName = "usbvideo";
    private static readonly string[] DeniedIds = ["35BD:0101", "35BD:0105"];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Regex UsbIdPattern = new(@"\A[0-9A-F]{4}:[0-9A-F]{4}\z", RegexOptions.CultureInvariant);
    private static readonly Regex InstanceIdPattern =
        new(@"\AUSB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})\\(.+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly IPnp _pnp;
    private readonly string _journal;
    private HashSet<string> _disabled = [];

    internal UsbHelper(IPnp pnp, string journal)
    {
        _pnp = pnp;
        _journal = journal;
    }

    internal static string JournalPath => Path.Combine(UsbTask.Folder, "usb_disabled.json");

    /// <summary>Serve the app as a client of its named pipe, restoring cameras on every exit.</summary>
    public static int Run() => Run(PipeName, new WindowsPnp(), JournalPath);

    internal static int Run(string pipeName, IPnp pnp, string journal, Func<string, Stream>? connect = null)
    {
        var helper = new UsbHelper(pnp, journal);
        try
        {
            helper.Recover();
            Stream stream;
            try
            {
                stream = connect is not null ? connect(pipeName) : Connect(pipeName);
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or Win32Exception)
            {
                Trace.TraceWarning($"usb helper connect: {e.Message}");
                return 1;
            }
            try
            {
                while (true)
                {
                    var raw = UsbPipe.ReadLine(stream);
                    if (raw is null) break;
                    byte[] reply;
                    try
                    {
                        reply = helper.Reply(raw);
                    }
                    catch (Exception e)
                    {
                        Trace.TraceError($"usb helper request: {e}");
                        reply = Encode("", true, "internal error");
                    }
                    try
                    {
                        UsbPipe.WriteLine(stream, reply);
                    }
                    catch (Exception e) when (e is IOException or ObjectDisposedException or Win32Exception)
                    {
                        break;
                    }
                }
            }
            finally
            {
                try
                {
                    stream.Dispose();
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    // The pipe is already gone; restore runs regardless.
                    Trace.TraceWarning($"usb helper close: {e.Message}");
                }
            }
            return 0;
        }
        finally
        {
            helper.Restore();
        }
    }

    /// <summary>Enable whatever a previously killed helper recorded, then clear the journal.</summary>
    internal void Recover() => EnableAll(ReadJournal());

    internal static void Recover(IPnp pnp, string journal) => new UsbHelper(pnp, journal).Recover();

    /// <summary>Enable every instance this helper disabled, keeping any that fail in the journal.</summary>
    internal void Restore() => EnableAll(_disabled.OrderBy(id => id, StringComparer.Ordinal).ToList());

    private void EnableAll(IReadOnlyList<string> instanceIds)
    {
        var remaining = new HashSet<string>();
        foreach (var instanceId in instanceIds.Where(JournalAllowed))
        {
            try
            {
                if (_pnp.Enable(instanceId) == 0) continue;
            }
            catch (Exception e)
            {
                Trace.TraceWarning($"usb helper enable {instanceId}: {e.Message}");
            }
            remaining.Add(instanceId);
        }
        _disabled = remaining;
        try
        {
            WriteJournal();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"usb journal: {e.Message}");
        }
    }

    /// <summary>Handle one UTF-8 JSON request. Malformed input gets an error reply, never an exception.</summary>
    internal byte[] Reply(byte[] raw)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            return Encode("", true, "invalid JSON");
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return Encode("", true, "invalid JSON");
        }
        using (document)
        {
            var request = document.RootElement;
            if (request.ValueKind != JsonValueKind.Object) return Encode("", true, "malformed request");
            var hasId = request.TryGetProperty("usb_id", out var idElement) && idElement.ValueKind == JsonValueKind.String;
            var usbId = hasId ? idElement.GetString() : null;
            var shown = usbId ?? "";
            if (usbId is null || !UsbIdPattern.IsMatch(usbId)) return Encode(shown, IsOn(shown), "invalid usb_id");
            if (Denied(usbId)) return Encode(usbId, IsOn(usbId), "refused: denied device");
            if (!request.TryGetProperty("on", out var onElement)
                || onElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return Encode(usbId, IsOn(usbId), "invalid on");
            try
            {
                var (actual, error) = onElement.GetBoolean() ? TurnOn(usbId) : TurnOff(usbId);
                return Encode(usbId, actual, error);
            }
            catch (Exception e)
            {
                Trace.TraceError($"usb helper turn {usbId}: {e}");
                return Encode(usbId, IsOn(usbId), "internal error");
            }
        }
    }

    private (bool On, string Error) TurnOff(string usbId)
    {
        if (MatchingDisabled(usbId).Count > 0) return (false, "");
        var (instanceId, error) = MatchCamera(usbId);
        if (instanceId is null) return (IsOn(usbId), error);
        var previous = new HashSet<string>(_disabled);
        _disabled.Add(instanceId);
        try
        {
            WriteJournal();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"usb journal: {e.Message}");
            _disabled = previous;
            return (IsOn(usbId), "journal write failed");
        }
        var result = _pnp.Disable(instanceId);
        if (result == 0) return (false, "");
        _disabled.Remove(instanceId);
        try
        {
            WriteJournal();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The camera stayed on; a stale journal entry is only a hint for the next helper.
            Trace.TraceWarning($"usb journal: {e.Message}");
        }
        return (IsOn(usbId), Failure("disable", result));
    }

    private (bool On, string Error) TurnOn(string usbId)
    {
        var matches = MatchingDisabled(usbId);
        if (matches.Count == 0) return (true, "");
        var failed = new List<int>();
        foreach (var instanceId in matches)
        {
            int result;
            try
            {
                result = _pnp.Enable(instanceId);
            }
            catch (Exception e)
            {
                Trace.TraceWarning($"usb helper enable {instanceId}: {e.Message}");
                result = -1;
            }
            if (result == 0) _disabled.Remove(instanceId);
            else failed.Add(result);
        }
        var error = failed.Count > 0 ? Failure("enable", failed[0]) : "";
        try
        {
            WriteJournal();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"usb journal: {e.Message}");
            if (error.Length == 0) error = "journal update failed";
        }
        return (IsOn(usbId), error);
    }

    private (string? Instance, string Error) MatchCamera(string usbId)
    {
        var ids = _pnp.DeviceIds();
        var nodes = TopIds(ids, usbId);
        if (nodes.Count != 1) return (null, $"expected one device, found {nodes.Count}");
        var node = nodes[0];
        foreach (var candidate in new[] { node }.Concat(InterfaceIds(ids, usbId)))
            if (_pnp.Service(candidate).Equals(ServiceName, StringComparison.OrdinalIgnoreCase)) return (node, "");
        return (null, "not a camera");
    }

    private List<string> MatchingDisabled(string usbId) =>
        [.. _disabled.Where(id => InstanceUsbId(id) == usbId).OrderBy(id => id, StringComparer.Ordinal)];

    private bool IsOn(string usbId) => MatchingDisabled(usbId).Count == 0;

    private static List<string> TopIds(IReadOnlyList<string> ids, string usbId)
    {
        var (vid, pid) = Split(usbId);
        var prefix = $"USB\\VID_{vid}&PID_{pid}\\";
        return
        [
            .. ids.Where(id => id.ToUpperInvariant().StartsWith(prefix, StringComparison.Ordinal)
                               && !id.ToUpperInvariant().Contains("&MI_", StringComparison.Ordinal)),
        ];
    }

    private static List<string> InterfaceIds(IReadOnlyList<string> ids, string usbId)
    {
        var (vid, pid) = Split(usbId);
        var prefix = $"USB\\VID_{vid}&PID_{pid}&MI_";
        return [.. ids.Where(id => id.ToUpperInvariant().StartsWith(prefix, StringComparison.Ordinal))];
    }

    private static (string Vid, string Pid) Split(string usbId)
    {
        var parts = usbId.Split(':');
        return (parts[0], parts[1]);
    }

    private static string? InstanceUsbId(string instanceId)
    {
        var match = InstanceIdPattern.Match(instanceId);
        return match.Success ? $"{match.Groups[1].Value}:{match.Groups[2].Value}".ToUpperInvariant() : null;
    }

    private static bool Denied(string usbId)
    {
        var upper = usbId.ToUpperInvariant();
        return upper.StartsWith("28DE:", StringComparison.Ordinal) || DeniedIds.Contains(upper);
    }

    private static bool JournalAllowed(string instanceId) =>
        InstanceUsbId(instanceId) is { } usbId && !Denied(usbId);

    private static string Failure(string action, int result)
    {
        var code = result is >= 0 and <= 0xFFFF ? $"0x{result:X2}" : result.ToString();
        var name = result == 0x17 ? "CR_REMOVE_VETOED" : null;
        return $"{action} failed: {code}" + (name is null ? "" : $" ({name})");
    }

    private static byte[] Encode(string usbId, bool on, string error) =>
        Encoding.UTF8.GetBytes(new JsonObject { ["usb_id"] = usbId, ["on"] = on, ["error"] = error }.ToJsonString());

    private IReadOnlyList<string> ReadJournal()
    {
        try
        {
            var text = StrictUtf8.GetString(File.ReadAllBytes(_journal));
            if (JsonNode.Parse(text) is not JsonArray items) return [];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var item in items)
                if (item is JsonValue value && value.TryGetValue<string>(out var id) && seen.Add(id)) result.Add(id);
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException or JsonException)
        {
            return [];
        }
    }

    private void WriteJournal()
    {
        if (_disabled.Count == 0)
        {
            File.Delete(_journal);
            return;
        }
        var directory = Path.GetDirectoryName(_journal) ?? "";
        if (directory.Length > 0) Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(_journal)}.{Environment.ProcessId}.tmp");
        try
        {
            var items = new JsonArray([.. _disabled.OrderBy(id => id, StringComparer.Ordinal).Select(id => JsonValue.Create(id))]);
            File.WriteAllText(temporary, items.ToJsonString() + "\n", new UTF8Encoding(false));
            File.Move(temporary, _journal, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The journal itself was written; the temporary file is only a leftover of a failed write.
                Trace.TraceWarning($"usb journal temp: {e.Message}");
            }
        }
    }

    private static Stream Connect(string pipeName)
    {
        var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        try
        {
            client.Connect(ConnectTimeoutMs); // the app may have given up already
            RefuseOtherUsers(client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    /// <summary>Another user could have created a pipe of this name first. CurrentUserOnly does not fit here:
    /// it expects the owner of an elevated process, which is the Administrators group.</summary>
    private static void RefuseOtherUsers(NamedPipeClientStream client)
    {
        using var self = WindowsIdentity.GetCurrent();
        var owner = client.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (owner != self.User && owner != self.Owner) throw new UnauthorizedAccessException("the pipe belongs to another user");
    }
}
