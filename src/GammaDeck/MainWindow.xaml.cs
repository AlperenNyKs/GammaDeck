using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using IOPath = System.IO.Path;

namespace GammaDeck;

public partial class MainWindow : Window
{
    private const int ResetHotkeyId = 1;
    private const int ProfileHotkeyBase = 100;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly GammaService _gamma;
    private readonly AppConfig _config;
    private readonly IntPtr _hwnd;
    private readonly Forms.NotifyIcon _tray;
    private readonly DispatcherTimer _reapplyTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DispatcherTimer _sharpTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    private readonly Dictionary<int, Action> _hotkeys = new();
    private readonly AutoProfileTracker _autoTracker = new();
    private readonly QuickPanel _quick;

    private sealed record AppliedEntry(ColorSettings Settings, ushort[] Ramp);
    private sealed record ProfileCardRef(Profile Profile, Border CardBorder, Border AccentBar, Ellipse ActiveDot, LutView Glyph);
    private sealed record SectionDotRef(Ellipse Dot, Func<bool> IsModified);

    /// <summary>Settings currently applied per display (device name). Re-applied by the timer.</summary>
    private readonly Dictionary<string, AppliedEntry> _applied = new();
    private readonly ushort[] _reapplyReadBuffer = new ushort[768];

    /// <summary>Settings whose color matrix (saturation etc.) is active; the matrix is global to all monitors.</summary>
    private ColorSettings? _effectSettings;

    /// <summary>Snapshot of manual state before auto-profile activated, restored when leaving the app.</summary>
    private readonly Dictionary<string, ColorSettings> _preAutoApplied = new();
    private ColorSettings? _preAutoEffect;
    private ColorSettings _preAutoCurrent = new();
    private string _preAutoProfileName = "";
    private string _preAutoMonitor = "";

    /// <summary>What the sliders edit; applied to the display(s) selected in MonitorBox.</summary>
    private ColorSettings _current = new();
    private string _activeProfileName = "";
    private int _selectedProfileIndex = -1;
    private bool _profileDirty;
    private bool _live = true;
    private QuickOverlay _overlay;
    private bool _suppress = true; // ignore control events while filling controls from code
    private bool _rangeJustSet;
    private bool _checkingUpdates;
    private bool _closed;
    private UpdateInfo? _availableUpdate;
    private DownloadedSetup? _readySetup;
    private string _updateProgress = "";
    private bool _updateFailed;
    private DateTime _lastUpdateCheck;
    private Action? _undo;

    /// <summary>Profile that was active before the current one ("" = none); see <see cref="AppConfig.HotkeyToggle"/>.</summary>
    private string _previousProfileName = "";

    // Adjustment controls & card refs.
    private sealed record SliderBinding(ParamSlider Slider, Func<ColorSettings, double> Get, Action<ColorSettings, double> Set);
    private readonly List<SliderBinding> _bindings = new();
    private readonly List<ProfileCardRef> _profileCards = new();
    private readonly List<SectionDotRef> _sectionDots = new();
    private ParamSlider _sharpSlider = null!;
    private TextBlock _sharpNote = null!;
    private ComboBox _colorblindBox = null!;
    private readonly CurveEditor _curveEditor = new();
    private int _curveIndex;

    // Preview.
    private PreviewImage? _previewSource; // loaded when before / after is first opened
    private WriteableBitmap? _adjustedBmp;
    private bool _comparing;
    private bool _liveBeforeCompare;
    private double _splitRatio = 0.5;
    private bool _draggingSplit;

