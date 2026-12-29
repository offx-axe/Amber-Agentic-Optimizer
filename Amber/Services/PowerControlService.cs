using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Aether.Services;

public sealed record PowerStateSnapshot(
    string ActiveSchemeGuid,
    string ActiveSchemeName,
    int? MinCoresPercent,
    int? BoostMode,
    int? IdleDisable,
    int? PcieAspm,
    bool ThrottleGuardEnabled);

/// <summary>Shared Windows power scheme and processor/PCIe power setting controller.</summary>
public static class PowerControlService
{
    public const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    public const string HighPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    public const string PowerSaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";

    private const string SubProcessor = "54533251-82be-4824-96c1-47b60b740d00";
    private const string CpMinCores = "0cc5b647-c1df-4637-891a-dec35c318583";
    private const string PerfBoostMode = "be337238-0d82-4146-a960-4f3749d470c7";
    private const string IdleDisable = "5d76a2ca-e8c0-402f-a133-2158492d58ad";

    private const string SubPciExpress = "501a4d13-42af-4429-9fd1-a8218c268e20";
    private const string AspmGuid = "ee12f906-d277-404b-b6da-e5fa1a576df5";

    private const string ThrottleRegPath = @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling";

    public static async Task<(string Guid, string Name)> GetActiveSchemeAsync()
    {
        var (code, o, _) = await ProcessRunner.RunAsync("powercfg", "/getactivescheme");
        if (code == 0)
        {
            var m = Regex.Match(o, @"GUID:\s*([0-9a-fA-F-]{36})\s*\((.*?)\)");
            if (m.Success) return (m.Groups[1].Value, m.Groups[2].Value);
        }
        return ("", "Unknown");
    }

    public static async Task<List<(string Guid, string Name, bool Active)>> ListSchemesAsync()
    {
        var list = new List<(string, string, bool)>();
        var (_, o, _) = await ProcessRunner.RunAsync("powercfg", "/list");
        foreach (Match m in Regex.Matches(o, @"GUID:\s*([0-9a-fA-F-]{36})\s*\((.*?)\)(\s*\*)?"))
            list.Add((m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success));
        return list;
    }

    public static async Task<int?> QuerySettingAcAsync(string subgroupGuid, string settingGuid)
    {
        var (code, o, _) = await ProcessRunner.RunAsync("powercfg", $"/qh SCHEME_CURRENT {subgroupGuid} {settingGuid}");
        if (code != 0) return null;
        var m = Regex.Match(o, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
        return m.Success ? Convert.ToInt32(m.Groups[1].Value, 16) : null;
    }

    public static async Task<(int? Ac, int? Dc)> QuerySettingAcDcAsync(string subgroupGuid, string settingGuid)
    {
        var (code, o, _) = await ProcessRunner.RunAsync("powercfg", $"/qh SCHEME_CURRENT {subgroupGuid} {settingGuid}");
        if (code != 0) return (null, null);
        var ac = Regex.Match(o, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
        var dc = Regex.Match(o, @"Current DC Power Setting Index:\s*0x([0-9a-fA-F]+)");
        return (
            ac.Success ? Convert.ToInt32(ac.Groups[1].Value, 16) : null,
            dc.Success ? Convert.ToInt32(dc.Groups[1].Value, 16) : null
        );
    }

    public static bool ReadThrottleGuardEnabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(ThrottleRegPath);
            var val = k?.GetValue("PowerThrottlingOff");
            return val is not int i || i == 0;
        }
        catch { return true; }
    }

    public static async Task<PowerStateSnapshot> ReadSnapshotAsync()
    {
        var activeTask = GetActiveSchemeAsync();
        var parkTask = QuerySettingAcAsync(SubProcessor, CpMinCores);
        var boostTask = QuerySettingAcAsync(SubProcessor, PerfBoostMode);
        var idleTask = QuerySettingAcAsync(SubProcessor, IdleDisable);
        var aspmTask = QuerySettingAcAsync(SubPciExpress, AspmGuid);
        await Task.WhenAll(activeTask, parkTask, boostTask, idleTask, aspmTask);

        var (guid, name) = activeTask.Result;
        return new PowerStateSnapshot(guid, name, parkTask.Result, boostTask.Result, idleTask.Result, aspmTask.Result, ReadThrottleGuardEnabled());
    }

    public static async Task<(bool Ok, string Message)> ActivatePlanAsync(string preferredGuid, string friendlyName)
    {
        var prev = await GetActiveSchemeAsync();
        var schemes = await ListSchemesAsync();

        string? targetGuid = schemes.FirstOrDefault(s =>
            string.Equals(s.Guid, preferredGuid, StringComparison.OrdinalIgnoreCase) ||
            s.Name.Contains(friendlyName, StringComparison.OrdinalIgnoreCase)).Guid;

        if (string.IsNullOrEmpty(targetGuid))
        {
            var (dupCode, dupOut, dupErr) = await ProcessRunner.RunAsync("powercfg", $"-duplicatescheme {preferredGuid}");
            if (dupCode != 0)
            {
                // On Modern Standby systems, Ultimate/Power Saver duplicate may fail; fallback to High Performance
                if (preferredGuid == UltimateGuid)
                    (dupCode, dupOut, dupErr) = await ProcessRunner.RunAsync("powercfg", $"-duplicatescheme {HighPerfGuid}");
                if (dupCode != 0)
                    return (false, string.IsNullOrWhiteSpace(dupErr) ? "Power plan is unavailable on this hardware/OS configuration." : dupErr.Trim());
            }
            var m = Regex.Match(dupOut, @"GUID:\s*([0-9a-fA-F-]{36})");
            targetGuid = m.Success ? m.Groups[1].Value : preferredGuid;
        }

        var (code, _, err) = await ProcessRunner.RunAsync("powercfg", $"/setactive {targetGuid}");
        if (code != 0)
            return (false, string.IsNullOrWhiteSpace(err) ? $"powercfg /setactive failed ({code})." : err.Trim());

        if (!string.IsNullOrEmpty(prev.Guid) && !string.Equals(prev.Guid, targetGuid, StringComparison.OrdinalIgnoreCase))
        {
            RollbackService.Instance.Push($"Power plan -> {prev.Name}", async () =>
            {
                var (rc, _, rerr) = await ProcessRunner.RunAsync("powercfg", $"/setactive {prev.Guid}");
                return (rc == 0, rc == 0 ? "" : rerr.Trim());
            });
        }
        return (true, $"Active power scheme set to {friendlyName} ({targetGuid}).");
    }

