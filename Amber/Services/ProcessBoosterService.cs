using System.Diagnostics;
using System.Runtime.InteropServices;
using Aether.Models;

namespace Aether.Services;

/// <summary>
/// Process Lasso / ProBalance-inspired foreground focus booster: gently elevates the active
/// foreground game/app to AboveNormal priority while safely restoring previous priority on unfocus.
/// Skips OS critical processes, Amber itself, and protected anticheat components.
/// </summary>
public sealed class ProcessBoosterService : ObservableBase
{
    public static ProcessBoosterService Instance { get; } = new();

    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "explorer", "dwm", "csrss", "smss", "wininit", "services",
        "lsass", "SearchHost", "ShellExperienceHost", "StartMenuExperienceHost",
        "ApplicationFrameHost", "TextInputHost", "Taskmgr"
    };

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private Timer? _timer;
    private int _boostedPid;
    private ProcessPriorityClass _originalPriority = ProcessPriorityClass.Normal;
    private readonly object _lock = new();
    private string _currentBoostedLabel = "Idle";

    private ProcessBoosterService()
    {
        Reconfigure();
    }

    public string CurrentBoostedLabel { get => _currentBoostedLabel; private set => Set(ref _currentBoostedLabel, value); }

    public void Reconfigure()
    {
        bool enabled = SettingsService.Instance.Data.ForegroundBoostEnabled;
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;

            if (!enabled)
            {
                RestoreBoostedLocked();
                CurrentBoostedLabel = "Disabled";
                return;
            }

            CurrentBoostedLabel = "Watching active window";
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        }
    }

    private void Tick()
    {
        if (!SettingsService.Instance.Data.ForegroundBoostEnabled || SafetyPolicy.Instance.DryRun)
            return;

        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return;
        _ = GetWindowThreadProcessId(hwnd, out uint pidU);
        int pid = unchecked((int)pidU);
        if (pid <= 4 || pid == Environment.ProcessId) return;

        lock (_lock)
        {
            if (pid == _boostedPid) return;
            RestoreBoostedLocked();

            try
            {
                using var proc = Process.GetProcessById(pid);
                if (SkipNames.Contains(proc.ProcessName) || SafetyPolicy.FindProtectedMention(proc.ProcessName) is not null)
                {
                    CurrentBoostedLabel = $"Skipped ({proc.ProcessName})";
                    return;
                }

                var current = proc.PriorityClass;
                if (current == ProcessPriorityClass.Normal || current == ProcessPriorityClass.BelowNormal)
                {
                    _originalPriority = current;
                    proc.PriorityClass = ProcessPriorityClass.AboveNormal;
                    _boostedPid = pid;
                    CurrentBoostedLabel = $"AboveNormal: {proc.ProcessName} ({pid})";
                }
                else
                {
                    CurrentBoostedLabel = $"Active: {proc.ProcessName} ({current})";
                }
            }
            catch
            {
                _boostedPid = 0;
            }
        }
    }

    private void RestoreBoostedLocked()
    {
        if (_boostedPid <= 0) return;
        try
        {
            using var prev = Process.GetProcessById(_boostedPid);
            if (!prev.HasExited && prev.PriorityClass == ProcessPriorityClass.AboveNormal)
                prev.PriorityClass = _originalPriority;
        }
        catch { }
        finally
        {
            _boostedPid = 0;
            CurrentBoostedLabel = "Watching active window";
        }
    }
}
