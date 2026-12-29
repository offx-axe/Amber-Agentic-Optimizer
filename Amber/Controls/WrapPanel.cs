using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Aether.Controls;

/// <summary>Responsive horizontal wrap layout for button bars, tags, and filter controls.</summary>
public sealed class WrapPanel : Panel
{
    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(nameof(HorizontalSpacing), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(8.0, (d, _) => ((WrapPanel)d).InvalidateMeasure()));

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(nameof(VerticalSpacing), typeof(double), typeof(WrapPanel),
            new PropertyMetadata(8.0, (d, _) => ((WrapPanel)d).InvalidateMeasure()));

    public double HorizontalSpacing { get => (double)GetValue(HorizontalSpacingProperty); set => SetValue(HorizontalSpacingProperty, value); }
    public double VerticalSpacing { get => (double)GetValue(VerticalSpacingProperty); set => SetValue(VerticalSpacingProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxW = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        double lineW = 0, lineH = 0, totalW = 0, totalH = 0;
        var childConstraint = new Size(maxW, availableSize.Height);

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(childConstraint);
            var desired = child.DesiredSize;
            double gap = lineW > 0 ? HorizontalSpacing : 0;

            if (lineW > 0 && lineW + gap + desired.Width > maxW)
            {
                totalW = Math.Max(totalW, lineW);
                totalH += lineH + VerticalSpacing;
                lineW = desired.Width;
                lineH = desired.Height;
            }
            else
            {
                lineW += gap + desired.Width;
                lineH = Math.Max(lineH, desired.Height);
            }
        }

        totalW = Math.Max(totalW, lineW);
        totalH += lineH;
        return new Size(totalW, totalH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, lineH = 0;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var desired = child.DesiredSize;
            double gap = x > 0 ? HorizontalSpacing : 0;

            if (x > 0 && x + gap + desired.Width > finalSize.Width + 0.5)
            {
                y += lineH + VerticalSpacing;
                x = 0;
                lineH = 0;
                gap = 0;
            }

            x += gap;
            child.Arrange(new Rect(x, y, desired.Width, desired.Height));
            x += desired.Width;
            lineH = Math.Max(lineH, desired.Height);
        }

        return finalSize;
    }
}
