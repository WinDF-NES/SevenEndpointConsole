using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;

namespace SevenEndpoint.Console.Services;

/// <summary>
/// Runs the handful of operations that need administrator rights in a second,
/// elevated copy of this executable, and waits for it to finish.
/// <para>
/// The console itself is not elevated: forcing every user to accept a UAC prompt
/// at launch just to read a page is worse than elevating for the three seconds
/// an operation actually needs. The elevated copy never shows a window — it does
/// the work named on its command line, writes a small result file and exits.
/// </para>
/// </summary>
public static class Elevation
{
    private static bool? _elevated;

    public static bool IsElevated
    {
        get
        {
            if (_elevated is bool known) return known;

            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                _elevated = principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                _elevated = false;
            }

            return _elevated.Value;
        }
    }

    private const string VerbArg = "--admin-op";
    private const string PayloadArg = "--admin-payload";
    private const string ResultArg = "--admin-result";

    /// <summary>
    /// Runs <paramref name="verb"/> elevated. Returns null on success, otherwise
    /// the reason it failed — including "the user declined the prompt".
    /// </summary>
    public static string? Run(string verb, object payload, int timeoutMs = 180_000)
    {
        var result = RunResult(verb, payload, timeoutMs);
        return result.Ok ? null : (string.IsNullOrWhiteSpace(result.Message) ? "failed" : result.Message);
    }

    /// <summary>Same elevated channel as <see cref="Run"/>, but preserves the
    /// worker's success message — used by operations whose result is data
    /// (BitLocker state, exported recovery password path) rather than a bare
    /// pass/fail.</summary>
    public static OpResult RunResult(string verb, object payload, int timeoutMs = 180_000)
    {
        // Already running as administrator: spawn the worker anyway so the
        // operation takes exactly one code path whether or not the console
        // was elevated.
        return RunWorker(verb, payload, elevate: !IsElevated, timeoutMs);
    }

    private static OpResult RunWorker(string verb, object payload, bool elevate, int timeoutMs)
    {
        var stamp = Guid.NewGuid().ToString("N");
        var payloadPath = Path.Combine(Path.GetTempPath(), $"se_op_{stamp}.json");
        var resultPath = Path.Combine(Path.GetTempPath(), $"se_res_{stamp}.json");

        try
        {
            File.WriteAllText(payloadPath, JsonSerializer.Serialize(payload));

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return new OpResult { Message = "cannot locate this executable" };

            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = elevate ? "runas" : null,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Path.GetTempPath(),
            };
            info.ArgumentList.Add(VerbArg);
            info.ArgumentList.Add(verb);
            info.ArgumentList.Add(PayloadArg);
            info.ArgumentList.Add(payloadPath);
            info.ArgumentList.Add(ResultArg);
            info.ArgumentList.Add(resultPath);

            using var process = Process.Start(info);
            if (process is null) return new OpResult { Message = "could not start the elevated worker" };

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new OpResult { Message = "timed out" };
            }

            if (!File.Exists(resultPath))
            {
                return new OpResult
                {
                    Message = process.ExitCode == 0
                        ? "the elevated worker produced no result"
                        : $"the elevated worker exited with code {process.ExitCode}",
                };
            }

            var json = File.ReadAllText(resultPath);
            var result = JsonSerializer.Deserialize<OpResult>(json);
            return result ?? new OpResult { Message = "unreadable result" };
        }
        catch (Exception ex)
        {
            // A declined UAC prompt surfaces as Win32Exception 1223; the message
            // is already localised by Windows, so pass it through.
            return new OpResult { Message = ex.Message };
        }
        finally
        {
            TryDelete(payloadPath);
            TryDelete(resultPath);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>
    /// True when this process was started as a worker. The shell calls this
    /// before it does anything else and exits when it returns true.
    /// </summary>
    public static bool TryRunHeadless(string[] args)
    {
        string? verb = null, payloadPath = null, resultPath = null;

        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case VerbArg: verb = args[i + 1]; break;
                case PayloadArg: payloadPath = args[i + 1]; break;
                case ResultArg: resultPath = args[i + 1]; break;
            }
        }

        if (verb is null || payloadPath is null) return false;

        var result = new OpResult { Ok = false, Message = "no handler" };
        try
        {
            result = AdminOps.Run(verb, File.Exists(payloadPath) ? File.ReadAllText(payloadPath) : "");
        }
        catch (Exception ex)
        {
            result = new OpResult { Ok = false, Message = ex.Message };
        }

        try
        {
            if (resultPath is not null)
            {
                File.WriteAllText(resultPath, JsonSerializer.Serialize(result));
            }
        }
        catch
        {
        }

        Environment.ExitCode = result.Ok ? 0 : 1;
        return true;
    }

    public sealed class OpResult
    {
        public bool Ok { get; set; }
        public string Message { get; set; } = "";
    }
}
