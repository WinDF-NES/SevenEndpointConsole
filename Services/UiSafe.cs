namespace SevenEndpoint.Console.Services;

/// <summary>
/// Guard for DispatcherQueue callbacks. An exception that escapes a
/// TryEnqueue continuation or a DispatcherQueueTimer.Tick handler never
/// reaches the managed UnhandledException handlers: CoreMessaging stows it
/// and re-raises it as a fail-fast (0xC000027B in CoreMessagingXP), killing
/// the process before anything can log. Every queue hop and every timer tick
/// therefore goes through here — a fault is recorded and the shell lives on.
/// </summary>
public static class UiSafe
{
    public static void Run(string tag, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            App.DevLog($"ui-safe ({tag}): {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
        }
    }
}
