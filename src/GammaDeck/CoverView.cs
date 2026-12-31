using System;
using System.Windows;
using System.Windows.Media;

namespace GammaDeck;

/// <summary>Shows a picture cropped to fill, centered on a focus point. Without a picture it draws a night scene.</summary>
internal sealed class CoverView : FrameworkElement
{
    private static readonly DrawingGroup Scene = BuildScene();
    private ImageSource? _source;
    private double _focus = 0.5;

    public double Radius { get; set; } = 18;
    /// <summary>Rounds only the upper corners (picture on top of a panel).</summary>
    public bool TopOnly { get; set; }
    /// <summary>Darkens the lower part so text on it stays readable.</summary>
    public bool Shade { get; set; }

    public CoverView()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        ClipToBounds = true;
        IsHitTestVisible = false;
    }

    public ImageSource? Source
    {
        get => _source;
        set { _source = value; InvalidateVisual(); }
    }

    /// <summary>0 = left edge, 1 = right edge.</summary>
    public double FocusX
    {
        get => _focus;
        set { _focus = value; InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        var rect = new Rect(0, 0, w, TopOnly ? h + Radius : h);

        double iw = _source?.Width ?? 1200, ih = _source?.Height ?? 760;
        double scale = Math.Max(w / iw, h / ih);
        double vw = w / scale / iw, vh = rect.Height / scale / ih;
        double x = Math.Clamp((_source != null ? _focus : 0.52) - vw / 2, 0, Math.Max(0, 1 - vw));
        double y = Math.Max(0, 1 - h / scale / ih) * (_source != null ? 0.3 : 0.6);
        TileBrush brush = _source != null ? new ImageBrush(_source) : new DrawingBrush(Scene);
        brush.Viewbox = new Rect(x, y, vw, vh);
        brush.Stretch = Stretch.Fill;
        dc.DrawRoundedRectangle(brush, null, rect, Radius, Radius);

        if (!Shade) return;
        var shade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        shade.GradientStops.Add(new GradientStop(Color.FromArgb(0x1A, 5, 8, 12), 0.45));
        shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, 5, 8, 12), 0.84));
        dc.DrawRoundedRectangle(shade, null, rect, Radius, Radius);
    }

    private static DrawingGroup BuildScene()
    {
        var g = new DrawingGroup();
        void Add(string path, string color, double opacity = 1)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) { Opacity = opacity };
            g.Children.Add(new GeometryDrawing(brush, null, Geometry.Parse(path)));
        }
        void Fade(string path, string top, string bottom) => g.Children.Add(new GeometryDrawing(new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90), null, Geometry.Parse(path)));

        Fade("M0,0 H1200 V760 H0Z", "#0C1A2B", "#3B5A5C");
        Add("M608,150 A92,92 0 1 1 792,150 A92,92 0 1 1 608,150Z", "#8FB0B4", 0.1);
        Add("M654,150 A46,46 0 1 1 746,150 A46,46 0 1 1 654,150Z", "#D5E0D8");
        Add("M0,430 L120,350 230,395 380,290 520,380 640,320 790,400 930,300 1070,370 1200,320 V760 H0Z", "#1C3541");
        Add("M0,480 C160,420 300,470 450,440 S760,470 900,430 S1120,460 1200,430 V760 H0Z", "#14262D");
        Fade("M0,560 C240,520 420,575 640,545 S1010,560 1200,530 V760 H0Z", "#16231F", "#070C0B");
        Add("M520,545 L600,478 690,545Z", "#0B1314");
        Add("M536,543 H674 V609 H536Z", "#121B1A");
        Add("M556,560 H580 V584 H556Z", "#F0B45C");
        Add("M628,558 H654 V609 H628Z", "#080D0D");
        Add("M430,760 C470,690 560,640 600,609 L640,609 C660,660 720,700 790,760Z", "#1A2622");
        g.ClipGeometry = new RectangleGeometry(new Rect(0, 0, 1200, 760));
        g.Freeze();
        return g;
    }
}
