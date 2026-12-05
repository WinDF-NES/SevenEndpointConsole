using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SevenEndpoint.ClassIsland.Controls;
using SevenEndpoint.ClassIsland.Services;

namespace SevenEndpoint.ClassIsland;

[PluginEntrance]
public class Plugin : PluginBase
{
    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        // Register through AddNotificationProvider — it does the registry
        // wiring AND adds the hosted service. AddSingleton/AddHostedService
        // alone never surfaces the provider in 设置→提醒, and the base
        // constructor throws "没有找到对应的提醒提供方" without registry info.
        // Second type parameter attaches the settings panel so users can
        // choose which notification categories fire.
        services.AddNotificationProvider<ScanProgressNotificationProvider, ScanNotificationSettingsControl>();

        // Desktop components — one independent component per dashboard value,
        // each with its own icon, so users compose exactly what they want on
        // the desktop instead of a single all-in-one card.
        services.AddComponent<SevenEndpointStatusComponentBase.Protection>();
        services.AddComponent<SevenEndpointStatusComponentBase.Engine>();
        services.AddComponent<SevenEndpointStatusComponentBase.Interceptions>();
        services.AddComponent<SevenEndpointStatusComponentBase.LiveScan>();
        services.AddComponent<SevenEndpointStatusComponentBase.Port>();
        services.AddComponent<SevenEndpointStatusComponentBase.StatusUrl>();
    }
}
