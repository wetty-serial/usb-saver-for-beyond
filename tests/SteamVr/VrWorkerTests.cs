using System.IO;
using System.IO.MemoryMappedFiles;
using UsbSaverForBeyond;
using Valve.VR;

namespace UsbSaverForBeyond.Tests;

public sealed class VrWorkerTests
{
    private static (Worker Worker, List<VrEvent> Events, string Marker) CreateWorker(
        FakeOpenVr fake, string folder, IOverlayRenderer? renderer = null)
    {
        var marker = Path.Combine(folder, "UsbSaverForBeyond", "sranipatch_off.flag");
        var events = new List<VrEvent>();
        var worker = new Worker(fake, events.Add, marker, renderer);
        Assert.Equal(0, worker.Connect());
        return (worker, events, marker);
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

    private static MemoryMappedFile WriteFrame(string name, byte[] data)
    {
        var mapping = MemoryMappedFile.CreateNew(name, data.Length * 2);
        using var view = mapping.CreateViewStream(0, 0, MemoryMappedFileAccess.ReadWrite);
        view.Write(data);
        return mapping;
    }

    private static byte[] ReadFrame(MemoryMappedFile mapping, int length)
    {
        using var view = mapping.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
        var data = new byte[length];
        view.ReadExactly(data);
        return data;
    }

    private static void AssertClose(double expected, double? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected, actual!.Value, 9);
    }

    [Fact]
    public void Default_marker_path_uses_appdata()
    {
        using var tmp = new TempFolder();
        var old = Environment.GetEnvironmentVariable("APPDATA");
        try
        {
            var roaming = Path.Combine(tmp.Path, "roaming");
            Environment.SetEnvironmentVariable("APPDATA", roaming);
            Assert.Equal(Path.Combine(roaming, "UsbSaverForBeyond", "sranipatch_off.flag"), Worker.DefaultMarkerPath());
        }
        finally
        {
            Environment.SetEnvironmentVariable("APPDATA", old);
        }
    }

    [Fact]
    public void Frame_drop_needs_thirty_seconds()
    {
        var window = new FrameDropWindow();
        Assert.Null(window.Update(0.0, 1000, 100));
        Assert.Null(window.Update(10.0, 1200, 130));
        Assert.Null(window.Update(29.9, 1500, 160));
        AssertClose(100.0 * 75 / 600, window.Update(30.0, 1600, 175));
    }

    [Fact]
    public void Frame_drop_slides_the_window()
    {
        var window = new FrameDropWindow();
        Assert.Null(window.Update(0.0, 0, 0));
        Assert.Null(window.Update(10.0, 100, 50));
        Assert.Null(window.Update(20.0, 200, 50));
        AssertClose(100.0 * 50 / 300, window.Update(30.0, 300, 50));
        // the sample at 0 s drops out: only 10 s..40 s remain
        AssertClose(100.0 * 10 / 300, window.Update(40.0, 400, 60));
    }

    [Fact]
    public void Frame_drop_restarts_when_counters_go_backwards()
    {
        var window = new FrameDropWindow();
        Assert.Null(window.Update(0.0, 100, 10));
        AssertClose(100.0 * 30 / 300, window.Update(30.0, 400, 40));
        Assert.Null(window.Update(32.0, 20, 5));  // a new scene app reset the counters
        Assert.Null(window.Update(61.9, 160, 19));
        AssertClose(100.0 * 15 / 150, window.Update(62.0, 170, 20));
    }

    [Fact]
    public void Frame_drop_without_presented_frames()
    {
        var window = new FrameDropWindow();
        Assert.Null(window.Update(0.0, 100, 10));
        Assert.Null(window.Update(30.0, 100, 10));  // zero presents and zero drops in the window
        var other = new FrameDropWindow();
        Assert.Null(other.Update(0.0, 0, 0));
        AssertClose(0.0, other.Update(30.0, 300, 0));
    }

