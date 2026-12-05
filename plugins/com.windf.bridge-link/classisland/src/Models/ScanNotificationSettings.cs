using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SevenEndpoint.ClassIsland.Models;

/// <summary>
/// Persisted settings for the SevenEndpoint notification provider. Each switch
/// controls one notification category, so users choose exactly which events
/// ClassIsland should raise instead of receiving every scan tick.
/// Plain POCO (no extra NuGet dependency) — ClassIsland serialises it with
/// System.Text.Json into the provider settings file.
/// </summary>
public sealed class ScanNotificationSettings : INotifyPropertyChanged
{
    private bool _notifyProgress = true;
    private bool _notifyResult = true;
    private bool _notifyThreat = true;
    private bool _notifyBridgeOffline;
    private int _progressStepPercent = 25;

    /// <summary>Live progress while a scan runs (throttled by ProgressStepPercent).</summary>
    public bool NotifyProgress
    {
        get => _notifyProgress;
        set => Set(ref _notifyProgress, value);
    }

    /// <summary>Final verdict when a scan finishes (safe / threats / cancelled).</summary>
    public bool NotifyResult
    {
        get => _notifyResult;
        set => Set(ref _notifyResult, value);
    }

    /// <summary>Immediate alert when threats are found (at least one threat).</summary>
    public bool NotifyThreat
    {
        get => _notifyThreat;
        set => Set(ref _notifyThreat, value);
    }

    /// <summary>Optional "Bridge offline" notice (off by default to avoid spam).</summary>
    public bool NotifyBridgeOffline
    {
        get => _notifyBridgeOffline;
        set => Set(ref _notifyBridgeOffline, value);
    }

    /// <summary>Progress announcement granularity in percent (5–50, default 25).</summary>
    public int ProgressStepPercent
    {
        get => _progressStepPercent;
        set => Set(ref _progressStepPercent, value is >= 5 and <= 50 ? value : 25);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
