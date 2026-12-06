using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Carries the app's own light-dark choice onto elements that do not sit under
/// the shell's root.
/// </summary>
/// <remarks>
/// The shell applies <see cref="ThemeMode"/> by setting <c>RequestedTheme</c> on
/// the window's root grid. A <see cref="ContentDialog"/> is not a child of that
/// grid: it is hosted on the XamlRoot's popup layer, so it resolves
/// <c>Default</c> and follows the operating system instead of the app — a dark
/// dialog floating over a light console. There is no application-level knob to
/// fix this once (Application.RequestedTheme cannot be changed after startup),
/// so each dialog has to be told which theme to use.
/// <para>
/// The mapping lives here rather than being written out a second time in the
/// shell, so a dialog and the window behind it can never disagree.
/// </para>
/// </remarks>
public static class ShellTheme
{
    /// <summary>Turns a saved mode into the element-level theme it means.</summary>
    public static ElementTheme Resolve(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => ElementTheme.Light,
        ThemeMode.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    /// <summary>
    /// Stamps the current light-dark choice and the saved window material onto
    /// a dialog. Call it before <c>ShowAsync</c>; after that the theme is already
    /// resolved and baked. Material lives here alongside the theme so a dialog
    /// and the window behind it can never disagree on either.
    /// </summary>
    public static void ApplyTo(ContentDialog dialog)
    {
        dialog.RequestedTheme = Resolve(AppSettings.Theme);
        ShellMaterial.Decorate(dialog);
    }

    /// <summary>
    /// Whether the shell is currently dark, resolved the same way the shell
    /// resolves it: the saved mode first, the OS only when the mode is Follow.
    /// </summary>
    /// <remarks>
    /// Windows that paint their own colours instead of using theme resources
    /// (the scan toast, the lock screen overlay) cannot ask an element — they
    /// have no element under the shell's root to ask. They need the answer as a
    /// bool so they can pick between two literal palettes.
    /// </remarks>
    public static bool IsDark()
    {
        switch (AppSettings.Theme)
        {
            case ThemeMode.Dark:
                return true;
            case ThemeMode.Light:
                return false;
            default:
                return SystemPrefersDark();
        }
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            // AppsUseLightTheme: 0 = dark. A stripped image without the value is
            // treated as dark, matching what the shell's own surfaces fall back to.
            return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
        }
        catch
        {
            return true;
        }
    }
}
