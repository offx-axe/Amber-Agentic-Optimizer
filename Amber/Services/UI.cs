using Aether.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Aether;

/// <summary>Static helpers for x:Bind function bindings and consistent dialogs. Brushes come from the theme, never hardcoded.</summary>
public static class UI
{
    private static Brush B(string key) => (Brush)Application.Current.Resources[key];

    public static Visibility Vis(bool v) => v ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility VisNot(bool v) => v ? Visibility.Collapsed : Visibility.Visible;

    public static string StatusText(OptStatus s) => s switch { OptStatus.Active => "ACTIVE", OptStatus.Review => "REVIEW", _ => "IDLE" };
    public static Brush StatusFg(OptStatus s) => s switch { OptStatus.Active => B("StatusSuccessBrush"), OptStatus.Review => B("StatusWarningBrush"), _ => B("TextSecondaryBrush") };
    public static Brush StatusBg(OptStatus s) => s switch { OptStatus.Active => B("StatusSuccessTintBrush"), OptStatus.Review => B("StatusWarningTintBrush"), _ => B("BgElevatedBrush") };

    public static string LogText(bool ok) => ok ? "SUCCESS" : "FAILED";
    public static Brush LogFg(bool ok) => B(ok ? "StatusSuccessBrush" : "StatusErrorBrush");
    public static Brush LogBg(bool ok) => B(ok ? "StatusSuccessTintBrush" : "StatusErrorTintBrush");

    public static Brush DotBrush(bool ok) => B(ok ? "StatusSuccessBrush" : "TextMutedBrush");

    public static InfoBarSeverity StatusSeverity(bool isError) => isError ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
    public static Brush ModeFg(bool dryRun) => B(dryRun ? "StatusWarningBrush" : "StatusSuccessBrush");
    public static Brush ModeBg(bool dryRun) => B(dryRun ? "StatusWarningTintBrush" : "StatusSuccessTintBrush");

    public static Brush ToolFg(ToolState s) => s switch
    {
        ToolState.Done => B("StatusSuccessBrush"),
        ToolState.Failed => B("StatusErrorBrush"),
        ToolState.Denied => B("TextSecondaryBrush"),
        ToolState.AwaitingApproval => B("StatusWarningBrush"),
        _ => B("AccentPrimaryBrush"),
    };

    public static Brush ToolBg(ToolState s) => s switch
    {
        ToolState.Done => B("StatusSuccessTintBrush"),
        ToolState.Failed => B("StatusErrorTintBrush"),
        ToolState.Denied => B("BgElevatedBrush"),
        ToolState.AwaitingApproval => B("StatusWarningTintBrush"),
        _ => B("AccentTintBrush"),
    };

    public static string ToolGlyph(ToolState s) => s switch
    {
        ToolState.Done => "\uE73E",
        ToolState.Failed => "\uEA39",
        ToolState.Denied => "\uE711",
        ToolState.AwaitingApproval => "\uE7BA",
        _ => "\uE945",
    };

    public static Brush GameStateFg(GameState s) => s switch
    {
        GameState.Optimized => B("StatusSuccessBrush"),
        GameState.Ready => B("StatusInfoBrush"),
        _ => B("TextSecondaryBrush"),
    };

    public static Brush GameStateBg(GameState s) => s switch
    {
        GameState.Optimized => B("StatusSuccessTintBrush"),
        GameState.Ready => B("StatusInfoTintBrush"),
        _ => B("BgElevatedBrush"),
    };

    public static Brush AntiCheatFg(string ac) => string.IsNullOrWhiteSpace(ac) || ac.Contains("Standard", StringComparison.OrdinalIgnoreCase)
        ? B("TextSecondaryBrush")
        : B("StatusWarningBrush");

    public static Brush AntiCheatBg(string ac) => string.IsNullOrWhiteSpace(ac) || ac.Contains("Standard", StringComparison.OrdinalIgnoreCase)
        ? B("BgElevatedBrush")
        : B("StatusWarningTintBrush");

    /// <summary>Projects time-series samples onto a coordinated line + closed gradient polygon across host bounds.</summary>
    public static void UpdateAreaChart(FrameworkElement host, Polyline line, Polygon fill, IReadOnlyList<double> values, double maxValue)
    {
        double w = host.ActualWidth, h = host.ActualHeight;
        if (w <= 1 || h <= 1 || values.Count == 0 || maxValue <= 0)
        {
            line.Points = new PointCollection();
            fill.Points = new PointCollection();
            return;
        }

        var linePts = new PointCollection();
        var fillPts = new PointCollection { new Point(0, h) };
        double clampedMax = Math.Max(maxValue, 0.001);

        if (values.Count == 1)
        {
            double y = Math.Clamp(h - (values[0] / clampedMax) * h, 1, h - 1);
            linePts.Add(new Point(0, y));
            linePts.Add(new Point(w, y));
            fillPts.Add(new Point(0, y));
            fillPts.Add(new Point(w, y));
        }
        else
        {
            int last = values.Count - 1;
            for (int i = 0; i <= last; i++)
            {
                double x = (double)i / last * w;
                double y = Math.Clamp(h - (values[i] / clampedMax) * h, 1, h - 1);
                var pt = new Point(x, y);
                linePts.Add(pt);
                fillPts.Add(pt);
            }
        }

        fillPts.Add(new Point(w, h));
        line.Points = linePts;
        fill.Points = fillPts;
    }

    /// <summary>Presents a consistent dark-themed confirmation dialog before high-impact or destructive actions.</summary>
    public static async Task<bool> ConfirmAsync(XamlRoot? root, string title, string message, string confirmText = "Confirm", bool destructive = true)
    {
        if (root is null) return false;
        var dlg = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ElementTheme.Dark,
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Foreground = B("TextSecondaryBrush"),
                MaxWidth = 440,
            },
            PrimaryButtonText = confirmText,
            CloseButtonText = "Cancel",
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };
        if (destructive) dlg.PrimaryButtonStyle = (Style)Application.Current.Resources["DangerButtonStyle"];
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Presents a consistent dark-themed read-only info/details modal dialog.</summary>
    public static async Task ShowInfoDialogAsync(XamlRoot? root, string title, UIElement content, string closeText = "Close")
    {
        if (root is null) return;
        var dlg = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = ElementTheme.Dark,
            Title = title,
            Content = content,
            CloseButtonText = closeText,
            DefaultButton = ContentDialogButton.Close,
        };
        await dlg.ShowAsync();
    }
}
