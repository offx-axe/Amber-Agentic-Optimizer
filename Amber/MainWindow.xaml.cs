using System.Collections.ObjectModel;
using Aether.Models;
using Aether.Pages;
using Aether.Services;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Aether;

public sealed partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    public AgentOrchestrator Orchestrator => AgentOrchestrator.Instance;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public KeyAuthService KeyAuth => KeyAuthService.Instance;
    public ObservableCollection<string> Crumbs { get; } = new() { "Amber", "Dashboard" };

    public IReadOnlyList<NavEntry> General { get; } = new List<NavEntry>
    {
        new("dashboard", "Dashboard", "\uE80F", typeof(DashboardPage)),
        new("telemetry", "System Telemetry", "\uE9D9", typeof(TelemetryPage)),
        new("agent", "AI Agent", "\uE99A", typeof(AgentConsolePage)),
        new("restore", "Restore Points", "\uE81C", typeof(RestorePointsPage)),
    };

    public IReadOnlyList<NavEntry> Tweaks { get; } = new List<NavEntry>
    {
        new("performance", "Performance", "\uEC4A", typeof(PerformancePage)),
        new("ram", "RAM Cleaner", "\uE964", typeof(RamCleanerPage)),
        new("tweaks", "Input & Tweaks", "\uE765", typeof(SystemInputPage)),
        new("debloat", "Debloating", "\uE74D", typeof(StoragePage)),
        new("network", "Networking", "\uE968", typeof(NetworkingPage)),
        new("services", "Services", "\uE912", typeof(ServicesPage)),
        new("games", "Game Profiles", "\uE7FC", typeof(GameProfilesPage)),
        new("emulator", "Emulator ADB", "\uE8EA", typeof(EmulatorAdbPage)),
        new("startup", "Startup Apps", "\uE7B5", typeof(StartupPage)),
    };

    private bool _syncing;
    private string? _currentKey;
    private bool _loaded;

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        Title = "Amber";
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Aether.ico");
        if (File.Exists(icoPath)) AppWindow.SetIcon(icoPath);

        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new SmokedAcrylicBackdrop();
        if (!Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            RootGrid.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["BgCanvasBrush"];
        SetTitleBar(KeyAuth.IsAuthenticated ? TitleBarDragRegion : AuthDragRegion);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1360, 860));
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op)
        {
            op.PreferredMinimumWidth = 860;
            op.PreferredMinimumHeight = 600;
        }

        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 0xC8, 0xC8, 0xD2);
        tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);
        tb.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 0xFA, 0xFA, 0xFC);
        tb.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF);

        KeyAuth.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(KeyAuthService.IsAuthenticated)) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                SetTitleBar(KeyAuth.IsAuthenticated ? TitleBarDragRegion : AuthDragRegion);
                if (KeyAuth.IsAuthenticated)
                {
                    if (ContentFrame.Content is DashboardPage dp) dp.ReplayTelemetryStagger();
                    Safety.PostStatus($"Signed in to {KeyAuthService.AppName} as {KeyAuth.Username} ({KeyAuth.SubscriptionName}).");
                }
            });
        };

        GeneralNav.SelectedIndex = 0; // triggers first navigation
        SettingsButton.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator
        {
            Modifiers = Windows.System.VirtualKeyModifiers.Control,
            Key = (Windows.System.VirtualKey)188,
        });
        ContentFrame.NavigationFailed += (_, e) =>
        {
            LogCrash("NavigationFailed", e.Exception);
            Safety.PostStatus("Navigation failed: " + e.Exception?.Message, isError: true);
        };
        _ = Orchestrator.TestActiveKeyAsync();
        Closed += (_, _) =>
        {
            TimerResolutionService.Instance.Reset();
            HardwareSensorHub.Instance.Dispose();
        };
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || (sender as ListView)?.SelectedItem is not NavEntry entry) return;
        _syncing = true;
        (ReferenceEquals(sender, GeneralNav) ? TweaksNav : GeneralNav).SelectedItem = null;
        _syncing = false;
        Navigate(entry);
    }

    private void Navigate(NavEntry entry)
    {
        if (entry.Key == _currentKey) return; // already active: no-op
        _currentKey = entry.Key;

        Crumbs.Clear();
        Crumbs.Add("Amber");
        Crumbs.Add(entry.Title);

        // Transition is handled by MotionHelper.PlayEntrance inside each page, so suppress the built-in one.
        ContentFrame.Navigate(entry.PageType, entry.Title, new SuppressNavigationTransitionInfo());
    }

    /// <summary>Used by quick actions on pages. Selecting the item runs the normal navigation path.</summary>
    public void NavigateTo(string key)
    {
        var g = General.FirstOrDefault(n => n.Key == key);
        if (g is not null) { GeneralNav.SelectedItem = g; return; }
        var t = Tweaks.FirstOrDefault(n => n.Key == key);
        if (t is not null) TweaksNav.SelectedItem = t;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        _currentKey = "settings";
        _syncing = true; GeneralNav.SelectedItem = null; TweaksNav.SelectedItem = null; _syncing = false;
        Crumbs.Clear(); Crumbs.Add("Amber"); Crumbs.Add("Settings");
        try
        {
            ContentFrame.Navigate(typeof(SettingsPage), "Settings", new SuppressNavigationTransitionInfo());
        }
        catch (Exception ex)
        {
            LogCrash("Settings_Click", ex);
            Safety.PostStatus("Settings failed to open: " + ex.Message, isError: true);
        }
    }

    private static void LogCrash(string where, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aether");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "crash.log"), $"{DateTime.Now:O} [{where}]\n{ex}");
        }
        catch { }
    }

    private void StopAgent_Click(object sender, RoutedEventArgs e) => Orchestrator.RequestStop();

    private void TopBreadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0 && _currentKey != "dashboard") NavigateTo("dashboard");
    }

    private void ToggleDryRun_Click(object sender, RoutedEventArgs e)
    {
        Safety.DryRun = !Safety.DryRun;
        Safety.PostStatus(Safety.DryRun ? "Dry-Run simulation enabled. Changes will only be logged." : "Live mode active. Changes will be applied to Windows.");
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (Safety.TryRelaunchElevated()) Close();
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        if (SettingsService.Instance.Data.AutoRamCleanEnabled) _ = RamCleanerService.Instance;
        if (SettingsService.Instance.Data.ForegroundBoostEnabled) _ = ProcessBoosterService.Instance;
        _ = KeyAuth.InitializeAndTryAutoLoginAsync();
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (!await UI.ConfirmAsync(RootGrid.XamlRoot, "Sign out of KeyAuth?",
            $"You will be returned to the {KeyAuthService.AppName} sign-in screen and auto sign-in will be turned off.", "Sign Out", destructive: false))
            return;
        await KeyAuth.LogoutAsync(clearRemembered: true);
    }
}
