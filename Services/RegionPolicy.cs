using System;
using System.Collections.Generic;
using System.Linq;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// A console capability that a region rule can switch off. Adding a member here
/// is what makes a capability governable; the rules table below decides which
/// regions lose it.
/// </summary>
public enum Capability
{
    /// <summary>
    /// The product as a whole. When this is off the console still opens, but it
    /// says up front that it is not meant to be used here and the rest of the
    /// rules are moot.
    /// </summary>
    FullUse,

    /// <summary>The hidden developer page and the logo taps that open it.</summary>
    DeveloperOptions,

    /// <summary>Checking for a newer build (About → update).</summary>
    UpdateCheck,

    /// <summary>Sending a hash to the cloud model for a verdict.</summary>
    CloudScan,

    /// <summary>Uploading a diagnostics bundle.</summary>
    /// <remarks>
    /// No sender exists yet: the developer page's "export diagnostics" writes a
    /// zip to the desktop and stops there, so nothing leaves the machine and
    /// there is nothing here to gate. The rule stays in the tables because the
    /// warning dialog is meant to be a complete list of what a region costs, and
    /// the bundle is the next thing that would cross a border — whoever adds the
    /// upload has to check this capability at that call site, the same way
    /// CloudScan is checked in DownloadGuard and CloudScanPage.
    /// </remarks>
    DiagnosticsUpload,
}

/// <summary>
/// Per-region capability rules.
/// </summary>
/// <remarks>
/// Deliberately a table rather than a pair of hard-coded comparisons: a rule is
/// data, so adding a region — or relaxing one capability for a region that keeps
/// the others — is a one-line change here and nowhere else. Nothing outside this
/// class is allowed to test a region code directly, otherwise the rules end up
/// duplicated and drift apart.
/// </remarks>
public static class RegionPolicy
{
    /// <summary>
    /// Region code → capabilities switched off there. A missing entry means
    /// "no restrictions".
    /// </summary>
    /// <remarks>
    /// Two tiers, and the difference between them is not severity but reach:
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="Blocked"/> carries <see cref="Capability.FullUse"/>. The console
    /// is not offered there at all, so the first-run page has to stop and say so
    /// before anything else happens.
    /// </description></item>
    /// <item><description>
    /// <see cref="NetworkOnly"/> leaves the product usable and switches off only
    /// what would cross a border — the cloud verdict, the update check and the
    /// diagnostics upload. Local scanning still works, so interrupting first run
    /// for these would be out of proportion: they get the dashboard banner
    /// instead of a gate.
    /// </description></item>
    /// </list>
    /// Both are built by method rather than shared as a single array: the table
    /// hands each region its own instance, so a caller that mutated what
    /// <see cref="DisabledFor"/> returned could not corrupt its neighbours.
    /// </remarks>
    private static readonly Dictionary<string, Capability[]> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        // --- not offered at all: first run stops and asks for an acknowledgement
        ["KP"] = Blocked(),
        ["IR"] = Blocked(),
        ["SY"] = Blocked(),
        ["CU"] = Blocked(),

        // --- offered, but nothing that leaves the machine
        ["RU"] = NetworkOnly(),
        ["BY"] = NetworkOnly(),
        ["VE"] = NetworkOnly(),
        ["MM"] = NetworkOnly(),
        ["SD"] = NetworkOnly(),
        ["NI"] = NetworkOnly(),
        ["ZW"] = NetworkOnly(),
        ["LA"] = NetworkOnly(),
        ["MN"] = NetworkOnly(),
        ["TZ"] = NetworkOnly(),
        ["UG"] = NetworkOnly(),
        ["ZM"] = NetworkOnly(),
        ["IQ"] = Blocked(),
        ["LY"] = Blocked(),
        ["YE"] = Blocked(),

        // --- cloud verdicts off, but update checks still available ---
        ["TR"] = CloudOnly(),
        ["ID"] = CloudOnly(),
        ["VN"] = CloudOnly(),

