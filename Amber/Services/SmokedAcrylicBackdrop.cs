using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Aether.Services;

/// <summary>
/// Smoked obsidian frosted desktop acrylic backdrop powered by WinUI DesktopAcrylicController.
/// Blurs desktop windows and wallpaper behind Aether while preserving dark-mode contrast.
/// </summary>
public sealed class SmokedAcrylicBackdrop : SystemBackdrop
{
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _configuration;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);

        if (_controller is not null || !DesktopAcrylicController.IsSupported())
            return;

        _configuration = GetDefaultSystemBackdropConfiguration(connectedTarget, xamlRoot);
        _configuration.Theme = SystemBackdropTheme.Dark;

        _controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Base,
            TintColor = Color.FromArgb(0xFF, 0x16, 0x16, 0x1E),
            TintOpacity = 0.24f,
            LuminosityOpacity = 0.44f,
            FallbackColor = Color.FromArgb(0xFF, 0x12, 0x12, 0x18),
        };

        _controller.SetSystemBackdropConfiguration(_configuration);
        _controller.AddSystemBackdropTarget(connectedTarget);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);

        _controller?.Dispose();
        _controller = null;
        _configuration = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(
        ICompositionSupportsSystemBackdrop target,
        XamlRoot xamlRoot)
    {
        if (_controller is null)
            return;

        base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
    }
}
