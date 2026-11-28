using System.Runtime.InteropServices;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Windows keeps resolved names for minutes and also caches negative answers, so
/// a hosts file that was just rewritten can look like it did nothing: the browser
/// still resolves the old address. One call drops the whole resolver cache and
/// needs no elevation.
/// </summary>
public static class DnsCache
{
    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache", SetLastError = true)]
    private static extern int DnsFlushResolverCache();

    public static bool Flush()
    {
        try
        {
            return DnsFlushResolverCache() != 0;
        }
        catch (System.Exception ex)
        {
            App.DevLog("dns: flush failed — " + ex.Message);
            return false;
        }
    }
}
