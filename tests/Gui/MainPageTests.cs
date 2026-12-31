using System.IO;
using System.Windows;
using System.Windows.Input;

namespace UsbSaverForBeyond.Tests;

public sealed class MainPageTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"bc-gui-{Guid.NewGuid():N}.json");

    [StaFact]
    public void Changes_survive_a_restart()
    {
        var path = TempFile();
        try
        {
            var engine = new FakeEngine();
            var page = Gui.NewPage(engine, () => engine.Settings.Save(path));
            page.PrepareLayout();
            Gui.Click(Gui.Check(page, "ミュート"));
            Gui.Click(Gui.Check(page, "ファン強化"));
            Gui.ClickSegment(page.Modes[Camera.Face], 2);
            page.PrepareLayout();
            Gui.Click(Gui.Check(page, "フェイス"));
            var slider = page.Sliders["fan_normal"];
            Gui.Click(slider, 0, 22);

            var settings = Settings.Load(path);
            Assert.Equal((false, false, 40), (settings.FanMuteEnabled, settings.FanAloneEnabled, settings.FanNormal));
            Assert.Equal((Mode.Off, Mode.Auto), (settings.FaceMode, settings.EyeMode));
            Assert.Equal((false, true), (settings.AloneFace, settings.AloneEye));
            Assert.Equivalent(engine.Settings, settings, strict: true);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [StaFact]
    public void State_is_shown()
    {
        var page = Gui.NewPage(new FakeEngine());
        var state = new AppState(
            new Snapshot { VrchatRunning = true, Muted = true, Others = 0, BoardTemp = 73.14 },
            new Decision(100, FanReason.Alone, new CameraDecision(false, Reason.Alone),
                new CameraDecision(true, Reason.Normal), DropCause.Unknown),
            true, [States.Face, States.Bigeye], CameraState.Off, CameraState.On, null, [], Registration.Unused,
            Registration.Unregistered);
        page.Show(state);

        Assert.Equal(["73.1℃", "不明", "0人", "ミュート"],
            new[] { page.Values["temp"].Text, page.Values["loss"].Text, page.Values["others"].Text, page.Values["mic"].Text });
        Assert.Equal(["無人", "100%"], page.FanTags.Select(t => t.Text));
        Assert.Equal(Visibility.Visible, page.FanTags[0].Visibility);
        Assert.Equal(("無人", "切"), (page.Tags[Camera.Face].Reason.Text, page.Tags[Camera.Face].State.Text));
        Assert.Equal((Visibility.Visible, TagKind.Off),
            (page.Tags[Camera.Face].Reason.Visibility, page.Tags[Camera.Face].State.TagKind));
        Assert.Equal(("", "入"), (page.Tags[Camera.Eye].Reason.Text, page.Tags[Camera.Eye].State.Text));
        Assert.Equal((Visibility.Collapsed, TagKind.On),
            (page.Tags[Camera.Eye].Reason.Visibility, page.Tags[Camera.Eye].State.TagKind));
        Assert.Single(page.Picker.Items);
        Assert.Equal("HTC Multimedia Camera", page.Picker.Items[0].Name);
    }

    [StaFact]
    public void Missing_camera_and_stopped_apps()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Stopped());

        Assert.Equal("未接続", page.Tags[Camera.Face].State.Text);
        Assert.Equal(Visibility.Collapsed, page.Tags[Camera.Face].Reason.Visibility);
        Assert.Single(page.Picker.Items);
        Assert.Equal("未接続", page.Picker.Items[0].Name);
        Assert.False(page.Picker.IsEnabled);
        Assert.Equal("待機中", page.FanTags[1].Text);
        Assert.Equal(Visibility.Collapsed, page.FanTags[0].Visibility);
        Assert.Equal("—", page.Values["mic"].Text);
        Assert.Equal("—", page.Values["others"].Text);
        Assert.Equal("不明", page.Values["temp"].Text);
        Assert.Equal("", page.Values["forecast"].Text);
        Assert.Equal("—", page.Values["cause"].Text);
    }

    [StaFact]
    public void Fan_changed_by_hand_elsewhere()
    {
        var page = Gui.NewPage(new FakeEngine());
        page.Show(States.Stopped() with { SteamVrRunning = true, FanOverridden = 85 });

        Assert.Equal(["他アプリ", "85%"], page.FanTags.Select(t => t.Text));
    }

    [StaFact]
    public void Face_camera_can_be_registered_when_it_needs_the_usb_helper()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        var state = States.Stopped() with
        {
            Face = CameraState.Unregistered, Eye = CameraState.On, Usb = Registration.Unregistered,
        };
        page.Show(state);
        Assert.Equal(Visibility.Collapsed, page.Modes[Camera.Face].Visibility);
        Assert.Equal(Visibility.Visible, page.Setups[Camera.Face].Visibility);
        page.PrepareLayout();
        page.Setups[Camera.Face].Click();
        Assert.Equal([true], engine.RegisterUsbCalls);

        page.Show(state with { Face = CameraState.On, Usb = Registration.On });
        Assert.Equal(Visibility.Collapsed, page.Setups[Camera.Face].Visibility);
        Assert.Equal("解除", page.Registrations["usb"].Button.Text);
        page.PrepareLayout();
        page.Registrations["usb"].Button.Click();
        Assert.Equal([true, false], engine.RegisterUsbCalls);
        Assert.Equal(Visibility.Collapsed, page.Setups[Camera.Face].Visibility);

        page.Show(state with { Face = CameraState.On, Usb = Registration.Unused });
        Assert.Equal(Visibility.Collapsed, page.Registrations["usb"].Button.Visibility);
    }

    [StaFact]
    public void Eye_camera_is_registered_before_it_can_be_switched()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        var state = States.Stopped() with
        {
            Decision = new Decision(60, FanReason.Normal, new CameraDecision(true, Reason.Normal),
                new CameraDecision(false, Reason.Alone), DropCause.Unknown),
            SteamVrRunning = true, Face = CameraState.On, Eye = CameraState.Unregistered,
        };
        page.Show(state);
        Assert.Equal(Visibility.Collapsed, page.Modes[Camera.Eye].Visibility);
        Assert.Equal(Visibility.Visible, page.Setups[Camera.Eye].Visibility);
        Assert.Equal("未登録", page.Tags[Camera.Eye].State.Text);
        Assert.Equal(Visibility.Collapsed, page.Tags[Camera.Eye].Reason.Visibility);
        page.PrepareLayout();
        page.Setups[Camera.Eye].Click();
        Assert.Equal([true], engine.RegisterEyeCalls);

        page.Show(state with { Eye = CameraState.Off });
        Assert.Equal([true], engine.RegisterEyeCalls);
        Assert.Equal(Visibility.Collapsed, page.Setups[Camera.Eye].Visibility);
        Assert.Equal(Visibility.Visible, page.Modes[Camera.Eye].Visibility);
        Assert.Equal(["無人", "切"], new[] { page.Tags[Camera.Eye].Reason.Text, page.Tags[Camera.Eye].State.Text });
    }

    [StaFact]
    public void Manual_fan()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.PrepareLayout();
        var modes = page.AllSegments[0];
        var slider = page.Sliders["fan_manual"];
        Assert.False(slider.IsEnabled);

        slider.Press(new Point(slider.RenderSize.Width - 1, 22)); // a disabled control ignores the laser
        slider.Release(new Point(slider.RenderSize.Width - 1, 22));
        Assert.Equal(60, engine.Settings.FanManual);

        Gui.ClickSegment(modes, 1);
        Assert.True(slider.IsEnabled);
        Assert.Equal(FanMode.Manual, engine.Settings.FanMode);
        page.PrepareLayout();
        Gui.Click(slider, slider.RenderSize.Width - 1, 22);
        Assert.Equal(100, engine.Settings.FanManual);
    }

    [StaFact]
    public void Reset_needs_two_presses_and_restores_everything()
    {
        var path = TempFile();
        try
        {
            var engine = new FakeEngine();
            var page = Gui.NewPage(engine, () => engine.Settings.Save(path));
            page.PrepareLayout();
            Gui.ClickSegment(page.AllSegments[0], 1);
            Gui.Click(Gui.Check(page, "高温予測"));
            page.PrepareLayout();
            Gui.Click(Gui.Check(page, "フェイス"));
            engine.Settings.LossLimit = 1.0;
            engine.Settings.SteamVrAutostart = false;
            var autostartCalls = engine.ApplyAutostartCalls;

            page.PrepareLayout();
            page.ResetButton.Click();
            Assert.Equal(1.0, engine.Settings.LossLimit);
            Assert.Equal("確定", page.ResetButton.Text);
            Assert.Equal(ButtonKind.Danger, page.ResetButton.Kind);
            page.ResetButton.Click();
            Assert.Equivalent(new Settings(), engine.Settings, strict: true);
            Assert.Equal("初期化", page.ResetButton.Text);
            Assert.Equal(ButtonKind.Normal, page.ResetButton.Kind);
            Assert.Equivalent(new Settings(), Settings.Load(path), strict: true);
            Assert.Equal(autostartCalls + 1, engine.ApplyAutostartCalls);

            var fresh = Gui.NewPage(new FakeEngine());
            Assert.Equal(fresh.Checks.Select(c => c.Checked), page.Checks.Select(c => c.Checked));
            Assert.Equal(fresh.AllSliders.Select(s => (s.Value, s.IsEnabled)),
                page.AllSliders.Select(s => (s.Value, s.IsEnabled)));
            Assert.All(page.AllSegments, s => Assert.Equal(0, s.SelectedIndex));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [StaFact]
    public void Reset_confirm_expires_after_the_timeout()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.PrepareLayout();
        engine.Settings.FanNormal = 55;
        engine.Settings.LossLimit = 1.0;

        page.ResetButton.Click();
        Assert.Equal("確定", page.ResetButton.Text);
        Assert.True(page.ResetConfirming);
        page.ResetConfirmTimeout();
        Assert.Equal("初期化", page.ResetButton.Text);
        Assert.False(page.ResetConfirming);
        Assert.Equal(ButtonKind.Normal, page.ResetButton.Kind);
        Assert.Equal(55, engine.Settings.FanNormal);

        page.ResetButton.Click();
        Assert.Equal("確定", page.ResetButton.Text);
        Assert.True(page.ResetConfirming);
        Assert.Equal(55, engine.Settings.FanNormal);
        Assert.Equal(1.0, engine.Settings.LossLimit);
        page.ResetConfirmTimeout();
        Assert.False(page.ResetConfirming);
    }

    [StaFact]
    public void Camera_picker_shows_the_name_and_goes_to_the_next_one()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.Pages.CurrentIndex = 1;
        page.PrepareLayout();
        var picker = page.Picker;
        Assert.Equal(2, picker.Items.Count);
        Assert.True(picker.IsEnabled);
        Assert.Equal(("HTC Multimedia Camera", 0), (picker.Items[picker.SelectedIndex].Name, picker.SelectedIndex));

        Gui.Click(picker);
        Assert.Equal("1234:5678", engine.Settings.FaceCamera);
        Assert.Equal(("USB Camera", 1), (picker.Items[picker.SelectedIndex].Name, picker.SelectedIndex));
        page.PrepareLayout();
        Gui.Click(picker);
        Assert.Equal(UsbIds.ViveFacialTracker, engine.Settings.FaceCamera);
        Assert.Equal("HTC Multimedia Camera", picker.Items[picker.SelectedIndex].Name);

        page.Show(States.Talking() with { Cameras = [States.Face] });
        page.Pages.CurrentIndex = 1;
        page.PrepareLayout();
        Assert.False(picker.IsEnabled); // one item cannot be changed
        Assert.Single(picker.Items);
        Gui.Click(picker);
        Assert.Equal(UsbIds.ViveFacialTracker, engine.Settings.FaceCamera);

        page.Show(States.Talking() with { Cameras = [] });
        Assert.Single(picker.Items);
        Assert.Equal("未接続", picker.Items[0].Name);
        Assert.False(picker.IsEnabled);
    }

    [StaFact]
    public void Keyboard_space_and_arrows()
    {
        var engine = new FakeEngine();
        var page = Gui.NewPage(engine);
        page.Show(States.Talking());
        page.PrepareLayout();

        var mute = Gui.Check(page, "ミュート");
        Assert.True(mute.HandleKey(Key.Space, repeat: false));
        Assert.False(engine.Settings.FanMuteEnabled);
        Assert.False(mute.HandleKey(Key.Space, repeat: true));
        Assert.False(engine.Settings.FanMuteEnabled);

        var slider = page.Sliders["fan_normal"];
        Assert.True(slider.HandleKey(Key.Right, repeat: false));
        Assert.Equal(65, engine.Settings.FanNormal);
        Assert.True(slider.HandleKey(Key.Left, repeat: false));
        Assert.Equal(60, engine.Settings.FanNormal);
        Assert.False(slider.HandleKey(Key.A, repeat: false));

        var modes = page.Modes[Camera.Face];
        Assert.True(modes.HandleKey(Key.Right, repeat: false));
        Assert.Equal((Mode.On, 1), (engine.Settings.FaceMode, modes.SelectedIndex));
        modes.HandleKey(Key.Right, repeat: false);
        Assert.Equal(Mode.Off, engine.Settings.FaceMode);
        modes.HandleKey(Key.Right, repeat: false);
        Assert.Equal((Mode.Auto, 0), (engine.Settings.FaceMode, modes.SelectedIndex));

        page.PrepareLayout();
        Assert.True(page.ResetButton.HandleKey(Key.Space, repeat: false));
        Assert.Equal("確定", page.ResetButton.Text);
        page.ResetConfirmTimeout();
        Assert.True(page.ResetButton.HandleKey(Key.Space, repeat: false));
        Assert.Equal("確定", page.ResetButton.Text);
        page.ResetConfirmTimeout();
    }

    [StaFact]
    public void Refresh_ticks_the_engine_and_shows_the_state()
    {
        var engine = new FakeEngine { NextState = States.Talking() };
        var page = Gui.NewPage(engine);
        page.Refresh(123.5);
        Assert.Equal([123.5], engine.TickTimes);
        Assert.Equal("72.7℃", page.Values["temp"].Text);
        Assert.Equal(["高温予測", "80%"], page.FanTags.Select(t => t.Text));

        page.Show(States.Alone());
        Assert.Single(engine.TickTimes);
        Assert.Equal("57.2℃", page.Values["temp"].Text);
    }
}
