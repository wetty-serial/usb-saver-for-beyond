using System.IO;
using System.Text.RegularExpressions;

namespace UsbSaverForBeyond;

/// <summary>Counts the other players in the current VRChat instance from output_log_*.txt.</summary>
internal sealed partial class VrchatLog
{
    private readonly Dictionary<string, string> _players = new(); // id -> display name
    private int _inRoom;
    private bool _arrived;

    public bool Loading { get; private set; }

    private void Reset()
    {
        _players.Clear();
        _inRoom = 0;
        _arrived = false;
    }

    /// <summary>null = unknown (not in a world, or the log format is not the known one).</summary>
    public int? Others
    {
        get
        {
            if (!_arrived) return null;
            // A player enters the room about 15 s before OnPlayerJoined, so take the larger one.
            return Math.Max(_inRoom, _players.Count) - 1;
        }
    }

    public void Feed(string line)
    {
        if (!line.Contains("[Behaviour]"))
        {
            if (line.Contains("VRCApplication: HandleApplicationQuit"))
            {
                Loading = false;
                Reset();
            }
        }
        else if (Leaving().IsMatch(line))
        {
            Loading = true;
            Reset();
        }
        else if (Player().Match(line) is { Success: true } player)
        {
            if (player.Groups[1].Value == "Joined")
            {
                _players[player.Groups[3].Value] = player.Groups[2].Value;
                // Players who were here before me may appear after me, without entering.
                _inRoom = Math.Max(_inRoom, _players.Count);
            }
            else
            {
                _players.Remove(player.Groups[3].Value);
            }
        }
        else if (Local().Match(line) is { Success: true } local)
        {
            Loading = false;
            _arrived = _players.Values.Contains(local.Groups[1].Value);
            _inRoom = _players.Count;
        }
        else if (_arrived && Room().Match(line) is { Success: true } room)
        {
            _inRoom += room.Groups[1].Value == "Entered" ? 1 : -1;
        }
    }

    // Old accounts have ids without the usr_ prefix.
    [GeneratedRegex(@"\[Behaviour\] OnPlayer(Joined|Left) (.*) \(([^()\s]+)\)\s*$")]
    private static partial Regex Player();

    [GeneratedRegex("""\[Behaviour\] Initialized PlayerAPI "(.*)" is local\s*$""")]
    private static partial Regex Local();

    [GeneratedRegex(@"\[Behaviour\] (?:OnLeftRoom\s*$|Entering Room: |Joining wrld_)")]
    private static partial Regex Leaving();

    [GeneratedRegex(@"\[Behaviour\] OnPlayer(Entered|Left)Room\s*$")]
    private static partial Regex Room();
}

/// <summary>Follows the newest log. Reads it from the start, so a late launch still knows the room.</summary>
internal sealed class VrchatLogReader
{
    private readonly Tail _tail;

    public VrchatLogReader(string logDir)
    {
        _tail = new Tail(() => Newest(logDir));
    }

    public VrchatLog Log { get; private set; } = new();

    public VrchatLog Poll()
    {
        var (restarted, lines) = _tail.Poll();
        if (restarted) Log = new VrchatLog();
        foreach (var line in lines) Log.Feed(line);
        return Log;
    }

    private static string? Newest(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            return Directory.GetFiles(dir, "output_log_*.txt")
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).LastOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
