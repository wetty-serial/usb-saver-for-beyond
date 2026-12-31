using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static UsbSaverForBeyond.Words;

namespace UsbSaverForBeyond;

/// <summary>The single screen. Exactly 1200 x 800 units; no XAML.</summary>
internal sealed class MainPage : Panel
{
    private static string Unknown => T("不明");
    private const double RightX = 24 + Theme.LeftWidth + 24;
    private const double RightWidth = Theme.WindowWidth - RightX - 24;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly IEngine _engine;
    private readonly Action _save;
    private readonly List<Action> _bindings = [];
    private readonly Dictionary<string, TextLabel> _values = [];
    private readonly TextLabel[] _fanTags = new TextLabel[2];
    private readonly Dictionary<string, Slider> _sliders = [];
    private readonly List<Slider> _allSliders = [];
    private readonly List<Check> _allChecks = [];
    private readonly List<Segments> _allSegments = [];
    private readonly Dictionary<Camera, (TextLabel Reason, TextLabel State)> _tags = [];
    private readonly Dictionary<Camera, Segments> _modes = [];
    private readonly Dictionary<Camera, Button> _setups = [];
    private readonly Dictionary<string, (TextLabel State, Button Button, string Action)> _registrations = [];
    private readonly List<FrameworkElement> _manualWidgets = [], _boostWidgets = [], _forecastWidgets = [],
        _aloneWidgets = [], _tempWidgets = [], _lossWidgets = [], _dropWidgets = [];
    private readonly Column _left;
    private readonly Column _right;
    private readonly TempChart _chart;
    private readonly CameraPicker _picker;
    private readonly DispatcherTimer _confirmTimer;
    private Button _reset = null!;
    private Card _update = null!;
    private TextLabel _updateState = null!;
    private Button _updateButton = null!;
    private Func<Task>? _install;
    private Pages _pages = null!;
    private AppState? _state;
    private bool _confirming;

    public MainPage(IEngine engine, Action save)
    {
        _engine = engine;
        _save = save;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        _chart = new TempChart();
        _picker = new CameraPicker();
        _left = BuildLeft();
        _right = BuildRight();
        _confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _confirmTimer.Tick += (_, _) => ResetConfirmTimeout();
        Children.Add(_left);
        Children.Add(_right);
        RefreshControls();
    }

    internal IReadOnlyDictionary<string, TextLabel> Values => _values;
    internal IReadOnlyList<TextLabel> FanTags => _fanTags;
    internal TempChart Chart => _chart;
    internal IReadOnlyDictionary<string, Slider> Sliders => _sliders;
    internal IReadOnlyList<Slider> AllSliders => _allSliders;
    internal IReadOnlyList<Check> Checks => _allChecks;
    internal IReadOnlyList<Segments> AllSegments => _allSegments;
    internal IReadOnlyDictionary<Camera, (TextLabel Reason, TextLabel State)> Tags => _tags;
    internal IReadOnlyDictionary<Camera, Segments> Modes => _modes;
    internal IReadOnlyDictionary<Camera, Button> Setups => _setups;
    internal CameraPicker Picker => _picker;
    internal IReadOnlyDictionary<string, (TextLabel State, Button Button, string Action)> Registrations => _registrations;
    internal Button ResetButton => _reset;
    internal Pages Pages => _pages;

    /// <summary>Ticks the engine and shows the new state; now is monotonic seconds.</summary>
    internal void Refresh(double now) => Show(_engine.Tick(now));

