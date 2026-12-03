using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Reversible theme-resource colour overrides contributed by modification
/// plugins ("resources" block in body/modification.json). Mutates the
/// Theme.xaml brushes in place — the same mechanism <see cref="AccentPalette"/>
/// uses — so every live <c>{ThemeResource …}</c> consumer repaints immediately,
/// and restoring the saved colours reverts just as fast when the plugin is
/// disabled or deleted. Nothing touches settings.json.
/// </summary>
/// <remarks>
/// A plugin may override ANY key the palette owns: Bg, Panel, Text, Muted,
/// Border, Accent, AccentSoft, Sidebar… as well as re-key a brand-new name,
/// which becomes available to everything that looks it up afterwards.
/// </remarks>
public static class PluginResources
{
    private static readonly object Gate = new();

    /// <summary>Original colours captured before the first override of a key,
    /// per theme dictionary, keyed "theme\u0001key" so a disable puts back
    /// exactly what was on screen before the plugin touched it.</summary>
    private static readonly Dictionary<string, Windows.UI.Color> _saved =
        new(StringComparer.Ordinal);

    /// <summary>Keys currently overridden. Keys that did not exist before are
    /// added as new brushes and removed again on restore.</summary>
    private static readonly List<string> _activeKeys = new();

    /// <summary>Applies the merged resource overlay of every enabled
    /// modification plugin. An empty map restores the originals.</summary>
    public static void Apply(IReadOnlyDictionary<string, string> resources)
    {
        var owner = Palette.FindPaletteOwner();
        if (owner?.ThemeDictionaries is null) return;

        lock (Gate)
        {
            Restore(owner);
            if (resources is null || resources.Count == 0) return;

            foreach (var (key, hex) in resources)
            {
                if (string.IsNullOrWhiteSpace(key)) continue;
                Windows.UI.Color color;
                try { color = AccentPalette.Parse(hex); }
                catch { continue; } // a bad colour in a plugin must not break the shell

                foreach (var themeName in new[] { "Light", "Dark" })
                {
                    if (owner.ThemeDictionaries.TryGetValue(themeName, out var d) &&
                        d is ResourceDictionary dict)
                    {
                        var slot = themeName + '\u0001' + key;
                        if (!_saved.ContainsKey(slot))
                        {
                            if (dict.TryGetValue(key, out var existing) && existing is SolidColorBrush original)
                            {
                                _saved[slot] = original.Color;
                            }
                            else
                            {
                                _activeKeys.Add(themeName + '\u0000' + key); // brand-new key: remove on restore
                            }
                        }
                        SetBrush(dict, key, color);
                    }
                }
            }
        }
    }

    /// <summary>Puts every saved colour back and drops brushes this service
    /// invented. Safe to call repeatedly.</summary>
    private static void Restore(ResourceDictionary owner)
    {
        foreach (var (slot, color) in _saved)
        {
            var sep = slot.IndexOf('\u0001');
            if (sep <= 0) continue;
            var themeName = slot[..sep];
            var key = slot[(sep + 1)..];
            if (owner.ThemeDictionaries.TryGetValue(themeName, out var d) && d is ResourceDictionary dict)
            {
                SetBrush(dict, key, color);
            }
        }
        _saved.Clear();

        foreach (var slot in _activeKeys)
        {
            var sep = slot.IndexOf('\u0000');
            if (sep <= 0) continue;
            var themeName = slot[..sep];
            var key = slot[(sep + 1)..];
            if (owner.ThemeDictionaries.TryGetValue(themeName, out var d) && d is ResourceDictionary dict)
            {
                dict.Remove(key);
            }
        }
        _activeKeys.Clear();
    }

    /// <summary>Mutates an existing brush in place (StaticResource consumers
    /// keep working and repaint) or adds a new one when the key is unknown.</summary>
    private static void SetBrush(ResourceDictionary dict, string key, Windows.UI.Color color)
    {
        if (dict.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            dict[key] = new SolidColorBrush(color);
        }
    }
}
