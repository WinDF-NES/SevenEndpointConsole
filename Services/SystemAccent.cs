using System;
using Microsoft.UI.Dispatching;
using Windows.UI.ViewManagement;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// The Windows personalisation accent. While <see cref="AppSettings.AccentFollowSystem"/>
/// is on, the shell's shared accent brushes track this colour instead of the stored
/// swatch: <see cref="Apply"/> repaints them through <see cref="AccentPalette"/> (which
/// keeps its dark-theme lift and derived fills), and <see cref="Watch"/> subscribes to
/// the OS colour-changed event so a new system colour lands without a restart.
/// </summary>
public static class SystemAccent
{
    private static UISettings? _settings;
    private static DispatcherQueue? _queue;

    /// <summary>The current Windows accent colour, as canonical #RRGGBB. Falls back
    /// to the brand default on systems where the WinRT call is unavailable.</summary>
    public static string CurrentHex()
    {
        try
        {
            var c = new UISettings().GetColorValue(UIColorType.Accent);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch
        {
            return AppSettings.DefaultAccent;
        }
    }

    /// <summary>Repaints the shared accent brushes from Windows. UI thread.</summary>
    public static void Apply(bool animate = false)
        => AccentPalette.Apply(CurrentHex(), animate);

    /// <summary>
    /// Subscribes to the OS colour-changed event. Must run on the UI thread: the
    /// callback arrives on a thread-pool thread and hops back through the
    /// DispatcherQueue captured here.
    /// </summary>
    public static void Watch()
    {
        try
        {
            _queue = DispatcherQueue.GetForCurrentThread();
            _settings = new UISettings();
            _settings.ColorValuesChanged += (s, e) =>
                _queue?.TryEnqueue(() =>
                UiSafe.Run("SystemAccent.cs:50", () => {
                    // The developer rainbow owns the brushes while it runs;
                    // following yields until the wheel is off again.
                    if (AppSettings.AccentFollowSystem && !AppSettings.AccentRainbow)
                    {
                        Apply(animate: true);
                    }
                }));
        }
        catch
        {
            // No live updates on this machine then; the next launch picks the
            // system colour up through the startup Apply.
            _settings = null;
        }
    }
}
