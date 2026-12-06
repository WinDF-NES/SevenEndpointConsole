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
    /// 材质模式下显式构造半透明的 in-app AcrylicBrush（tint 按当前明暗主题选），
    /// 让宿主窗口的 Mica/Acrylic 透出来；纯色模式（或系统关闭透明效果）下退回
    /// 不透明主题刷。这里不依赖 ThemeResource 的解析时机——对话框的 RequestedTheme
    /// 可能与 Application 的有效主题不同，按主题字典取刷会取错。
    /// </para>
    /// </summary>
    public static void Decorate(ContentDialog dialog)
    {
        try
        {
            if (CreateBackdrop() is null)
            {
                // 纯色模式：用主题字典里那块不透明刷，和原来一致。
                var res = Application.Current?.Resources;
                if (res is not null && res.TryGetValue("ContentDialogBackground", out var opaque)
                    && opaque is Brush solid) dialog.Background = solid;
                return;
            }

            var dark = ShellTheme.IsDark();
            // 半透明 in-app acrylic：tint 只给底色，Mica/Acrylic 从底下透上来。
            dialog.Background = new AcrylicBrush
            {
                TintColor = dark
                    ? Windows.UI.Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E)
                    : Windows.UI.Color.FromArgb(0xFF, 0xF6, 0xF6, 0xF6),
                TintOpacity = 0.72,
                FallbackColor = dark
                    ? Windows.UI.Color.FromArgb(0xFF, 0x28, 0x28, 0x28)
                    : Windows.UI.Color.FromArgb(0xFF, 0xF9, 0xF9, 0xF9),
            };
        }
        catch
        {
            // 材质失败绝不能让对话框打不开：保留模板默认背景即可。
        }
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
