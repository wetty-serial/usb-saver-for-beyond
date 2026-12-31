using UsbSaverForBeyond;

namespace UsbSaverForBeyond.Tests;

public sealed class VrProtocolTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("[1, 2]")]
    [InlineData("\"hello\"")]
    [InlineData("{\"no_ev\": true}")]
    [InlineData("{\"ev\": 123}")]
    [InlineData("{\"ev\": \"face\", \"on\": false}")]
    public void Malformed_event_lines_are_ignored(string line)
    {
        Assert.False(VrProtocol.TryParseEvent(line, out var ev));
        Assert.Null(ev);
    }

    [Fact]
    public void Accepts_an_event_object()
    {
        Assert.True(VrProtocol.TryParseEvent("{\"ev\": \"hello\", \"hmd_serial\": null, \"sranipatch\": false}\r\n", out var ev));
        Assert.Equal(new VrEvent.Hello(null, false), ev);
    }

    [Fact]
    public void Events_survive_a_round_trip()
    {
        VrEvent[] events =
        [
            new VrEvent.Hello("LHR-テスト", true),
            new VrEvent.Hello(null, false),
            new VrEvent.Stats(null, true),
            new VrEvent.Stats(5.5, false),
            new VrEvent.Stats(null, null),
            new VrEvent.Visible(true),
            new VrEvent.Visible(false),
            new VrEvent.Laser(LaserKind.Move, 3.5, 2.25),
            new VrEvent.Laser(LaserKind.Down, 1, 0),
            new VrEvent.Laser(LaserKind.Up, 4, 3),
            new VrEvent.Laser(LaserKind.Leave, 0, 0),
            new VrEvent.Quit(),
            new VrEvent.Gone(),
        ];
        foreach (var ev in events)
        {
            var line = VrProtocol.Encode(ev);
            Assert.DoesNotContain("\n", line);
            Assert.True(VrProtocol.TryParseEvent(line, out var parsed), line);
            Assert.Equal(ev, parsed);
        }
    }

    [Fact]
    public void Events_are_compact_utf8_json()
    {
        Assert.Equal(
            """{"ev":"hello","hmd_serial":"LHR-テスト","sranipatch":true}""",
            VrProtocol.Encode(new VrEvent.Hello("LHR-テスト", true)));
        Assert.Equal("""{"ev":"mouse","type":"leave","x":3,"y":2.5}""",
            VrProtocol.Encode(new VrEvent.Laser(LaserKind.Leave, 3, 2.5)));
        Assert.Equal("""{"ev":"stats","frame_drop":null,"face_on":null}""",
            VrProtocol.Encode(new VrEvent.Stats(null, null)));
    }

    [Fact]
    public void Unknown_fields_in_an_event_are_ignored()
    {
        Assert.True(VrProtocol.TryParseEvent(
            """{"ev":"stats","frame_drop":null,"face_on":true,"devices":[{"kind":"hmd","serial":"LHR-FAKE"}]}""",
            out var ev));
        Assert.Equal(new VrEvent.Stats(null, true), ev);
    }

    [Theory]
    [InlineData("{\"ev\":\"hello\",\"hmd_serial\":5,\"sranipatch\":true}")]
    [InlineData("{\"ev\":\"hello\",\"hmd_serial\":null}")]
    [InlineData("{\"ev\":\"visible\",\"on\":1}")]
    [InlineData("{\"ev\":\"mouse\",\"type\":\"shoot\",\"x\":1,\"y\":2}")]
    [InlineData("{\"ev\":\"mouse\",\"type\":\"move\",\"x\":1}")]
    [InlineData("{\"ev\":\"stats\",\"frame_drop\":\"fast\",\"face_on\":true}")]
    public void Known_event_names_with_wrong_fields_are_ignored(string line)
    {
        Assert.False(VrProtocol.TryParseEvent(line, out _));
    }

    [Fact]
    public void Commands_survive_a_round_trip()
    {
        VrCommand[] commands =
        [
            new VrCommand.Face(false),
            new VrCommand.Face(true),
            new VrCommand.Frame("UsbSaverForBeyondFrame-abc", 4, 3, 1),
            new VrCommand.Icon(@"C:\App Data\テスト\icon.png"),
            new VrCommand.Quit(),
        ];
        foreach (var command in commands)
        {
            var line = VrProtocol.Encode(command);
            Assert.DoesNotContain("\n", line);
            Assert.True(VrProtocol.TryParseCommand(line, out var parsed));
            Assert.Equal(command, parsed);
        }
    }

    [Fact]
    public void Frame_commands_carry_the_slot_and_a_path_keeps_its_backslashes()
    {
        Assert.Equal("""{"cmd":"frame","name":"f","width":4,"height":3,"slot":1}""",
            VrProtocol.Encode(new VrCommand.Frame("f", 4, 3, 1)));
        Assert.True(VrProtocol.TryParseCommand("""{"cmd":"icon","path":"C:\\UsbSaverForBeyond\\icon.png"}""", out var icon));
        Assert.Equal(new VrCommand.Icon(@"C:\UsbSaverForBeyond\icon.png"), icon);
    }

    [Fact]
    public void Malformed_command_lines_are_rejected_or_kept_for_a_specific_warning()
    {
        Assert.False(VrProtocol.TryParseCommand("", out _));
        Assert.False(VrProtocol.TryParseCommand("not json", out _));
        Assert.False(VrProtocol.TryParseCommand("[1]", out _));

        Assert.True(VrProtocol.TryParseCommand("""{"cmd":"no_such"}""", out var unknown));
        Assert.Equal(new VrCommand.Unknown("no_such"), unknown);

        Assert.True(VrProtocol.TryParseCommand("""{"no_cmd":true}""", out var nameless));
        Assert.Equal(new VrCommand.Unknown(null), nameless);

        Assert.True(VrProtocol.TryParseCommand("""{"cmd":"face","on":"no"}""", out var face));
        Assert.Equal(new VrCommand.Face(null), face);

        Assert.True(VrProtocol.TryParseCommand("""{"cmd":"frame","name":"f","width":4,"height":3,"slot":1,"extra":0}""",
            out var frame));
        Assert.Equal(new VrCommand.Frame("f", 4, 3, 1), frame);
    }
}
