using System.Collections.Specialized;
using System.ComponentModel;
using Aether.Models;
using Aether.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Aether.Pages;

public sealed partial class AgentConsolePage : Page, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public AgentOrchestrator Orchestrator => AgentOrchestrator.Instance;
    public SafetyPolicy Safety => SafetyPolicy.Instance;
    public RollbackService Rollback => RollbackService.Instance;

    private readonly TelemetryService _tele = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private string _cpu = "--", _temp = "-- / --";
    private string? _attachedImageUrl;
    private string _attachedLabel = "";

    public bool IsEmpty => Orchestrator.Messages.Count == 0;
    public bool HasMessages => Orchestrator.Messages.Count > 0;
    public bool HasAttachment => !string.IsNullOrEmpty(_attachedImageUrl);
    public string AttachedLabel { get => _attachedLabel; set { _attachedLabel = value; R(nameof(AttachedLabel)); R(nameof(HasAttachment)); } }
    public string CpuText { get => _cpu; set { _cpu = value; R(nameof(CpuText)); } }
    public string TempText { get => _temp; set { _temp = value; R(nameof(TempText)); } }
    public string ActionCount => ActivityLog.Instance.All.Count.ToString();
    public string SafetyText => SafetyPolicy.Instance.DryRun
        ? $"Dry-run is ON ({SafetyPolicy.Instance.AutonomyLabel}). Nothing is changed."
        : $"Live mode ({SafetyPolicy.Instance.AutonomyLabel}).";

    private void R(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public AgentConsolePage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Poll();
    }

    private void Poll()
    {
        if (_tele.SampleCpuPercent() is double c) CpuText = $"{c:0}%";
        var hw = _tele.SampleHardware();
        string ct = hw.CpuTempC is double cv ? $"{cv:0}°C" : "--";
        string gt = hw.GpuTempC is double gv ? $"{gv:0}°C" : "--";
        TempText = $"{ct} / {gt}";
    }

    private void OnMessages(object? s, NotifyCollectionChangedEventArgs e)
    {
        R(nameof(IsEmpty));
        R(nameof(HasMessages));
        R(nameof(ActionCount));
        if (e.NewItems is not null)
        {
            foreach (ChatItem ci in e.NewItems)
                ci.PropertyChanged += OnChatItemChanged;
        }
        DispatcherQueue.TryEnqueue(() => Scroller.ChangeView(null, Scroller.ScrollableHeight, null));
    }

    private void OnChatItemChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChatItem.Text) or nameof(ChatItem.Reasoning))
            DispatcherQueue.TryEnqueue(() => Scroller.ChangeView(null, Scroller.ScrollableHeight, null));
    }

    private void OnActivityChanged() => DispatcherQueue.TryEnqueue(() => R(nameof(ActionCount)));

    private void OnSafetyChanged(object? s, PropertyChangedEventArgs e)
        => DispatcherQueue.TryEnqueue(() => R(nameof(SafetyText)));

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        MotionHelper.PlayEntrance(this);
        Orchestrator.Messages.CollectionChanged += OnMessages;
        ActivityLog.Instance.Changed += OnActivityChanged;
        SafetyPolicy.Instance.PropertyChanged += OnSafetyChanged;
        R(nameof(SafetyText));
        R(nameof(ActionCount));
        R(nameof(IsEmpty));
        R(nameof(HasMessages));
        Poll();
        _timer.Start();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _timer.Stop();
        Orchestrator.Messages.CollectionChanged -= OnMessages;
        ActivityLog.Instance.Changed -= OnActivityChanged;
        SafetyPolicy.Instance.PropertyChanged -= OnSafetyChanged;
        foreach (var ci in Orchestrator.Messages) ci.PropertyChanged -= OnChatItemChanged;
    }

    private async void AttachImage_Click(object sender, RoutedEventArgs e)
    {
        if (MainWindow.Instance is null) return;
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".webp");
            picker.FileTypeFilter.Add(".bmp");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.Instance));
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var bytes = await File.ReadAllBytesAsync(file.Path);
            if (bytes.Length > 8 * 1024 * 1024)
            {
                SafetyPolicy.Instance.PostStatus("Image exceeds 8 MB limit.", isError: true);
                return;
            }
            string ext = Path.GetExtension(file.Name).ToLowerInvariant();
            string mime = ext switch
            {
                ".png" => "image/png",
                ".webp" => "image/webp",
                ".bmp" => "image/bmp",
                _ => "image/jpeg"
            };
            _attachedImageUrl = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            AttachedLabel = file.Name;
        }
        catch (Exception ex)
        {
            SafetyPolicy.Instance.PostStatus("Could not read image: " + ex.Message, isError: true);
        }
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        _attachedImageUrl = null;
        AttachedLabel = "";
    }

    private async void Suggestion_Click(object sender, RoutedEventArgs e)
    {
        if (Orchestrator.IsRunning || (sender as FrameworkElement)?.Tag is not string prompt) return;
        Input.Text = prompt;
        await SendAsync();
    }

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendAsync();

    private void Stop_Click(object sender, RoutedEventArgs e) => Orchestrator.RequestStop();

    private async void Input_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        var shiftDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        if (shiftDown) return; // allow Shift+Enter for newline
        e.Handled = true;
        await SendAsync();
    }

    private async Task SendAsync()
    {
        if (Orchestrator.IsRunning)
        {
            SafetyPolicy.Instance.PostStatus("Agent is still running. Wait or click Stop first.");
            return;
        }
        var t = Input.Text;
        var img = _attachedImageUrl;
        var lbl = _attachedLabel;
        if (string.IsNullOrWhiteSpace(t) && string.IsNullOrWhiteSpace(img)) return;
        Input.Text = "";
        _attachedImageUrl = null;
        AttachedLabel = "";
        await Orchestrator.SendAsync(t, img, lbl);
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (Orchestrator.Messages.Count == 0) return;
        if (!await UI.ConfirmAsync(XamlRoot, "Clear conversation?", "Remove all messages and pending tool cards from this chat session?", "Clear Chat")) return;
        Orchestrator.ClearChat();
    }

    private async void Rollback_Click(object sender, RoutedEventArgs e)
    {
        if (!await UI.ConfirmAsync(XamlRoot, "Rollback session changes?",
            $"Revert {RollbackService.Instance.Count} reversible system modification(s) made during this session?", "Rollback All")) return;
        var (_, _, summary) = await RollbackService.Instance.RollbackAllAsync();
        SafetyPolicy.Instance.PostStatus(summary);
    }

    private static ChatItem? ItemOf(object s)
        => ((s as FrameworkElement)?.Tag as ChatItem) ?? ((s as FrameworkElement)?.DataContext as ChatItem);
    private void Deny_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) Orchestrator.ResolveApproval(i, false); }
    private void Approve_Click(object sender, RoutedEventArgs e) { if (ItemOf(sender) is { } i) Orchestrator.ResolveApproval(i, true); }
}
