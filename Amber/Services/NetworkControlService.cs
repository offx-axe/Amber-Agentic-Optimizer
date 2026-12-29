using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace Aether.Services;

public sealed record NetworkTweaksState(
    bool NagleDisabled,
    bool InterruptModDisabled,
    bool DnsCacheTuned,
    bool QosGamingEnabled,
    bool QosReserveRemoved,
    bool LowLatencyProfileEnabled,
    bool SmbUnthrottled,
    bool TcpRscOptimized,
    bool NicPowerSavingDisabled);

/// <summary>Shared Windows TCP/IP, DNS, and network adapter tuning service.</summary>
public static class NetworkControlService
{
    private const string TcpInterfacesPath = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    private const string DnscachePath = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters";
    private const string MmProfilePath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private const string MmGamesPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
    private const string MmLowLatencyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Low Latency";
    private const string PschedPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\Psched";
    private const string LanmanPath = @"SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters";

    private static readonly RegSpec[] QosReserveSpecs =
    {
        new(RegistryHive.LocalMachine, PschedPolicyPath, "NonBestEffortLimit", RegistryValueKind.DWord, 0, null),
    };

    private static readonly RegSpec[] LowLatencySpecs =
    {
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "Affinity", RegistryValueKind.DWord, 0, null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "Background Only", RegistryValueKind.String, "False", null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "Clock Rate", RegistryValueKind.DWord, 0x2710, null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "GPU Priority", RegistryValueKind.DWord, 8, null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "Priority", RegistryValueKind.DWord, 6, null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "Scheduling Category", RegistryValueKind.String, "High", null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "SFIO Priority", RegistryValueKind.String, "High", null),
        new(RegistryHive.LocalMachine, MmLowLatencyPath, "Latency Sensitive", RegistryValueKind.String, "True", null),
    };

    private static readonly RegSpec[] SmbThrottleSpecs =
    {
        new(RegistryHive.LocalMachine, LanmanPath, "DisableBandwidthThrottling", RegistryValueKind.DWord, 1, null),
    };

    private static List<string> ActiveInterfaceGuids()
        => NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .Select(n => n.Id)
            .ToList();

    public static async Task<NetworkTweaksState> ReadStateAsync()
    {
        bool nagle = ReadNagleDisabled();
        bool dns = ReadDnsCacheTuned();
        bool qos = ReadQosGamingEnabled();
        bool qosBw = SystemTweaksService.AreAllMatch(QosReserveSpecs);
        bool lowLat = SystemTweaksService.AreAllMatch(LowLatencySpecs);
        bool smb = SystemTweaksService.AreAllMatch(SmbThrottleSpecs);
        bool intMod = await ReadInterruptModDisabledAsync();
        bool tcpRsc = await ReadTcpRscOptimizedAsync();
        bool nicPwr = await ReadNicPowerSavingDisabledAsync();
        return new NetworkTweaksState(nagle, intMod, dns, qos, qosBw, lowLat, smb, tcpRsc, nicPwr);
    }

    private static bool ReadNagleDisabled()
    {
        try
        {
            var guids = ActiveInterfaceGuids();
            if (guids.Count == 0) return false;
            foreach (var g in guids)
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"{TcpInterfacesPath}\{g}");
                if (k?.GetValue("TcpAckFrequency") is int a && a == 1 &&
                    k?.GetValue("TCPNoDelay") is int n && n == 1)
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static bool ReadDnsCacheTuned()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(DnscachePath);
            return k?.GetValue("MaxCacheTtl") is int ttl && ttl >= 86400 &&
                   k?.GetValue("MaxNegativeCacheTtl") is int neg && neg == 0;
        }
        catch { return false; }
    }

    private static bool ReadQosGamingEnabled()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(MmProfilePath);
            return k?.GetValue("NetworkThrottlingIndex") is int nt && unchecked((uint)nt) == 0xFFFFFFFF &&
                   k?.GetValue("SystemResponsiveness") is int sr && sr == 0;
        }
        catch { return false; }
    }

    private static Task<bool> ReadInterruptModDisabledAsync() =>
        ReadAdapterKeywordsZeroAsync(new[] { "*InterruptModeration" });

    private static async Task<bool> ReadAdapterKeywordsZeroAsync(string[] keywords)
    {
        try
        {
            string kwFilter = string.Join(",", keywords.Select(k => $"'{k}'"));
            var (code, o, _) = await ProcessRunner.PowerShellAsync(
                $"$p = Get-NetAdapter | Where-Object Status -eq 'Up' | Get-NetAdapterAdvancedProperty -RegistryKeyword @({kwFilter}) -ErrorAction SilentlyContinue; " +
                $"if (-not $p) {{ 'NONE' }} elseif (@($p | Where-Object {{ $_.RegistryValue.ToString().Trim() -ne '0' }}).Count -eq 0) {{ 'ALLZERO' }} else {{ 'NONZERO' }}");
            return code == 0 && o.Trim() == "ALLZERO";
        }
        catch { return false; }
    }

    private static async Task<bool> ReadTcpRscOptimizedAsync()
    {
        try
        {
            var (code, o, _) = await ProcessRunner.PowerShellAsync(
                "$rsc = Get-NetAdapterRsc -ErrorAction SilentlyContinue | Where-Object { $_.IPv4Enabled -or $_.IPv6Enabled }; " +
                "$g = (netsh int tcp show global) -join \"`n\"; " +
                "$tsOff = $g -match 'Timestamps\\s*:\\s*disabled'; " +
                "if ($tsOff -and @($rsc).Count -eq 0) { 'OPT' } else { 'STOCK' }");
            return code == 0 && o.Trim() == "OPT";
        }
        catch { return false; }
    }

    private static Task<bool> ReadNicPowerSavingDisabledAsync() =>
        ReadAdapterKeywordsZeroAsync(new[] { "*EEE", "EEE", "*FlowControl", "PowerSavingMode" });

    public static Task<(bool Ok, string Message)> SetNagleDisabledAsync(bool disableNagle)
    {
        try
        {
            var guids = ActiveInterfaceGuids();
            if (guids.Count == 0) return Task.FromResult((false, "No active network adapters found."));

            var backups = new List<(string Guid, object? Ack, object? NoDelay)>();
            int updated = 0;
            foreach (var g in guids)
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"{TcpInterfacesPath}\{g}", true);
                if (k is null) continue;
                backups.Add((g, k.GetValue("TcpAckFrequency"), k.GetValue("TCPNoDelay")));
                if (disableNagle)
                {
                    k.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                    k.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
                }
                else
                {
                    k.DeleteValue("TcpAckFrequency", false);
                    k.DeleteValue("TCPNoDelay", false);
                }
                updated++;
            }
            if (updated == 0) return Task.FromResult((false, "No writable TCP/IP interface keys found."));

            RollbackService.Instance.Push("Nagle's Algorithm", () =>
            {
                try
                {
                    foreach (var (g, ack, nd) in backups)
                    {
                        using var k = Registry.LocalMachine.OpenSubKey($@"{TcpInterfacesPath}\{g}", true);
                        if (k is null) continue;
                        if (ack is null) k.DeleteValue("TcpAckFrequency", false); else k.SetValue("TcpAckFrequency", ack, RegistryValueKind.DWord);
                        if (nd is null) k.DeleteValue("TCPNoDelay", false); else k.SetValue("TCPNoDelay", nd, RegistryValueKind.DWord);
                    }
                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });
            return Task.FromResult((true, disableNagle
                ? $"Disabled Nagle's algorithm on {updated} active interface(s)."
                : $"Restored default Nagle TCP behavior on {updated} active interface(s)."));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult((false, "Needs Administrator rights to write TCP/IP interface registry keys."));
        }
        catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
    }

    public static Task<(bool Ok, string Message)> SetInterruptModerationAsync(bool disableModeration) =>
        SetAdapterKeywordsAsync("Interrupt Moderation", new[] { "*InterruptModeration" }, disableModeration ? "0" : "1", disableModeration ? "1" : "0",
            disableModeration ? "Interrupt Moderation disabled on active adapter(s)." : "Interrupt Moderation enabled on active adapter(s).",
            "Active network adapter(s) do not expose *InterruptModeration.");

    private static async Task<(bool Ok, string Message)> SetAdapterKeywordsAsync(
        string label, string[] keywords, string targetVal, string prevVal, string successMsg, string unsupportedMsg)
    {
        string kwFilter = string.Join(",", keywords.Select(k => $"'{k}'"));
        var (code, o, err) = await ProcessRunner.PowerShellAsync(
            $"$adapters = Get-NetAdapter | Where-Object Status -eq 'Up'; " +
            $"$props = $adapters | Get-NetAdapterAdvancedProperty -RegistryKeyword @({kwFilter}) -ErrorAction SilentlyContinue; " +
            $"if (-not $props) {{ Write-Output 'UNSUPPORTED'; exit 0 }}; " +
            $"$props | ForEach-Object {{ Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword $_.RegistryKeyword -RegistryValue '{targetVal}' -NoRestart -ErrorAction SilentlyContinue }}; " +
            $"Write-Output ('OK:' + ($props | Measure-Object).Count)");

        if (o.Contains("UNSUPPORTED", StringComparison.OrdinalIgnoreCase))
            return (false, unsupportedMsg);
        if (code != 0)
            return (false, string.IsNullOrWhiteSpace(err) ? "Needs Administrator rights to configure adapter properties." : err.Trim().Split('\n')[0]);

        RollbackService.Instance.Push(label, async () =>
        {
            var (rc, _, rerr) = await ProcessRunner.PowerShellAsync(
                $"Get-NetAdapter | Where-Object Status -eq 'Up' | Get-NetAdapterAdvancedProperty -RegistryKeyword @({kwFilter}) -ErrorAction SilentlyContinue | " +
                $"ForEach-Object {{ Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword $_.RegistryKeyword -RegistryValue '{prevVal}' -NoRestart -ErrorAction SilentlyContinue }}");
            return (rc == 0, rc == 0 ? "" : rerr.Trim());
        });
        return (true, successMsg);
    }

    public static async Task<(bool Ok, string Message)> SetDnsCacheTuningAsync(bool enableTuning)
    {
        try
        {
            using var existing = Registry.LocalMachine.OpenSubKey(DnscachePath, false);
            var prevTtl = existing?.GetValue("MaxCacheTtl");
            var prevNeg = existing?.GetValue("MaxNegativeCacheTtl");
            var prevFail = existing?.GetValue("NetFailureCacheTime");

            using var key = Registry.LocalMachine.CreateSubKey(DnscachePath, true);
            if (enableTuning)
            {
                key.SetValue("MaxCacheTtl", 86400, RegistryValueKind.DWord);
                key.SetValue("MaxNegativeCacheTtl", 0, RegistryValueKind.DWord);
                key.SetValue("NetFailureCacheTime", 0, RegistryValueKind.DWord);
            }
            else
            {
                key.DeleteValue("MaxCacheTtl", false);
                key.DeleteValue("MaxNegativeCacheTtl", false);
                key.DeleteValue("NetFailureCacheTime", false);
            }

            await ProcessRunner.RunAsync("ipconfig", "/flushdns");

            RollbackService.Instance.Push("DNS Cache Tuning", () =>
            {
                try
                {
                    using var rk = Registry.LocalMachine.CreateSubKey(DnscachePath, true);
                    RestoreOrDeleteDword(rk, "MaxCacheTtl", prevTtl);
                    RestoreOrDeleteDword(rk, "MaxNegativeCacheTtl", prevNeg);
                    RestoreOrDeleteDword(rk, "NetFailureCacheTime", prevFail);
                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });
            return (true, enableTuning ? "DNS cache tuned and DNS resolver cache flushed." : "DNS cache parameters restored to Windows defaults.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Needs Administrator rights to configure Dnscache parameters.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static Task<(bool Ok, string Message)> SetQosGamingPriorityAsync(bool enable)
    {
        try
        {
            using var mmRead = Registry.LocalMachine.OpenSubKey(MmProfilePath, false);
            var prevNt = mmRead?.GetValue("NetworkThrottlingIndex");
            var prevSr = mmRead?.GetValue("SystemResponsiveness");

            using var gamesRead = Registry.LocalMachine.OpenSubKey(MmGamesPath, false);
            var prevPrio = gamesRead?.GetValue("Priority");
            var prevSched = gamesRead?.GetValue("Scheduling Category");
            var prevSfio = gamesRead?.GetValue("SFIO Priority");
            var prevGpu = gamesRead?.GetValue("GPU Priority");

            using var mm = Registry.LocalMachine.CreateSubKey(MmProfilePath, true);
            using var games = Registry.LocalMachine.CreateSubKey(MmGamesPath, true);
            if (enable)
            {
                mm.SetValue("NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                mm.SetValue("SystemResponsiveness", 0, RegistryValueKind.DWord);
                games.SetValue("Priority", 6, RegistryValueKind.DWord);
                games.SetValue("GPU Priority", 8, RegistryValueKind.DWord);
                games.SetValue("Scheduling Category", "High", RegistryValueKind.String);
                games.SetValue("SFIO Priority", "High", RegistryValueKind.String);
            }
            else
            {
                mm.SetValue("NetworkThrottlingIndex", 10, RegistryValueKind.DWord);
                mm.SetValue("SystemResponsiveness", 20, RegistryValueKind.DWord);
                games.SetValue("Priority", 2, RegistryValueKind.DWord);
                games.SetValue("GPU Priority", 8, RegistryValueKind.DWord);
                games.SetValue("Scheduling Category", "Medium", RegistryValueKind.String);
                games.SetValue("SFIO Priority", "Normal", RegistryValueKind.String);
            }

            RollbackService.Instance.Push("QoS Gaming Priority", () =>
            {
                try
                {
                    using var rmm = Registry.LocalMachine.CreateSubKey(MmProfilePath, true);
                    RestoreOrDeleteDword(rmm, "NetworkThrottlingIndex", prevNt);
                    RestoreOrDeleteDword(rmm, "SystemResponsiveness", prevSr);
                    using var rg = Registry.LocalMachine.CreateSubKey(MmGamesPath, true);
                    RestoreOrDeleteDword(rg, "Priority", prevPrio);
                    RestoreOrDeleteDword(rg, "GPU Priority", prevGpu);
                    if (prevSched is string s1) rg.SetValue("Scheduling Category", s1, RegistryValueKind.String);
                    if (prevSfio is string s2) rg.SetValue("SFIO Priority", s2, RegistryValueKind.String);
                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });
            return Task.FromResult((true, enable ? "Multimedia network throttling disabled and gaming scheduling prioritized." : "Multimedia QoS settings restored to defaults."));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult((false, "Needs Administrator rights to update Multimedia SystemProfile."));
        }
        catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
    }

    public static async Task<(bool Ok, string Message)> SetDnsServersAsync(string name, string[] ips)
    {
        var (_, prevJson, _) = await ProcessRunner.PowerShellAsync(
            "Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object { $c = Get-DnsClientServerAddress -InterfaceIndex $_.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue; [pscustomobject]@{ Index=$_.ifIndex; Servers=@($c.ServerAddresses) } } | ConvertTo-Json -Compress");

        var (code, _, err) = await ProcessRunner.PowerShellAsync(
            $"Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object {{ Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ServerAddresses ('{ips[0]}','{ips[1]}') }}; ipconfig /flushdns | Out-Null");
        if (code != 0)
            return (false, "Needs Administrator rights. " + err.Trim().Split('\n')[0]);

        if (!string.IsNullOrWhiteSpace(prevJson))
        {
            RollbackService.Instance.Push($"DNS -> {name}", async () =>
            {
                string escaped = prevJson.Replace("'", "''");
                var (rc, _, rerr) = await ProcessRunner.PowerShellAsync(
                    $"$items = '{escaped}' | ConvertFrom-Json; foreach ($x in @($items)) {{ if ($x.Servers -and $x.Servers.Count -gt 0) {{ Set-DnsClientServerAddress -InterfaceIndex $x.Index -ServerAddresses $x.Servers }} else {{ Set-DnsClientServerAddress -InterfaceIndex $x.Index -ResetServerAddresses }} }}");
                return (rc == 0, rc == 0 ? "" : rerr.Trim());
            });
        }
        return (true, $"DNS set to {name} ({ips[0]}, {ips[1]}) and cache flushed.");
    }

    public static async Task<(bool Ok, string Message)> ResetDnsToDhcpAsync()
    {
        var (code, _, err) = await ProcessRunner.PowerShellAsync(
            "Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object { Set-DnsClientServerAddress -InterfaceIndex $_.ifIndex -ResetServerAddresses }; ipconfig /flushdns | Out-Null");
        return (code == 0, code == 0 ? "DNS reset to automatic (DHCP) and cache flushed." : "Needs Administrator rights. " + err.Trim().Split('\n')[0]);
    }

    public static Task<(bool Ok, string Message)> SetQosReserveRemovedAsync(bool removeReserve) =>
        Task.FromResult(SystemTweaksService.ApplySpecs("QoS Bandwidth Limit", QosReserveSpecs, removeReserve));

    public static Task<(bool Ok, string Message)> SetLowLatencyProfileAsync(bool enable) =>
        Task.FromResult(SystemTweaksService.ApplySpecs("MMCSS Low Latency Profile", LowLatencySpecs, enable));

    public static Task<(bool Ok, string Message)> SetSmbUnthrottledAsync(bool disableThrottling) =>
        Task.FromResult(SystemTweaksService.ApplySpecs("SMB Bandwidth Throttling", SmbThrottleSpecs, disableThrottling));

    public static async Task<(bool Ok, string Message)> SetTcpRscLowLatencyAsync(bool enable)
    {
        string cmd = enable
            ? "netsh int tcp set global autotuninglevel=normal ecn=disabled timestamps=disabled rss=enabled; Disable-NetAdapterRsc -Name * -ErrorAction SilentlyContinue"
            : "netsh int tcp set global autotuninglevel=normal ecn=disabled timestamps=allowed rss=enabled; Enable-NetAdapterRsc -Name * -ErrorAction SilentlyContinue";
        string undo = enable
            ? "netsh int tcp set global autotuninglevel=normal timestamps=allowed; Enable-NetAdapterRsc -Name * -ErrorAction SilentlyContinue"
            : "netsh int tcp set global autotuninglevel=normal ecn=disabled timestamps=disabled rss=enabled; Disable-NetAdapterRsc -Name * -ErrorAction SilentlyContinue";

        var (code, _, err) = await ProcessRunner.PowerShellAsync(cmd);
        if (code != 0)
            return (false, string.IsNullOrWhiteSpace(err) ? "Needs Administrator rights to update TCP globals and RSC." : err.Trim().Split('\n')[0]);

        RollbackService.Instance.Push("TCP Stack & RSC Tuning", async () =>
        {
            var (rc, _, rerr) = await ProcessRunner.PowerShellAsync(undo);
            return (rc == 0, rc == 0 ? "" : rerr.Trim());
        });
        return (true, enable
            ? "TCP autotuning normalized, ECN/timestamps disabled, RSS enabled, and adapter RSC disabled."
            : "TCP timestamps and adapter RSC restored to defaults.");
    }

    public static async Task<(bool Ok, string Message)> SetNicPowerSavingDisabledAsync(bool disable)
    {
        var kwRes = await SetAdapterKeywordsAsync(
            "NIC Energy-Efficient Ethernet & Flow Control",
            new[] { "*EEE", "EEE", "*FlowControl", "PowerSavingMode" },
            disable ? "0" : "1",
            disable ? "1" : "0",
            disable ? "Disabled NIC Energy-Efficient Ethernet / Flow Control & power saving." : "Restored NIC EEE / power saving defaults.",
            "Active NIC does not expose *EEE or PowerSavingMode properties.");

        string pwrAction = disable ? "Disable-NetAdapterPowerManagement" : "Enable-NetAdapterPowerManagement";
        await ProcessRunner.PowerShellAsync($"Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object {{ {pwrAction} -Name $_.Name -NoRestart -ErrorAction SilentlyContinue }}");
        return kwRes;
    }

    private static void RestoreOrDeleteDword(RegistryKey key, string name, object? value)
    {
        if (value is null) key.DeleteValue(name, false);
        else key.SetValue(name, value, RegistryValueKind.DWord);
    }
}