    private static async Task<(bool Ok, string Message)> SetProcessorOrPcieValueAsync(
        string label, string subgroupGuid, string settingGuid, int acValue, int? dcValue = null)
    {
        var (prevAc, prevDc) = await QuerySettingAcDcAsync(subgroupGuid, settingGuid);
        var (c1, _, e1) = await ProcessRunner.RunAsync("powercfg", $"/setacvalueindex SCHEME_CURRENT {subgroupGuid} {settingGuid} {acValue}");
        int dc = dcValue ?? acValue;
        var (c2, _, e2) = await ProcessRunner.RunAsync("powercfg", $"/setdcvalueindex SCHEME_CURRENT {subgroupGuid} {settingGuid} {dc}");
        var (c3, _, e3) = await ProcessRunner.RunAsync("powercfg", "/setactive SCHEME_CURRENT");

        if (c1 != 0 && c2 != 0)
            return (false, (e1 + " " + e2 + " " + e3).Trim());

        if (prevAc.HasValue || prevDc.HasValue)
        {
            RollbackService.Instance.Push(label, async () =>
            {
                if (prevAc.HasValue)
                    await ProcessRunner.RunAsync("powercfg", $"/setacvalueindex SCHEME_CURRENT {subgroupGuid} {settingGuid} {prevAc.Value}");
                if (prevDc.HasValue)
                    await ProcessRunner.RunAsync("powercfg", $"/setdcvalueindex SCHEME_CURRENT {subgroupGuid} {settingGuid} {prevDc.Value}");
                var (rc, _, rerr) = await ProcessRunner.RunAsync("powercfg", "/setactive SCHEME_CURRENT");
                return (rc == 0, rc == 0 ? "" : rerr.Trim());
            });
        }
        return (true, $"{label} set to {acValue}.");
    }

    public static Task<(bool Ok, string Message)> SetCoreParkingMinCoresAsync(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        return SetProcessorOrPcieValueAsync($"Core Parking Min Cores ({clamped}%)", SubProcessor, CpMinCores, clamped);
    }

    public static Task<(bool Ok, string Message)> SetBoostModeAsync(int modeIndex)
    {
        // UI ComboBox indices: 0 = Aggressive (2), 1 = Efficient Aggressive (4), 2 = Disabled (0)
        int val = modeIndex switch { 1 => 4, 2 => 0, _ => 2 };
        return SetProcessorOrPcieValueAsync($"Processor Boost Mode ({val})", SubProcessor, PerfBoostMode, val);
    }

    public static Task<(bool Ok, string Message)> SetIdleDisableAsync(bool disableIdle)
        => SetProcessorOrPcieValueAsync($"Idle States ({(disableIdle ? "Disabled" : "Enabled")})", SubProcessor, IdleDisable, disableIdle ? 1 : 0);

    public static Task<(bool Ok, string Message)> SetPcieAspmAsync(int aspmMode)
    {
        int val = Math.Clamp(aspmMode, 0, 2);
        return SetProcessorOrPcieValueAsync($"PCIe Link State PM ({val})", SubPciExpress, AspmGuid, val);
    }

    public static Task<(bool Ok, string Message)> SetThrottleGuardAsync(bool enabled)
    {
        try
        {
            using var existing = Registry.LocalMachine.OpenSubKey(ThrottleRegPath, false);
            var prevVal = existing?.GetValue("PowerThrottlingOff");

            using var key = Registry.LocalMachine.CreateSubKey(ThrottleRegPath, true);
            key.SetValue("PowerThrottlingOff", enabled ? 0 : 1, RegistryValueKind.DWord);

            RollbackService.Instance.Push("Throttle Guard", () =>
            {
                try
                {
                    using var rk = Registry.LocalMachine.CreateSubKey(ThrottleRegPath, true);
                    if (prevVal is null) rk.DeleteValue("PowerThrottlingOff", false);
                    else rk.SetValue("PowerThrottlingOff", prevVal, RegistryValueKind.DWord);
                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });
            return Task.FromResult((true, enabled ? "Power throttling guard enabled (PowerThrottlingOff=0)." : "Power throttling disabled (PowerThrottlingOff=1)."));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult((false, "Needs Administrator rights to modify HKLM PowerThrottling."));
        }
        catch (Exception ex)
        {
            return Task.FromResult((false, ex.Message));
        }
    }
}
