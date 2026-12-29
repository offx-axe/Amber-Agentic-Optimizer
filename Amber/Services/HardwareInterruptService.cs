using Aether.Models;
using Microsoft.Win32;

namespace Aether.Services;

/// <summary>
/// Manages Message Signaled Interrupts (MSI Mode) and IRQ Priority for GPU and Network PCI devices
/// safely via HKLM\SYSTEM\CurrentControlSet\Enum\PCI with full rollback snapshots.
/// </summary>
public static class HardwareInterruptService
{
    private const string PciRoot = @"SYSTEM\CurrentControlSet\Enum\PCI";
    private const string DisplayClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string NetClassGuid = "{4d36e972-e325-11ce-bfc1-08002be10318}";

    public static List<PciMsiDeviceItem> ScanGpuAndNetworkDevices()
    {
        var results = new List<PciMsiDeviceItem>();
        try
        {
            using var pci = Registry.LocalMachine.OpenSubKey(PciRoot, false);
            if (pci is null) return results;

            foreach (string hwId in pci.GetSubKeyNames())
            {
                using var devKey = pci.OpenSubKey(hwId, false);
                if (devKey is null) continue;

                foreach (string instance in devKey.GetSubKeyNames())
                {
                    try
                    {
                        using var instKey = devKey.OpenSubKey(instance, false);
                        if (instKey is null) continue;

                        string classGuid = instKey.GetValue("ClassGUID")?.ToString() ?? "";
                        string category = classGuid.Equals(DisplayClassGuid, StringComparison.OrdinalIgnoreCase)
                            ? "GPU"
                            : classGuid.Equals(NetClassGuid, StringComparison.OrdinalIgnoreCase)
                                ? "Network"
                                : "";
                        if (string.IsNullOrEmpty(category)) continue;

                        using var msiKey = instKey.OpenSubKey(@"Device Parameters\Interrupt Management\MessageSignaledInterruptProperties", false);
                        if (msiKey is null) continue; // Only surface devices that advertise MSI capability in INF/registry

                        string rawName = instKey.GetValue("FriendlyName")?.ToString()
                                         ?? instKey.GetValue("DeviceDesc")?.ToString()
                                         ?? hwId;
                        int semi = rawName.LastIndexOf(';');
                        string cleanName = semi >= 0 && semi + 1 < rawName.Length ? rawName[(semi + 1)..].Trim() : rawName.Trim();

                        bool msiOn = msiKey.GetValue("MSISupported") is int m && m == 1;
                        using var affKey = instKey.OpenSubKey(@"Device Parameters\Interrupt Management\Affinity Policy", false);
                        int prio = affKey?.GetValue("DevicePriority") is int p && p is >= 1 and <= 3 ? p : 0;

                        results.Add(new PciMsiDeviceItem
                        {
                            DeviceName = cleanName,
                            Category = category,
                            PciRegPath = $@"{PciRoot}\{hwId}\{instance}",
                            MsiSupportedKeyExists = true,
                            MsiEnabled = msiOn,
                            PriorityIndex = prio,
                        });
                    }
                    catch { }
                }
            }
        }
        catch { }

        return results.OrderBy(d => d.Category).ThenBy(d => d.DeviceName).ToList();
    }

    public static Task<(bool Ok, string Message)> SetDeviceMsiAsync(PciMsiDeviceItem dev, bool enableMsi, int priorityIndex)
    {
        try
        {
            string msiPath = $@"{dev.PciRegPath}\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
            string affPath = $@"{dev.PciRegPath}\Device Parameters\Interrupt Management\Affinity Policy";

            using var msiRead = Registry.LocalMachine.OpenSubKey(msiPath, false);
            object? prevMsi = msiRead?.GetValue("MSISupported");

            using var affRead = Registry.LocalMachine.OpenSubKey(affPath, false);
            object? prevPrio = affRead?.GetValue("DevicePriority");

            using var msiWrite = Registry.LocalMachine.CreateSubKey(msiPath, true);
            msiWrite.SetValue("MSISupported", enableMsi ? 1 : 0, RegistryValueKind.DWord);

            using var affWrite = Registry.LocalMachine.CreateSubKey(affPath, true);
            if (priorityIndex is >= 1 and <= 3)
                affWrite.SetValue("DevicePriority", priorityIndex, RegistryValueKind.DWord);
            else
                affWrite.DeleteValue("DevicePriority", false);

            dev.MsiEnabled = enableMsi;
            dev.PriorityIndex = priorityIndex;

            RollbackService.Instance.Push($"MSI Mode ({dev.DeviceName})", () =>
            {
                try
                {
                    using var rm = Registry.LocalMachine.CreateSubKey(msiPath, true);
                    if (prevMsi is null) rm.DeleteValue("MSISupported", false);
                    else rm.SetValue("MSISupported", prevMsi, RegistryValueKind.DWord);

                    using var ra = Registry.LocalMachine.CreateSubKey(affPath, true);
                    if (prevPrio is null) ra.DeleteValue("DevicePriority", false);
                    else ra.SetValue("DevicePriority", prevPrio, RegistryValueKind.DWord);

                    return Task.FromResult((true, ""));
                }
                catch (Exception ex) { return Task.FromResult((false, ex.Message)); }
            });

            string prioText = priorityIndex == 3 ? "High" : priorityIndex == 2 ? "Normal" : priorityIndex == 1 ? "Low" : "Default";
            return Task.FromResult((true, $"{dev.DeviceName}: MSI={(enableMsi ? "ON" : "OFF")}, Priority={prioText} (reboot required)."));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult((false, $"Needs Administrator rights to write PCI interrupt parameters for {dev.DeviceName}."));
        }
        catch (Exception ex)
        {
            return Task.FromResult((false, ex.Message));
        }
    }
}
