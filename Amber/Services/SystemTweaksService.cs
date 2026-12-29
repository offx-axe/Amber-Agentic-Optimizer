using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Aether.Services;

public sealed record RegSpec(
    RegistryHive Hive,
    string SubKey,
    string Name,
    RegistryValueKind Kind,
    object EnableValue,
    object? DisableValue = null)
{
    public bool DeleteOnDisable => DisableValue is null;
}

public sealed record SystemTweaksState(
    int DisplayDpiScalePercent,
    double TotalRamGb,
    bool MarkCApplied,
    bool KeyboardTuned,
    bool DesktopResponsive,
    bool GameDvrDisabled,
    bool GlobalFsoDisabled,
    int PrioritySeparationMode, // 0 = Stock/Other (0x02), 1 = Gaming Short/Var (0x26), 2 = Fixed Long (0x28)
    uint PrioritySeparationRaw,
    bool EnergyTelemetryDisabled,
    bool FastStartupDisabled,
    bool HibernationDisabled,
    bool Ntfs8dot3Disabled,
    bool TrimEnabled,
    bool PagingExecutiveDisabled,
    bool? MemoryCompressionDisabled,
    bool BackgroundUwpDisabled,
    bool ConsumerAdsDisabled,
    bool HagsEnabled,
    bool GameModeEnabled,
    bool WindowedOptEnabled,
    bool MpoDisabled,
    bool HvciDisabled,
    bool TelemetryDisabled,
    bool SearchBloatDisabled,
    bool? NvidiaTelemetryDisabled,
    bool BcdTimersForced,
    string BcdTimerDetail);

/// <summary>Table-driven Windows input, GameDVR, scheduler, memory, NTFS, and bloat optimization service with per-entry rollback.</summary>
public static class SystemTweaksService
{
    // ----- Win32 DPI & live Mouse/Keyboard SPI refresh -----
    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[]? pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    private const uint SPI_SETMOUSE = 0x0004;
    private const uint SPI_SETKEYBOARDDELAY = 0x0017;
    private const uint SPI_SETKEYBOARDSPEED = 0x000B;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    // Shared 1:1 vertical curve & stock Windows 10/11 default curves (MarkC Mouse Fix v2.x)
    private static readonly byte[] MarkCYCurve =
    {
        0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0x38,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0x70,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0xA8,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0xE0,0x00,0x00,0x00,0x00,0x00
    };

    private static readonly byte[] DefaultXCurve =
    {
        0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,
        0x15,0x6E,0x00,0x00,0x00,0x00,0x00,0x00,
        0x00,0x40,0x01,0x00,0x00,0x00,0x00,0x00,
        0x29,0xDC,0x03,0x00,0x00,0x00,0x00,0x00,
        0x00,0x00,0x28,0x00,0x00,0x00,0x00,0x00
    };

    private static readonly byte[] DefaultYCurve =
    {
        0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00,
        0xFD,0x11,0x01,0x00,0x00,0x00,0x00,0x00,
        0x00,0x24,0x04,0x00,0x00,0x00,0x00,0x00,
        0x00,0xFC,0x12,0x00,0x00,0x00,0x00,0x00,
        0x00,0xC0,0xBB,0x01,0x00,0x00,0x00,0x00
    };

