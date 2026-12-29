using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Aether.Controls;

/// <summary>20-segment discrete bar. Active ticks use semantic/accent color, inactive ticks the subtle border brush.</summary>
public sealed class TickBar : Grid
{
    private const int Segments = 20;
    private readonly Rectangle[] _ticks = new Rectangle[Segments];

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(TickBar), new PropertyMetadata(0.0, (d, _) => ((TickBar)d).Refresh()));
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public TickBar()
    {
        Height = 10;
        MinWidth = 64;
        ColumnSpacing = 1.5;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        for (int i = 0; i < Segments; i++)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var r = new Rectangle { RadiusX = 1.5, RadiusY = 1.5 };
            SetColumn(r, i);
            _ticks[i] = r;
            Children.Add(r);
        }
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        double clamped = Math.Clamp(Value, 0, 100);
        string activeKey = clamped >= 90 ? "StatusErrorBrush"
            : clamped >= 75 ? "StatusWarningBrush"
            : "AccentPrimaryBrush";
        var on = (Brush)Application.Current.Resources[activeKey];
        var off = (Brush)Application.Current.Resources["BorderSubtleBrush"];
        int active = (int)Math.Round(clamped / 100.0 * Segments);
        for (int i = 0; i < Segments; i++) _ticks[i].Fill = i < active ? on : off;
    }
}
