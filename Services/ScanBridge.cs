using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Carries a "scan this file" request from a short-lived second process into
/// the instance that is already running.
/// </summary>
/// <remarks>
/// The Explorer entry starts the executable once per right-click. With the
/// single-instance limit on (the default) that second process would hit the
/// mutex and exit, taking the request with it — the user would see the console
/// pop up and nothing else. So the resident instance listens on a pipe and the
/// second process hands the path over before it quits.
/// <para>
/// Nothing here is trusted: the pipe is per-user (<c>Local\</c>), the request
/// is a single line, and the receiving side re-checks that the file exists and
/// locks it before touching the engine.
/// </para>
/// </remarks>
public static class ScanBridge
{
    private const string PipeName = "SevenEndpointConsole.Scan.v1";
    private static int _listening;

    /// <summary>Hands the path to the running instance. False when nobody is
    /// listening, which means this process is the one that has to do the work.</summary>
    public static bool TrySend(string path)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(900);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(path);
            return true;
        }
        catch (Exception ex)
        {
            App.DevLog("scan bridge send failed: " + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }

    /// <summary>Starts the receiving side once per process. Calls
    /// <paramref name="onPath"/> on a worker thread for every request.</summary>
    public static void StartListener(Func<string, Task> onPath)
    {
        if (Interlocked.Exchange(ref _listening, 1) == 1)
        {
            return;
        }

        Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.None);

                    await server.WaitForConnectionAsync().ConfigureAwait(false);

                    using var reader = new StreamReader(server);
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        await onPath(line).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    // The pipe is gone (another instance took it, or the process
                    // is shutting down). Retrying in a tight loop would burn CPU
                    // and log nothing useful, so back off once and try again.
                    App.DevLog("scan bridge listen failed: " + ex.GetType().Name + " " + ex.Message);
                    await Task.Delay(1500).ConfigureAwait(false);
                }
            }
        });
    }
}
