using System.Diagnostics;
using System.Security.Principal;
using Aether.Models;

namespace Aether.Services;

public enum AutonomyMode
{
    Supervised = 0,
    SmartAuto = 1,
    FullControl = 2,
}

/// <summary>
/// Central gate for anything that changes the system.
/// Anticheat components are protected: Aether never stops, disables or modifies them.
/// </summary>
public sealed class SafetyPolicy : ObservableBase
{
    public static SafetyPolicy Instance { get; } = new();

    private bool _dryRun;
    private AutonomyMode _autonomy;
    private string _statusMessage = "";
    private bool _statusIsError;
    private bool _statusOpen;

    private SafetyPolicy()
    {
        var s = SettingsService.Instance.Data;
        _dryRun = s.DryRun;
        _autonomy = Enum.IsDefined(typeof(AutonomyMode), s.AutonomyIndex)
            ? (AutonomyMode)s.AutonomyIndex
            : AutonomyMode.Supervised;
    }

    public bool IsElevated
    {
        get
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    public string ElevationText => IsElevated ? "Administrator" : "Standard User";
    public string ElevationDetail => $"Running as {ElevationText} · {ModeText}";

    public bool DryRun
    {
        get => _dryRun;
        set
        {
            if (Set(ref _dryRun, value))
            {
                SettingsService.Instance.Data.DryRun = value;
                SettingsService.Instance.Save();
                Raise(nameof(ModeText));
                Raise(nameof(ModeBadgeText));
                Raise(nameof(ElevationDetail));
            }
        }
    }

    public AutonomyMode Autonomy
    {
        get => _autonomy;
        set
        {
            if (Set(ref _autonomy, value))
            {
                SettingsService.Instance.Data.AutonomyIndex = (int)value;
                SettingsService.Instance.Save();
                Raise(nameof(AutonomyIndex));
                Raise(nameof(AutonomyLabel));
            }
        }
    }

    public int AutonomyIndex
    {
        get => (int)_autonomy;
        set => Autonomy = Enum.IsDefined(typeof(AutonomyMode), value) ? (AutonomyMode)value : AutonomyMode.Supervised;
    }

    public string AutonomyLabel => _autonomy switch
    {
        AutonomyMode.SmartAuto => "Smart Auto",
        AutonomyMode.FullControl => "Full Control",
        _ => "Supervised",
    };

    public string ModeText => DryRun ? "Dry-run: changes are logged, not applied" : "Live: changes will be applied";
    public string ModeBadgeText => DryRun ? "DRY-RUN" : "LIVE";

    public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
    public bool StatusIsError { get => _statusIsError; private set => Set(ref _statusIsError, value); }
    public bool StatusOpen { get => _statusOpen; set => Set(ref _statusOpen, value); }

    public static readonly string[] ProtectedProcesses =
    {
        "vgc.exe", "vgtray.exe", "EasyAntiCheat.exe", "EasyAntiCheat_EOS.exe", "BEService.exe",
        "EAAntiCheat.GameService.exe", "FACEITClient.exe", "faceit.exe", "vanguard.exe", "ESEA.exe", "GameGuard.des", "xigncode.exe"
    };

    public static readonly string[] ProtectedServices =
    {
        "vgc", "vgk", "EasyAntiCheat", "EasyAntiCheatSys", "EasyAntiCheat_EOS", "BEService", "BEDaisy",
        "FACEIT", "FACEITService", "EABackgroundService", "EAAntiCheatService"
    };

    public static bool IsProtectedService(string name)
        => ProtectedServices.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));

    public static string? FindProtectedMention(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var svc in ProtectedServices)
            if (ContainsToken(text, svc)) return svc;
        foreach (var proc in ProtectedProcesses)
        {
            if (ContainsToken(text, proc)) return proc;
            string stem = Path.GetFileNameWithoutExtension(proc);
            if (ContainsToken(text, stem)) return proc;
        }
        return null;
    }

    private static bool ContainsToken(string haystack, string token)
    {
        int idx = 0;
        while ((idx = haystack.IndexOf(token, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool leftOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
            int end = idx + token.Length;
            bool rightOk = end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);
            if (leftOk && rightOk) return true;
            idx = end;
        }
        return false;
    }

    public void PostStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        StatusIsError = isError;
        StatusOpen = !string.IsNullOrWhiteSpace(message);
    }

    /// <summary>Runs a change through dry-run, logging, and UI status feedback.</summary>
    public async Task<bool> RunAsync(string label, Func<Task<(bool Ok, string Message)>> action)
    {
        if (DryRun)
        {
            ActivityLog.Instance.Add($"[DRY RUN] {label}", true, "Simulated in Dry-Run mode. Toggle Live mode to apply changes to Windows.");
            PostStatus($"[DRY RUN] {label}", isError: false);
            return true;
        }
        try
        {
            var (ok, msg) = await action();
            string cleanMsg = msg?.Trim() ?? "";
            string summary = ok || string.IsNullOrEmpty(cleanMsg) ? label : $"{label}: {cleanMsg}";
            string details = string.IsNullOrEmpty(cleanMsg) ? label : $"{label}\n\n{cleanMsg}";
            ActivityLog.Instance.Add(summary, ok, details);
            PostStatus(string.IsNullOrEmpty(cleanMsg) ? (ok ? $"{label} — done." : $"{label} — failed.") : $"{label}: {cleanMsg}", !ok);
            return ok;
        }
        catch (Exception ex)
        {
            ActivityLog.Instance.Add($"{label}: {ex.Message}", false, ex.ToString());
            PostStatus($"{label}: {ex.Message}", isError: true);
            return false;
        }
    }

    public bool TryRelaunchElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Exception ex)
        {
            PostStatus("Elevation cancelled or failed: " + ex.Message, isError: true);
            return false;
        }
    }
}
