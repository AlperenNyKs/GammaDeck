using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace GammaDeck;

/// <summary>
/// Lays the profiles out side by side: every child keeps its width except the open one, which takes the rest.
/// Position comes from the Order property, so a strip can change places while the mouse holds it.
/// </summary>
internal sealed class StripPanel : Panel
{
    private const double Gap = 10;

    public UIElement? Open { get; set; }
    public double OpenMinWidth { get; set; } = 640;

    public static readonly DependencyProperty OrderProperty = DependencyProperty.RegisterAttached("Order", typeof(int), typeof(StripPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static int GetOrder(UIElement e) => (int)e.GetValue(OrderProperty);
    public static void SetOrder(UIElement e, int value) => e.SetValue(OrderProperty, value);

    private IEnumerable<UIElement> Ordered => InternalChildren.Cast<UIElement>().OrderBy(GetOrder);

    // MinWidth is bound to the visible width: inside a horizontal scroller the offered width is infinite.
    protected override Size MeasureOverride(Size available)
    {
        double used = Gap * Math.Max(0, InternalChildren.Count - 1);
        foreach (UIElement c in InternalChildren)
        {
            if (c == Open) continue;
            c.Measure(new Size(double.PositiveInfinity, available.Height));
            used += c.DesiredSize.Width;
        }
        if (Open != null)
        {
            double width = Math.Max(OpenMinWidth, MinWidth - used);
            Open.Measure(new Size(width, available.Height));
            used += width;
        }
        return new Size(used, double.IsInfinity(available.Height) ? 0 : available.Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double others = InternalChildren.Cast<UIElement>().Where(c => c != Open).Sum(c => c.DesiredSize.Width) + Gap * Math.Max(0, InternalChildren.Count - 1);
        double x = 0;
        foreach (var c in Ordered)
        {
            double w = c == Open ? Math.Max(OpenMinWidth, final.Width - others) : c.DesiredSize.Width;
            c.Arrange(new Rect(x, 0, w, final.Height));
            x += w + Gap;
        }
        return final;
    }
}
