using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace Aether.Services;

public static class MotionHelper
{
    private static readonly Windows.UI.ViewManagement.UISettings Settings = new();

    /// <summary>Honors Windows "Animation effects". When false, non-essential motion settles immediately.</summary>
    public static bool AnimationsEnabled => Settings.AnimationsEnabled;

    /// <summary>Page entrance: Expo.Out (~cubic-bezier(0.16, 1, 0.3, 1)), Opacity 0->1 and Y +10->0 over 260ms.</summary>
    public static void PlayEntrance(FrameworkElement el)
    {
        if (!AnimationsEnabled) { el.Opacity = 1; return; }
        var ct = el.RenderTransform as CompositeTransform ?? new CompositeTransform();
        ct.TranslateY = 10;
        el.RenderTransform = ct;
        el.Opacity = 0;

        var ease = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        var fade = new DoubleAnimation { From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(220)), EasingFunction = ease };
        Storyboard.SetTarget(fade, el);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation { From = 10, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(260)), EasingFunction = ease };
        Storyboard.SetTarget(slide, ct);
        Storyboard.SetTargetProperty(slide, "TranslateY");

        sb.Children.Add(fade);
        sb.Children.Add(slide);
        sb.Begin();
    }

    /// <summary>Staggers up to 8 panel children by 40ms each with Expo.Out micro-lift.</summary>
    public static void PlayStagger(Panel container, int stepMs = 40)
    {
        int count = Math.Min(container.Children.Count, 8);
        if (count == 0) return;
        if (!AnimationsEnabled)
        {
            for (int i = 0; i < container.Children.Count; i++) container.Children[i].Opacity = 1;
            return;
        }

        var ease = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        for (int i = 0; i < count; i++)
        {
            var child = container.Children[i];
            var ct = child.RenderTransform as CompositeTransform ?? new CompositeTransform();
            ct.TranslateY = 12;
            child.RenderTransform = ct;
            child.Opacity = 0;

            var delay = TimeSpan.FromMilliseconds(i * stepMs);
            var fade = new DoubleAnimation { From = 0, To = 1, BeginTime = delay, Duration = new Duration(TimeSpan.FromMilliseconds(240)), EasingFunction = ease };
            Storyboard.SetTarget(fade, child);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var slide = new DoubleAnimation { From = 12, To = 0, BeginTime = delay, Duration = new Duration(TimeSpan.FromMilliseconds(280)), EasingFunction = ease };
            Storyboard.SetTarget(slide, ct);
            Storyboard.SetTargetProperty(slide, "TranslateY");

            sb.Children.Add(fade);
            sb.Children.Add(slide);
        }
        sb.Begin();
    }
}
