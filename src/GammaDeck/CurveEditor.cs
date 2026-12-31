using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GammaDeck;

/// <summary>
/// Point-based tone curve editor. Click to add a point, drag to move it,
/// right-click to remove it. End points only move vertically.
/// </summary>
internal sealed class CurveEditor : FrameworkElement
{
    private const double Pad = 10;
    private const double HitRadius = 10;
    private const double MinGap = 0.02;

    private List<CurvePoint> _points = CurveSet.Identity();
    private int _drag = -1;
    private int _hover = -1;

    public Brush CurveBrush { get; set; } = Brushes.White;

    /// <summary>Raised while the curve changes (drag, add, remove).</summary>
    public event Action? CurveChanged;

    public CurveEditor()
    {
        Cursor = Cursors.Cross;
        Focusable = false;
    }

    public List<CurvePoint> Points
    {
        get => _points;
        set { _points = value.OrderBy(p => p.X).ToList(); InvalidateVisual(); }
    }

    private Rect Area => new(Pad, Pad, Math.Max(1, ActualWidth - 2 * Pad), Math.Max(1, ActualHeight - 2 * Pad));

    private Point ToScreen(double x, double y) => new(Area.Left + x * Area.Width, Area.Bottom - y * Area.Height);

    private (double X, double Y) ToCurve(Point p) =>
        (Math.Clamp((p.X - Area.Left) / Area.Width, 0, 1), Math.Clamp((Area.Bottom - p.Y) / Area.Height, 0, 1));

    private int HitTest(Point p)
    {
        for (int i = 0; i < _points.Count; i++)
        {
            var s = ToScreen(_points[i].X, _points[i].Y);
            if ((s - p).Length <= HitRadius) return i;
        }
        return -1;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        int hit = HitTest(p);
        if (hit < 0)
        {
            var (x, y) = ToCurve(p);
            int index = _points.FindIndex(q => q.X > x);
            if (index <= 0) return;
            if (x - _points[index - 1].X < MinGap || _points[index].X - x < MinGap) return;
            _points.Insert(index, new CurvePoint(x, y));
            hit = index;
            CurveChanged?.Invoke();
        }
        _drag = hit;
        _hover = hit;
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_drag < 0)
        {
            int h = HitTest(pos);
            if (h != _hover)
            {
                _hover = h;
                Cursor = h >= 0 ? Cursors.Hand : Cursors.Cross;
                InvalidateVisual();
            }
            return;
        }

        var (x, y) = ToCurve(pos);
        var pt = _points[_drag];
        bool isEnd = _drag == 0 || _drag == _points.Count - 1;
        if (!isEnd)
            pt.X = Math.Clamp(x, _points[_drag - 1].X + MinGap, _points[_drag + 1].X - MinGap);
        pt.Y = y;
        InvalidateVisual();
        CurveChanged?.Invoke();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_drag < 0 && _hover >= 0)
        {
            _hover = -1;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag < 0) return;
        _drag = -1;
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        int hit = HitTest(e.GetPosition(this));
        if (hit > 0 && hit < _points.Count - 1)
        {
            _points.RemoveAt(hit);
            _hover = -1;
            InvalidateVisual();
            CurveChanged?.Invoke();
        }
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var area = Area;
        var bg = (Brush)FindResource("Bg");
        var border = new Pen((Brush)FindResource("Line"), 1);
        dc.DrawRoundedRectangle(bg, border, new Rect(0, 0, ActualWidth, ActualHeight), 8, 8);

        // Quarter grid and identity diagonal.
        var gridPen = new Pen((Brush)FindResource("Card"), 1);
        for (int i = 1; i < 4; i++)
        {
            double gx = area.Left + area.Width * i / 4, gy = area.Top + area.Height * i / 4;
            dc.DrawLine(gridPen, new Point(gx, area.Top), new Point(gx, area.Bottom));
            dc.DrawLine(gridPen, new Point(area.Left, gy), new Point(area.Right, gy));
        }
        var dashed = new Pen((Brush)FindResource("LineHover"), 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(dashed, ToScreen(0, 0), ToScreen(1, 1));

        // Curve + soft area fill underneath.
        var curve = new ToneCurve(_points);
        var strokeGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        using (var sCtx = strokeGeo.Open())
        using (var fCtx = fillGeo.Open())
        {
            var start = ToScreen(0, curve.Eval(0));
            sCtx.BeginFigure(start, false, false);
            fCtx.BeginFigure(ToScreen(0, 0), true, true);
            fCtx.LineTo(start, false, false);
            for (int i = 1; i <= 128; i++)
            {
                double x = i / 128.0;
                var pt = ToScreen(x, curve.Eval(x));
                sCtx.LineTo(pt, true, false);
                fCtx.LineTo(pt, false, false);
            }
            fCtx.LineTo(ToScreen(1, 0), false, false);
        }
        strokeGeo.Freeze();
        fillGeo.Freeze();

        if (CurveBrush is SolidColorBrush scb)
        {
            var c = scb.Color;
            var areaBrush = new LinearGradientBrush(
                Color.FromArgb(44, c.R, c.G, c.B),
                Color.FromArgb(0, c.R, c.G, c.B),
                90);
            areaBrush.Freeze();
            dc.DrawGeometry(areaBrush, null, fillGeo);

            var glowBrush = new SolidColorBrush(Color.FromArgb(55, c.R, c.G, c.B));
            glowBrush.Freeze();
            dc.DrawGeometry(null, new Pen(glowBrush, 5), strokeGeo);
        }

        dc.DrawGeometry(null, new Pen(CurveBrush, 2), strokeGeo);

        // Control points.
        var dark = bg;
        for (int i = 0; i < _points.Count; i++)
        {
            var s = ToScreen(_points[i].X, _points[i].Y);
            bool active = i == _drag || i == _hover;
            if (active && CurveBrush is SolidColorBrush pb)
            {
                var halo = new SolidColorBrush(Color.FromArgb(65, pb.Color.R, pb.Color.G, pb.Color.B));
                halo.Freeze();
                dc.DrawEllipse(halo, null, s, 9, 9);
            }
            dc.DrawEllipse(i == _drag ? CurveBrush : dark, new Pen(CurveBrush, 2), s, active ? 5.5 : 4.5, active ? 5.5 : 4.5);
        }

        // Coordinate readout badge while hovering or dragging a point.
        int badgeIdx = _drag >= 0 ? _drag : _hover;
        if (badgeIdx >= 0 && badgeIdx < _points.Count)
        {
            var pt = _points[badgeIdx];
            string txt = $"{Math.Round(pt.X * 255):0} → {Math.Round(pt.Y * 255):0}";
            var ft = new FormattedText(
                txt,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Cascadia Mono, Consolas"),
                11,
                (Brush)FindResource("Text"),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var pill = new Rect(area.Right - ft.Width - 16, area.Bottom - ft.Height - 10, ft.Width + 12, ft.Height + 6);
            dc.DrawRoundedRectangle((Brush)FindResource("Card"), border, pill, 5, 5);
            dc.DrawText(ft, new Point(pill.Left + 6, pill.Top + 3));
        }
    }
}
