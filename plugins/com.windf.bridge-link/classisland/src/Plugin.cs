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
        // Register as a hosted service so ClassIsland constructs it (the
        // constructor self-registers via NotificationProviderBase autoRegister)
        // and starts the Bridge polling loop for live scan progress.
        services.AddSingleton<ScanProgressNotificationProvider>();
        services.AddHostedService(sp => sp.GetRequiredService<ScanProgressNotificationProvider>());

        // Desktop component for the live security status card.
        services.AddComponent<SecurityStatusComponent>();
    }
}
