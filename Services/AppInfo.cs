using System;
using System.Reflection;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Assembly metadata shown on the About page. Read from attributes rather than
/// from Assembly.Location, which is empty in a single-file build.
/// </summary>
public static class AppInfo
{
    static AppInfo()
    {
        var asm = Assembly.GetExecutingAssembly();

        Version = ReadInformational(asm) ?? ReadName(asm);
        Product = Attribute<AssemblyProductAttribute>(asm)?.Product ?? "SevenEndpoint Security Console";
        Company = Attribute<AssemblyCompanyAttribute>(asm)?.Company ?? "NewEra Studio";
        Copyright = Attribute<AssemblyCopyrightAttribute>(asm)?.Copyright
                    ?? $"Copyright (c) {DateTime.Now.Year} NewEra Studio";
    }

    public static string Version { get; }
    public static string Product { get; }
    public static string Company { get; }
    public static string Copyright { get; }

    /// <summary>Trims the build metadata suffix ("1.0.0+abc123") off the informational version.</summary>
    private static string? ReadInformational(Assembly asm)
    {
        var value = Attribute<AssemblyInformationalVersionAttribute>(asm)?.InformationalVersion;
        if (string.IsNullOrEmpty(value)) return null;

        var plus = value.IndexOf('+');
        return plus > 0 ? value.Substring(0, plus) : value;
    }

    private static string ReadName(Assembly asm)
    {
        var v = asm.GetName().Version;
        if (v is null) return "1.0.0";

        // 1.0.0.0 -> "1.0.0"; a two-part version keeps its two parts
        return v.Revision == 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
    }

    private static T? Attribute<T>(Assembly asm) where T : Attribute
        => asm.GetCustomAttribute<T>();
}
