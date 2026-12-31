using System;
using System.Windows;
using System.Windows.Media;

namespace GammaDeck;

/// <summary>
/// Draws the output ramp: input level left to right, screen output bottom to top. The large version is the
/// main window's scope; the compact one is the small curve shown next to a profile's name.
/// </summary>
internal sealed class LutView : FrameworkElement
{
    /// <summary>Input levels where dark games hide detail.</summary>
    internal const int NearBlack = 30;

    private static readonly Brush[] ChannelBrushes = { Frozen(0xE8, 0x6A, 0x5E), Frozen(0x6C, 0xC4, 0x7E), Frozen(0x6A, 0x9C, 0xF0) };
    private static readonly Brush Shade = Frozen(0xFF, 0xFF, 0xFF, 0x0A);

    private readonly bool _compact;
    private ushort[]? _ramp;
    private bool _highlighted;

    public LutView() : this(false) { }

    public LutView(bool compact)
    {
        _compact = compact;
        IsHitTestVisible = false;
        if (compact) { Width = 36; Height = 24; }
    }

    public static LutView Glyph(ColorSettings settings) => new(compact: true) { Ramp = settings.BuildRamp() };

    /// <summary>768 entries: R, G, B.</summary>
    public ushort[]? Ramp
    {
        get => _ramp;
        set { _ramp = value; InvalidateVisual(); }
    }

    /// <summary>Compact only: draws the curve in the accent color.</summary>
    public bool Highlighted
    {
        get => _highlighted;
        set { if (_highlighted != value) { _highlighted = value; InvalidateVisual(); } }
    }

    private static Brush Frozen(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 8 || ActualHeight < 8) return;
        double pad = _compact ? 3 : 0;
        var area = new Rect(pad, pad, ActualWidth - 2 * pad, ActualHeight - 2 * pad);

        if (_compact)
        {
            dc.DrawRoundedRectangle(Res("Bg"), null, new Rect(0, 0, ActualWidth, ActualHeight), 4, 4);
        }
        else
        {
            dc.DrawRectangle(Shade, null, new Rect(area.Left, area.Top, area.Width * NearBlack / 255.0, area.Height));
            var grid = new Pen(Res("Field"), 1);
            for (int i = 0; i <= 4; i++)
            {
                double x = area.Left + area.Width * i / 4, y = area.Top + area.Height * i / 4;
                dc.DrawLine(grid, new Point(x, area.Top), new Point(x, area.Bottom));
                dc.DrawLine(grid, new Point(area.Left, y), new Point(area.Right, y));
            }
        }
        dc.DrawLine(new Pen(Res("LineHover"), 1) { DashStyle = _compact ? DashStyles.Solid : DashStyles.Dash }, area.BottomLeft, area.TopRight);
        if (_ramp == null) return;

        bool neutral = _ramp.AsSpan(0, 256).SequenceEqual(_ramp.AsSpan(256, 256)) &&
                       _ramp.AsSpan(0, 256).SequenceEqual(_ramp.AsSpan(512, 256));
        double width = _compact ? 1.5 : 2.25;
        var single = _compact && !_highlighted ? Res("Text") : Res("Accent");
        if (neutral || _compact) Draw(dc, area, neutral ? 0 : 1, new Pen(single, width));
        else
            for (int c = 2; c >= 0; c--) Draw(dc, area, c, new Pen(ChannelBrushes[c], width));
    }

    private void Draw(DrawingContext dc, Rect area, int channel, Pen pen)
    {
        pen.LineJoin = PenLineJoin.Round;
        var geometry = new StreamGeometry();
        int step = _compact ? 15 : 1;
        using (var ctx = geometry.Open())
            for (int i = 0; i < 256; i += step)
            {
                var p = new Point(area.Left + area.Width * i / 255.0, area.Bottom - area.Height * _ramp![channel * 256 + i] / 65535.0);
                if (i == 0) ctx.BeginFigure(p, false, false);
                else ctx.LineTo(p, true, true);
            }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>Average output (0..100 %) of the three channels for an input level 0..255.</summary>
    internal static double OutputPercent(ushort[] ramp, int level) =>
        (ramp[level] + ramp[256 + level] + ramp[512 + level]) / 3.0 / 65535.0 * 100;
}