    /// <summary>Only shows a state that the engine has already produced.</summary>
    internal void Show(AppState state)
    {
        _state = state;
        var s = state.Snapshot;
        var d = state.Decision;
        _values["temp"].Text = Number(s.BoardTemp, "℃", 1);
        var over = s.ForecastTemp is { } forecast && forecast >= _engine.Settings.TempLimitC;
        _values["forecast"].Text = s.ForecastTemp is { } f ? T("5分後 ", "In 5 min ") + f.ToString("F0", Inv) + "℃" : "";
        _values["forecast"].Over = over;
        _chart.Show(state.Temps, s.ForecastTemp, _engine.Settings.TempLimitC);
        _values["loss"].Text = Number(s.ImuLoss, "%", 1);
        _values["drop"].Text = Number(s.FrameDrop, "%", 0);
        _values["cause"].Text = DropCauseText(d.DropCause);
        string reason, fan;
        if (!state.SteamVrRunning)
        {
            reason = "";
            fan = T("待機中");
        }
        else if (state.FanOverridden is { } overridden)
        {
            reason = T("他アプリ");
            fan = $"{overridden}%";
        }
        else
        {
            reason = FanReasonText(d.FanReason);
            fan = $"{d.FanPercent}%";
        }
        _fanTags[0].Text = reason;
        _fanTags[0].Visibility = reason.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _fanTags[1].Text = fan;
        string others, mic;
        if (!s.VrchatRunning)
        {
            others = "—";
            mic = "—";
        }
        else
        {
            others = s.Loading ? T("移動中") : Number(s.Others, T("人", ""), 0);
            mic = s.Afk == true ? T("離席") : s.Muted switch { true => T("ミュート"), false => T("オン"), _ => Unknown };
        }
        _values["others"].Text = others;
        _values["mic"].Text = mic;

        ShowCamera(Camera.Face, d.Face, state.Face);
        ShowCamera(Camera.Eye, d.Eye, state.Eye);
        ShowRegistration("usb", state.Usb);
        ShowRegistration("eye", state.EyeRegistration);
        FillPicker(state);
    }

    /// <summary>Lays out and renders the page even when it has never been in a shown window.</summary>
    internal void PrepareLayout()
    {
        InvalidateMeasure();
        Measure(new Size(Theme.WindowWidth, Theme.WindowHeight));
        Arrange(new Rect(0, 0, Theme.WindowWidth, Theme.WindowHeight));
        UpdateLayout();
    }

    protected override void OnRender(DrawingContext dc) =>
        dc.DrawRectangle(Theme.Brush(Theme.Background), null, new Rect(0, 0, RenderSize.Width, RenderSize.Height));

