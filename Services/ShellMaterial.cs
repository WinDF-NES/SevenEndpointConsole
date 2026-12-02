using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// One material decision for every popup window. Reads the user's saved
/// backdrop choice (Settings ▸ appearance — the same <see cref="BackdropKind"/>
/// the main console drives) and the Windows personalization transparency
/// switch, then assigns the matching SystemBackdrop.
/// <para>
/// Why a shared helper: ConsentWindow hardcoded Mica-Alt, the USB float
/// hardcoded Mica-Base, the device popup and the cloud toast hardcoded acrylic.
/// A user who picked "solid" in Settings got translucent popups anyway, and a
/// user with transparency effects disabled at the OS level got materials the
/// system renders as garbage. Every popup now answers the same two questions:
/// what did the user pick, and does the OS still do transparency.
/// </para>
/// </summary>
public static class ShellMaterial
{
    /// <summary>Windows 11 personalization ▸ transparency effects. Off means
    /// every material degrades to a solid fill — the user asked for it, and the
    /// composition system stops blending those layers anyway.
    /// <para>
    /// Read from the Themes\Personalize registry value (the same one the
    /// Settings page toggles) rather than UISettings.TransparencyEffectsEnabled:
    /// this SDK projection does not expose that property.
    /// </para></summary>
    public static bool TransparencyEnabled
    {
        get
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue("EnableTransparency") is not 0;
            }
            catch { return true; }
        }
    }

    /// <summary>Builds the backdrop object for the saved choice, or null when
    /// the user picked solid / the OS killed transparency. Shared by windows
    /// (<see cref="TryApply"/>) and ContentDialogs (<see cref="Decorate"/>) so
    /// every surface in the app answers the same two questions.</summary>
    public static Microsoft.UI.Xaml.Media.SystemBackdrop? CreateBackdrop()
    {
        var kind = AppSettings.Backdrop;
        if (kind == BackdropKind.None || !TransparencyEnabled) return null;
        return kind switch
        {
            BackdropKind.MicaAlt => new Microsoft.UI.Xaml.Media.MicaBackdrop
            {
                Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt,
            },
            BackdropKind.Acrylic => new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop(),
            _ => new Microsoft.UI.Xaml.Media.MicaBackdrop
            {
                Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base,
            },
        };
    }

    /// <summary>Applies the saved backdrop choice to the window. True = a live
    /// material is on and the window must keep its background transparent;
    /// false = the window must paint a solid fill instead.</summary>
    /// <remarks>Call once from the constructor, after the HWND exists. The
    /// toast re-calls it after first activation (backdrops assigned before the
    /// window was ever shown sometimes do not attach — re-asserting is
    /// idempotent).</remarks>
    public static bool TryApply(Window window)
    {
        try
        {
            window.SystemBackdrop = CreateBackdrop();
            return window.SystemBackdrop is not null;
        }
        catch
        {
            // A backdrop that refuses to apply must never take the popup down:
            // degrade to whatever the caller's solid path paints.
            try { window.SystemBackdrop = null; } catch { }
            return false;
        }
    }
}
