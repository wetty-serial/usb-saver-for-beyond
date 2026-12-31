using System.Globalization;
using System.IO;

namespace UsbSaverForBeyond.Tests;

public sealed class LogsTests : IDisposable
{
    private const string Stamp = "2026.12.30 15:41:52 Debug      -  ";
    private const string Me = "me (usr_0)";
    private const string Ann = "Ann (B) (usr_1)";
    private const string Bob = "Bob (8JoV9XEdpo)";

    private readonly string _dir = Directory.CreateTempSubdirectory("bc-logs-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Line(string text) => $"{Stamp}[Behaviour] {text}";

    private static void Feed(VrchatLog log, params string[] texts)
    {
        foreach (var text in texts) log.Feed(Line(text));
    }

    private static void Enter(VrchatLog log, params string[] others)
    {
        Feed(log, "OnLeftRoom", "Entering Room: Somewhere", "Joining wrld_1:1~private", "Successfully joined room");
        Assert.Equal((true, (int?)null), (log.Loading, log.Others));
        var joined = new List<string> { "Finished entering world." };
        joined.AddRange(others.Select(player => $"OnPlayerJoined {player}"));
        joined.Add($"OnPlayerJoined {Me}");
        Feed(log, joined.ToArray());
        Assert.True(log.Loading);
        Feed(log, "Initialized PlayerAPI \"Ann (B)\" is remote", "Initialized PlayerAPI \"me\" is local");
    }

    [Fact]
    public void Others_already_present()
    {
        var log = new VrchatLog();
        Assert.Equal((false, (int?)null), (log.Loading, log.Others));
        Enter(log, Ann, Bob);
        Assert.Equal((false, 2), (log.Loading, log.Others));
    }

    [Fact]
    public void Everyone_leaves_then_move()
    {
        var log = new VrchatLog();
        Enter(log, Ann, Bob);
        Feed(log, "OnPlayerLeftRoom", $"OnPlayerLeft {Ann}", "OnPlayerLeftRoom", $"OnPlayerLeft {Bob}");
        Assert.Equal(0, log.Others);
        Enter(log);
        Assert.Equal(0, log.Others);
    }

    [Fact]
    public void Newcomer_counts_before_the_avatar_appears()
    {
        var log = new VrchatLog();
        Enter(log);
        Feed(log, "OnPlayerEnteredRoom");
        Assert.Equal(1, log.Others);
        Feed(log, $"OnPlayerJoined {Ann}", "Initialized PlayerAPI \"Ann (B)\" is remote");
        Assert.Equal(1, log.Others);
    }

    [Fact]
    public void Newcomer_who_leaves_while_loading()
    {
        var log = new VrchatLog();
        Enter(log);
        Feed(log, "OnPlayerEnteredRoom", "OnPlayerLeftRoom");
        Assert.Equal(0, log.Others);
    }

    [Fact]
    public void Player_appearing_right_after_me()
    {
        var log = new VrchatLog();
        Enter(log);
        Feed(log, $"OnPlayerJoined {Ann}");
        Assert.Equal(1, log.Others);
        Feed(log, "OnPlayerEnteredRoom");
        Assert.Equal(2, log.Others);
        Feed(log, "OnPlayerLeftRoom", "OnPlayerLeftRoom", $"OnPlayerLeft {Ann}");
        Assert.Equal(0, log.Others);
    }

    [Fact]
    public void Unknown_format_is_unknown()
    {
        var log = new VrchatLog();
        Feed(log, "PlayerArrived Ann", "Something new");
        Assert.Equal((false, (int?)null), (log.Loading, log.Others));
        Feed(log, "Initialized PlayerAPI \"me\" is local"); // OnPlayerJoined was renamed
        Assert.Null(log.Others);
    }

    [Fact]
    public void Quit_forgets_the_room()
    {
        var log = new VrchatLog();
        Enter(log, Ann);
        log.Feed($"{Stamp}VRCApplication: HandleApplicationQuit at 11061.02");
        Assert.Equal((false, (int?)null), (log.Loading, log.Others));
    }

    [Fact]
    public void Reader_moves_to_a_new_log()
    {
        var reader = new VrchatLogReader(_dir);
        Assert.Null(reader.Poll().Others);
        var first = new[] { Line($"OnPlayerJoined {Me}"), Line("Initialized PlayerAPI \"me\" is local") };
        File.WriteAllText(Path.Combine(_dir, "output_log_2026-12-30_10-00-00.txt"), string.Join("\n", first) + "\n");
        Assert.Equal(0, reader.Poll().Others);
        File.WriteAllText(Path.Combine(_dir, "output_log_2026-12-30_11-00-00.txt"), Line("Entering Room: A") + "\n");
        Assert.Equal((true, (int?)null), (reader.Poll().Loading, reader.Log.Others));
    }

    [Fact]
    public void Tail_partial_line_replacement_and_from_end()
    {
        var path = Path.Combine(_dir, "a.log");
        File.WriteAllBytes(path, "old\n"u8.ToArray());
        var tail = new Tail(() => path, fromEnd: true);
        var (restarted, lines) = tail.Poll();
        Assert.True(restarted);
        Assert.Empty(lines);
        File.AppendAllText(path, "あ\r\nhal");
        (restarted, lines) = tail.Poll();
        Assert.False(restarted);
        Assert.Equal(new[] { "あ" }, lines);
        File.AppendAllText(path, "f\n");
        (restarted, lines) = tail.Poll();
        Assert.False(restarted);
        Assert.Equal(new[] { "half" }, lines);
        File.WriteAllBytes(path, "new\n"u8.ToArray());
        (restarted, lines) = tail.Poll();
        Assert.True(restarted);
        Assert.Equal(new[] { "new" }, lines);
        File.Delete(path);
        (restarted, lines) = tail.Poll();
        Assert.False(restarted);
        Assert.Empty(lines);
    }

    [Fact]
    public void Tail_follows_a_replacement_bigger_than_the_offset()
    {
        var path = Path.Combine(_dir, "b.log");
        File.WriteAllText(path, "one\n");
        var tail = new Tail(() => path);
        var (restarted, lines) = tail.Poll();
        Assert.True(restarted);
        Assert.Equal(new[] { "one" }, lines);
        File.Move(path, path + ".old"); // the file identity changes while the path stays the same
        File.WriteAllText(path, "a much longer replacement line\nand another\n");
        (restarted, lines) = tail.Poll();
        Assert.True(restarted);
        Assert.Equal(new[] { "a much longer replacement line", "and another" }, lines);
    }

    [Fact]
    public void Board_temp()
    {
        var temp = new BoardTemp();
        Assert.Null(temp.Value(0));
        temp.Feed("12-30 17:54:14 | \"FanDuty\":0,\"MainboardT\":73.1,\"DisplayLeftT\":-0.02", 0);
        Assert.Equal(73.1, temp.Value(45));
        Assert.Null(temp.Value(46));
    }

    private static string Imu(int seconds, int samples, string serial = "LHR-00000001") =>
        $"Wed Dec 30 2026 17:40:13.858 [Info] - lighthouse: [INFO] {serial}: light diagnostics ({seconds} s): "
        + $"3805 frames, 3050 used, 0 tracking resets; {samples} IMU samples; processing 0.13 ms per pass";

    [Fact]
    public void Imu_loss_is_a_thirty_second_average()
    {
        var loss = new ImuLoss("LHR-00000001");
        loss.Feed(Imu(10, 9030), 0);
        loss.Feed(Imu(10, 1, "LHR-00000002"), 5);
        loss.Feed(Imu(10, 10033), 10);
        Assert.Null(loss.Value(10));
        loss.Feed(Imu(10, 10033), 20);
        Assert.InRange(loss.Value(20)!.Value, 3.32, 3.34);
        loss.Feed(Imu(10, 10037), 30);
        Assert.Equal(0.0, loss.Value(30));
        Assert.Null(loss.Value(121));
    }

    [Fact]
    public void Imu_loss_window_restarts_after_a_gap()
    {
        var loss = new ImuLoss("LHR-00000001");
        loss.Feed(Imu(60, 30000), 0);
        Assert.True(loss.Value(0) > 50);
        loss.Feed(Imu(10, 10033), 200);
        Assert.Null(loss.Value(200));
    }

    private static (BoardTemp Temp, double Now) Temps(IEnumerable<double> values, int step = 15)
    {
        var temp = new BoardTemp();
        var list = values.ToList();
        for (var i = 0; i < list.Count; i++)
            temp.Feed($"\"MainboardT\":{list[i].ToString(CultureInfo.InvariantCulture)}", i * step);
        return (temp, (list.Count - 1) * step);
    }

    [Fact]
    public void Forecast_follows_the_trend_of_two_minutes()
    {
        var (temp, now) = Temps(Enumerable.Range(0, 9).Select(i => 70 + i * 0.25)); // 1 degree a minute
        Assert.Equal(77.0, temp.Forecast(now)!.Value, 5);
        (temp, now) = Temps(Enumerable.Range(0, 5).Select(i => 80.0 - i).Concat(Enumerable.Repeat(72.0, 9)));
        Assert.Equal(72.0, temp.Forecast(now)!.Value, 5);
    }

    [Fact]
    public void Forecast_needs_enough_recent_data()
    {
        var (temp, now) = Temps([70.0, 71.0, 72.0]);
        Assert.Null(temp.Forecast(now));
        (temp, now) = Temps(Enumerable.Repeat(70.0, 9));
        Assert.Null(temp.Forecast(now + 46));
        temp.Feed("\"MainboardT\":50.0", now + 60);
        Assert.Equal(50.0, temp.Value(now + 60));
        Assert.Null(temp.Forecast(now + 60));
    }

    [Fact]
    public void The_past_minutes_are_read_at_start()
    {
        var log = Path.Combine(_dir, "utility.log");
        Assert.Empty(PastLines.Read(log, 1000));
        var lines = new[] { 900, 300, 30 }
            .Select((age, i) => $"{DateTime.Now - TimeSpan.FromSeconds(age):MM-dd HH:mm:ss} | \"MainboardT\":{60 + i}")
            .ToArray();
        File.WriteAllText(log, string.Join("\n", lines.Prepend("broken")));
        var past = PastLines.Read(log, 1000.0);
        Assert.Equal(new[] { "61", "62" }, past.Select(entry => entry.Line[^2..]).ToArray());
        var temp = new BoardTemp();
        foreach (var (line, at) in past) temp.Feed(line, at);
        Assert.Equal(62.0, temp.Value(1000.0));
        Assert.Equal(new[] { 30, 3 },
            temp.History(1000.0).Select(sample => (int)Math.Round(sample.Age / 10)).ToArray());
        Assert.Null(temp.Forecast(1000.0)); // the two samples are too far apart
    }
}
