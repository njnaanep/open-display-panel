using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Odp.App;

/// <summary>Places children in a row and continues below when they do not fit.</summary>
public sealed partial class WrapPanel : Microsoft.UI.Xaml.Controls.Panel
{
    public double Gap { get; set; } = 8;
    public double LineGap { get; set; } = 4;

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(new(available.Width, double.PositiveInfinity));
        return Place(available.Width, null);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Place(final.Width, final);
        return final;
    }

    Size Place(double width, Size? arrange)
    {
        double x = 0, y = 0, widest = 0;
        for (int i = 0; i < Children.Count;)
        {
            // Collect one line, then place it, so that its children are centered on each other.
            int first = i;
            double line = 0;
            x = 0;
            for (; i < Children.Count; i++)
            {
                var size = Children[i].DesiredSize;
                if (Children[i].Visibility == Visibility.Collapsed) continue;
                double next = x == 0 ? size.Width : x + Gap + size.Width;
                if (x > 0 && next > width + 0.5) break;
                x = next;
                line = Math.Max(line, size.Height);
            }
            if (arrange is not null)
            {
                double at = 0;
                for (int c = first; c < i; c++)
                {
                    if (Children[c].Visibility == Visibility.Collapsed) continue;
                    var size = Children[c].DesiredSize;
                    Children[c].Arrange(new(at, y + (line - size.Height) / 2, Math.Min(size.Width, width), size.Height));
                    at += size.Width + Gap;
                }
            }
            widest = Math.Max(widest, x);
            y += line + (i < Children.Count ? LineGap : 0);
        }
        return new(widest, y);
    }
}