    private static readonly Dictionary<int, byte[]> MarkCXCurvesByDpi = new()
    {
        [100] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0xC0,0xCC,0x0C,0x00,0x00,0x00,0x00,0x00, 0x80,0x99,0x19,0x00,0x00,0x00,0x00,0x00, 0x40,0x66,0x26,0x00,0x00,0x00,0x00,0x00, 0x00,0x33,0x33,0x00,0x00,0x00,0x00,0x00 },
        [125] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x10,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x20,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x30,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x40,0x00,0x00,0x00,0x00,0x00 },
        [150] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0x30,0x33,0x13,0x00,0x00,0x00,0x00,0x00, 0x60,0x66,0x26,0x00,0x00,0x00,0x00,0x00, 0x90,0x99,0x39,0x00,0x00,0x00,0x00,0x00, 0xC0,0xCC,0x4C,0x00,0x00,0x00,0x00,0x00 },
        [175] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0x60,0x66,0x16,0x00,0x00,0x00,0x00,0x00, 0xC0,0xCC,0x2C,0x00,0x00,0x00,0x00,0x00, 0x20,0x33,0x43,0x00,0x00,0x00,0x00,0x00, 0x80,0x99,0x59,0x00,0x00,0x00,0x00,0x00 },
        [200] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0x90,0x99,0x19,0x00,0x00,0x00,0x00,0x00, 0x20,0x33,0x33,0x00,0x00,0x00,0x00,0x00, 0xB0,0xCC,0x4C,0x00,0x00,0x00,0x00,0x00, 0x40,0x66,0x66,0x00,0x00,0x00,0x00,0x00 },
        [225] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0xC0,0xCC,0x1C,0x00,0x00,0x00,0x00,0x00, 0x80,0x99,0x39,0x00,0x00,0x00,0x00,0x00, 0x40,0x66,0x56,0x00,0x00,0x00,0x00,0x00, 0x00,0x33,0x73,0x00,0x00,0x00,0x00,0x00 },
        [250] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x20,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x40,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x60,0x00,0x00,0x00,0x00,0x00, 0x00,0x00,0x80,0x00,0x00,0x00,0x00,0x00 },
        [300] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0x60,0x66,0x26,0x00,0x00,0x00,0x00,0x00, 0xC0,0xCC,0x4C,0x00,0x00,0x00,0x00,0x00, 0x20,0x33,0x73,0x00,0x00,0x00,0x00,0x00, 0x80,0x99,0x99,0x00,0x00,0x00,0x00,0x00 },
        [350] = new byte[] { 0x00,0x00,0x00,0x00,0x00,0x00,0x00,0x00, 0xC0,0xCC,0x2C,0x00,0x00,0x00,0x00,0x00, 0x80,0x99,0x59,0x00,0x00,0x00,0x00,0x00, 0x40,0x66,0x86,0x00,0x00,0x00,0x00,0x00, 0x00,0x33,0xB3,0x00,0x00,0x00,0x00,0x00 },
    };

    private static IReadOnlyList<RegSpec> BuildMarkCSpecs(int dpiPercent)
    {
        var xCurve = MarkCXCurvesByDpi.GetValueOrDefault(dpiPercent, MarkCXCurvesByDpi[100]);
        const string mouseKey = @"Control Panel\Mouse";
        return new RegSpec[]
        {
            new(RegistryHive.CurrentUser, mouseKey, "MouseSensitivity", RegistryValueKind.String, "10", "10"),
            new(RegistryHive.CurrentUser, mouseKey, "MouseSpeed", RegistryValueKind.String, "0", "1"),
            new(RegistryHive.CurrentUser, mouseKey, "MouseThreshold1", RegistryValueKind.String, "0", "6"),
            new(RegistryHive.CurrentUser, mouseKey, "MouseThreshold2", RegistryValueKind.String, "0", "10"),
            new(RegistryHive.CurrentUser, mouseKey, "SmoothMouseXCurve", RegistryValueKind.Binary, xCurve, DefaultXCurve),
            new(RegistryHive.CurrentUser, mouseKey, "SmoothMouseYCurve", RegistryValueKind.Binary, MarkCYCurve, DefaultYCurve),
        };
    }

    private static readonly RegSpec[] KeyboardSpecs =
    {
        new(RegistryHive.CurrentUser, @"Control Panel\Keyboard", "KeyboardDelay", RegistryValueKind.String, "0", "1"),
        new(RegistryHive.CurrentUser, @"Control Panel\Keyboard", "KeyboardSpeed", RegistryValueKind.String, "31", "31"),
    };

    private static readonly RegSpec[] DesktopResponsiveSpecs =
    {
        new(RegistryHive.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", RegistryValueKind.String, "0", "400"),
        new(RegistryHive.CurrentUser, @"Control Panel\Desktop", "AutoEndTasks", RegistryValueKind.String, "1", "0"),
        new(RegistryHive.CurrentUser, @"Control Panel\Desktop", "HungAppTimeout", RegistryValueKind.String, "2000", "5000"),
        new(RegistryHive.CurrentUser, @"Control Panel\Desktop", "WaitToKillAppTimeout", RegistryValueKind.String, "2500", "20000"),
        new(RegistryHive.CurrentUser, @"Control Panel\Mouse", "MouseHoverTime", RegistryValueKind.String, "100", "400"),
    };

    private static readonly RegSpec[] ServiceShutdownSpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control", "WaitToKillServiceTimeout", RegistryValueKind.String, "2000", "5000"),
    };

    private static readonly RegSpec[] GameDvrUserSpecs =
    {
        new(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "ShowStartupPanel", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", RegistryValueKind.DWord, 0, null),
    };

    private static readonly RegSpec[] GameDvrPolicySpecs =
    {
        new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", RegistryValueKind.DWord, 0, null),
    };

    private static readonly RegSpec[] GlobalFsoSpecs =
    {
        new(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", RegistryValueKind.DWord, 2, 0),
        new(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_HonorUserFSEBehaviorMode", RegistryValueKind.DWord, 1, 0),
        new(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_DXGIHonorFSEWindowsCompatible", RegistryValueKind.DWord, 1, 0),
        new(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_FSEBehavior", RegistryValueKind.DWord, 2, null),
    };

    private static readonly RegSpec[] EnergyTelemetrySpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\EnergyEstimation\TaggedEnergy", "DisableTaggedEnergyLogging", RegistryValueKind.DWord, 1, 0),
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\EnergyEstimation\TaggedEnergy", "TelemetryMaxApplication", RegistryValueKind.DWord, 0, 250),
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\EnergyEstimation\TaggedEnergy", "TelemetryMaxTagPerApplication", RegistryValueKind.DWord, 0, 50),
    };

    private static readonly RegSpec[] FastStartupSpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", RegistryValueKind.DWord, 0, 1),
    };

    private static readonly RegSpec[] Ntfs8dot3Specs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "NtfsDisable8dot3NameCreation", RegistryValueKind.DWord, 1, 2),
    };

    private static readonly RegSpec[] TrimSpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\FileSystem", "DisableDeleteNotification", RegistryValueKind.DWord, 0, 0),
    };

    private static readonly RegSpec[] PagingExecSpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "DisablePagingExecutive", RegistryValueKind.DWord, 1, 0),
    };

    private static readonly RegSpec[] BackgroundUwpSpecs =
    {
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", RegistryValueKind.DWord, 1, 0),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "BackgroundAppGlobalToggle", RegistryValueKind.DWord, 0, 1),
    };

    private static readonly RegSpec[] ConsumerAdsUserSpecs =
    {
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SilentInstalledAppsEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SystemPaneSuggestionsEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SoftLandingEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "RotatingLockScreenOverlayEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", "SubscribedContent-310093Enabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSyncProviderNotifications", RegistryValueKind.DWord, 0, 1),
    };

    private static readonly RegSpec[] ConsumerAdsPolicySpecs =
    {
        new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", RegistryValueKind.DWord, 1, null),
        new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", RegistryValueKind.DWord, 0, null),
    };

    private static readonly RegSpec[] HagsSpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", RegistryValueKind.DWord, 2, 1),
    };

    private static readonly RegSpec[] GameModeSpecs =
    {
        new(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode", RegistryValueKind.DWord, 1, 0),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", RegistryValueKind.DWord, 1, 0),
    };

    private static readonly RegSpec[] MpoDisableSpecs =
    {
        new(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode", RegistryValueKind.DWord, 5, null),
    };

    private static readonly RegSpec[] HvciDisableSpecs =
    {
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled", RegistryValueKind.DWord, 0, 1),
    };

    private static readonly RegSpec[] TelemetryUserSpecs =
    {
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", RegistryValueKind.DWord, 0, null),
    };

    private static readonly RegSpec[] TelemetryPolicySpecs =
    {
        new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 0, null),
        new(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications", RegistryValueKind.DWord, 1, null),
    };

    private static readonly RegSpec[] SearchBloatSpecs =
    {
        new(RegistryHive.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", RegistryValueKind.DWord, 1, null),
        new(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", RegistryValueKind.DWord, 0, 1),
        new(RegistryHive.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1, null),
    };

    private const string DirectXGlobalPrefsPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string DirectXGlobalPrefsName = "DirectXUserGlobalSettings";
    private static readonly string[] ForcedBcdTimerFlags = { "useplatformclock", "useplatformtick", "disabledynamictick" };

    private const string PriorityControlPath = @"SYSTEM\CurrentControlSet\Control\PriorityControl";

    public static int GetPrimaryDpiScalePercent()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi == 0) return 100;
            int pct = (int)Math.Round(dpi / 96.0 * 100.0);
            int nearest = 100;
            int bestDiff = int.MaxValue;
            foreach (int k in MarkCXCurvesByDpi.Keys)
            {
                int diff = Math.Abs(k - pct);
                if (diff < bestDiff) { bestDiff = diff; nearest = k; }
            }
            return nearest;
        }
        catch { return 100; }
    }

    public static double GetTotalRamGb()
    {
        try
        {
            long bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            return bytes > 0 ? Math.Round(bytes / (1024.0 * 1024 * 1024), 1) : 0;
        }
        catch { return 0; }
    }

    public static async Task<SystemTweaksState> ReadStateAsync()
    {
        int dpi = GetPrimaryDpiScalePercent();
        double ramGb = GetTotalRamGb();

        bool markC = AreAllMatch(BuildMarkCSpecs(dpi).Take(4)) && ReadMarkCCurveMatch();
        bool kbd = AreAllMatch(KeyboardSpecs);
        bool desktop = AreAllMatch(DesktopResponsiveSpecs);
        bool gamedvr = AreAllMatch(GameDvrUserSpecs.Take(2));
        bool fso = AreAllMatch(GlobalFsoSpecs.Take(3));

        uint rawPrio = ReadDword(RegistryHive.LocalMachine, PriorityControlPath, "Win32PrioritySeparation") ?? 2;
        int prioMode = rawPrio == 0x26 ? 1 : rawPrio == 0x28 ? 2 : 0;

        bool energy = ReadDword(RegistryHive.LocalMachine, EnergyTelemetrySpecs[0].SubKey, EnergyTelemetrySpecs[0].Name) == 1;
        bool fastBootOff = ReadDword(RegistryHive.LocalMachine, FastStartupSpecs[0].SubKey, FastStartupSpecs[0].Name) == 0;
        bool ntfs83 = ReadDword(RegistryHive.LocalMachine, Ntfs8dot3Specs[0].SubKey, Ntfs8dot3Specs[0].Name) == 1;
        bool trimOn = (ReadDword(RegistryHive.LocalMachine, TrimSpecs[0].SubKey, TrimSpecs[0].Name) ?? 0) == 0;
        bool pagingOff = ReadDword(RegistryHive.LocalMachine, PagingExecSpecs[0].SubKey, PagingExecSpecs[0].Name) == 1;
        bool bgUwp = AreAllMatch(BackgroundUwpSpecs);
        bool adsOff = AreAllMatch(ConsumerAdsUserSpecs.Take(3));
        bool hags = ReadDword(RegistryHive.LocalMachine, HagsSpecs[0].SubKey, HagsSpecs[0].Name) == 2;
        bool gameMode = (ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled") ?? 1) != 0 &&
                        (ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode") ?? 1) != 0;
        bool windowedOpt = ReadDirectXGlobalFlag("SwapEffectUpgradeEnable") == "1";
        bool mpoOff = ReadDword(RegistryHive.LocalMachine, MpoDisableSpecs[0].SubKey, MpoDisableSpecs[0].Name) == 5;
        bool hvciOff = ReadDword(RegistryHive.LocalMachine, HvciDisableSpecs[0].SubKey, HvciDisableSpecs[0].Name) == 0;
        bool telemetryOff = AreAllMatch(TelemetryUserSpecs) &&
                            (!SafetyPolicy.Instance.IsElevated || AreAllMatch(TelemetryPolicySpecs));
        bool searchBloatOff = AreAllMatch(SearchBloatSpecs);

        var hiberTask = ReadHibernationDisabledAsync();
        var memCompTask = ReadMemoryCompressionDisabledAsync();
        var nvTelemTask = ReadNvidiaTelemetryDisabledAsync();
        var bcdTask = ReadBcdTimersAsync();
        await Task.WhenAll(hiberTask, memCompTask, nvTelemTask, bcdTask);

        return new SystemTweaksState(
            dpi, ramGb, markC, kbd, desktop, gamedvr, fso,
            prioMode, rawPrio, energy, fastBootOff,
            hiberTask.Result, ntfs83, trimOn, pagingOff,
            memCompTask.Result, bgUwp, adsOff,
            hags, gameMode, windowedOpt, mpoOff, hvciOff,
            telemetryOff, searchBloatOff, nvTelemTask.Result,
            bcdTask.Result.Forced, bcdTask.Result.Detail);
    }

    // ----- Apply / Revert Tweak Entry Points -----
    public static Task<(bool Ok, string Message)> SetMarkC1To1Async(bool enable)
    {
        int dpi = GetPrimaryDpiScalePercent();
        var res = ApplySpecs("MarkC 1:1 Pointer Scale", BuildMarkCSpecs(dpi), enable);
        if (res.Ok)
        {
            int[] mouseParams = enable ? new[] { 0, 0, 0 } : new[] { 6, 10, 1 };
            SystemParametersInfo(SPI_SETMOUSE, 0, mouseParams, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        return Task.FromResult(res.Ok
            ? (true, enable ? $"Applied MarkC 1:1 pointer curve for {dpi}% DPI (sign out to reload kernel curve)." : "Restored Windows default pointer acceleration curves.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetKeyboardResponseAsync(bool enable)
    {
        var res = ApplySpecs("Keyboard Repeat Tuning", KeyboardSpecs, enable);
        if (res.Ok)
        {
            SystemParametersInfo(SPI_SETKEYBOARDDELAY, enable ? 0u : 1u, IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            SystemParametersInfo(SPI_SETKEYBOARDSPEED, 31u, IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        return Task.FromResult(res.Ok
            ? (true, enable ? "Keyboard repeat delay set to minimum (250 ms) and max rate." : "Keyboard repeat settings restored to defaults.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetDesktopResponsiveAsync(bool enable)
    {
        var list = new List<RegSpec>(DesktopResponsiveSpecs);
        if (SafetyPolicy.Instance.IsElevated) list.AddRange(ServiceShutdownSpecs);
        var res = ApplySpecs("Desktop Responsiveness", list, enable);
        return Task.FromResult(res.Ok
            ? (true, enable ? "Menu delay and hung app shutdown timeouts tightened safely." : "Desktop menu & shutdown timeouts restored to Windows defaults.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetGameDvrDisabledAsync(bool disable)
    {
        var list = new List<RegSpec>(GameDvrUserSpecs);
        if (SafetyPolicy.Instance.IsElevated) list.AddRange(GameDvrPolicySpecs);
        var res = ApplySpecs("GameDVR Background Capture", list, disable);
        return Task.FromResult(res.Ok
            ? (true, disable ? "GameDVR background capture and Game Bar tips disabled." : "GameDVR capture settings restored.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetGlobalFsoDisabledAsync(bool disable)
    {
        var res = ApplySpecs("Global FSO Opt-Out", GlobalFsoSpecs, disable);
        return Task.FromResult(res.Ok
            ? (true, disable ? "Global Fullscreen Optimizations opt-out applied (prefer legacy exclusive fullscreen)." : "Global Fullscreen Optimizations restored to Windows default.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetPrioritySeparationAsync(int mode)
    {
        int target = mode switch { 1 => 0x26, 2 => 0x28, _ => 0x02 };
        var spec = new RegSpec(RegistryHive.LocalMachine, PriorityControlPath, "Win32PrioritySeparation", RegistryValueKind.DWord, target, 0x02);
        var res = ApplySpecs($"Processor Scheduling (0x{target:X2})", new[] { spec }, enable: true);
        return Task.FromResult(res.Ok
            ? (true, $"Win32PrioritySeparation set to 0x{target:X2}.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetEnergyTelemetryDisabledAsync(bool disable) =>
        Task.FromResult(ApplySpecs("Tagged Energy Telemetry", EnergyTelemetrySpecs, disable));

    public static Task<(bool Ok, string Message)> SetFastStartupDisabledAsync(bool disable) =>
        Task.FromResult(ApplySpecs("Fast Startup (Hiberboot)", FastStartupSpecs, disable));

    public static Task<(bool Ok, string Message)> SetNtfs8dot3DisabledAsync(bool disable) =>
        Task.FromResult(ApplySpecs("NTFS 8.3 Short Names", Ntfs8dot3Specs, disable));

    public static Task<(bool Ok, string Message)> EnsureTrimEnabledAsync() =>
        Task.FromResult(ApplySpecs("SSD TRIM Notifications", TrimSpecs, enable: true));

    public static Task<(bool Ok, string Message)> SetPagingExecutiveDisabledAsync(bool disable) =>
        Task.FromResult(ApplySpecs("Disable Kernel Paging Executive", PagingExecSpecs, disable));

    public static Task<(bool Ok, string Message)> SetBackgroundUwpDisabledAsync(bool disable) =>
        Task.FromResult(ApplySpecs("Background UWP Apps", BackgroundUwpSpecs, disable));

    public static Task<(bool Ok, string Message)> SetConsumerAdsDisabledAsync(bool disable)
    {
        var list = new List<RegSpec>(ConsumerAdsUserSpecs);
        if (SafetyPolicy.Instance.IsElevated) list.AddRange(ConsumerAdsPolicySpecs);
        var res = ApplySpecs("Consumer Suggestions & Ads", list, disable);
        return Task.FromResult(res.Ok
            ? (true, disable ? "Windows advertising, timeline feed, and silent app suggestions disabled." : "Windows suggestions & tips restored.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetHagsEnabledAsync(bool enable)
    {
        var res = ApplySpecs("Hardware-Accelerated GPU Scheduling", HagsSpecs, enable);
        return Task.FromResult(res.Ok
            ? (true, enable ? "HAGS enabled (HwSchMode=2). Reboot required to take effect." : "HAGS disabled (HwSchMode=1). Reboot required.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetGameModeEnabledAsync(bool enable) =>
        Task.FromResult(ApplySpecs("Windows Game Mode", GameModeSpecs, enable));

    public static Task<(bool Ok, string Message)> SetWindowedOptEnabledAsync(bool enable)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
            using var read = baseKey.OpenSubKey(DirectXGlobalPrefsPath, false);
            bool existed = read?.GetValueNames().Contains(DirectXGlobalPrefsName, StringComparer.OrdinalIgnoreCase) == true;
            string? prev = existed ? read!.GetValue(DirectXGlobalPrefsName)?.ToString() : null;

            var pairs = ParseSemicolonPairs(prev);
            if (enable) pairs["SwapEffectUpgradeEnable"] = "1";
            else pairs.Remove("SwapEffectUpgradeEnable");

            string next = string.Join(";", pairs.Select(kv => $"{kv.Key}={kv.Value}"));
            if (next.Length > 0) next += ";";

            using var write = baseKey.CreateSubKey(DirectXGlobalPrefsPath, true);
            if (next.Length == 0 && !existed) write.DeleteValue(DirectXGlobalPrefsName, false);
            else write.SetValue(DirectXGlobalPrefsName, next, RegistryValueKind.String);

            RollbackService.Instance.Push("Windowed-Game Optimizations", () =>
            {
                using var bk = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
                using var wk = bk.CreateSubKey(DirectXGlobalPrefsPath, true);
                if (!existed || prev is null) wk.DeleteValue(DirectXGlobalPrefsName, false);
                else wk.SetValue(DirectXGlobalPrefsName, prev, RegistryValueKind.String);
                return Task.FromResult((true, ""));
            });
            return Task.FromResult((true, enable ? "Windowed-game swap-effect optimizations enabled." : "Windowed-game optimizations restored."));
        }
        catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
    }

    public static Task<(bool Ok, string Message)> SetMpoDisabledAsync(bool disable)
    {
        var res = ApplySpecs("Disable Multi-Plane Overlay (MPO)", MpoDisableSpecs, disable);
        return Task.FromResult(res.Ok
            ? (true, disable ? "DWM Multi-Plane Overlay disabled (OverlayTestMode=5). Sign out or reboot to apply." : "Stock DWM Multi-Plane Overlay restored.")
            : res);
    }

    public static Task<(bool Ok, string Message)> SetHvciDisabledAsync(bool disable)
    {
        var res = ApplySpecs("Memory Integrity (HVCI)", HvciDisableSpecs, disable);
        return Task.FromResult(res.Ok
            ? (true, disable ? "HVCI Memory Integrity disabled for higher CPU game FPS. Reboot required." : "HVCI Memory Integrity re-enabled. Reboot required.")
            : res);
    }

    public static async Task<(bool Ok, string Message)> SetTelemetryDisabledAsync(bool disable)
    {
        var specs = new List<RegSpec>(TelemetryUserSpecs);
        if (SafetyPolicy.Instance.IsElevated) specs.AddRange(TelemetryPolicySpecs);
        var res = ApplySpecs("Windows Telemetry Policies", specs, disable);
        if (!res.Ok) return res;
        if (SafetyPolicy.Instance.IsElevated)
            await ConfigureServiceStartAsync("DiagTrack", disable);
        return (true, disable ? "Windows telemetry policies and DiagTrack disabled." : "Windows telemetry defaults restored.");
    }

    public static Task<(bool Ok, string Message)> SetSearchBloatDisabledAsync(bool disable) =>
        Task.FromResult(ApplySpecs("Web Search, Suggestions & Copilot", SearchBloatSpecs, disable));

    public static async Task<(bool Ok, string Message)> SetNvidiaTelemetryDisabledAsync(bool disable)
    {
        bool any = false;
        if (await ConfigureServiceStartAsync("NvTelemetryContainer", disable)) any = true;
        string psCmd = disable
            ? "Get-ScheduledTask -TaskName 'NvTm*' -ErrorAction SilentlyContinue | Disable-ScheduledTask -ErrorAction SilentlyContinue"
            : "Get-ScheduledTask -TaskName 'NvTm*' -ErrorAction SilentlyContinue | Enable-ScheduledTask -ErrorAction SilentlyContinue";
        var (code, o, _) = await ProcessRunner.PowerShellAsync($"@({psCmd}).Count");
        if (code == 0 && int.TryParse(o.Trim(), out int cnt) && cnt > 0) any = true;
        if (!any) return (false, "No NVIDIA telemetry service or scheduled tasks found on this PC.");
        RollbackService.Instance.Push("NVIDIA Telemetry", async () =>
        {
            string undoPs = disable
                ? "Get-ScheduledTask -TaskName 'NvTm*' -ErrorAction SilentlyContinue | Enable-ScheduledTask -ErrorAction SilentlyContinue"
                : "Get-ScheduledTask -TaskName 'NvTm*' -ErrorAction SilentlyContinue | Disable-ScheduledTask -ErrorAction SilentlyContinue";
            await ConfigureServiceStartAsync("NvTelemetryContainer", !disable);
            await ProcessRunner.PowerShellAsync(undoPs);
            return (true, "");
        });
        return (true, disable ? "NVIDIA telemetry container and reporting tasks disabled." : "NVIDIA telemetry restored.");
    }

    public static async Task<(bool Ok, string Message)> ResetBcdTimersAsync()
    {
        var (_, enumOut, err) = await ProcessRunner.RunAsync("bcdedit", "/enum {current}");
        var toDelete = ParseForcedBcdFlags(enumOut);
        if (toDelete.Count == 0)
            return (true, "Stock Invariant TSC timers are already active (no forced useplatformclock/tick overrides).");

        var deleted = new List<(string Key, string Value)>();
        foreach (var (key, val) in toDelete)
        {
            var (code, o, e) = await ProcessRunner.RunAsync("bcdedit", $"/deletevalue {{current}} {key}");
            if (code == 0) deleted.Add((key, val));
            else return (false, string.IsNullOrWhiteSpace(e) ? $"Needs Administrator rights to update BCDEdit ({o.Trim()})." : e.Trim());
        }

        RollbackService.Instance.Push("BCDEdit Stock Timers", async () =>
        {
            foreach (var (k, v) in deleted)
                await ProcessRunner.RunAsync("bcdedit", $"/set {{current}} {k} {v}");
            return (true, "");
        });
        return (true, $"Removed forced timer flags ({string.Join(", ", deleted.Select(d => d.Key))}). Reboot to apply stock TSC.");
    }

    public static async Task<(bool Ok, string Summary)> CheckWindowsHealthAsync()
    {
        var (code, o, err) = await ProcessRunner.RunAsync("dism.exe", "/Online /Cleanup-Image /CheckHealth", 30000);
        string combined = (o + "\n" + err).Trim();
        if (code == 740)
            return (false, "Needs Administrator rights to inspect DISM component store integrity.");
        bool healthy = code == 0 && (combined.Contains("No component store corruption detected", StringComparison.OrdinalIgnoreCase) ||
                                     combined.Contains("completed successfully", StringComparison.OrdinalIgnoreCase));
        if (healthy)
            return (true, "Healthy: No Windows component store corruption detected (DISM /CheckHealth passed).");
        string tail = combined.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? $"DISM exited {code}";
        return (code == 0, tail.Length > 180 ? tail[..180] : tail);
    }

    public static async Task<(bool Ok, string Message)> SetHibernationDisabledAsync(bool disable)
    {
        string arg = disable ? "/hibernate off" : "/hibernate on";
        string undoArg = disable ? "/hibernate on" : "/hibernate off";
        var (code, o, err) = await ProcessRunner.RunAsync("powercfg", arg);
        if (code != 0)
            return (false, string.IsNullOrWhiteSpace(err) ? $"Needs Administrator rights to configure hibernation ({o.Trim()})." : err.Trim());

        RollbackService.Instance.Push("Hibernation State", async () =>
        {
            var (rc, _, rerr) = await ProcessRunner.RunAsync("powercfg", undoArg);
            return (rc == 0, rc == 0 ? "" : rerr.Trim());
        });
        return (true, disable ? "Hibernation disabled and hiberfil.sys reclaimed." : "Hibernation re-enabled.");
    }

    public static async Task<(bool Ok, string Message)> SetMemoryCompressionDisabledAsync(bool disable)
    {
        string cmd = disable ? "Disable-MMAgent -MemoryCompression" : "Enable-MMAgent -MemoryCompression";
        string undoCmd = disable ? "Enable-MMAgent -MemoryCompression" : "Disable-MMAgent -MemoryCompression";
        var (code, _, err) = await ProcessRunner.PowerShellAsync(cmd);
        if (code != 0)
            return (false, string.IsNullOrWhiteSpace(err) ? "Needs Administrator rights to change Memory Compression." : err.Trim().Split('\n')[0]);

        RollbackService.Instance.Push("Memory Compression", async () =>
        {
            var (rc, _, rerr) = await ProcessRunner.PowerShellAsync(undoCmd);
            return (rc == 0, rc == 0 ? "" : rerr.Trim());
        });
        return (true, disable ? "Windows Memory Compression disabled." : "Windows Memory Compression enabled.");
    }

    // ----- Shared Registry Snapshot / Apply / Rollback Engine -----
    public static (bool Ok, string Message) ApplySpecs(string label, IReadOnlyList<RegSpec> specs, bool enable)
    {
        var snapshots = new List<(RegSpec Spec, bool Existed, object? Value, RegistryValueKind Kind)>();
        try
        {
            foreach (var s in specs)
            {
                using var baseKey = RegistryKey.OpenBaseKey(s.Hive, RegistryView.Default);
                using var read = baseKey.OpenSubKey(s.SubKey, false);
                bool existed = false;
                object? prev = null;
                RegistryValueKind prevKind = s.Kind;
                if (read is not null && read.GetValueNames().Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                {
                    existed = true;
                    prev = read.GetValue(s.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    prevKind = read.GetValueKind(s.Name);
                }
                snapshots.Add((s, existed, prev, prevKind));

                using var write = baseKey.CreateSubKey(s.SubKey, true);
                if (enable)
                {
                    write.SetValue(s.Name, s.EnableValue, s.Kind);
                }
                else if (s.DeleteOnDisable)
                {
                    write.DeleteValue(s.Name, false);
                }
                else
                {
                    write.SetValue(s.Name, s.DisableValue!, s.Kind);
                }
            }

            RollbackService.Instance.Push(label, () =>
            {
                try
                {
                    foreach (var (spec, existed, prev, prevKind) in snapshots)
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(spec.Hive, RegistryView.Default);
                        using var write = baseKey.CreateSubKey(spec.SubKey, true);
                        if (!existed || prev is null) write.DeleteValue(spec.Name, false);
                        else write.SetValue(spec.Name, prev, prevKind);
                    }
                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });

            return (true, $"{label} {(enable ? "applied" : "reverted")}.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"Needs Administrator rights to update {label}.");
        }
        catch (Exception ex)
        {
            return (false, $"{label} failed: {ex.Message}");
        }
    }

    public static bool AreAllMatch(IEnumerable<RegSpec> specs)
    {
        try
        {
            foreach (var s in specs)
            {
                using var baseKey = RegistryKey.OpenBaseKey(s.Hive, RegistryView.Default);
                using var k = baseKey.OpenSubKey(s.SubKey, false);
                var val = k?.GetValue(s.Name);
                if (val is null) return false;
                if (s.EnableValue is byte[] targetBytes)
                {
                    if (val is not byte[] cur || !cur.SequenceEqual(targetBytes)) return false;
                }
                else if (s.EnableValue is int ti)
                {
                    if (val is not int ci || ci != ti) return false;
                }
                else if (!string.Equals(val.ToString(), s.EnableValue.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }
        catch { return false; }
    }

    public static uint? ReadDword(RegistryHive hive, string subKey, string name)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var k = baseKey.OpenSubKey(subKey, false);
            var val = k?.GetValue(name);
            return val is int i ? unchecked((uint)i) : null;
        }
        catch { return null; }
    }

    private static bool ReadMarkCCurveMatch()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Mouse", false);
            return k?.GetValue("SmoothMouseYCurve") is byte[] y && y.SequenceEqual(MarkCYCurve);
        }
        catch { return false; }
    }

    private static async Task<bool> ReadHibernationDisabledAsync()
    {
        try
        {
            var (code, o, _) = await ProcessRunner.RunAsync("powercfg", "/availablesleepstates");
            if (code == 0 && !string.IsNullOrWhiteSpace(o))
            {
                if (o.Contains("Hibernation has not been enabled", StringComparison.OrdinalIgnoreCase) ||
                    o.Contains("hibernate has been disabled", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (o.Contains("Hibernate", StringComparison.OrdinalIgnoreCase) &&
                    !o.Contains("following sleep states are not available", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            if (k?.GetValue("HibernateEnabled") is int h) return h == 0;
        }
        catch { }
        return false;
    }

    private static async Task<bool?> ReadMemoryCompressionDisabledAsync()
    {
        try
        {
            var (code, o, _) = await ProcessRunner.PowerShellAsync("(Get-MMAgent).MemoryCompression");
            if (code == 0 && bool.TryParse(o.Trim(), out bool enabled))
                return !enabled;
        }
        catch { }
        return null;
    }

    private static Dictionary<string, string> ParseSemicolonPairs(string? raw)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return dict;
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && eq < part.Length - 1)
                dict[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        return dict;
    }

    private static string? ReadDirectXGlobalFlag(string name)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(DirectXGlobalPrefsPath, false);
            return ParseSemicolonPairs(k?.GetValue(DirectXGlobalPrefsName)?.ToString()).TryGetValue(name, out var val) ? val : null;
        }
        catch { return null; }
    }

    private static async Task<bool> ConfigureServiceStartAsync(string serviceName, bool disable)
    {
        var (qCode, qOut, _) = await ProcessRunner.RunAsync("sc.exe", $"qc {serviceName}");
        if (qCode != 0 || string.IsNullOrWhiteSpace(qOut)) return false;
        string prevStart = qOut.Contains("DISABLED", StringComparison.OrdinalIgnoreCase) ? "disabled"
            : qOut.Contains("AUTO_START", StringComparison.OrdinalIgnoreCase) ? "auto" : "demand";
        if (disable)
        {
            await ProcessRunner.RunAsync("sc.exe", $"stop {serviceName}");
            var (c, _, _) = await ProcessRunner.RunAsync("sc.exe", $"config {serviceName} start= disabled");
            if (c == 0)
            {
                RollbackService.Instance.Push($"{serviceName} Startup", async () =>
                {
                    await ProcessRunner.RunAsync("sc.exe", $"config {serviceName} start= {prevStart}");
                    return (true, "");
                });
            }
            return c == 0;
        }
        else
        {
            var (c, _, _) = await ProcessRunner.RunAsync("sc.exe", $"config {serviceName} start= demand");
            return c == 0;
        }
    }

    private static async Task<bool?> ReadNvidiaTelemetryDisabledAsync()
    {
        try
        {
            var (code, o, _) = await ProcessRunner.PowerShellAsync(
                "$s = Get-Service NvTelemetryContainer -ErrorAction SilentlyContinue; " +
                "$t = @(Get-ScheduledTask -TaskName 'NvTm*' -ErrorAction SilentlyContinue); " +
                "if ($null -eq $s -and $t.Count -eq 0) { 'NONE' } " +
                "elseif (($null -eq $s -or $s.StartType -eq 'Disabled') -and (@($t | Where-Object State -ne 'Disabled').Count -eq 0)) { 'OFF' } else { 'ON' }");
            if (code == 0)
            {
                return o.Trim() switch { "OFF" => true, "ON" => false, _ => null };
            }
        }
        catch { }
        return null;
    }

    private static List<(string Key, string Value)> ParseForcedBcdFlags(string bcdOutput)
    {
        var found = new List<(string Key, string Value)>();
        if (string.IsNullOrWhiteSpace(bcdOutput)) return found;
        foreach (var rawLine in bcdOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && ForcedBcdTimerFlags.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
                found.Add((parts[0].ToLowerInvariant(), parts[1].Trim()));
        }
        return found;
    }

    private static async Task<(bool Forced, string Detail)> ReadBcdTimersAsync()
    {
        try
        {
            var (code, o, _) = await ProcessRunner.RunAsync("bcdedit", "/enum {current}");
            if (code != 0) return (false, "Stock Invariant TSC (run elevated to inspect BCDEdit)");
            var flags = ParseForcedBcdFlags(o);
            if (flags.Count == 0) return (false, "Clean: Invariant TSC defaults (no forced HPET/tick overrides)");
            return (true, "Forced override detected: " + string.Join(", ", flags.Select(f => $"{f.Key}={f.Value}")));
        }
        catch { return (false, "BCDEdit timer check unavailable"); }
    }
}
