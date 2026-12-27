using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace SevenEndpoint.Console;

/// <summary>
/// Replaces the WinUI-generated entry point so the executable can also run as
/// the Session 0 <c>SevenEndpointGuard</c> Windows service without loading any
/// XAML. The normal desktop path is identical to the generated Main.
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (Services.GuardService.TryRun(args)) return;

        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(
                DispatcherQueue.GetForCurrentThread());
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
