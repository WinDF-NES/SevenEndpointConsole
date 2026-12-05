using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace SevenEndpoint.ClassIsland.Models;

/// <summary>
/// Per-instance settings for the SevenEndpoint security component — which
/// dashboard rows to show. Plain INPC (no CommunityToolkit): the settings
/// object is JSON-serialized by ClassIsland per component instance.
/// </summary>
public class SecurityStatusSettings : INotifyPropertyChanged
{
    private bool _showProtection = true;
    private bool _showEngine = true;
    private bool _showInterceptions = true;
    private bool _showScan = true;
    private bool _showPort;
    private bool _showUrl;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>防护状态（未连接 / 已防护 / 已关闭）。</summary>
    [JsonPropertyName("showProtection")]
    public bool ShowProtection { get => _showProtection; set => Set(ref _showProtection, value); }

    /// <summary>引擎状态（运行中 / 未连接）。</summary>
    [JsonPropertyName("showEngine")]
    public bool ShowEngine { get => _showEngine; set => Set(ref _showEngine, value); }

    /// <summary>拦截 / 隔离数量，扫描进行中合并显示扫描进度。</summary>
    [JsonPropertyName("showInterceptions")]
    public bool ShowInterceptions { get => _showInterceptions; set => Set(ref _showInterceptions, value); }

    /// <summary>实时扫描（扫描进行中才显示这一行）。</summary>
    [JsonPropertyName("showScan")]
    public bool ShowScan { get => _showScan; set => Set(ref _showScan, value); }

    /// <summary>Bridge 端口。</summary>
    [JsonPropertyName("showPort")]
    public bool ShowPort { get => _showPort; set => Set(ref _showPort, value); }

    /// <summary>状态地址（/api/status 完整 URL）。</summary>
    [JsonPropertyName("showUrl")]
    public bool ShowUrl { get => _showUrl; set => Set(ref _showUrl, value); }
}
