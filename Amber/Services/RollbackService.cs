using Aether.Models;

namespace Aether.Services;

public sealed record UndoEntry(string Label, Func<Task<(bool Ok, string Message)>> UndoAsync);

/// <summary>Tracks reversible system changes performed in the current session and applies them in reverse order.</summary>
public sealed class RollbackService : ObservableBase
{
    public static RollbackService Instance { get; } = new();

    private readonly List<UndoEntry> _stack = new();
    private bool _isRollingBack;

    public int Count => _stack.Count;
    public bool CanRollback => _stack.Count > 0 && !_isRollingBack;
    public string SummaryText => _stack.Count == 0
        ? "No reversible changes recorded in this session."
        : $"{_stack.Count} reversible change{(_stack.Count == 1 ? "" : "s")} recorded in this session.";

    public event Action? Changed;

    public void Push(string label, Func<Task<(bool Ok, string Message)>> undoAsync)
    {
        if (SafetyPolicy.Instance.DryRun) return;
        _stack.Add(new UndoEntry(label, undoAsync));
        Notify();
    }

    public IReadOnlyList<string> PeekLabels()
        => _stack.AsEnumerable().Reverse().Select(u => u.Label).ToList();

    public async Task<(int Reverted, int Failed, string Summary)> RollbackAllAsync()
    {
        if (_stack.Count == 0 || _isRollingBack) return (0, 0, "Nothing to roll back.");
        _isRollingBack = true;
        Notify();
        int okCount = 0, failCount = 0;
        var notes = new List<string>();
        try
        {
            while (_stack.Count > 0)
            {
                var entry = _stack[^1];
                _stack.RemoveAt(_stack.Count - 1);
                bool ok = await SafetyPolicy.Instance.RunAsync($"Rollback: {entry.Label}", entry.UndoAsync);
                if (ok) okCount++;
                else { failCount++; notes.Add(entry.Label); }
            }
        }
        finally
        {
            _isRollingBack = false;
            Notify();
        }
        string msg = failCount == 0
            ? $"Rolled back {okCount} session change{(okCount == 1 ? "" : "s")}."
            : $"Rolled back {okCount}, failed {failCount} ({string.Join(", ", notes)}).";
        return (okCount, failCount, msg);
    }

    private void Notify()
    {
        Raise(nameof(Count));
        Raise(nameof(CanRollback));
        Raise(nameof(SummaryText));
        Changed?.Invoke();
    }
}
