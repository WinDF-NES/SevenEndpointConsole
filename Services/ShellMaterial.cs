using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    /// <summary>Raised whenever the saved window material changes (Settings ▸
    /// appearance, or a policy restore). In-window surfaces that keep a shared
    /// brush — e.g. the store cards — subscribe and re-tint in place.</summary>
    public static event Action? MaterialChanged;
    public static void NotifyMaterialChanged() => MaterialChanged?.Invoke();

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

    /// <summary>
    /// 让一个 ContentDialog 跟随用户选择的窗口材质。
    /// <para>
    /// ContentDialog 承载在 XamlRoot 的 popup 层，不是 Window，无法直接挂
    /// SystemBackdrop。Theme.xaml 把 ContentDialogBackground 覆盖成了不透明纯色，
    /// 于是对话框挡住了宿主窗口的 Mica/Acrylic，看起来就是一块死板的纯色板——
    /// 「编辑授权方式」这类弹窗尤其明显。
    /// </para>
    /// <para>
    /// Mica/Mica Alt 使用半透明色调让宿主窗口的真实材质透出来；Acrylic 使用
    /// 真正的 in-app AcrylicBrush。纯色模式（或系统关闭透明效果）下退回不透明
    /// 表面。这里不依赖 ThemeResource 的解析时机——对话框的 RequestedTheme
    /// 可能与 Application 的有效主题不同，按主题字典取刷会取错。
    /// </para>
    /// </summary>
    public static void Decorate(ContentDialog dialog)
    {
        try
        {
            dialog.Background = CreateSurfaceBrush();
        }
        catch
        {
            // 材质失败绝不能让对话框打不开：保留模板默认背景即可。
        }
    }

    /// <summary>
    /// Creates the surface used by ContentDialogs and in-window detail sheets.
    /// Neither surface is a Window, so neither can own a SystemBackdrop — and
    /// Mica itself lives only on the window backdrop (desktop wall-paper tint),
    /// so a sheet can never carry a "second Mica". The only way a surface drawn
    /// over window content can blur is an in-app <see cref="AcrylicBrush"/>,
    /// which gaussian-blurs whatever XAML sits behind it. Every material mode
    /// therefore gets an acrylic surface; the modes differ by how much tint
    /// they stack on top (Acrylic lightest → MicaAlt heaviest), so the chosen
    /// material still reads through the hierarchy. Solid mode keeps an opaque
    /// SolidColorBrush fallback.
    /// </summary>
    public static Brush CreateSurfaceBrush()
    {
        var dark = ShellTheme.IsDark();
        var (tint, fallback) = SurfaceColours(dark);
        var kind = AppSettings.Backdrop;

        if (kind == BackdropKind.None || !TransparencyEnabled)
        {
            return new SolidColorBrush(fallback);
        }

        var (tintOpacity, luminosity) = SurfaceOpacities(kind, dark);
        return new AcrylicBrush
        {
            TintColor = tint,
            TintOpacity = tintOpacity,
            TintLuminosityOpacity = luminosity,
            FallbackColor = fallback,
        };
    }

    private static (Windows.UI.Color tint, Windows.UI.Color fallback) SurfaceColours(bool dark)
        => dark
            ? (Windows.UI.Color.FromArgb(0xFF, 0x20, 0x20, 0x20),
               Windows.UI.Color.FromArgb(0xFF, 0x28, 0x28, 0x28))
            : (Windows.UI.Color.FromArgb(0xFF, 0xF6, 0xF6, 0xF6),
               Windows.UI.Color.FromArgb(0xFF, 0xF9, 0xF9, 0xF9));

    private static (double tintOpacity, double luminosity) SurfaceOpacities(BackdropKind kind, bool dark)
        => kind switch
        {
            BackdropKind.Acrylic => dark ? (0.32, 0.72) : (0.30, 0.86),
            BackdropKind.MicaAlt => dark ? (0.58, 0.62) : (0.52, 0.74),
            _ => dark ? (0.44, 0.68) : (0.40, 0.80),
        };

    /// <summary>
    /// Re-tints an EXISTING shared AcrylicBrush in place so a whole grid of
    /// cards bound to one brush follows a material/theme change without any
    /// element rebuild. Kept type-stable (always AcrylicBrush): a shared brush
    /// cannot change runtime type, so "none"/transparency-off is expressed by
    /// tintOpacity 1.0 + the solid fallback colour, which renders identically
    /// to a SolidColorBrush. Every caller keeps the same brush instance.
    /// </summary>
    public static void RetintSharedSurface(AcrylicBrush brush)
    {
        try
        {
            var dark = ShellTheme.IsDark();
            var (tint, fallback) = SurfaceColours(dark);
            var kind = AppSettings.Backdrop;
            if (kind == BackdropKind.None || !TransparencyEnabled)
            {
                brush.TintColor = fallback;
                brush.TintOpacity = 1.0;
                brush.TintLuminosityOpacity = 1.0;
                brush.FallbackColor = fallback;
                return;
            }
            var (tintOpacity, luminosity) = CardOpacities(kind, dark);
            brush.TintColor = tint;
            brush.TintOpacity = tintOpacity;
            brush.TintLuminosityOpacity = luminosity;
            brush.FallbackColor = fallback;
        }
        catch
        {
            // Material refresh must never crash a page; keep the current tint.
        }
    }

    /// <summary>
    /// The store cards carry a coloured bloom UNDER this acrylic sheet, so the
    /// material choice has to visibly change how much of that bloom shows
    /// through — otherwise "switch material" looks identical on every card.
    /// Wider spread than <see cref="SurfaceOpacities"/>: Acrylic is the most
    /// transmissive (tinted glass), Mica mid, MicaAlt heavier; "none" is handled
    /// above as an opaque fill that hides the bloom completely.
    /// </summary>
    private static (double tintOpacity, double luminosity) CardOpacities(BackdropKind kind, bool dark)
        => kind switch
        {
            BackdropKind.Acrylic => dark ? (0.20, 0.55) : (0.16, 0.62),
            BackdropKind.MicaAlt => dark ? (0.66, 0.62) : (0.58, 0.70),
            _ => dark ? (0.40, 0.58) : (0.34, 0.66),
        };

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