        // --- local use allowed, developer surface withheld ---
        ["PK"] = DeveloperOff(),
        ["NG"] = DeveloperOff(),
        ["BD"] = DeveloperOff(),
    };

    private static Capability[] Blocked() => new[]
    {
        Capability.FullUse,
        Capability.DeveloperOptions,
        Capability.UpdateCheck,
        Capability.CloudScan,
        Capability.DiagnosticsUpload,
    };

    private static Capability[] NetworkOnly() => new[]
    {
        Capability.UpdateCheck,
        Capability.CloudScan,
        Capability.DiagnosticsUpload,
    };

    private static Capability[] CloudOnly() => new[]
    {
        Capability.CloudScan,
        Capability.DiagnosticsUpload,
    };

    private static Capability[] DeveloperOff() => new[]
    {
        Capability.DeveloperOptions,
        Capability.DiagnosticsUpload,
    };

    /// <summary>True when the region has any rule at all.</summary>
    public static bool IsRestricted(string? regionId)
        => DisabledFor(regionId).Length > 0;

    /// <summary>
    /// The "what this place costs" sentence: the capabilities the region loses,
    /// behind the translated prefix. One implementation so the dashboard banner
    /// and the settings row cannot drift into two different wordings.
    /// Empty string when nothing is lost.
    /// </summary>
    public static string DescribeDisabled(string? regionId)
    {
        var caps = DisabledFor(regionId);
        if (caps.Length == 0) return "";

        var names = string.Join(" · ", caps.Select(c => Localization.T(NameKey(c))));
        var prefix = Localization.T("Set_RegionLimited");
        // The Chinese prefix ends with a full-width colon, which already carries
        // its own spacing; an ASCII colon wants a space before the list.
        var gap = prefix.EndsWith(":", StringComparison.Ordinal) ? " " : "";
        return prefix + gap + names;
    }

    /// <summary>
    /// True when the region blocks the product outright — the case that has to
    /// interrupt first run with a warning rather than quietly degrading.
    /// </summary>
    public static bool BlocksUse(string? regionId)
        => IsDisabled(regionId, Capability.FullUse);

    /// <summary>True when one specific capability is off in that region.</summary>
    public static bool IsDisabled(string? regionId, Capability capability)
    {
        if (string.IsNullOrWhiteSpace(regionId)) return false;
        return Rules.TryGetValue(regionId, out var caps) && caps.Contains(capability);
    }

    /// <summary>Every capability the region loses. Empty when unrestricted.</summary>
    public static Capability[] DisabledFor(string? regionId)
    {
        if (string.IsNullOrWhiteSpace(regionId)) return Array.Empty<Capability>();
        return Rules.TryGetValue(regionId, out var caps) ? (Capability[])caps.Clone() : Array.Empty<Capability>();
    }

    /// <summary>
    /// The currently selected region. Kept here so callers never re-read — and
    /// never re-interpret — the raw settings value.
    /// </summary>
    public static string? CurrentRegion => AppSettings.Region;

    public static bool CurrentIsRestricted => IsRestricted(CurrentRegion);

    public static bool CurrentBlocksUse => BlocksUse(CurrentRegion);

    public static bool CurrentLacks(Capability capability)
        => IsDisabled(CurrentRegion, capability);

    /// <summary>
    /// String-table key for a capability's human name, so the warning dialog can
    /// list what exactly is being lost without hard-coding any wording.
    /// </summary>
    public static string NameKey(Capability capability) => capability switch
    {
        Capability.FullUse => "Cap_FullUse",
        Capability.DeveloperOptions => "Cap_DeveloperOptions",
        Capability.UpdateCheck => "Cap_UpdateCheck",
        Capability.CloudScan => "Cap_CloudScan",
        Capability.DiagnosticsUpload => "Cap_DiagnosticsUpload",
        _ => "Cap_FullUse",
    };
}