    [Fact]
    public void Face_off_and_on_round_trip()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: true);
        var (worker, events, marker) = CreateWorker(fake, tmp.Path);
        Assert.Equal(new VrEvent.Hello("LHR-HMD", true), events[0]);

        worker.HandleCommand(new VrCommand.Face(false));
        Assert.Equal([false], fake.Settings.Writes);
        Assert.False(fake.Settings.RunServer);
        Assert.True(File.Exists(marker));

        worker.HandleCommand(new VrCommand.Face(true));
        Assert.Equal([false, true], fake.Settings.Writes);
        Assert.True(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));

        worker.Close();
        Assert.Equal([false, true], fake.Settings.Writes);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Marker_restores_the_camera_after_a_crash()
    {
        using var tmp = new TempFolder();
        var marker = Path.Combine(tmp.Path, "UsbSaverForBeyond", "sranipatch_off.flag");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "left over");
        var fake = new FakeOpenVr(runServer: false);
        var events = new List<VrEvent>();
        var worker = new Worker(fake, events.Add, marker);
        Assert.Equal(0, worker.Connect());
        Assert.Equal([true], fake.Settings.Writes);
        Assert.True(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));
        Assert.Equal(new VrEvent.Hello("LHR-HMD", true), events[0]);
        worker.Close();
        Assert.Equal([true], fake.Settings.Writes);
    }

    [Fact]
    public void Exit_while_off_turns_the_camera_back_on()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: true);
        var (worker, _, marker) = CreateWorker(fake, tmp.Path);
        worker.HandleCommand(new VrCommand.Face(false));
        Assert.Equal([false], fake.Settings.Writes);
        Assert.True(File.Exists(marker));

        worker.Close();
        Assert.Equal([false, true], fake.Settings.Writes);
        Assert.True(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));

        worker.Close();  // idempotent; no second write
        Assert.Equal([false, true], fake.Settings.Writes);
    }

    [Fact]
    public void Face_off_by_the_user_before_us_is_left_alone()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: false);
        var (worker, events, marker) = CreateWorker(fake, tmp.Path);
        Assert.Equal(new VrEvent.Hello("LHR-HMD", true), events[0]);
        Assert.Empty(fake.Settings.Writes);

        worker.HandleCommand(new VrCommand.Face(false));
        Assert.Empty(fake.Settings.Writes);
        Assert.False(File.Exists(marker));
        worker.HandleCommand(new VrCommand.Face(true));
        Assert.Empty(fake.Settings.Writes);
        Assert.False(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));

        worker.Close();
        Assert.Empty(fake.Settings.Writes);
        Assert.False(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Hello_reports_hmd_and_setting_readability()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: false, readable: false);
        var events = new List<VrEvent>();
        var worker = new Worker(fake, events.Add, Path.Combine(tmp.Path, "marker"));
        Assert.Equal(0, worker.Connect());
        Assert.Equal(new VrEvent.Hello("LHR-HMD", false), Assert.Single(events));
        events.Clear();
        Assert.False(worker.Tick(0.0));
        var stats = Assert.Single(events.OfType<VrEvent.Stats>());
        Assert.Null(stats.FaceOn);
        Assert.Null(stats.FrameDrop);
        worker.Close();
        Assert.Empty(fake.Settings.Writes);
    }

    [Fact]
    public void Mouse_events_and_frame_upload()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(visible: true);
        var renderer = new FakeRenderer();
        var (worker, events, _) = CreateWorker(fake, tmp.Path, renderer);
        events.Clear();

        var data = Pattern(1, 2, 3, 4, 4 * 3);
        var name = "bc-worker-" + Guid.NewGuid().ToString("N");
        using var mapping = WriteFrame(name, data);
        worker.HandleCommand(new VrCommand.Frame(name, 4, 3, 0));
        Assert.Equal(data, ReadFrame(mapping, data.Length));

        fake.Overlay.Push(EVREventType.VREvent_MouseMove, 3.0f, 1.0f);
        fake.Overlay.Push(EVREventType.VREvent_MouseButtonDown, 3.0f, 1.0f);
        fake.Overlay.Push(EVREventType.VREvent_MouseButtonUp, 2.0f, 2.0f);
        fake.Overlay.Push(EVREventType.VREvent_MouseLeave);
        Assert.False(worker.Tick(0.0));

        Assert.Equal(new[] { (101UL, 4f, 3f) }, fake.Overlay.MouseScales);
        Assert.Equal(new[] { (4, 3, data) }, renderer.Uploads);
        Assert.Equal(new[] { (101UL, new IntPtr(4242), ETextureType.DirectX, EColorSpace.Auto) }, fake.Overlay.Textures);
        Assert.Equal(1, renderer.FlushCalls);
        Assert.Equal(new[] { new VrEvent.Visible(true) }, events.OfType<VrEvent.Visible>());
        // With a DirectX texture y comes from the bottom left, so 1 of 3 rows becomes 2 from the top.
        Assert.Equal(
            new VrEvent.Laser[]
            {
                new(LaserKind.Move, 3.0, 2.0), new(LaserKind.Down, 3.0, 2.0),
                new(LaserKind.Up, 2.0, 1.0), new(LaserKind.Leave, 2.0, 1.0),
            },
            events.OfType<VrEvent.Laser>());
        worker.Close();
        Assert.True(renderer.Closed);
        Assert.Equal([101UL], fake.Overlay.Destroyed);  // SteamVR refuses to destroy the thumbnail
        Assert.Equal(1, fake.ShutdownCalls);
    }

    [Fact]
    public void Frame_in_the_second_slot_is_read_from_its_offset()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(visible: true);
        var renderer = new FakeRenderer();
        var (worker, events, _) = CreateWorker(fake, tmp.Path, renderer);
        events.Clear();

        var slot0 = Pattern(1, 1, 1, 255, 2 * 2);
        var slot1 = Pattern(2, 2, 2, 255, 2 * 2);
        var name = "bc-worker-" + Guid.NewGuid().ToString("N");
        using var mapping = MemoryMappedFile.CreateNew(name, slot0.Length * 2);
        using (var view = mapping.CreateViewStream(0, 0, MemoryMappedFileAccess.ReadWrite))
        {
            view.Write(slot0);
            view.Seek(slot0.Length, SeekOrigin.Begin);
            view.Write(slot1);
        }
        worker.HandleCommand(new VrCommand.Frame(name, 2, 2, 1));
        Assert.False(worker.Tick(0.0));
        Assert.Equal(new[] { (2, 2, slot1) }, renderer.Uploads);
        worker.Close();
    }

    [Fact]
    public void Malformed_or_missing_frames_are_ignored()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(visible: true);
        var renderer = new FakeRenderer();
        var (worker, events, _) = CreateWorker(fake, tmp.Path, renderer);
        events.Clear();

        var name = "bc-worker-" + Guid.NewGuid().ToString("N");
        var shortName = "bc-short-" + Guid.NewGuid().ToString("N");
        using var mapping = MemoryMappedFile.CreateNew(name, 2 * 16);  // a 2x2 frame in two slots
        using var shortMapping = MemoryMappedFile.CreateNew(shortName, 64);  // too small for 100 x 100 pixels
        worker.HandleCommand(new VrCommand.Face(null));
        worker.HandleCommand(new VrCommand.Icon(null));
        worker.HandleCommand(new VrCommand.Frame(name, 2, 2, 2));  // no such slot
        worker.HandleCommand(new VrCommand.Frame(null, 2, 2, 0));
        worker.HandleCommand(new VrCommand.Frame(name, 0, 2, 0));
        worker.HandleCommand(new VrCommand.Frame("bc-missing-" + Guid.NewGuid().ToString("N"), 2, 2, 0));
        worker.HandleCommand(new VrCommand.Frame(shortName, 100, 100, 0));
        Assert.Empty(fake.Settings.Writes);
        Assert.Empty(fake.Overlay.Icons);
        Assert.False(worker.Tick(0.0));
        Assert.Empty(renderer.Uploads);
        worker.Close();
    }

    [Fact]
    public void Icon_command_sets_the_thumbnail()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr();
        var (worker, _, _) = CreateWorker(fake, tmp.Path);
        const string icon = @"C:\App Data\テスト\icon.png";
        worker.HandleCommand(new VrCommand.Icon(icon));
        Assert.Equal(new[] { (202UL, icon) }, fake.Overlay.Icons);
        worker.Close();
    }

    [Fact]
    public void Frames_wait_until_the_overlay_is_visible()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(visible: false);
        var renderer = new FakeRenderer();
        var (worker, events, _) = CreateWorker(fake, tmp.Path, renderer);
        events.Clear();

        var data = Pattern(9, 8, 7, 255, 2 * 2);
        var name = "bc-worker-" + Guid.NewGuid().ToString("N");
        using var mapping = WriteFrame(name, data);
        worker.HandleCommand(new VrCommand.Frame(name, 2, 2, 0));

        Assert.False(worker.Tick(0.0));
        Assert.Empty(renderer.Uploads);
        fake.Overlay.Visible = true;
        Assert.False(worker.Tick(1.0));
        Assert.Equal(new[] { (2, 2, data) }, renderer.Uploads);
        fake.Overlay.Visible = false;
        Assert.False(worker.Tick(2.0));
        Assert.Equal(new[] { true, false }, events.OfType<VrEvent.Visible>().Select(e => e.On));
        worker.Close();
    }

    [Fact]
    public void Stats_report_face_state_and_frame_drop()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: true);
        var (worker, events, _) = CreateWorker(fake, tmp.Path);
        events.Clear();

        fake.Compositor.Presents = 1000;
        fake.Compositor.Reprojected = 100;
        Assert.False(worker.Tick(0.0));
        Assert.Equal(new VrEvent.Stats(null, true), Assert.Single(events.OfType<VrEvent.Stats>()));
        for (var t = 2; t < 32; t += 2)
        {
            fake.Compositor.Presents = (uint)(1000 + 20 * (t / 2));
            fake.Compositor.Reprojected = (uint)(100 + t / 2);
            Assert.False(worker.Tick(t));
        }
        var stats = events.OfType<VrEvent.Stats>().ToList();
        AssertClose(100.0 * 15 / 300, stats[^1].FrameDrop);

        worker.HandleCommand(new VrCommand.Face(false));
        Assert.False(worker.Tick(32.0));
        Assert.False(events.OfType<VrEvent.Stats>().Last().FaceOn);
        worker.Close();
    }

    [Theory]
    [InlineData("overlay")]
    [InlineData("system")]
    public void Quit_event_acknowledges_and_stops(string source)
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr();
        var (worker, events, _) = CreateWorker(fake, tmp.Path);
        if (source == "overlay") fake.Overlay.Push(EVREventType.VREvent_Quit);
        else fake.System.EventTypes.Enqueue(EVREventType.VREvent_Quit);
        Assert.True(worker.Tick(0.0));
        Assert.Equal(1, fake.System.AckCalls);
        Assert.Contains(events, e => e is VrEvent.Quit);
        worker.Close();
        Assert.Equal([101UL], fake.Overlay.Destroyed);  // SteamVR refuses to destroy the thumbnail
        Assert.Equal(1, fake.ShutdownCalls);
    }

    [Fact]
    public void Init_failure_returns_2_without_a_traceback()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr { InitError = new InvalidOperationException("SteamVR is not running") };
        var events = new List<VrEvent>();
        var marker = Path.Combine(tmp.Path, "marker");
        var code = VrWorker.Run(fake, marker, new StringReader(""), events.Add, clock: () => 0.0);
        Assert.Equal(2, code);
        Assert.Empty(events);
        Assert.Equal([EVRApplicationType.VRApplication_Overlay], fake.InitCalls);
        Assert.Equal(0, fake.ShutdownCalls);
        Assert.Empty(fake.Overlay.Created);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void Run_applies_commands_and_exits_on_quit()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: true);
        var marker = Path.Combine(tmp.Path, "UsbSaverForBeyond", "sranipatch_off.flag");
        var events = new List<VrEvent>();
        var code = VrWorker.Run(fake, marker,
            new StringReader("{\"cmd\":\"face\",\"on\":false}\n{\"cmd\":\"quit\"}\n"), events.Add, clock: () => 0.0);
        Assert.Equal(0, code);
        Assert.IsType<VrEvent.Hello>(events[0]);
        Assert.Equal([false, true], fake.Settings.Writes);
        Assert.True(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));
        Assert.Equal([(Worker.AppKey, Worker.OverlayName)], fake.Overlay.Created);
        Assert.Equal((101UL, 2.0f), fake.Overlay.WidthMeters!.Value);
        Assert.Equal((101UL, VROverlayInputMethod.Mouse), fake.Overlay.InputMethod!.Value);
        Assert.Equal((101UL, 0f, 0f, 1f, 1f), fake.Overlay.Bounds!.Value);
        Assert.Equal([101UL], fake.Overlay.Destroyed);  // SteamVR refuses to destroy the thumbnail
        Assert.Equal(1, fake.ShutdownCalls);
    }

    [Fact]
    public void Run_ignores_malformed_and_unknown_commands()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr(runServer: true);
        var marker = Path.Combine(tmp.Path, "UsbSaverForBeyond", "sranipatch_off.flag");
        var events = new List<VrEvent>();
        var code = VrWorker.Run(fake, marker,
            new StringReader("not json\n\n{\"cmd\":\"nope\"}\n{\"cmd\":\"face\",\"on\":false}\n{\"cmd\":\"face\",\"on\":true}\n{\"cmd\":\"quit\"}\n"),
            events.Add, clock: () => 0.0);
        Assert.Equal(0, code);
        Assert.Equal([false, true], fake.Settings.Writes);
        Assert.True(fake.Settings.RunServer);
        Assert.False(File.Exists(marker));
        Assert.Equal(1, fake.ShutdownCalls);
    }

    [Fact]
    public void Run_exits_cleanly_on_end_of_stdin()
    {
        using var tmp = new TempFolder();
        var fake = new FakeOpenVr();
        var events = new List<VrEvent>();
        var code = VrWorker.Run(fake, Path.Combine(tmp.Path, "marker"), new StringReader(""), events.Add, clock: () => 0.0);
        Assert.Equal(0, code);
        Assert.IsType<VrEvent.Hello>(events[0]);
        Assert.Equal(1, fake.ShutdownCalls);
    }
}