    protected override Size MeasureOverride(Size availableSize)
    {
        _left.Measure(new Size(Theme.LeftWidth, Theme.WindowHeight - 32));
        _right.Measure(new Size(RightWidth, Theme.WindowHeight - 32));
        return new Size(Theme.WindowWidth, Theme.WindowHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _left.Arrange(new Rect(24, 16, Theme.LeftWidth, Theme.WindowHeight - 32));
        _right.Arrange(new Rect(RightX, 16, RightWidth, Theme.WindowHeight - 32));
        return new Size(Theme.WindowWidth, Theme.WindowHeight);
    }

    // --- layout ---

    private Column BuildLeft()
    {
        var column = new Column { Spacing = 12 };

        // Board temperature and readouts
        {
            var rows = new Column { Spacing = Theme.Gap };
            _values["loss"] = new TextLabel(Unknown, LabelStyle.Value) { Align = HAlign.Right };
            _values["others"] = new TextLabel(Unknown, LabelStyle.Value) { Align = HAlign.Right };
            _values["drop"] = new TextLabel(Unknown, LabelStyle.Value) { Align = HAlign.Right };
            _values["mic"] = new TextLabel(Unknown, LabelStyle.Value) { Align = HAlign.Right };
            _values["cause"] = new TextLabel(Unknown, LabelStyle.Value) { Align = HAlign.Right };
            _values["temp"] = new TextLabel(Unknown, LabelStyle.Figure);
            _values["forecast"] = new TextLabel("", LabelStyle.Muted);
            var titleRow = new Row();
            titleRow.Children.Add(new TextLabel(T("基板温度"), LabelStyle.Title));
            titleRow.Children.Add(new Spacer(true));
            titleRow.Children.Add(_values["forecast"]);
            titleRow.Children.Add(_values["temp"]);
            rows.Children.Add(titleRow);
            rows.Children.Add(_chart);
            rows.Children.Add(new Spacer(false, 8));
            rows.Children.Add(BuildReadouts());
            column.Children.Add(new Card(rows));
        }

        // Fan
        {
            var rows = new Column { Spacing = Theme.Gap };
            _fanTags[0] = new TextLabel("", LabelStyle.Tag) { Height = 32 };
            _fanTags[1] = new TextLabel("", LabelStyle.Tag) { Height = 32 };
            var titleRow = new Row();
            titleRow.Children.Add(new TextLabel(T("ファン"), LabelStyle.Title));
            titleRow.Children.Add(new Spacer(true));
            titleRow.Children.Add(_fanTags[0]);
            titleRow.Children.Add(_fanTags[1]);
            rows.Children.Add(titleRow);
            var modes = new Segments(T("自動"), T("手動"));
            _allSegments.Add(modes);
            Bind(() => modes.SelectedIndex = _engine.Settings.FanMode == FanMode.Manual ? 1 : 0);
            modes.Chosen += i =>
            {
                _engine.Settings.FanMode = i == 1 ? FanMode.Manual : FanMode.Auto;
                OnSettingChanged();
            };
            rows.Children.Add(modes);
            var head = new TextLabel(T("手動"));
            var (slider, value) = SliderRow(rows, "fan_manual", "%", head, Math.Max(56, Theme.Px(head.Text)), nameof(Settings.FanManual), 5,
                s => s.FanManual, (s, v) => s.FanManual = v);
            _manualWidgets.AddRange([head, slider, value]);
            column.Children.Add(new Card(rows));
        }

        column.Children.Add(BuildCameraCard(Camera.Face, T("フェイスカメラ"), T("登録（PC で管理者の許可）"),
            on => _engine.RegisterUsb(on)));
        column.Children.Add(BuildCameraCard(Camera.Eye, T("アイカメラ"), T("登録（視線 約10秒停止）"),
            on => _engine.RegisterEye(on)));

        column.Children.Add(new Spacer(true));
        column.Children.Add(new TextLabel($"USB Saver for Beyond {AppVersion()}", LabelStyle.Muted));
        return column;
    }

    private Readouts BuildReadouts()
    {
        var grid = new Readouts();
        grid.Add(new TextLabel(T("トラッキング欠け")), 0, 0);
        grid.Add(_values["loss"], 0, 1, right: true);
        grid.Add(new TextLabel(T("他の人")), 0, 3);
        grid.Add(_values["others"], 0, 4, right: true);
        grid.Add(new TextLabel(T("フレーム落ち")), 1, 0);
        grid.Add(_values["drop"], 1, 1, right: true);
        grid.Add(new TextLabel(T("マイク")), 1, 3);
        grid.Add(_values["mic"], 1, 4, right: true);
        grid.Add(new TextLabel(T("フレーム落ちの原因")), 2, 0, span: 2);
        grid.Add(_values["cause"], 2, 2, span: 3, right: true);
        return grid;
    }

    private Card BuildCameraCard(Camera camera, string title, string action, Action<bool> register)
    {
        var rows = new Column { Spacing = Theme.Gap };
        var reason = new TextLabel("", LabelStyle.Tag) { Height = 32, Visibility = Visibility.Collapsed };
        var state = new TextLabel("", LabelStyle.Tag) { Height = 32 };
        _tags[camera] = (reason, state);
        var titleRow = new Row();
        titleRow.Children.Add(new TextLabel(title, LabelStyle.Title));
        titleRow.Children.Add(new Spacer(true));
        titleRow.Children.Add(reason);
        titleRow.Children.Add(state);
        rows.Children.Add(titleRow);
        var modes = new Segments(T("自動"), T("入", "On"), T("切", "Off"));
        _allSegments.Add(modes);
        _modes[camera] = modes;
        Bind(() => modes.SelectedIndex = ModeIndex(_engine.Settings.ModeOf(camera)));
        modes.Chosen += i => SetMode(camera, i);
        rows.Children.Add(modes);
        var setup = new Button(action) { Visibility = Visibility.Collapsed };
        setup.Clicked += () => register(setup.Text != T("解除"));
        _setups[camera] = setup;
        rows.Children.Add(setup);
        return new Card(rows);
    }

    private Column BuildRight()
    {
        var column = new Column { Spacing = 12 };
        _pages = new Pages(BuildAutomaticPage(), BuildAppPage());
        var tabs = new Segments(true, T("自動制御"), T("アプリ設定"));
        _allSegments.Add(tabs);
        tabs.Chosen += i => _pages.CurrentIndex = tabs.SelectedIndex = i;
        column.Children.Add(tabs);
        column.Children.Add(_pages);
        return column;
    }

    private Column BuildAutomaticPage()
    {
        var page = new Column { Spacing = 12 };

        // Fan conditions
        {
            var rows = new Column { Spacing = Theme.Gap };
            var title = new Row();
            title.Children.Add(new TextLabel(T("ファン条件"), LabelStyle.Title));
            rows.Children.Add(title);
            SliderRow(rows, "fan_normal", "%", new TextLabel(T("通常")), Theme.LabelWidth, nameof(Settings.FanNormal), 5,
                s => s.FanNormal, (s, v) => s.FanNormal = v);
            var forecastCheck = AddCheck(T("高温予測"), s => s.FanForecastEnabled, (s, v) => s.FanForecastEnabled = v);
            var (forecastSlider, forecastValue) = SliderRow(rows, "fan_forecast", "%", forecastCheck, Theme.LabelWidth,
                nameof(Settings.FanForecast), 5, s => s.FanForecast, (s, v) => s.FanForecast = v);
            _forecastWidgets.AddRange([forecastSlider, forecastValue]);
            var boostHead = new TextLabel(T("マイク不使用"));
            var (boostSlider, boostValue) = SliderRow(rows, "fan_boost", "%", boostHead, Theme.LabelWidth,
                nameof(Settings.FanBoost), 5, s => s.FanBoost, (s, v) => s.FanBoost = v);
            _boostWidgets.AddRange([boostHead, boostSlider, boostValue]);
            var mute = AddCheck(T("ミュート"), s => s.FanMuteEnabled, (s, v) => s.FanMuteEnabled = v);
            var moving = AddCheck(T("移動中"), s => s.FanMovingEnabled, (s, v) => s.FanMovingEnabled = v);
            var afk = AddCheck(T("離席"), s => s.FanAfkEnabled, (s, v) => s.FanAfkEnabled = v);
            var closed = AddCheck(T("VRChat 停止中"), s => s.FanClosedEnabled, (s, v) => s.FanClosedEnabled = v);
            var checksRow = new Row { Margin = new Thickness(24, 0, 0, 0) };
            checksRow.Children.Add(mute);
            checksRow.Children.Add(new Spacer(true));
            checksRow.Children.Add(moving);
            checksRow.Children.Add(new Spacer(true));
            checksRow.Children.Add(afk);
            checksRow.Children.Add(new Spacer(true));
            checksRow.Children.Add(closed);
            rows.Children.Add(checksRow);
            page.Children.Add(new Card(rows));
        }

        // Alone
        {
            var rows = new Column { Spacing = Theme.Gap };
            rows.Children.Add(TitleWithTargets(T("無人"), s => s.AloneFace, (s, v) => s.AloneFace = v,
                s => s.AloneEye, (s, v) => s.AloneEye = v));
            SliderRow(rows, "alone_delay_s", T("秒", " s"), new TextLabel(T("判定時間")), Theme.LabelWidth, nameof(Settings.AloneDelayS),
                10, s => s.AloneDelayS, (s, v) => s.AloneDelayS = v);
            var aloneCheck = AddCheck(T("ファン強化"), s => s.FanAloneEnabled, (s, v) => s.FanAloneEnabled = v);
            var (aloneSlider, aloneValue) = SliderRow(rows, "fan_alone", "%", aloneCheck, Theme.LabelWidth,
                nameof(Settings.FanAlone), 5, s => s.FanAlone, (s, v) => s.FanAlone = v);
            _aloneWidgets.AddRange([aloneSlider, aloneValue]);
            page.Children.Add(new Card(rows));
        }

        // Overload
        {
            var rows = new Column { Spacing = Theme.Gap };
            rows.Children.Add(TitleWithTargets(T("過負荷"), s => s.ProtectFace, (s, v) => s.ProtectFace = v,
                s => s.ProtectEye, (s, v) => s.ProtectEye = v));
            var tempCheck = AddCheck(T("基板温度"), s => s.TempEnabled, (s, v) => s.TempEnabled = v);
            var (tempSlider, tempValue) = SliderRow(rows, "temp_limit_c", "℃", tempCheck, Theme.LabelWidth,
                nameof(Settings.TempLimitC), 1, s => s.TempLimitC, (s, v) => s.TempLimitC = v);
            _tempWidgets.AddRange([tempSlider, tempValue]);
            var lossCheck = AddCheck(T("トラッキング欠け"), s => s.LossEnabled, (s, v) => s.LossEnabled = v);
            var (lossSlider, lossValue) = SliderRow(rows, "loss_limit", "%", lossCheck, Theme.LabelWidth,
                nameof(Settings.LossLimit), 0.5, s => s.LossLimit, (s, v) => s.LossLimit = v);
            _lossWidgets.AddRange([lossSlider, lossValue]);
            var dropCheck = AddCheck(T("フレーム落ち"), s => s.DropEnabled, (s, v) => s.DropEnabled = v);
            var (dropSlider, dropValue) = SliderRow(rows, "drop_limit", "%", dropCheck, Theme.LabelWidth,
                nameof(Settings.DropLimit), 5, s => s.DropLimit, (s, v) => s.DropLimit = v);
            _dropWidgets.AddRange([dropSlider, dropValue]);
            SliderRow(rows, "protect_wait_min", T("分", " min"), new TextLabel(T("最短停止時間")), Theme.LabelWidth,
                nameof(Settings.ProtectWaitMin), 1, s => s.ProtectWaitMin, (s, v) => s.ProtectWaitMin = v);
            page.Children.Add(new Card(rows));
        }

        page.Children.Add(new Spacer(true));
        return page;
    }

    private Column BuildAppPage()
    {
        var page = new Column { Spacing = 12 };

        // Startup
        {
            var rows = new Column { Spacing = Theme.Gap };
            var title = new Row();
            title.Children.Add(new TextLabel(T("起動"), LabelStyle.Title));
            rows.Children.Add(title);
            rows.Children.Add(AddCheck(T("SteamVR 連動起動"), s => s.SteamVrAutostart, (s, v) => s.SteamVrAutostart = v,
                autostart: true));
            rows.Children.Add(AddCheck(T("タスクトレイ内起動"), s => s.StartInTray, (s, v) => s.StartInTray = v));
            page.Children.Add(new Card(rows));
        }

        // Cameras
        {
            var rows = new Column { Spacing = Theme.Gap };
            var title = new Row();
            title.Children.Add(new TextLabel(T("カメラ"), LabelStyle.Title));
            rows.Children.Add(title);
            Bind(() => _picker.SelectedIndex = Math.Max(0, _picker.IndexOf(_engine.Settings.FaceCamera)));
            _picker.Activated += i =>
            {
                if (i < 0 || i >= _picker.Items.Count) return;
                _engine.Settings.FaceCamera = _picker.Items[i].Id;
                OnSettingChanged();
            };
            var pickerRow = new Row();
            pickerRow.Children.Add(Head(T("フェイスカメラ")));
            pickerRow.Children.Add(_picker);
            rows.Children.Add(pickerRow);
            _registrations["usb"] = AddRegistration(rows, T("フェイスカメラ連携"), T("登録（PC で管理者の許可）"),
                on => _engine.RegisterUsb(on));
            _registrations["eye"] = AddRegistration(rows, T("アイカメラ連携"), T("登録（視線 約10秒停止）"),
                on => _engine.RegisterEye(on));
            page.Children.Add(new Card(rows));
        }

        // Update, only while there is one
        {
            var rows = new Column { Spacing = Theme.Gap };
            _updateState = new TextLabel("", LabelStyle.Tag) { Height = 32 };
            _updateButton = new Button(T("更新")) { Width = 120 };
            _updateButton.Clicked += UpdatePressed;
            var row = new Row();
            row.Children.Add(new TextLabel(T("新バージョン"), LabelStyle.Title));
            row.Children.Add(_updateState);
            row.Children.Add(new Spacer(true));
            row.Children.Add(_updateButton);
            rows.Children.Add(row);
            _update = new Card(rows) { Visibility = Visibility.Collapsed };
            page.Children.Add(_update);
        }

        // All settings
        {
            var rows = new Column { Spacing = Theme.Gap };
            _reset = new Button(T("初期化")) { Width = 120 };
            _reset.Clicked += ResetPressed;
            var row = new Row();
            row.Children.Add(new TextLabel(T("全設定"), LabelStyle.Title));
            row.Children.Add(new Spacer(true));
            row.Children.Add(_reset);
            rows.Children.Add(row);
            page.Children.Add(new Card(rows));
        }

        page.Children.Add(new Spacer(true));
        return page;
    }

    // --- controls bound to a setting ---

    private void Bind(Action show)
    {
        show();
        _bindings.Add(show);
    }

    private Check AddCheck(string text, Func<Settings, bool> get, Action<Settings, bool> set, bool autostart = false)
    {
        var check = new Check(text);
        _allChecks.Add(check);
        Bind(() => check.Checked = get(_engine.Settings));
        check.Changed += on =>
        {
            set(_engine.Settings, on);
            if (autostart) _engine.ApplyAutostart();
            OnSettingChanged();
        };
        return check;
    }

    private (Slider Slider, TextLabel Value) SliderRow(Column rows, string name, string unit, FrameworkElement head,
        double headWidth, string rangeKey, double step, Func<Settings, double> get, Action<Settings, double> set)
    {
        var range = Settings.Ranges[rangeKey];
        var slider = new Slider((int)Math.Round(range.Low / step, MidpointRounding.ToEven),
            (int)Math.Round(range.High / step, MidpointRounding.ToEven));
        _sliders[name] = slider;
        _allSliders.Add(slider);
        var value = new TextLabel("", LabelStyle.Value) { Width = 72, Align = HAlign.Right };
        slider.ValueChanged += v => value.Text = (v * step).ToString("G", Inv) + unit;
        slider.Committed += v =>
        {
            set(_engine.Settings, v * step);
            OnSettingChanged();
        };
        head.Width = headWidth;
        if (head is TextLabel label) label.Height = Theme.Row;
        AutomationProperties.SetName(slider, head is Check check ? check.Text : head is TextLabel text ? text.Text : "");
        Bind(() => slider.Value = (int)Math.Round(get(_engine.Settings) / step, MidpointRounding.ToEven));
        value.Text = (slider.Value * step).ToString("G", Inv) + unit;
        var row = new Row();
        row.Children.Add(head);
        row.Children.Add(slider);
        row.Children.Add(value);
        rows.Children.Add(row);
        return (slider, value);
    }

    private Row TitleWithTargets(string title, Func<Settings, bool> getFace, Action<Settings, bool> setFace,
        Func<Settings, bool> getEye, Action<Settings, bool> setEye)
    {
        var row = new Row { Spacing = 16 };
        row.Children.Add(new TextLabel(title, LabelStyle.Title));
        row.Children.Add(new Spacer(true));
        row.Children.Add(new TextLabel(T("カメラ停止")));
        row.Children.Add(AddCheck(T("フェイス"), getFace, setFace));
        row.Children.Add(AddCheck(T("アイ"), getEye, setEye));
        return row;
    }

    private static TextLabel Head(string text) => new(text) { Width = Theme.LabelWidth, Height = Theme.Row };

    private (TextLabel State, Button Button, string Action) AddRegistration(Column rows, string title, string action,
        Action<bool> register)
    {
        var state = new TextLabel("", LabelStyle.Tag) { Height = 32 };
        var button = new Button(action);
        button.Clicked += () => register(button.Text != T("解除"));
        var row = new Row();
        row.Children.Add(Head(title));
        row.Children.Add(state);
        row.Children.Add(new Spacer(true));
        row.Children.Add(button);
        rows.Children.Add(row);
        return (state, button, action);
    }

    private void SetMode(Camera camera, int index)
    {
        var mode = index switch { 1 => Mode.On, 2 => Mode.Off, _ => Mode.Auto };
        if (camera == Camera.Face) _engine.Settings.FaceMode = mode;
        else _engine.Settings.EyeMode = mode;
        OnSettingChanged();
    }

    private static int ModeIndex(Mode mode) => mode switch { Mode.On => 1, Mode.Off => 2, _ => 0 };

    private void OnSettingChanged()
    {
        RefreshControls();
        if (_state is not null) Show(_state);
        _save();
    }

    private void RefreshControls()
    {
        foreach (var show in _bindings) show();
        var s = _engine.Settings;
        var manual = s.FanMode == FanMode.Manual;
        foreach (var widget in _manualWidgets) widget.IsEnabled = manual;
        var boost = s.FanMuteEnabled || s.FanMovingEnabled || s.FanAfkEnabled || s.FanClosedEnabled;
        foreach (var widget in _boostWidgets) widget.IsEnabled = boost;
        foreach (var widget in _forecastWidgets) widget.IsEnabled = s.FanForecastEnabled;
        foreach (var widget in _aloneWidgets) widget.IsEnabled = s.FanAloneEnabled;
        foreach (var widget in _tempWidgets) widget.IsEnabled = s.TempEnabled;
        foreach (var widget in _lossWidgets) widget.IsEnabled = s.LossEnabled;
        foreach (var widget in _dropWidgets) widget.IsEnabled = s.DropEnabled;
    }

    /// <summary>install returns only when it failed: a successful one ends the app.</summary>
    internal void ShowUpdate(string version, Func<Task> install)
    {
        _install = install;
        _updateState.Text = version;
        _update.Visibility = Visibility.Visible;
    }

    private async void UpdatePressed()
    {
        _updateButton.IsEnabled = false;
        _updateButton.Text = T("処理中");
        await _install!();
        _updateButton.Text = T("再試行");
        _updateButton.IsEnabled = true;
    }

    private void ResetPressed()
    {
        if (!_confirming)
        {
            _confirming = true;
            ShowReset(T("確定"), ButtonKind.Danger);
            _confirmTimer.Stop();
            _confirmTimer.Start();
            return;
        }
        _confirming = false;
        _confirmTimer.Stop();
        ShowReset(T("初期化"), ButtonKind.Normal);
        var autostart = _engine.Settings.SteamVrAutostart;
        _engine.Settings.Reset();
        RefreshControls();
        if (_engine.Settings.SteamVrAutostart != autostart) _engine.ApplyAutostart();
        if (_state is not null) Show(_state);
        _save();
    }

    internal bool ResetConfirming => _confirming;

    internal void ResetConfirmTimeout()
    {
        _confirmTimer.Stop();
        if (!_confirming) return;
        _confirming = false;
        ShowReset(T("初期化"), ButtonKind.Normal);
    }

    private void ShowReset(string text, ButtonKind kind)
    {
        _reset.Text = text;
        _reset.Kind = kind;
    }

    // --- display ---

    private void ShowCamera(Camera camera, CameraDecision decision, CameraState state)
    {
        var (text, kind) = CameraStateText(state);
        var (reason, tag) = _tags[camera];
        var reasonText = ReasonText(decision.Reason);
        reason.Text = reasonText;
        reason.Visibility = reasonText.Length > 0 && state is not (CameraState.Missing or CameraState.Unregistered)
            ? Visibility.Visible
            : Visibility.Collapsed;
        tag.Text = text;
        tag.TagKind = kind;
        _modes[camera].Visibility = state == CameraState.Unregistered ? Visibility.Collapsed : Visibility.Visible;
        _setups[camera].Visibility = state == CameraState.Unregistered ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowRegistration(string key, Registration state)
    {
        var (tag, button, action) = _registrations[key];
        tag.Text = state switch
        {
            Registration.Unused => T("不要"),
            Registration.On => T("登録済"),
            Registration.Pending => T("処理中"),
            _ => T("未登録"),
        };
        tag.TagKind = TagKind.None;
        button.Text = state == Registration.Unregistered ? action : T("解除");
        button.Visibility = state == Registration.Unused ? Visibility.Collapsed : Visibility.Visible;
        button.IsEnabled = state is Registration.Unregistered or Registration.On;
    }

    private void FillPicker(AppState state)
    {
        var chosen = _engine.Settings.FaceCamera;
        var items = new List<(string Name, string Id)>();
        foreach (var camera in state.Cameras)
            if (camera.UsbId != UsbIds.Eye) items.Add((camera.Name, camera.UsbId));
        if (!items.Any(i => i.Id == chosen)) items.Add((T("未接続"), chosen));
        var selected = items.FindIndex(i => i.Id == chosen);
        _picker.SetItems(items, selected < 0 ? 0 : selected);
    }

    private static (string Text, TagKind Kind) CameraStateText(CameraState state) => state switch
    {
        CameraState.On => (T("入", "On"), TagKind.On),
        CameraState.Off => (T("切", "Off"), TagKind.Off),
        CameraState.Pending => (T("切替中"), TagKind.None),
        CameraState.Error => (T("操作不可"), TagKind.Off),
        CameraState.Missing => (T("未接続"), TagKind.None),
        CameraState.Unregistered => (T("未登録"), TagKind.None),
        _ => ("", TagKind.None),
    };

    private static string ReasonText(Reason reason) => reason switch
    {
        Reason.Alone => T("無人"),
        Reason.Manual => T("手動"),
        Reason.Temperature => T("高温"),
        Reason.ImuLoss => T("欠け"),
        Reason.FrameDrop => T("フレーム落ち"),
        Reason.Trial => T("原因判定"),
        _ => "",
    };

    private static string FanReasonText(FanReason reason) => reason switch
    {
        FanReason.Normal => T("通常"),
        FanReason.MicUnused => T("マイク不使用"),
        FanReason.Forecast => T("高温予測"),
        FanReason.Alone => T("無人"),
        FanReason.Manual => T("手動"),
        _ => "",
    };

    private static string DropCauseText(DropCause cause) => cause switch
    {
        DropCause.Testing => T("判定中"),
        DropCause.Suspected => T("カメラの疑い"),
        DropCause.Camera => T("カメラ"),
        DropCause.Other => T("カメラ以外"),
        _ => "—",
    };

    private static string Number(double? value, string unit, int digits) =>
        value is null ? Unknown : value.Value.ToString("F" + digits, Inv) + unit;

    private static string AppVersion()
    {
        var assembly = typeof(MainPage).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            var plus = info.IndexOf('+');
            return plus >= 0 ? info[..plus] : info;
        }
        return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }
}
