using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace GammaDeck;

/// <summary>Small panel shown above the tray icon: power, profiles, screen dim, eye care.</summary>
public partial class QuickPanel : Window
{
    private readonly MainWindow _owner;
    private DateTime _hiddenAt = DateTime.MinValue;
    private bool _suppress;
    private bool _closing;

    internal QuickPanel(MainWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        SizeChanged += (_, _) => PlaceAboveTray();
    }

    /// <summary>Tray left-click.</summary>
    internal void Toggle()
    {
        if (IsVisible) { Hide(); return; }
        // A click on the tray icon first deactivates (hides) the panel; don't reopen it on that same click.
        if ((DateTime.Now - _hiddenAt).TotalMilliseconds < 300) return;
        _screen = ScreenPlacement.MonitorAtCursor(); // the tray icon that was just clicked
        _rowsKey = "";
        Show();
        Refresh();
        PlaceAboveTray();
        Activate();
    }

    private (Int32Rect Bounds, Int32Rect Work, double Dpi, Point Cursor)? _screen;

    /// <summary>
    /// Puts the panel next to the taskbar on the monitor whose tray was clicked, whichever edge the
    /// taskbar is on. Works in physical pixels so it is right on every monitor scale.
    /// </summary>
    private void PlaceAboveTray()
    {
        if (_screen is not { } s || !IsVisible) return;
        double scale = s.Dpi / 96.0;
        var size = new Size(ActualWidth * scale, ActualHeight * scale);
        var pos = ScreenPlacement.TrayPanelPosition(s.Bounds, s.Work, s.Cursor, size, 4 * scale);
        Native.SetWindowPos(new WindowInteropHelper(this).Handle, IntPtr.Zero, (int)pos.X, (int)pos.Y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>Re-reads state from the main window. Cheap no-op while hidden.</summary>
    internal void Refresh()
    {
        if (!IsVisible) return;
        _suppress = true;

        PowerButton.IsChecked = _owner.IsLive;
        string active = _owner.ActiveProfileName;
        ProfileText.Text = string.IsNullOrEmpty(active) ? Loc.T("ManualSettings") : active;
        StateText.Text = _owner.IsLive ? Loc.T("StateOn") : Loc.T("StateOff");
        StateDot.Fill = (Brush)FindResource(_owner.IsLive ? "Success" : "Muted");

        var overlay = _owner.Overlay;
        if (Math.Abs(DimSlider.Value - overlay.DimPercent) > 0.5) DimSlider.Value = overlay.DimPercent;
        DimValue.Text = $"{overlay.DimPercent:0}%";
        EyeCareButton.IsChecked = overlay.EyeCare;
        AutoSwitchButton.IsChecked = _owner.AutoSwitch;

        BuildRows(active);
        _suppress = false;
    }

    private string _rowsKey = "";

    /// <summary>One row per profile. Refresh also runs on every slider step, so rows are only rebuilt when they changed.</summary>
    private void BuildRows(string active)
    {
        string key = _owner.IsLive + "|" + active + "|" + string.Join("|", _owner.Profiles.Select(p => p.Name + "\t" + p.Hotkey));
        if (key == _rowsKey) return;
        _rowsKey = key;

        ProfileRows.Children.Clear();
        foreach (var profile in _owner.Profiles)
        {
            var p = profile;
            bool isActive = active.Length > 0 && p.Name == active;

            var cover = new CoverView { Width = 46, Height = 42, Radius = 9, Margin = new Thickness(0, 0, 11, 0) };
            _ = ShowCoverAsync(cover, p);
            var glyph = LutView.Glyph(p.Settings);
            glyph.Highlighted = isActive;
            glyph.Margin = new Thickness(10, 0, 0, 0);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontSize = 13,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (p.Hotkey.Length > 0)
                text.Children.Add(new TextBlock { Text = p.Hotkey, FontSize = 11, Foreground = (Brush)FindResource("Dim"), Margin = new Thickness(0, 2, 0, 0) });

            var row = new DockPanel();
            DockPanel.SetDock(cover, Dock.Left);
            DockPanel.SetDock(glyph, Dock.Right);
            row.Children.Add(cover);
            row.Children.Add(glyph);
            row.Children.Add(text);

            var button = new Button
            {
                Style = (Style)FindResource("Tile"),
                Margin = new Thickness(0, 0, 0, 4),
                Padding = new Thickness(6, 5, 10, 5),
                Content = row,
                Background = (Brush)FindResource(isActive ? "AccentSoft" : "Panel"),
                BorderBrush = isActive ? (Brush)FindResource("AccentBorder") : Brushes.Transparent,
            };
            button.Click += (_, _) => _owner.QuickApplyProfile(p);
            ProfileRows.Children.Add(button);
        }
    }

    private async Task ShowCoverAsync(CoverView view, Profile profile) => view.Source = await _owner.SliceAsync(profile);

    private void PowerButton_Click(object sender, RoutedEventArgs e) => _owner.SetLive(PowerButton.IsChecked == true);

    private void DimSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        DimValue.Text = $"{e.NewValue:0}%";
        if (_suppress) return;
        _owner.SetOverlay(e.NewValue, _owner.Overlay.EyeCare);
    }

    private void EyeCare_Click(object sender, RoutedEventArgs e) =>
        _owner.SetOverlay(_owner.Overlay.DimPercent, !_owner.Overlay.EyeCare);

    private void AutoSwitch_Click(object sender, RoutedEventArgs e) => _owner.SetAutoSwitch(AutoSwitchButton.IsChecked == true);

    private void Open_Click(object sender, RoutedEventArgs e) => _owner.QuickOpen();

    private void Reset_Click(object sender, RoutedEventArgs e) => _owner.QuickReset();

    private void Quit_Click(object sender, RoutedEventArgs e) => _owner.QuickExit();

    private void Window_Deactivated(object sender, EventArgs e)
    {
        _hiddenAt = DateTime.Now;
        Hide();
    }

    internal void CloseForGood()
    {
        _closing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closing)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
