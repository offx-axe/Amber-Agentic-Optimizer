using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Aether.Models;

public abstract class ObservableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed record NavEntry(string Key, string Title, string Glyph, Type PageType);

public enum OptStatus { Active, Review, Idle }

public sealed class OptimizationItem : ObservableBase
{
    private bool _isEnabled;
    private OptStatus _status;
    private string _description = "";
    public required string Title { get; init; }
    public string Description { get => _description; set => Set(ref _description, value); }
    public OptStatus Status { get => _status; set => Set(ref _status, value); }
    public required string NavKey { get; init; }
    public bool IsEnabled { get => _isEnabled; set => Set(ref _isEnabled, value); }
}

public sealed record LogEntry(string Time, string Summary, bool Succeeded, string Details = "");

/// <summary>Shows "--" until the first real sample arrives. Never fake 0% or 0 C.</summary>
public sealed class TelemetryCard : ObservableBase
{
    private string _detail = "--";
    private string _percentText = "--";
    private double _percent;
    public required string Label { get; init; }
    public string Detail { get => _detail; set => Set(ref _detail, value); }
    public string PercentText { get => _percentText; set => Set(ref _percentText, value); }
    public double Percent { get => _percent; set => Set(ref _percent, value); }
}