    public MainWindow(GammaService gamma, AppConfig config, bool resume = false)
    {
        InitializeComponent();
        _gamma = gamma;
        _config = config;
        _overlay = new QuickOverlay(config.DimPercent, config.EyeCare);

        // The handle must exist even when starting hidden in the tray, for hotkeys.
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);
        FitToScreen();

        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream,
                                           Forms.SystemInformation.SmallIconSize),
            Text = "GammaDeck",
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) _quick!.Toggle(); };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowFromTray(); };
        _quick = new QuickPanel(this);

        _reapplyTimer.Tick += (_, _) => Reapply();
        _autoTimer.Tick += (_, _) => CheckForegroundApp();
        _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RenderPreview(); };
        _updateTimer.Tick += (_, _) => UpdateTick();
        IsVisibleChanged += (_, _) => { if (IsVisible) SchedulePreview(); };
        _sharpTimer.Tick += (_, _) => { _sharpTimer.Stop(); PushSharpness(); };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); _config.Save(); };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        BuildAdjustPanel();
        BuildChannelsPanel();
        BuildCurvesPage();
        BuildPresetBar();

        FillMonitors(0);
        ReapplyCheck.IsChecked = _config.Reapply;
        AutoProfileCheck.IsChecked = _config.AutoProfile;
        StartupProfileCheck.IsChecked = _config.ApplyOnStartup;
        HotkeyToggleCheck.IsChecked = _config.HotkeyToggle;
        AutoUpdateCheck.IsChecked = _config.AutoUpdate;
        AutoStart.RefreshPath();
        StartupCheck.IsChecked = AutoStart.IsEnabled();
        ResetHotkeyBox.Text = _config.ResetHotkey;
        VersionText.Text = UpdateChecker.CurrentVersionText;
        OptionsVersionText.Text = $"GammaDeck {UpdateChecker.CurrentVersionText}";
        _suppress = false;

        FillProfiles(0);
        LoadSliders();
        _reapplyTimer.IsEnabled = _config.Reapply;
        UpdateAutoTimerState();
        _tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        _tray.ContextMenuStrip.Opening += (_, e) => { FillTrayMenu(_tray.ContextMenuStrip); e.Cancel = false; };
        RegisterHotkeys();
        RefreshNotices();

        if (!_overlay.IsNeutral) ApplyOverlay();
        if ((_config.ApplyOnStartup || resume) && !string.IsNullOrEmpty(_config.LastProfile))
        {
            var startupProfile = _config.Profiles.FirstOrDefault(p => p.Name == _config.LastProfile);
            if (startupProfile != null) ApplyProfile(startupProfile, manual: false);
        }
        UpdateHeader();
        _ = RefreshSharpnessAsync();
        UpdateChecker.CleanupDownloads();
        _ = CheckForUpdatesAsync(manual: false);
        _updateTimer.Start();
    }

    // ================= State exposed to the tray quick panel =================

    internal IReadOnlyList<Profile> Profiles => _config.Profiles;
    internal string ActiveProfileName => _activeProfileName;
    internal bool IsLive => _live;
    internal QuickOverlay Overlay => _overlay;
    internal bool AutoSwitch => _config.AutoProfile;
    internal void QuickApplyProfile(Profile p) => ApplyProfile(p);
    internal void QuickReset() => ResetAll();
    internal void QuickOpen() => ShowFromTray();
    internal void QuickExit() => Close();

    internal void SetAutoSwitch(bool on)
    {
        AutoProfileCheck.IsChecked = on;
        AutoProfileCheck_Click(this, new RoutedEventArgs());
    }

    internal void SetOverlay(double dimPercent, bool eyeCare)
    {
        _overlay = new QuickOverlay(Math.Clamp(dimPercent, 0, 80), eyeCare);
        _config.DimPercent = _overlay.DimPercent;
        _config.EyeCare = _overlay.EyeCare;
        // The dim slider fires on every tick; write the config once it settles.
        _saveTimer.Stop();
        _saveTimer.Start();
        ApplyOverlay();
        SchedulePreview();
    }

    // ================= Gamma / effect / sharpness =================

    private string SelectedMonitor => (MonitorBox.SelectedItem as MonitorInfo)?.DeviceName ?? "";

    private string SelectedMonitorId => (MonitorBox.SelectedItem as MonitorInfo)?.Id ?? "";

    // "All monitors" skips displays whose gamma ramp cannot be read (virtual / indirect / remote
    // displays); writing to them always fails and would report every apply as rejected.
    private IEnumerable<string> Targets(string monitor) =>
        _gamma.Monitors.Any(m => m.DeviceName == monitor)
            ? new[] { monitor }
            : _gamma.Monitors.Where(m => m.SupportsRamp).Select(m => m.DeviceName);

    private bool Apply(string monitor, ColorSettings settings, bool sharpness)
    {
        var ramp = settings.BuildRamp(_overlay);
        bool ok = true;
        var targets = Targets(monitor).ToList();
        foreach (var device in targets)
        {
            _applied[device] = new AppliedEntry(settings.Clone(), ramp);
            if (_live) ok &= _gamma.SetRamp(device, ramp);
        }

        _effectSettings = settings.Clone();
        if (_live) ApplyEffect();

        if (sharpness && _live && settings.Sharpness >= 0)
            foreach (var device in targets) _ = Ddc.SetSharpnessAsync(device, settings.Sharpness);
        return ok;
    }

    private void ApplyEffect()
    {
        var matrix = _effectSettings != null ? ColorMath.EffectMatrix(_effectSettings) : ColorMath.Identity;
        if (!ColorEffect.Apply(matrix)) SetStatus(Loc.T("StatusEffectFailed"));
    }

    private void ApplyCurrent()
    {
        bool ok = Apply(SelectedMonitor, _current, sharpness: false);
        SetStatus(ok ? "" : Loc.T("StatusRejected"));
    }

    /// <summary>Rebuilds every applied ramp with the current tray overlay (dim / eye care).</summary>
    private void ApplyOverlay()
    {
        if (_applied.Count == 0)
        {
            if (!_overlay.IsNeutral) Apply("", new ColorSettings(), sharpness: false);
            UpdateHeader();
            return;
        }
        foreach (var (device, entry) in _applied.ToList())
        {
            var ramp = entry.Settings.BuildRamp(_overlay);
            _applied[device] = entry with { Ramp = ramp };
            if (_live) _gamma.SetRamp(device, ramp);
        }
        UpdateHeader();
    }

    /// <summary>Puts displays back to their startup ramps (or to a plain ramp with the tray overlay).</summary>
    private void RestoreDevices(IEnumerable<string> devices)
    {
        var list = devices.ToList();
        foreach (var d in list) _applied.Remove(d);
        if (_overlay.IsNeutral)
        {
            if (_live) _gamma.RestoreOriginal(list);
            return;
        }
        var neutral = new ColorSettings();
        var ramp = neutral.BuildRamp(_overlay);
        foreach (var d in list)
        {
            _applied[d] = new AppliedEntry(neutral.Clone(), ramp);
            if (_live) _gamma.SetRamp(d, ramp);
        }
    }

    private void Reapply(bool force = false)
    {
        if (_applied.Count == 0 || !_live) return;

        string? activeProc = null;
        bool procResolved = false;

        foreach (var (device, entry) in _applied)
        {
            if (force)
            {
                _gamma.SetRamp(device, entry.Ramp);
                continue;
            }

            _gamma.SetRampIfChanged(device, entry.Ramp, _reapplyReadBuffer, out bool overwritten);
            if (overwritten)
            {
                if (!procResolved)
                {
                    activeProc = ForegroundProcess.GetActiveProcessName();
                    procResolved = true;
                }
                OverrideLog.Record(device, activeProc);
            }
        }
    }

    /// <summary>Power / "Show on screen": off restores the original screen but remembers the settings.</summary>
    internal void SetLive(bool on)
    {
        _live = on;
        if (on && _comparing) ShowStage(comparing: false); // the screen shows the result again, so comparing is over

        if (on)
        {
            Reapply(force: true);
            ApplyEffect();
            foreach (var (device, entry) in _applied)
                if (entry.Settings.Sharpness >= 0) _ = Ddc.SetSharpnessAsync(device, entry.Settings.Sharpness);
        }
        else
        {
            _gamma.RestoreOriginal();
            ColorEffect.Reset();
            _ = Ddc.RestoreAsync();
        }
        _reapplyTimer.IsEnabled = _config.Reapply && _live;
        SchedulePreview();
        UpdateHeader();
    }

    private void ResetAll(bool manual = true)
    {
        if (manual) _autoTracker.NotifyManualAction(ForegroundProcess.GetActiveProcessName());
        _overlay = new QuickOverlay(0, false);
        _config.DimPercent = 0;
        _config.EyeCare = false;
        _gamma.RestoreOriginal();
        _applied.Clear();
        _effectSettings = null;
        ColorEffect.Reset();
        _ = Ddc.RestoreAsync();
        _current = new ColorSettings();
        _activeProfileName = "";
        _profileDirty = false;
        if (manual) _config.LastProfile = "";
        _config.Save();
        LoadSliders();
        SetStatus(Loc.T("StatusReset"));
        UpdateHeader();
        _ = RefreshSharpnessAsync();
    }

    /// <summary>"Reset all" in the adjustment panel: resets the editor for the selected display(s).</summary>
    private void ResetSelected()
    {
        _autoTracker.NotifyManualAction(ForegroundProcess.GetActiveProcessName());
        var targets = Targets(SelectedMonitor).ToList();
        RestoreDevices(targets);
        _ = Ddc.RestoreAsync(targets);

        _current = new ColorSettings();
        if (_applied.Values.All(e => !e.Settings.NeedsMatrix))
        {
            _effectSettings = null;
            ColorEffect.Reset();
        }
        if (_applied.Count == 0 || targets.Count == _gamma.Monitors.Count)
        {
            _activeProfileName = "";
            if (_config.LastProfile.Length > 0)
            {
                _config.LastProfile = "";
                _config.Save();
            }
        }
        _profileDirty = SelectedProfile != null;
        UpdateDirtyState();
        LoadSliders();
        SetStatus(Loc.T("StatusReset"));
        UpdateHeader();
        _ = RefreshSharpnessAsync();
    }

    private void ApplyProfile(Profile profile, bool manual = true, string? autoProcessName = null)
    {
        if (manual) _autoTracker.NotifyManualAction(ForegroundProcess.GetActiveProcessName());

        Action? undo = manual && _profileDirty ? RememberEdits() : null;
        if (_activeProfileName != profile.Name) _previousProfileName = _activeProfileName;

        string monitor = MonitorInfo.Resolve(profile.MonitorId, profile.Monitor, _gamma.Monitors);
        bool ok = Apply(monitor, profile.Settings, sharpness: true);
        _current = profile.Settings.Clone();
        _activeProfileName = profile.Name;

        int idx = _config.Profiles.IndexOf(profile);
        if (idx >= 0) _selectedProfileIndex = idx;
        _profileDirty = false;

        if (manual && _config.LastProfile != profile.Name)
        {
            _config.LastProfile = profile.Name;
            _config.Save();
        }

        _suppress = true;
        MonitorBox.SelectedItem = MonitorBox.Items.Cast<MonitorInfo>().First(m => m.DeviceName == monitor);
        _suppress = false;
        ShowSelectedProfile();
        LoadSliders();

        string status = !ok
            ? Loc.T("StatusRejected")
            : autoProcessName != null
                ? string.Format(Loc.T("StatusAutoApplied"), profile.Name, autoProcessName)
                : string.Format(Loc.T("StatusApplied"), profile.Name);
        if (undo != null) status = string.Format(Loc.T("StatusEditsDropped"), profile.Name);
        SetStatus(status, undo);

        if (manual && !_live) SetLive(true);
        UpdateHeader();
    }

    /// <summary>Keeps the unsaved edits of the selected profile and returns an action that brings them back.</summary>
    private Action? RememberEdits()
    {
        if (SelectedProfile is not { } profile) return null;
        var settings = _current.Clone();
        string name = ProfileNameBox.Text, process = ProcessBox.Text;
        return () =>
        {
            if (!_config.Profiles.Contains(profile)) return;
            _profileDirty = false;
            ApplyProfile(profile);
            _current = settings;
            ProfileNameBox.Text = name;
            ProcessBox.Text = process;
            LoadSliders();
            OnEdited();
        };
    }

    private void ProfileHotkeyPressed(Profile profile)
    {
        if (!_config.HotkeyToggle || !_live || _profileDirty || _activeProfileName != profile.Name)
        {
            ApplyProfile(profile);
            return;
        }
        var previous = _config.Profiles.FirstOrDefault(p => p != profile && p.Name == _previousProfileName);
        if (previous != null) ApplyProfile(previous);
        else ResetAll();
    }

    private async Task RefreshSharpnessAsync()
    {
        string device = Targets(SelectedMonitor).FirstOrDefault() ?? "";
        var info = device.Length > 0 ? await Ddc.ReadSharpnessAsync(device) : null;
        if (_closed || device != (Targets(SelectedMonitor).FirstOrDefault() ?? "")) return; // another display was picked meanwhile

        _sharpSlider.IsEnabled = info != null;
        _sharpNote.SetResourceReference(TextBlock.TextProperty, info != null ? "SharpNote" : "SharpUnsupported");
        if (_current.Sharpness >= 0) _sharpSlider.Value = _current.Sharpness;
        else if (info != null) _sharpSlider.Value = Math.Round(info.Current * 100.0 / info.Max);
        UpdateSectionDots();
    }

    private void PushSharpness()
    {
        if (!_live || _current.Sharpness < 0) return;
        foreach (var device in Targets(SelectedMonitor)) _ = Ddc.SetSharpnessAsync(device, _current.Sharpness);
    }

    // ================= Adjustment panel =================

    private ParamSlider Bind(string key, double min, double max, double def, double step, Func<double, string> fmt,
                             Func<ColorSettings, double> get, Action<ColorSettings, double> set, Brush? track = null)
    {
        var s = new ParamSlider(key, min, max, def, step, fmt, track);
        _bindings.Add(new SliderBinding(s, get, set));
        s.ValueChanged += v =>
        {
            set(_current, v);
            OnEdited();
        };
        return s;
    }

    private Expander Section(string headerKey, string icon, Action reset, Func<bool> isModified, params UIElement[] children)
    {
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.TextProperty, headerKey);
        var glyph = new TextBlock
        {
            Text = icon,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 12,
            Foreground = (Brush)FindResource("Accent"),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var modDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = (Brush)FindResource("Accent"),
            Margin = new Thickness(7, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _sectionDots.Add(new SectionDotRef(modDot, isModified));

        var resetButton = new Button
        {
            Style = (Style)FindResource("Ghost"),
            Content = "\uE777",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11,
            Padding = new Thickness(6, 3, 6, 3),
            MinWidth = 0,
        };
        resetButton.SetResourceReference(ToolTipProperty, "ResetSectionTip");
        resetButton.Click += (_, e) =>
        {
            e.Handled = true;
            reset();
            LoadSliders();
            OnEdited();
        };

        var leftHeader = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHeader.Children.Add(glyph);
        leftHeader.Children.Add(title);
        leftHeader.Children.Add(modDot);

        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(resetButton, Dock.Right);
        header.Children.Add(resetButton);
        header.Children.Add(leftHeader);

        var body = new StackPanel { Margin = new Thickness(2, 2, 2, 0) };
        foreach (var c in children) body.Children.Add(c);
        return new Expander { Style = (Style)FindResource("Section"), Header = header, Content = body };
    }

    private TextBlock Note(string key)
    {
        var t = new TextBlock
        {
            Foreground = (Brush)FindResource("Dim"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 2),
        };
        t.SetResourceReference(TextBlock.TextProperty, key);
        return t;
    }

    private static Brush Gradient(params (double Offset, Color Color)[] stops)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        foreach (var (o, c) in stops) b.GradientStops.Add(new GradientStop(c, o));
        b.Freeze();
        return b;
    }

    private static Color Rgb(double r, double g, double b) =>
        Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));

    private void BuildAdjustPanel()
    {
        var d = new ColorSettings();
        var light = Section("SectionLight", "\uE706", () =>
            {
                _current.Gamma = d.Gamma; _current.Shadows = d.Shadows; _current.Highlights = d.Highlights;
                _current.Brightness = d.Brightness; _current.Contrast = d.Contrast;
            },
            () => _current.Gamma != d.Gamma || _current.Shadows != d.Shadows || _current.Highlights != d.Highlights
               || _current.Brightness != d.Brightness || _current.Contrast != d.Contrast,
            Bind("Gamma", 0.3, 3, 1, 0.01, ParamSlider.Fixed2, s => s.Gamma, (s, v) => s.Gamma = v),
            Bind("Shadows", -100, 100, 0, 1, ParamSlider.Signed, s => s.Shadows, (s, v) => s.Shadows = v),
            Bind("Highlights", -100, 100, 0, 1, ParamSlider.Signed, s => s.Highlights, (s, v) => s.Highlights = v),
            Bind("Brightness", -100, 100, 0, 1, ParamSlider.Signed, s => s.Brightness, (s, v) => s.Brightness = v),
            Bind("Contrast", -100, 100, 0, 1, ParamSlider.Signed, s => s.Contrast, (s, v) => s.Contrast = v));

        var levels = Section("SectionLevels", "\uE9E9", () =>
            {
                _current.Exposure = d.Exposure; _current.BlackPoint = d.BlackPoint;
                _current.BlackLevel = d.BlackLevel; _current.WhiteLevel = d.WhiteLevel;
            },
            () => _current.Exposure != d.Exposure || _current.BlackPoint != d.BlackPoint
               || _current.BlackLevel != d.BlackLevel || _current.WhiteLevel != d.WhiteLevel,
            Bind("Exposure", -100, 100, 0, 1, ParamSlider.Signed, s => s.Exposure, (s, v) => s.Exposure = v),
            Bind("BlackPoint", 0, 0.5, 0, 0.01, ParamSlider.Fixed2, s => s.BlackPoint, (s, v) => s.BlackPoint = v),
            Bind("BlackLevel", 0, 0.5, 0, 0.01, ParamSlider.Fixed2, s => s.BlackLevel, (s, v) => s.BlackLevel = v),
            Bind("WhiteLevel", 0.5, 1, 1, 0.01, ParamSlider.Fixed2, s => s.WhiteLevel, (s, v) => s.WhiteLevel = v));

        var (wr, wg, wb) = ColorMath.KelvinToRgb(3000);
        var (cr, cg, cb) = ColorMath.KelvinToRgb(10000);
        var tempBrush = Gradient((0, Rgb(wr, wg, wb)), (0.5, Colors.White), (1, Rgb(cr, cg, cb)));
        var gmBrush = Gradient((0, Color.FromRgb(70, 200, 90)), (0.5, Color.FromRgb(90, 96, 104)), (1, Color.FromRgb(210, 70, 200)));
        var hueStops = Enumerable.Range(0, 7).Select(i =>
        {
            var (r, g, b) = ColorMath.HueToRgb(i * 60);
            return (i / 6.0, Rgb(r, g, b));
        }).ToArray();

        var color = Section("SectionColor", "\uE790", () =>
            {
                _current.Saturation = d.Saturation; _current.Temperature = d.Temperature; _current.GreenMagenta = d.GreenMagenta;
                _current.TintHue = d.TintHue; _current.TintStrength = d.TintStrength;
            },
            () => _current.Saturation != d.Saturation || _current.Temperature != d.Temperature
               || _current.GreenMagenta != d.GreenMagenta || _current.TintStrength != d.TintStrength,
            Bind("Saturation", 0, 200, 100, 1, ParamSlider.Percent, s => s.Saturation, (s, v) => s.Saturation = v),
            Bind("Temperature", 3000, 10000, 6500, 50, ParamSlider.Kelvin, s => s.Temperature, (s, v) => s.Temperature = v, tempBrush),
            Bind("GreenMagenta", -100, 100, 0, 1, ParamSlider.Signed, s => s.GreenMagenta, (s, v) => s.GreenMagenta = v, gmBrush),
            Bind("TintColor", 0, 360, 30, 1, ParamSlider.Degrees, s => s.TintHue, (s, v) => s.TintHue = v, Gradient(hueStops)),
            Bind("TintStrength", 0, 100, 0, 1, ParamSlider.Percent, s => s.TintStrength, (s, v) => s.TintStrength = v),
            Note("MatrixNote"));

        _sharpSlider = new ParamSlider("SharpAmount", 0, 100, 50, 1, ParamSlider.Percent);
        _sharpSlider.ValueChanged += v =>
        {
            _current.Sharpness = (int)Math.Round(v);
            _sharpTimer.Stop();
            _sharpTimer.Start();
            OnEdited();
        };
        _sharpNote = Note("SharpNote");
        var sharpen = Section("SectionSharpen", "\uE7B3", () =>
            {
                _current.Sharpness = -1;
                _ = Ddc.RestoreAsync(Targets(SelectedMonitor)).ContinueWith(_ => Dispatcher.BeginInvoke(() => _ = RefreshSharpnessAsync()));
            },
            () => _current.Sharpness >= 0,
            _sharpSlider, _sharpNote);

        var bw = Section("SectionBlackWhite", "\uE793", () => _current.BlackWhite = 0,
            () => _current.BlackWhite > 0,
            Bind("Strength", 0, 100, 0, 1, ParamSlider.Percent, s => s.BlackWhite, (s, v) => s.BlackWhite = v));

        _colorblindBox = new ComboBox { Margin = new Thickness(0, 2, 0, 8) };
        foreach (var key in new[] { "Protanopia", "Deuteranopia", "Tritanopia" })
        {
            var item = new ComboBoxItem();
            item.SetResourceReference(ContentProperty, key);
            _colorblindBox.Items.Add(item);
        }
        _colorblindBox.SelectionChanged += (_, _) =>
        {
            if (_suppress || _colorblindBox.SelectedIndex < 0) return;
            _current.ColorblindType = (ColorblindType)(_colorblindBox.SelectedIndex + 1);
            OnEdited();
        };
        var typeRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var typeLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Foreground = (Brush)FindResource("Dim") };
        typeLabel.SetResourceReference(TextBlock.TextProperty, "ColorblindType");
        typeRow.Children.Add(typeLabel);
        typeRow.Children.Add(_colorblindBox);
        var colorblind = Section("SectionColorblind", "\uE7B3", () =>
            {
                _current.ColorblindStrength = 0;
                _current.ColorblindType = ColorblindType.Deuteranopia;
            },
            () => _current.ColorblindStrength > 0,
            typeRow,
            Bind("Strength", 0, 100, 0, 1, ParamSlider.Percent, s => s.ColorblindStrength, (s, v) => s.ColorblindStrength = v));

        foreach (var e in new[] { light, levels, color, sharpen, bw, colorblind }) AdjustPanel.Children.Add(e);
        levels.IsExpanded = false;
        sharpen.IsExpanded = false;
        bw.IsExpanded = false;
        colorblind.IsExpanded = false;
    }

    private void BuildChannelsPanel()
    {
        string[] keys = { "ChannelRed", "ChannelGreen", "ChannelBlue" };
        for (int c = 0; c < 3; c++)
        {
            int ch = c;
            ChannelsPanel.Children.Add(Section(keys[c], "\uE91F", () =>
                {
                    _current[ch].Gamma = 1.0;
                    _current[ch].Brightness = 0;
                    _current[ch].Contrast = 0;
                },
                () => !_current[ch].IsNeutral,
                Bind("Gamma", 0.3, 3, 1, 0.01, ParamSlider.Fixed2, s => s[ch].Gamma, (s, v) => s[ch].Gamma = v),
                Bind("Brightness", -100, 100, 0, 1, ParamSlider.Signed, s => s[ch].Brightness, (s, v) => s[ch].Brightness = v),
                Bind("Contrast", -100, 100, 0, 1, ParamSlider.Signed, s => s[ch].Contrast, (s, v) => s[ch].Contrast = v)));
        }
        ChannelsPanel.Children.Add(Note("ChannelsHint"));
    }

    private static readonly Brush[] CurveBrushes =
    {
        new SolidColorBrush(Color.FromRgb(0xE8, 0x92, 0x2E)),
        new SolidColorBrush(Color.FromRgb(0xE8, 0x6A, 0x5E)),
        new SolidColorBrush(Color.FromRgb(0x6C, 0xC4, 0x7E)),
        new SolidColorBrush(Color.FromRgb(0x6A, 0x9C, 0xF0)),
    };

    private void BuildCurvesPage()
    {
        string[] keys = { "CurveMaster", "R", "G", "B" };
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Segment"),
                GroupName = "CurveChannel",
                IsChecked = i == 0,
                MinWidth = 42,
            };
            if (i == 0) rb.SetResourceReference(ContentProperty, keys[0]);
            else rb.Content = keys[i];
            rb.Checked += (_, _) =>
            {
                _curveIndex = index;
                _curveEditor.CurveBrush = CurveBrushes[index];
                _curveEditor.Points = _current.Curves[index];
                _current.Curves[index] = _curveEditor.Points;
            };
            CurveChannelBar.Children.Add(rb);
        }
        _curveEditor.CurveBrush = CurveBrushes[0];
        _curveEditor.CurveChanged += () =>
        {
            _current.Curves[_curveIndex] = _curveEditor.Points;
            OnEdited();
        };
        CurveHost.Children.Add(_curveEditor);
    }

    private void ResetCurve_Click(object sender, RoutedEventArgs e)
    {
        _current.Curves[_curveIndex] = CurveSet.Identity();
        _curveEditor.Points = _current.Curves[_curveIndex];
        _current.Curves[_curveIndex] = _curveEditor.Points;
        OnEdited();
    }

    private void BuildPresetBar()
    {
        foreach (var (key, create) in Presets.All)
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "Presets" };
            chip.SetResourceReference(ContentProperty, key);
            chip.Click += (_, _) =>
            {
                int sharp = _current.Sharpness;
                _current = create();
                _current.Sharpness = sharp;
                LoadSliders();
                OnEdited(keepPreset: true);
            };
            PresetBar.Children.Add(chip);
        }
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (AdjustPage == null) return;
        AdjustPage.Visibility = sender == TabAdjust ? Visibility.Visible : Visibility.Collapsed;
        CurvesPage.Visibility = sender == TabCurves ? Visibility.Visible : Visibility.Collapsed;
        ChannelsPage.Visibility = sender == TabChannels ? Visibility.Visible : Visibility.Collapsed;
        OptionsPage.Visibility = sender == TabOptions ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSectionDots()
    {
        foreach (var s in _sectionDots)
            s.Dot.Visibility = s.IsModified() ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadSliders()
    {
        bool old = _suppress;
        _suppress = true;
        foreach (var b in _bindings) b.Slider.Value = b.Get(_current);
        _colorblindBox.SelectedIndex = (int)_current.ColorblindType - 1;
        if (_current.Sharpness >= 0) _sharpSlider.Value = _current.Sharpness;
        _curveEditor.Points = _current.Curves[_curveIndex];
        _current.Curves[_curveIndex] = _curveEditor.Points;
        _suppress = old;
        UpdateSectionDots();
        SchedulePreview();
    }

    /// <summary>Called after any user edit in the adjustment panel.</summary>
    private void OnEdited(bool keepPreset = false)
    {
        if (_suppress) return;
        _autoTracker.NotifyManualAction(ForegroundProcess.GetActiveProcessName());
        // Editing the active profile keeps it active ("edited"); anything else is a manual setting.
        bool headerChanged = !_profileDirty;
        if (_activeProfileName.Length > 0 && SelectedProfile?.Name != _activeProfileName)
        {
            _activeProfileName = "";
            headerChanged = true;
        }
        if (SelectedProfile != null)
        {
            _profileDirty = true;
            UpdateDirtyState();
        }
        if (headerChanged) UpdateHeader();
        if (!keepPreset)
            foreach (RadioButton chip in PresetBar.Children) chip.IsChecked = false;

        UpdateSectionDots();
        ApplyCurrent();
        SchedulePreview();
    }

    // ================= Preview =================

    private void LoadPreviewSource()
    {
        PreviewImage? img = null;
        if (!string.IsNullOrEmpty(_config.PreviewImage) && File.Exists(_config.PreviewImage))
            img = PreviewImage.Load(_config.PreviewImage);
        SetPreviewSource(img ?? PreviewImage.TestPattern());
    }

    private void SetPreviewSource(PreviewImage image)
    {
        _previewSource = image;
        _adjustedBmp = new WriteableBitmap(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null);
        OriginalImage.Source = image.ToBitmap();
        AdjustedImage.Source = _adjustedBmp;
        RenderPreview();
    }

    /// <summary>At most one render per timer interval, also while a slider is being dragged.</summary>
    private void SchedulePreview()
    {
        if (!_previewTimer.IsEnabled) _previewTimer.Start();
        _quick?.Refresh();
    }

    private void RenderPreview()
    {
        if (!IsVisible) return; // rendered when the window is shown again
        if (_comparing)
        {
            if (_previewSource == null) LoadPreviewSource();
            else _previewSource.RenderInto(_adjustedBmp!, _current, _overlay);
            UpdateSplit();
            return;
        }

        var ramp = _current.BuildRamp(_overlay);
        Scope.Ramp = ramp;
        ScopeNearBlack.Text = ScopeChange(ramp, 13);  // 5 %
        ScopeMid.Text = ScopeChange(ramp, 128);       // 50 %
        ScopeWhite.Text = ScopeChange(ramp, 255);
    }

    private static string ScopeChange(ushort[] ramp, int level) =>
        $"{level / 2.55:0} → {LutView.OutputPercent(ramp, level):0}%";

    /// <summary>
    /// Before / after needs an untouched screen: with the ramp on, both halves would be changed again. So the
    /// screen is switched off while comparing and put back afterwards.
    /// </summary>
    private void SetComparing(bool on)
    {
        if (on == _comparing) return;
        ShowStage(on);
        if (on)
        {
            _liveBeforeCompare = _live;
            if (_live) SetLive(false);
        }
        else if (_liveBeforeCompare) SetLive(true);
        SchedulePreview();
    }

    private void ShowStage(bool comparing)
    {
        _comparing = comparing;
        if (comparing) StageCompare.IsChecked = true;
        else StageScope.IsChecked = true;
        CompareTools.Visibility = ComparePage.Visibility = comparing ? Visibility.Visible : Visibility.Collapsed;
        ScopePage.Visibility = comparing ? Visibility.Collapsed : Visibility.Visible;
        if (comparing) return;
        // Full-frame bitmaps (8-15 MB) are only worth keeping while they are on screen.
        _previewSource = null;
        _adjustedBmp = null;
        OriginalImage.Source = AdjustedImage.Source = null;
    }

    private void StageScope_Click(object sender, RoutedEventArgs e) => SetComparing(false);

    private void StageCompare_Click(object sender, RoutedEventArgs e) => SetComparing(true);

    private Rect ImageRect()
    {
        double w = PreviewHost.ActualWidth, h = PreviewHost.ActualHeight;
        if (_previewSource == null || w <= 0 || h <= 0) return Rect.Empty;
        double scale = Math.Min(w / _previewSource.Width, h / _previewSource.Height);
        double iw = _previewSource.Width * scale, ih = _previewSource.Height * scale;
        return new Rect((w - iw) / 2, (h - ih) / 2, iw, ih);
    }

    private void UpdateSplit()
    {
        var r = ImageRect();
        if (r.IsEmpty) return;
        double x = r.Left + _splitRatio * r.Width;
        OriginalImage.Clip = new RectangleGeometry(new Rect(0, 0, x, PreviewHost.ActualHeight));
        Canvas.SetLeft(SplitLine, x - 1);
        Canvas.SetTop(SplitLine, r.Top);
        SplitLine.Height = r.Height;
        Canvas.SetLeft(SplitKnob, x - SplitKnob.Width / 2);
        Canvas.SetTop(SplitKnob, r.Top + r.Height / 2 - SplitKnob.Height / 2);
        OriginalTag.Margin = new Thickness(r.Left + 10, r.Top + 10, 0, 0);
        AdjustedTag.Margin = new Thickness(0, r.Top + 10, PreviewHost.ActualWidth - r.Right + 10, 0);
    }

    private void SetSplitFromMouse(MouseEventArgs e)
    {
        var r = ImageRect();
        if (r.IsEmpty) return;
        _splitRatio = Math.Clamp((e.GetPosition(PreviewHost).X - r.Left) / r.Width, 0, 1);
        UpdateSplit();
    }

    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSplit();

    private void PreviewHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggingSplit = true;
        PreviewHost.CaptureMouse();
        SetSplitFromMouse(e);
    }

    private void PreviewHost_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingSplit) SetSplitFromMouse(e);
    }

    private void PreviewHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggingSplit = false;
        PreviewHost.ReleaseMouseCapture();
    }

    private async void Capture_Click(object sender, RoutedEventArgs e)
    {
        string device = Targets(SelectedMonitor).FirstOrDefault() ?? "";
        Hide();
        _quick.Hide();
        bool effect = ColorEffect.IsActive;
        if (effect) ColorEffect.Reset();
        await Task.Delay(350);
        PreviewImage? shot = null;
        try { shot = PreviewImage.CaptureScreen(device); }
        catch (Exception) { /* capture can fail on secure desktops */ }
        if (effect && _live) ApplyEffect();
        ShowFromTray();
        SetComparing(true);

        if (shot == null) return;
        string path = IOPath.Combine(AppConfig.Dir, "preview.png");
        try
        {
            Directory.CreateDirectory(AppConfig.Dir);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(shot.ToBitmap()));
            using var fs = File.Create(path);
            encoder.Save(fs);
            _config.PreviewImage = path;
            _config.Save();
        }
        catch (Exception) { /* preview still works for this session */ }
        SetPreviewSource(shot);
    }

    private void LoadImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files|*.*", CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;
        _config.PreviewImage = dlg.FileName;
        _config.Save();
        LoadPreviewSource();
    }

    private void TestPattern_Click(object sender, RoutedEventArgs e)
    {
        _config.PreviewImage = "";
        _config.Save();
        LoadPreviewSource();
    }

    private void PowerButton_Click(object sender, RoutedEventArgs e) => SetLive(PowerButton.IsChecked == true);

    // ================= Profiles (3-panel sidebar cards + editor) =================

    private Profile? SelectedProfile =>
        _selectedProfileIndex >= 0 && _selectedProfileIndex < _config.Profiles.Count
            ? _config.Profiles[_selectedProfileIndex]
            : null;

    private void FillMonitors(int selectIndex)
    {
        var items = new List<MonitorInfo> { new("", Loc.T("AllMonitors")) };
        items.AddRange(_gamma.Monitors);
        bool old = _suppress;
        _suppress = true;
        MonitorBox.ItemsSource = items;
        MonitorBox.SelectedIndex = Math.Clamp(selectIndex, 0, items.Count - 1);
        _suppress = old;
    }

    private void FillProfiles(int selectIndex)
    {
        _selectedProfileIndex = _config.Profiles.Count == 0
            ? -1
            : Math.Clamp(selectIndex, 0, _config.Profiles.Count - 1);
        BuildProfileCards();
        ShowSelectedProfile();
    }

    private void BuildProfileCards()
    {
        ProfileListPanel.Children.Clear();
        _profileCards.Clear();
        NoProfilesText.Visibility = _config.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < _config.Profiles.Count; i++)
        {
            int index = i;
            var p = _config.Profiles[i];

            var accentBar = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 2, 8, 2),
                Background = Brushes.Transparent,
            };

            var glyph = LutView.Glyph(p.Settings);
            glyph.Margin = new Thickness(0, 0, 10, 0);

            var activeDot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = (Brush)FindResource("Success"),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
            };

            var nameBlock = new TextBlock
            {
                Text = p.Name,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = (Brush)FindResource("Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var topRow = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(activeDot, Dock.Right);
            topRow.Children.Add(activeDot);
            topRow.Children.Add(nameBlock);

            var badges = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            if (!string.IsNullOrWhiteSpace(p.Hotkey))
                badges.Children.Add(MakeMetaBadge(p.Hotkey, isMonospace: true));
            if (!string.IsNullOrWhiteSpace(p.ProcessName))
            {
                string proc = p.ProcessName.Split(',')[0].Trim();
                badges.Children.Add(MakeMetaBadge(proc, isMonospace: false));
            }
            if (!string.IsNullOrWhiteSpace(p.Monitor) || !string.IsNullOrWhiteSpace(p.MonitorId))
            {
                // Show where the profile applies now; "#?" = its monitor is not connected.
                string device = MonitorInfo.Resolve(p.MonitorId, p.Monitor, _gamma.Monitors);
                badges.Children.Add(MakeMetaBadge(device.Length > 0 ? device.Replace(@"\\.\DISPLAY", "#") : "#?", isMonospace: true));
            }

            var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textCol.Children.Add(topRow);
            if (badges.Children.Count > 0) textCol.Children.Add(badges);

            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(accentBar, Dock.Left);
            row.Children.Add(accentBar);
            DockPanel.SetDock(glyph, Dock.Left);
            row.Children.Add(glyph);
            row.Children.Add(textCol);

            var cardBorder = new Border
            {
                Background = (Brush)FindResource("Card"),
                BorderBrush = (Brush)FindResource("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 7, 9, 7),
                Child = row,
            };

            var btn = new Button
            {
                Margin = new Thickness(0, 0, 0, 7),
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = cardBorder,
                Template = CreateBareButtonTemplate(),
            };
            btn.MouseEnter += (_, _) => UpdateProfileCardStates(hoverIndex: index);
            btn.MouseLeave += (_, _) => UpdateProfileCardStates();
            btn.Click += (_, _) => ApplyProfile(p);

            ProfileListPanel.Children.Add(btn);
            _profileCards.Add(new ProfileCardRef(p, cardBorder, accentBar, activeDot, glyph));
        }

        UpdateProfileCardStates();
    }

    private static ControlTemplate CreateBareButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        return template;
    }

    private Border MakeMetaBadge(string text, bool isMonospace) => new()
    {
        Background = (Brush)FindResource("Field"),
        BorderBrush = (Brush)FindResource("Line"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 1, 5, 1),
        Margin = new Thickness(0, 0, 4, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontFamily = isMonospace ? new FontFamily("Consolas") : new FontFamily("Segoe UI"),
            Foreground = (Brush)FindResource("Dim"),
            MaxWidth = 110,
            TextTrimming = TextTrimming.CharacterEllipsis,
        },
    };

    private void UpdateProfileCardStates(int hoverIndex = -1)
    {
        for (int i = 0; i < _profileCards.Count; i++)
        {
            var c = _profileCards[i];
            bool isActive = !string.IsNullOrEmpty(_activeProfileName) && _activeProfileName == c.Profile.Name;
            bool isSelected = i == _selectedProfileIndex;
            bool isHovered = i == hoverIndex;

            c.CardBorder.Background = (Brush)FindResource(isActive ? "AccentSoft" : isHovered ? "FieldHover" : isSelected ? "Field" : "Card");
            c.CardBorder.BorderBrush = (Brush)FindResource(isActive ? "AccentBorder" : (isSelected || isHovered) ? "LineHover" : "Line");
            c.AccentBar.Background = (Brush)FindResource(isActive ? "Accent" : isSelected ? "LineHover" : "Bg");
            if (!isActive && !isSelected) c.AccentBar.Background = Brushes.Transparent;
            c.Glyph.Highlighted = isActive;
            c.ActiveDot.Visibility = isActive && _live ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ShowSelectedProfile()
    {
        bool old = _suppress;
        _suppress = true;
        var p = SelectedProfile;
        ProfileNameBox.Text = p?.Name ?? "";
        ProfileHotkeyBox.Text = p?.Hotkey ?? "";
        ProcessBox.Text = p?.ProcessName ?? "";
        bool has = p != null;
        ProfileNameBox.IsEnabled = has;
        ProfileHotkeyBox.IsEnabled = has;
        ProcessBox.IsEnabled = has;
        PickAppBtn.IsEnabled = has;
        SaveProfileBtn.IsEnabled = has;
        DeleteProfileBtn.IsEnabled = has;
        _suppress = old;
        UpdateDirtyState();
        UpdateProfileCardStates();
    }

    private void UpdateDirtyState()
    {
        bool show = SelectedProfile != null && _profileDirty;
        UnsavedBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RevertProfileBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SaveProfileBtn.Style = (Style)FindResource(show ? "PrimaryButton" : typeof(Button));
    }

    private void ProfileField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppress || SelectedProfile == null) return;
        _profileDirty = true;
        UpdateDirtyState();
    }

    /// <summary>Call after any profile change: persists, refreshes lists, tray menu and hotkeys.</summary>
    private void ProfilesChanged(int selectIndex)
    {
        _autoTracker.Reset();
        _config.Save();
        FillProfiles(selectIndex);
        RegisterHotkeys();
        UpdateAutoTimerState();
        _quick.Refresh();
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        var p = SelectedProfile;
        if (p == null) return;
        string oldName = p.Name;
        string name = ProfileNameBox.Text.Trim();
        // Profiles are tracked by name (active profile, startup profile), so names must stay unique.
        bool nameTaken = name.Length > 0 && _config.Profiles.Any(o => o != p && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));
        if (name.Length > 0 && !nameTaken) p.Name = name;
        else ProfileNameBox.Text = p.Name;
        if (_config.LastProfile == oldName) _config.LastProfile = p.Name;
        p.Monitor = SelectedMonitor;
        p.MonitorId = SelectedMonitorId;
        p.ProcessName = ProcessBox.Text.Trim();
        p.Settings = _current.Clone();
        _activeProfileName = p.Name;
        _profileDirty = false;
        ProfilesChanged(_selectedProfileIndex);
        UpdateHeader();
        SetStatus(nameTaken
            ? string.Format(Loc.T("StatusNameTaken"), name)
            : string.Format(Loc.T("StatusSaved"), p.Name));
    }

    private void RevertProfile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } p) ApplyProfile(p);
    }

    private void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        string baseName = Loc.T("NewProfile");
        int n = _config.Profiles.Count + 1;
        string name = $"{baseName} {n}";
        while (_config.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{baseName} {++n}";

        var profile = new Profile
        {
            Name = name,
            Monitor = SelectedMonitor,
            MonitorId = SelectedMonitorId,
            Settings = _current.Clone(),
        };
        _config.Profiles.Add(profile);
        _activeProfileName = profile.Name;
        _profileDirty = false;
        ProfilesChanged(_config.Profiles.Count - 1);
        UpdateHeader();
        ProfileNameBox.Focus();
        ProfileNameBox.SelectAll();
    }

    private void DuplicateProfile_Click(object sender, RoutedEventArgs e)
    {
        var src = SelectedProfile;
        string raw = src != null ? src.Name : Loc.T("NewProfile");
        string name = $"{raw} (2)";
        int n = 2;
        while (_config.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            name = $"{raw} ({++n})";

        var copy = new Profile
        {
            Name = name,
            Monitor = src?.Monitor ?? SelectedMonitor,
            MonitorId = src?.MonitorId ?? SelectedMonitorId,
            ProcessName = src?.ProcessName ?? "",
            Settings = (src?.Settings ?? _current).Clone(),
        };
        _config.Profiles.Add(copy);
        _profileDirty = false;
        ProfilesChanged(_config.Profiles.Count - 1);
        ProfileNameBox.Focus();
        ProfileNameBox.SelectAll();
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        int index = _selectedProfileIndex;
        if (index < 0 || index >= _config.Profiles.Count) return;
        var removed = _config.Profiles[index];
        if (_activeProfileName == removed.Name) _activeProfileName = "";
        _config.Profiles.RemoveAt(index);
        _profileDirty = false;
        ProfilesChanged(Math.Max(0, index - 1));
        UpdateHeader();
        SetStatus(string.Format(Loc.T("StatusDeleted"), removed.Name), () =>
        {
            int at = Math.Min(index, _config.Profiles.Count);
            _config.Profiles.Insert(at, removed);
            ProfilesChanged(at);
        });
    }

    private void PickApp_Click(object sender, RoutedEventArgs e)
    {
        var menu = BuildAppMenu(RunningApps.List());
        menu.PlacementTarget = PickAppBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    /// <summary>Running programs (a click adds or removes one) and, below them, picking a file.</summary>
    private ContextMenu BuildAppMenu(IReadOnlyList<RunningApp> apps)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = Loc.T(apps.Count > 0 ? "PickAppHeader" : "PickAppNone"), IsEnabled = false });
        foreach (var app in apps)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = app.Title, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 280 });
            text.Children.Add(new TextBlock { Text = app.ExeName, FontSize = 10.5, Foreground = (Brush)FindResource("Dim"), Margin = new Thickness(0, 1, 0, 0) });
            var item = new MenuItem { Header = text, IsChecked = AutoProfileTracker.MatchesProcess(ProcessBox.Text, app.ExeName) };
            item.Click += (_, _) => ProcessBox.Text = RunningApps.Toggle(ProcessBox.Text, app.ExeName);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var browse = new MenuItem { Header = Loc.T("PickAppBrowse") };
        browse.Click += (_, _) => BrowseProcess();
        menu.Items.Add(browse);
        return menu;
    }

    private void BrowseProcess()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;

        string exe = IOPath.GetFileName(dlg.FileName);
        string existing = ProcessBox.Text.Trim();
        ProcessBox.Text = string.IsNullOrEmpty(existing) ? exe : $"{existing}, {exe}";
    }

    // ================= Hotkeys =================

    private void RegisterHotkeys()
    {
        UnregisterHotkeys();
        var failed = new List<string>();
        Register(ResetHotkeyId, _config.ResetHotkey, () => ResetAll(), failed);
        for (int i = 0; i < _config.Profiles.Count; i++)
        {
            var profile = _config.Profiles[i];
            Register(ProfileHotkeyBase + i, profile.Hotkey, () => ProfileHotkeyPressed(profile), failed);
        }
        if (failed.Count > 0) SetStatus(string.Format(Loc.T("StatusHotkeyFailed"), string.Join(", ", failed)));
    }

    private void Register(int id, string text, Action action, List<string> failed)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (Hotkey.TryParse(text, out uint mods, out uint vk) && Native.RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk))
            _hotkeys[id] = action;
        else
            failed.Add(text);
    }

    private void UnregisterHotkeys()
    {
        foreach (int id in _hotkeys.Keys) Native.UnregisterHotKey(_hwnd, id);
        _hotkeys.Clear();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && _hotkeys.TryGetValue(wParam.ToInt32(), out var action))
        {
            action();
            handled = true;
        }
        return IntPtr.Zero;
    }

    // Global hotkeys would swallow the keys we want to capture, so they are off while a hotkey box has focus.
    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => UnregisterHotkeys();

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        string text = ((TextBox)sender).Text;
        if (sender == ResetHotkeyBox) _config.ResetHotkey = text;
        else if (SelectedProfile != null) SelectedProfile.Hotkey = text;
        _config.Save();
        BuildProfileCards();
        RegisterHotkeys();
        _quick.Refresh();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab) return;
        e.Handled = true;

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (key is Key.Back or Key.Delete or Key.Escape) box.Text = "";
            return; // require at least one modifier
        }
        box.Text = Hotkey.Format(Keyboard.Modifiers, key);
    }

    // ================= Options / auto-profile / display hotplug =================

    private void ReapplyCheck_Click(object sender, RoutedEventArgs e)
    {
        _config.Reapply = ReapplyCheck.IsChecked == true;
        _reapplyTimer.IsEnabled = _config.Reapply && _live;
        _config.Save();
    }

    private void AutoProfileCheck_Click(object sender, RoutedEventArgs e)
    {
        _config.AutoProfile = AutoProfileCheck.IsChecked == true;
        _config.Save();
        if (!_config.AutoProfile && _autoTracker.AutoActiveProfile != null)
        {
            _autoTracker.Reset();
            RestorePreAutoState();
        }
        else if (!_config.AutoProfile)
        {
            _autoTracker.Reset();
        }
        UpdateAutoTimerState();
    }

    private void StartupProfileCheck_Click(object sender, RoutedEventArgs e)
    {
        _config.ApplyOnStartup = StartupProfileCheck.IsChecked == true;
        if (_config.ApplyOnStartup && !string.IsNullOrEmpty(_activeProfileName))
            _config.LastProfile = _activeProfileName;
        _config.Save();
    }

    private void HotkeyToggleCheck_Click(object sender, RoutedEventArgs e)
    {
        _config.HotkeyToggle = HotkeyToggleCheck.IsChecked == true;
        _config.Save();
    }

    private void AutoUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        _config.AutoUpdate = AutoUpdateCheck.IsChecked == true;
        _config.Save();
        if (_config.AutoUpdate) _ = CheckForUpdatesAsync(manual: false);
    }

    private void StartupCheck_Click(object sender, RoutedEventArgs e)
    {
        if (AutoStart.Set(StartupCheck.IsChecked == true)) return;
        StartupCheck.IsChecked = AutoStart.IsEnabled();
        SetStatus(Loc.T("StatusAutoStartFailed"));
    }

    private void UpdateAutoTimerState() =>
        _autoTimer.IsEnabled = _config.AutoProfile && _config.Profiles.Any(p => !string.IsNullOrWhiteSpace(p.ProcessName));

    private void CheckForegroundApp()
    {
        string? proc = ForegroundProcess.GetActiveProcessName();
        if (proc == null) return; // no foreground window for a moment (Alt-Tab, mode switch): not a reason to switch
        bool wasAuto = _autoTracker.AutoActiveProfile != null;
        var decision = _autoTracker.Evaluate(proc, _config.Profiles);

        if (decision.Kind == AutoSwitchKind.Activate && decision.Profile != null)
        {
            SetComparing(false); // a game came to the front while before / after was open
            if (!wasAuto) SnapshotPreAutoState();
            ApplyProfile(decision.Profile, manual: false, autoProcessName: proc);
        }
        else if (decision.Kind == AutoSwitchKind.RestorePrevious)
        {
            RestorePreAutoState();
        }
    }

    private void SnapshotPreAutoState()
    {
        _preAutoApplied.Clear();
        foreach (var (device, entry) in _applied)
            _preAutoApplied[device] = entry.Settings.Clone();
        _preAutoEffect = _effectSettings?.Clone();
        _preAutoCurrent = _current.Clone();
        _preAutoProfileName = _activeProfileName;
        _preAutoMonitor = SelectedMonitor;
    }

    private void RestorePreAutoState()
    {
        // Displays can have been unplugged while the game ran.
        foreach (string gone in _preAutoApplied.Keys.Except(_gamma.Monitors.Select(m => m.DeviceName)).ToList())
            _preAutoApplied.Remove(gone);
        var toRestore = _gamma.Monitors
            .Where(m => m.SupportsRamp)
            .Select(m => m.DeviceName)
            .Where(d => !_preAutoApplied.ContainsKey(d))
            .ToList();
        _applied.Clear();
        if (toRestore.Count > 0) RestoreDevices(toRestore);

        _ = Ddc.RestoreAsync();
        foreach (var (device, settings) in _preAutoApplied)
        {
            var ramp = settings.BuildRamp(_overlay);
            _applied[device] = new AppliedEntry(settings.Clone(), ramp);
            if (_live)
            {
                _gamma.SetRamp(device, ramp);
                if (settings.Sharpness >= 0) _ = Ddc.SetSharpnessAsync(device, settings.Sharpness);
            }
        }
        _effectSettings = _preAutoEffect?.Clone();
        if (_live) ApplyEffect();

        _current = _preAutoCurrent.Clone();
        _activeProfileName = _preAutoProfileName;
        string monitor = _gamma.Monitors.Any(m => m.DeviceName == _preAutoMonitor) ? _preAutoMonitor : "";
        _suppress = true;
        MonitorBox.SelectedItem = MonitorBox.Items.Cast<MonitorInfo>().First(m => m.DeviceName == monitor);
        _suppress = false;
        LoadSliders();

        SetStatus(Loc.T("StatusAutoRestored"));
        UpdateHeader();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(HandleDisplaySettingsChanged);

    // Waking from sleep or unlocking the PC (Win+L) makes many drivers reset the gamma ramp. With
    // "Re-apply every 2.5 s" off nothing would put it back, so re-apply once the display is up again.
    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(ReapplySoon);
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect)
            Dispatcher.BeginInvoke(ReapplySoon);
    }

    private async void ReapplySoon()
    {
        await Task.Delay(1500);
        if (!_closed) Reapply(force: true);
    }

    private void HandleDisplaySettingsChanged()
    {
        string prevMonitor = SelectedMonitor;
        _gamma.RefreshMonitors();

        var activeDevices = new HashSet<string>(_gamma.Monitors.Select(m => m.DeviceName));
        foreach (var missing in _applied.Keys.Where(d => !activeDevices.Contains(d)).ToList())
            _applied.Remove(missing);

        int idx = 0;
        for (int i = 0; i < _gamma.Monitors.Count; i++)
        {
            if (_gamma.Monitors[i].DeviceName == prevMonitor) { idx = i + 1; break; }
        }
        FillMonitors(idx);
        BuildProfileCards(); // monitor badges follow the new layout
        Reapply(force: true);
        RefreshNotices();
    }

    private void MonitorBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        string first = Targets(SelectedMonitor).FirstOrDefault() ?? "";
        _current = _applied.TryGetValue(first, out var entry) ? entry.Settings.Clone() : new ColorSettings();
        LoadSliders();
        UpdateHeader();
        _ = RefreshSharpnessAsync();
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => ResetSelected();

    private void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (GammaRange.RequestUnlock()) _rangeJustSet = true;
        else SetStatus(Loc.T("RangeFailed"));
        RefreshNotices();
    }

    private void RefreshNotices()
    {
        bool unlocked = GammaRange.IsUnlocked();
        RangeNotice.Visibility = !unlocked || _rangeJustSet ? Visibility.Visible : Visibility.Collapsed;
        RangeText.Text = _rangeJustSet ? Loc.T("RangeDone") : Loc.T("RangeNotice");
        RangeButton.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;

        RangeStatusText.Text = unlocked ? Loc.T("RangeUnlocked") : Loc.T("RangeLimited");
        RangeStatusText.Foreground = (Brush)FindResource(unlocked ? "Success" : "WarnText");
        OptionsUnlockBtn.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;

        var hdr = Hdr.EnabledDisplays();
        string hdrList = string.Join(", ", hdr.Select(d => d.Replace(@"\\.\DISPLAY", "#")));
        HdrNotice.Visibility = hdr.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HdrText.Text = string.Format(Loc.T("HdrNotice"), hdrList);

        HdrStatusText.Text = hdr.Count > 0 ? string.Format(Loc.T("HdrActiveShort"), hdrList) : Loc.T("HdrOff");
        HdrStatusText.Foreground = (Brush)FindResource(hdr.Count > 0 ? "WarnText" : "Success");

        RefreshUpdateNotice();
    }

    private void RefreshUpdateNotice()
    {
        bool hasUpdate = _availableUpdate != null;
        UpdateNotice.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
        if (_availableUpdate != null)
        {
            UpdateText.Text = _updateProgress.Length > 0 ? _updateProgress
                : _updateFailed ? Loc.T("UpdateInstallFailed")
                : string.Format(Loc.T(_readySetup != null ? "UpdateReady" : "UpdateNotice"), _availableUpdate.Tag, UpdateChecker.CurrentVersionText);
            UpdateBtn.IsEnabled = _updateProgress.Length == 0;
            UpdateBtn.SetResourceReference(ContentProperty, CanInstallUpdate ? "UpdateInstallButton" : "UpdateButton");
        }

        VersionPill.Background = (Brush)FindResource(hasUpdate ? "AccentSoft" : "Field");
        VersionPill.BorderBrush = (Brush)FindResource(hasUpdate ? "AccentBorder" : "Line");
        VersionText.Foreground = (Brush)FindResource(hasUpdate ? "Accent" : "Dim");
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_checkingUpdates || _closed) return;
        _checkingUpdates = true;
        _lastUpdateCheck = DateTime.UtcNow;
        if (manual) SetStatus(Loc.T("UpdateChecking"));

        try
        {
            var (ok, update) = await UpdateChecker.CheckAsync();
            if (_closed) return;

            if (update != null)
            {
                if (update.Tag != _availableUpdate?.Tag) { DropReadySetup(); _updateFailed = false; }
                _availableUpdate = update;
                RefreshNotices();
                if (manual) SetStatus("");
            }
            else if (manual)
            {
                SetStatus(ok
                    ? string.Format(Loc.T("UpdateUpToDate"), UpdateChecker.CurrentVersionText)
                    : Loc.T("UpdateFailed"));
            }
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    /// <summary>A failed install falls back to the release page.</summary>
    private bool CanInstallUpdate => _availableUpdate?.Setup != null && !_updateFailed;

    /// <summary>
    /// Every minute: look for a release a few times a day, download it outside of games and install it once
    /// the user is away.
    /// </summary>
    private void UpdateTick()
    {
        if (DateTime.UtcNow - _lastUpdateCheck >= UpdateCheckInterval)
        {
            _ = CheckForUpdatesAsync(manual: false);
            return;
        }
        if (!CanInstallUpdate || _updateProgress.Length > 0 || !_config.AutoUpdate || !UpdateChecker.IsInstalled) return;
        if (_autoTracker.AutoActiveProfile != null || UserActivity.IsFullScreen()) return;

        if (_readySetup == null) _ = DownloadUpdateAsync();
        else if (!IsVisible && UserActivity.IsAway()) _ = InstallUpdateAsync();
    }

    private async Task<bool> DownloadUpdateAsync()
    {
        if (_readySetup != null) return true;
        var update = _availableUpdate!;
        ShowUpdateProgress(string.Format(Loc.T("UpdateDownloading"), 0));
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (_readySetup == null && _updateProgress.Length > 0) ShowUpdateProgress(string.Format(Loc.T("UpdateDownloading"), p));
            });
            _readySetup = await UpdateChecker.DownloadAsync(update, progress);
        }
        catch (Exception) { _updateFailed = true; }
        ShowUpdateProgress("");
        return _readySetup != null;
    }

    private async Task InstallUpdateAsync()
    {
        if (!await DownloadUpdateAsync() || _readySetup == null || _closed) return;
        if (_profileDirty && IsVisible)
        {
            SetStatus(Loc.T("UpdateSaveFirst"));
            return;
        }

        ShowUpdateProgress(Loc.T("UpdateInstalling"));
        string args = IsVisible ? "" : AutoStart.MinimizedArg;
        if (_live && _activeProfileName.Length > 0 && _activeProfileName == _config.LastProfile) args = $"{args} {App.ResumeArg}".Trim();
        try { await UpdateChecker.InstallAsync(_readySetup, args); }
        catch (Exception) { /* reported below */ }

        // Setup closes this app before it replaces anything, so still being here means it did not work.
        if (_closed) return;
        DropReadySetup();
        _updateFailed = true;
        ShowUpdateProgress("");
    }

    private void DropReadySetup()
    {
        _readySetup?.Lock.Dispose();
        _readySetup = null;
    }

    private void ShowUpdateProgress(string text)
    {
        _updateProgress = text;
        if (!_closed) RefreshUpdateNotice();
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate == null) return;
        if (CanInstallUpdate) _ = InstallUpdateAsync();
        else UpdateChecker.OpenReleasePage(_availableUpdate.Url);
    }

    private void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e) => _ = CheckForUpdatesAsync(manual: true);

    private void VersionText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _ = CheckForUpdatesAsync(manual: true);
    }

    private void SetStatus(string text, Action? undo = null)
    {
        _undo = undo;
        UndoButton.Visibility = undo != null ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = text;
        bool has = !string.IsNullOrEmpty(text);
        StatusText.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        StatusDot.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        var undo = _undo;
        SetStatus("");
        undo?.Invoke();
    }

    /// <summary>Refreshes the title-bar power/profile pill, profile cards, tray tooltip, tray menu and quick panel.</summary>
    private void UpdateHeader()
    {
        PowerButton.IsChecked = _live;
        LiveDot.Fill = (Brush)FindResource(_live ? "Success" : "Muted");
        ActiveProfileText.Text = string.IsNullOrEmpty(_activeProfileName) ? Loc.T("ManualSettings")
            : _profileDirty ? $"{_activeProfileName} · {Loc.T("Edited")}" : _activeProfileName;
        string target = (MonitorBox.SelectedItem as MonitorInfo)?.Label ?? "";
        ActiveStateText.Text = _live ? target : Loc.T("StateOff");
        // Dim and eye care are set in the tray panel but change what is on screen, so say so here.
        string overlay = (_overlay.DimPercent > 0 ? $"{Loc.T("ScreenDim")} {_overlay.DimPercent:0}%  ·  " : "")
                       + (_overlay.EyeCare ? $"{Loc.T("EyeCare")}  ·  " : "");
        EditStateText.Text = overlay + string.Format(Loc.T("EditingTarget"), target);

        string tip = "GammaDeck" + (string.IsNullOrEmpty(_activeProfileName) ? "" : " - " + _activeProfileName) + (_live ? "" : " (off)");
        _tray.Text = tip.Length > 63 ? tip[..63] : tip;
        UpdateProfileCardStates();
        _quick?.Refresh();
    }

    // ================= Window / tray =================

    private void FillTrayMenu(Forms.ContextMenuStrip menu)
    {
        while (menu.Items.Count > 0) menu.Items[0].Dispose(); // disposing an item also removes it
        menu.Items.Add(Loc.T("TrayShow"), null, (_, _) => ShowFromTray());
        menu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var profile in _config.Profiles)
        {
            var p = profile;
            string label = p.Name + (string.IsNullOrEmpty(p.Hotkey) ? "" : $"\t{p.Hotkey}");
            var item = new Forms.ToolStripMenuItem(label, null, (_, _) => ApplyProfile(p))
            {
                Checked = !string.IsNullOrEmpty(_activeProfileName) && _activeProfileName == p.Name,
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(Loc.T("TrayReset"), null, (_, _) => ResetAll());
        if (_availableUpdate != null)
        {
            menu.Items.Add(string.Format(Loc.T("TrayUpdate"), _availableUpdate.Tag), null, (_, _) =>
            {
                ShowFromTray();
                if (_updateProgress.Length == 0) Update_Click(this, new RoutedEventArgs());
            });
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("TrayExit"), null, (_, _) => Close());
    }

    private void ShowFromTray()
    {
        _quick.Hide();
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void Lang_Click(object sender, RoutedEventArgs e)
    {
        _config.Language = Loc.Language == "tr" ? "en" : "tr";
        _config.Save();
        Loc.Apply(_config.Language);
        FillMonitors(MonitorBox.SelectedIndex);
        BuildProfileCards();
        SetStatus("");
        RefreshNotices();
        UpdateHeader();
        _ = RefreshSharpnessAsync();
    }

    private void Window_Activated(object sender, EventArgs e) => RefreshNotices();

    /// <summary>
    /// The XAML size suits a large desktop; on small or highly scaled screens (e.g. 1366x768 at 125 %,
    /// 1080p at 175 %) shrink the window and its minimum size to the work area of the opening monitor.
    /// </summary>
    private void FitToScreen()
    {
        var (_, work, dpi, _) = ScreenPlacement.MonitorAtCursor();
        double w = work.Width * 96.0 / dpi, h = work.Height * 96.0 / dpi;
        if (w <= 0 || h <= 0) return;
        MinWidth = Math.Min(MinWidth, w);
        MinHeight = Math.Min(MinHeight, h);
        Width = Math.Min(Width, w);
        Height = Math.Min(Height, h);
    }

    /// <summary>
    /// A maximized borderless window overhangs the screen by the resize frame; that frame depends on
    /// the monitor's scale, so it is read from the system instead of using a fixed value.
    /// </summary>
    private Thickness MaximizedInset()
    {
        uint dpi = Native.GetDpiForWindow(_hwnd);
        if (dpi == 0) dpi = 96;
        int px = Native.GetSystemMetricsForDpi(Native.SM_CXSIZEFRAME, dpi)
               + Native.GetSystemMetricsForDpi(Native.SM_CXPADDEDBORDER, dpi);
        return new Thickness(px * 96.0 / dpi);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (WindowState == WindowState.Maximized) RootFrame.Margin = MaximizedInset();
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        RootFrame.Margin = max ? MaximizedInset() : new Thickness(0);
        RootFrame.BorderThickness = max ? new Thickness(0) : new Thickness(1);
        MaxButtonIcon.Text = max ? "\uE923" : "\uE922";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// The X keeps the app in the tray, so hotkeys and colors stay. A real close (tray "Exit", shutdown, or
    /// the installer's close request) goes through Window.Close.
    /// </summary>
    private void Close_Click(object sender, RoutedEventArgs e)
    {
        SetComparing(false);
        Hide();
    }

    private void Root_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Clicking anywhere else ends hotkey capture (re-registers the hotkeys).
        if (Keyboard.FocusedElement is UIElement focused && !focused.IsMouseOver) Keyboard.ClearFocus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _reapplyTimer.Stop();
        _autoTimer.Stop();
        _previewTimer.Stop();
        _updateTimer.Stop();
        _sharpTimer.Stop();
        if (_saveTimer.IsEnabled)
        {
            _saveTimer.Stop();
            _config.Save();
        }
        UnregisterHotkeys();
        _quick.CloseForGood();
        _tray.Visible = false;
        _tray.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown(); // App.OnExit restores the original ramps
    }
}
