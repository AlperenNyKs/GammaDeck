using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace GammaDeck;

/// <summary>Small panel shown above the tray icon: power, profile tiles, screen dim, eye care.</summary>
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

        string hotkey = "";
        foreach (var p in _owner.Profiles)
            if (p.Name == active) hotkey = p.Hotkey;
        HotkeyText.Text = hotkey;
        HotkeyBadge.Visibility = hotkey.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var overlay = _owner.Overlay;
        if (Math.Abs(DimSlider.Value - overlay.DimPercent) > 0.5) DimSlider.Value = overlay.DimPercent;
        DimValue.Text = $"{overlay.DimPercent:0}%";
        EyeCareState.Text = overlay.EyeCare ? Loc.T("StateOn") : Loc.T("StateOff");
        EyeCareButton.Background = (Brush)FindResource(overlay.EyeCare ? "AccentSoft" : "Card");
        EyeCareButton.BorderBrush = (Brush)FindResource(overlay.EyeCare ? "AccentBorder" : "Line");

        BuildTiles(active);
        _suppress = false;
    }

    private void BuildTiles(string active)
    {
        TilePanel.Children.Clear();
        int count = _owner.Profiles.Count;
        TilePanel.Columns = count >= 3 ? 3 : 2;
        TilePanel.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var source = _owner.PreviewSource?.Thumbnail(184);
        for (int i = 0; i < count; i++)
        {
            var p = _owner.Profiles[i];
            bool isActive = !string.IsNullOrEmpty(active) && p.Name == active;

            var stack = new StackPanel();
            if (source != null)
            {
                var bmp = new WriteableBitmap(source.Width, source.Height, 96, 96, PixelFormats.Bgra32, null);
                source.RenderInto(bmp, p.Settings);

                var thumbGrid = new Grid();
                thumbGrid.Children.Add(new Image { Source = bmp, Stretch = Stretch.UniformToFill });
                if (isActive && _owner.IsLive)
                {
                    thumbGrid.Children.Add(new Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Fill = (Brush)FindResource("Success"),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 4, 4, 0),
                    });
                }

                stack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    ClipToBounds = true,
                    Height = 46,
                    BorderBrush = (Brush)FindResource("Line"),
                    BorderThickness = new Thickness(1),
                    Child = thumbGrid,
                });
            }

            stack.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontSize = 11,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = (Brush)FindResource(isActive ? "Accent" : "Text"),
                Margin = new Thickness(0, 5, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
            });

            var tile = new Button
            {
                Style = (Style)FindResource("Tile"),
                Margin = new Thickness(0, 0, i % TilePanel.Columns == TilePanel.Columns - 1 ? 0 : 6, 6),
                Padding = new Thickness(5),
                Content = stack,
                ToolTip = string.IsNullOrEmpty(p.Hotkey) ? p.Name : $"{p.Name}  ({p.Hotkey})",
                Background = (Brush)FindResource(isActive ? "AccentSoft" : "Card"),
                BorderBrush = (Brush)FindResource(isActive ? "AccentBorder" : "Line"),
            };
            tile.Click += (_, _) => _owner.QuickApplyProfile(p);
            TilePanel.Children.Add(tile);
        }
    }

    private void PowerButton_Click(object sender, RoutedEventArgs e) => _owner.SetLive(PowerButton.IsChecked == true);

    private void DimSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        DimValue.Text = $"{e.NewValue:0}%";
        if (_suppress) return;
        _owner.SetOverlay(e.NewValue, _owner.Overlay.EyeCare);
    }

    private void EyeCare_Click(object sender, RoutedEventArgs e) =>
        _owner.SetOverlay(_owner.Overlay.DimPercent, !_owner.Overlay.EyeCare);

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
