using System;
using System.Threading;
using System.Threading.Tasks;

namespace SevenEndpoint.Console.Services;

/// <summary>Progress snapshot for one full-drive scan. Total is the real
/// candidate count, so the card can show a determinate percentage.</summary>
public sealed record UsbScanProgress(int Scanned, int Total, int Threats, string Current);

/// <summary>Final outcome of a full-drive scan.</summary>
public sealed record UsbScanResult(
    int Scanned, int Threats, int Handled, int Errors,
    bool Canceled, string Blocked);

/// <summary>
/// Full-volume scan for a newly inserted removable drive, backed by the local
/// SevenEngine executable. The engine takes the whole folder in one process and
/// streams verdicts back, so the UI stays responsive and the scan is bounded by
/// disk speed rather than round-trip latency.
/// <para>
/// This used to enumerate every file on the UI thread and make one HTTP request
/// per executable, then (briefly) hand the raw drive root to the local engine —
/// which walked hundreds of thousands of unrelated files. It now goes through
/// <see cref="LocalEngineService.ScanTreeAsync"/>: PE candidates are enumerated,
/// staged in bounded batches, and reported with real progress.
/// </para>
/// </summary>
public sealed class UsbScanService
{
    public async Task<UsbScanResult> ScanAsync(
        UsbDrive drive, IProgress<UsbScanProgress> progress, CancellationToken ct)
    {
        if (!LocalEngineService.Available)
        {
            return new UsbScanResult(0, 0, 0, 0, false, "engine");
        }

        // A stick has no OS-owned trees to skip — the user wants the whole
        // volume checked — but the batch cap still keeps one bad FAT32 stick
        // from producing an unbounded engine run.
        var options = new EngineScanOptions
        {
            IncludeSystemDirs = true,
            MaxCandidates = 12000,
            BatchSize = 2000,
            BatchTimeout = TimeSpan.FromMinutes(3),
            EnumerationBudget = TimeSpan.FromSeconds(10),
        };

        var bridge = new Progress<EngineScanProgress>(p =>
            progress.Report(new UsbScanProgress(p.Checked, p.Total, p.Threats, p.Current)));

        try
        {
            var outcome = await LocalEngineService.ScanTreeAsync(drive.Root, options, bridge, ct)
                .ConfigureAwait(false);

            if (outcome.Canceled || ct.IsCancellationRequested)
            {
                return new UsbScanResult(outcome.Checked, outcome.Threats, 0,
                    outcome.Errors, true, "");
            }

            var handled = 0;
            foreach (var finding in outcome.Findings)
            {
                if (!finding.Malware || string.IsNullOrWhiteSpace(finding.File)) continue;
                // ScanTreeAsync already resolved the engine's relative name to
                // an absolute path, so the policy acts on the real file.
                if (ApplyPolicy(finding.File, ParseScore(finding.Score))) handled++;
            }

            progress.Report(new UsbScanProgress(
                outcome.Checked, Math.Max(outcome.Checked, 1), outcome.Threats, ""));

            return new UsbScanResult(outcome.Checked, outcome.Threats, handled,
                outcome.Errors + outcome.Skipped, false, "");
        }
        catch (OperationCanceledException)
        {
            return new UsbScanResult(0, 0, 0, 0, true, "");
        }
        catch (Exception ex)
        {
            App.DevLog("usb scan: failed — " + ex.Message);
            return new UsbScanResult(0, 0, 0, 1, false, "error");
        }
    }

    private static double? ParseScore(string text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    private static bool ApplyPolicy(string path, double? score)
    {
        switch (AppSettings.Decision)
        {
            case AppSettings.MalwarePolicy.Quarantine:
                return QuarantineStore.Add(path, path, score) is not null;
            case AppSettings.MalwarePolicy.Delete:
                return DownloadGuard.RecycleToBin(path);
            default:
                App.DevLog($"usb scan: threat kept at {path}");
                return false;
        }
    }
}
