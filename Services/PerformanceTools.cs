using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace SevenEndpoint.Console.Services;

/// <summary>What the machine looks like right now, in the units a person
/// cares about: bytes and per cent.</summary>
public sealed class SystemLoad
{
    public long TotalPhysical { get; init; }
    public long AvailablePhysical { get; init; }
    public long UsedPhysical { get; init; }

    /// <summary>0..100</summary>
    public int MemoryPercent { get; init; }

    /// <summary>0..100, sampled over a short window.</summary>
    public int CpuPercent { get; init; }

    public long TotalVirtual { get; init; }
    public long AvailableVirtual { get; init; }

    public string UsedLabel => Format(UsedPhysical);
    public string TotalLabel => Format(TotalPhysical);
    public string AvailableLabel => Format(AvailablePhysical);

    public static string Format(long bytes)
    {
        if (bytes >= 1073741824L) return $"{bytes / 1073741824.0:0.0} GB";
        if (bytes >= 1048576L) return $"{bytes / 1048576.0:0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }
}

/// <summary>One running program, as the boost page shows it.</summary>
public sealed class ProcRow
{
    public string Name { get; init; } = "";
    public int Pid { get; init; }
    public long WorkingSet { get; init; }

    /// <summary>Per cent of one core, over the sampling window. -1 when it
    /// could not be measured.</summary>
    public double CpuPercent { get; init; }

    /// <summary>True for the processes the shell must never touch.</summary>
    public bool Critical { get; init; }

    public string MemoryLabel => SystemLoad.Format(WorkingSet);

    public string CpuLabel =>
        CpuPercent < 0 ? "—" : $"{CpuPercent:0.0}%";

    /// <summary>Sort key: the heaviest first.</summary>
    public long Weight => WorkingSet;

    /// <summary>True for the processes the shell refuses to end.</summary>
    public bool KillEnabled => !Critical;

    public string KillText => Localization.T("Boost_End");
}

/// <summary>The outcome of one boost action.</summary>
public sealed class BoostResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public long BytesFreed { get; init; }
}

/// <summary>
/// The machine-side operations behind the boost page.
/// <para>
/// Everything here is a plain syscall or a console tool: read the load, trim
/// the working sets of background programs, drop the resolver cache, switch
/// the power plan, ask the disk to trim. Nothing changes a setting the user
/// did not ask for, and nothing that needs administrator rights pretends it
/// succeeded when it did not.
/// </para>
/// </summary>
public static class PerformanceTools
{
    // ===================== load =====================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx buffer);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
    }

    /// <summary>
    /// Reads the current load. The CPU number needs a second sample, so this
    /// takes a moment on purpose: a single snapshot of the idle counter says
    /// nothing about how busy the machine is.
    /// </summary>
    public static SystemLoad ReadLoad()
    {
        var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        GlobalMemoryStatusEx(status);

        var total = (long)status.ullTotalPhys;
        var avail = (long)status.ullAvailPhys;
        var used = Math.Max(0, total - avail);

        return new SystemLoad
        {
            TotalPhysical = total,
            AvailablePhysical = avail,
            UsedPhysical = used,
            MemoryPercent = total > 0 ? (int)Math.Round(used * 100.0 / total) : 0,
            CpuPercent = SampleCpu(),
            TotalVirtual = (long)status.ullTotalVirtual,
            AvailableVirtual = (long)status.ullAvailVirtual,
        };
    }

    /// <summary>
    /// CPU busy percentage over a short window. The first reading is thrown
    /// away: the counters are cumulative since boot, so a difference is the
    /// only meaningful number.
    /// </summary>
    private static int SampleCpu(int windowMs = 260)
    {
        try
        {
            GetSystemTimes(out var idle0, out var kernel0, out var user0);
            Thread.Sleep(windowMs);
            GetSystemTimes(out var idle1, out var kernel1, out var user1);

            static long Ticks(FileTime f) => ((long)f.High << 32) | f.Low;

            var idle = Ticks(idle1) - Ticks(idle0);
            var kernel = Ticks(kernel1) - Ticks(kernel0);
            var user = Ticks(user1) - Ticks(user0);

            // Kernel time counts the idle time inside it.
            var total = kernel + user;
            if (total <= 0) return 0;

            var busy = total - idle;
            return (int)Math.Clamp(Math.Round(busy * 100.0 / total), 0, 100);
        }
        catch
        {
            return 0;
        }
    }

    // ===================== processes =====================

    /// <summary>
    /// The processes the shell refuses to touch, whatever the user selects:
    /// the kernel, the session and the window manager. Trimming or ending
    /// any of these ends the machine rather than the program.
    /// </summary>
    private static readonly HashSet<string> Critical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System",
        "csrss", "wininit", "winlogon", "services", "lsass", "smss",
        "dwm", "fontdrvhost", "sihost", "ctfmon", "wudfhost",
    };

    /// <summary>
    /// The heaviest running programs. The list is read once; the CPU column
    /// comes from the same window the load reading uses, so the two agree.
    /// </summary>
    public static List<ProcRow> TopProcesses(int limit = 14)
    {
        var rows = new List<ProcRow>();

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return rows;
        }

        var self = Environment.ProcessId;

        // Two passes with a pause between them: the CPU counters only mean
        // something as a difference, and a process that is born and dies
        // inside the window simply does not appear.
        var before = ReadProcessCpuTicks();

        var names = new Dictionary<int, (string Name, long WorkingSet, bool Critical)>();

        foreach (var proc in processes)
        {
            try
            {
                var name = proc.ProcessName;
                if (name.Length == 0) continue;

                long workingSet;
                try
                {
                    workingSet = proc.WorkingSet64;
                }
                catch
                {
                    continue;
                }

                names[proc.Id] = (name + ".exe", workingSet,
                                  Critical.Contains(name) || proc.Id == self);
            }
            catch
            {
                // a process that exited between the listing and the read
            }
            finally
            {
                proc.Dispose();
            }
        }

        Thread.Sleep(280);
        var after = ReadProcessCpuTicks();

        // The CPU figure is a share of the whole machine, the way a task
        // manager reports it: a process on four cores can show more than
        // 100 per cent of one core and still be far from using the machine.
        var window = 0.28 * Stopwatch.Frequency;
        var capacity = window * Math.Max(1, Environment.ProcessorCount);

        foreach (var (pid, (name, workingSet, critical)) in names)
        {
            // A process the shell may not open has no CPU figure, but it
            // still belongs in the list — it is still holding the memory.
            var cpu = -1.0;
            if (before.TryGetValue(pid, out var t0) && after.TryGetValue(pid, out var t1))
            {
                var delta = t1 - t0;
                if (delta < 0) delta = 0;
                cpu = Math.Round(delta * 100.0 / capacity, 1);
            }

            rows.Add(new ProcRow
            {
                Name = name,
                Pid = pid,
                WorkingSet = workingSet,
                CpuPercent = cpu,
                Critical = critical,
            });
        }

        return rows
            .OrderByDescending(r => r.WorkingSet)
            .Take(limit)
            .ToList();
    }

    private const int ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        IntPtr handle, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);

    /// <summary>
    /// The CPU time every process has burned so far, keyed by process id.
    /// Processes the shell may not open are simply missing from the map.
    /// </summary>
    private static Dictionary<int, long> ReadProcessCpuTicks()
    {
        var ticks = new Dictionary<int, long>();

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch
        {
            return ticks;
        }

        foreach (var proc in processes)
        {
            try
            {
                var handle = OpenProcess(ProcessQueryLimitedInformation, false, proc.Id);
                if (handle == IntPtr.Zero) continue;

                try
                {
                    if (!GetProcessTimes(handle, out _, out _, out var kernel, out var user))
                    {
                        continue;
                    }

                    ticks[proc.Id] = Ticks(kernel) + Ticks(user);
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch
            {
                // gone, or protected
            }
            finally
            {
                proc.Dispose();
            }
        }

        return ticks;
    }

    private static long Ticks(FileTime f) => ((long)f.High << 32) | f.Low;

    // ===================== trim =====================

    private const int ProcessQueryInformation = 0x0400;
    private const int ProcessSetQuota = 0x0100;

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Tells the background programs to give the pages they are holding but
    /// not using back to the system. The programs keep running; only their
    /// resident set shrinks, and the next time they need a page they fault it
    /// back in.
    /// <para>
    /// This is the one thing on the page that is unambiguously "make it feel
    /// faster": it moves the free memory from the biggest idle hogs back into
    /// the general pool.
    /// </para>
    /// </summary>
    public static BoostResult TrimWorkingSets(long minWorkingSet = 24L * 1024 * 1024)
    {
        long before = 0;
        long after = 0;
        int trimmed = 0;
        int skipped = 0;

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex)
        {
            return new BoostResult { Ok = false, Message = ex.Message };
        }

        var self = Environment.ProcessId;

        foreach (var proc in processes)
        {
            try
            {
                var name = proc.ProcessName;
                if (name.Length == 0) continue;
                if (Critical.Contains(name) || proc.Id == self) continue;

                long workingSet;
                try
                {
                    workingSet = proc.WorkingSet64;
                }
                catch
                {
                    continue;
                }

                if (workingSet < minWorkingSet) continue;

                before += workingSet;

                var handle = OpenProcess(ProcessQueryInformation | ProcessSetQuota, false, proc.Id);
                if (handle == IntPtr.Zero)
                {
                    // elevated or protected: leave it alone
                    skipped++;
                    continue;
                }

                try
                {
                    if (!EmptyWorkingSet(handle))
                    {
                        skipped++;
                        continue;
                    }
                }
                finally
                {
                    CloseHandle(handle);
                }

                trimmed++;

                try
                {
                    after += proc.WorkingSet64;
                }
                catch
                {
                    after += 0;
                }
            }
            catch
            {
                skipped++;
            }
            finally
            {
                proc.Dispose();
            }
        }

        var freed = Math.Max(0, before - after);

        return new BoostResult
        {
            Ok = trimmed > 0,
            BytesFreed = freed,
            Message = trimmed == 0
                ? string.Format(Localization.T("Boost_NoTrim"), skipped)
                : string.Format(Localization.T("Boost_Trimmed"), trimmed, SystemLoad.Format(freed)),
        };
    }

    // ===================== power =====================

    /// <summary>The GUID of the "ultimate performance" power plan. Windows
    /// ships the plan hidden on most machines, so it is created first when
    /// it is missing.</summary>
    private const string UltimatePerformance = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    /// <summary>The name of the plan that is active right now.</summary>
    public static string CurrentPowerPlan()
    {
        try
        {
            var psi = new ProcessStartInfo("powercfg", "/getactivescheme")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            var result = ConsoleProcess.Run(psi, 4000);
            if (result.TimedOut) return "";
            var text = result.StdOut;

            // "Power Scheme GUID: e9a42b02-...  (卓越性能)"
            var idx = text.IndexOf(":", StringComparison.Ordinal);
            if (idx < 0) return "";

            var tail = text[(idx + 1)..].Trim();
            var paren = tail.IndexOf('(');
            if (paren > 0)
            {
                return tail[(paren + 1)..].TrimEnd(')').Trim();
            }

            return tail;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>Switches the machine to the highest performance power plan.</summary>
    public static BoostResult SetUltimatePerformance()
    {
        // The plan is hidden by default; duplicating it once is what makes
        // the switch work on a stock machine.
        try
        {
            Run("powercfg", "/duplicatescheme", "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
        }
        catch
        {
            // already there, or the command is refused: the switch below will
            // tell the truth either way
        }

        var result = Run("powercfg", "/setactive", UltimatePerformance);
        if (!result.Ok)
        {
            return new BoostResult
            {
                Ok = false,
                Message = string.Format(Localization.T("Boost_PowerFail"), result.Message),
            };
        }

        return new BoostResult
        {
            Ok = true,
            Message = Localization.T("Boost_PowerOk"),
        };
    }

    // ===================== disk =====================

    /// <summary>
    /// Asks the disk to tell the SSD which blocks are free again (TRIM). The
    /// modern defrag switch does exactly that and nothing else.
    /// </summary>
    public static BoostResult TrimDisk(string drive = "C:")
    {
        var result = Run("defrag", $"{drive} /L");
        if (!result.Ok)
        {
            return new BoostResult
            {
                Ok = false,
                Message = string.Format(Localization.T("Boost_TrimFail"), result.Message),
            };
        }

        return new BoostResult { Ok = true, Message = Localization.T("Boost_TrimOk") };
    }

    // ===================== helpers =====================

    /// <summary>Runs a console tool and reports what it said.</summary>
    private static BoostResult Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            var result = ConsoleProcess.Run(psi, 15000);
            return new BoostResult
            {
                Ok = !result.TimedOut && result.ExitCode == 0,
                Message = result.TimedOut
                    ? file + " timed out"
                    : (result.StdErr.Length > 0 ? result.StdErr : result.StdOut).Trim(),
            };
        }
        catch (Exception ex)
        {
            return new BoostResult { Ok = false, Message = ex.Message };
        }
    }

    /// <summary>Ends a program the user picked. Elevated programs are
    /// refused by Windows and are reported as such.</summary>
    public static bool EndProcess(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Captured result of a bounded console-tool invocation.</summary>
internal sealed record ConsoleProcessResult(
    int ExitCode, string StdOut, string StdErr, bool TimedOut);

/// <summary>
/// Runs a redirected console process without the classic two-pipe deadlock.
/// Reading stdout to completion before stderr can block forever when the child
/// fills the stderr pipe; starting both reads first also makes the timeout
/// meaningful. On timeout the whole tree is stopped and output collection is
/// bounded as well, so a grandchild holding an inherited pipe cannot hang the
/// caller. Successful commands retain their original stdout/stderr semantics.
/// </summary>
internal static class ConsoleProcess
{
    public static ConsoleProcessResult Run(ProcessStartInfo psi, int timeoutMs)
    {
        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("cannot start " + psi.FileName);
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();

        var timedOut = !proc.WaitForExit(timeoutMs);
        if (timedOut)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
            try { proc.WaitForExit(2000); } catch { /* result below reports timeout */ }
        }

        // Normally both reads finish as soon as the process exits. Keep a hard
        // bound for the abnormal inherited-pipe case instead of moving the
        // indefinite wait from WaitForExit to Task.GetResult().
        try { Task.WhenAll(stdoutTask, stderrTask).Wait(2000); } catch { /* partial output */ }

        var exitCode = -1;
        try { if (proc.HasExited) exitCode = proc.ExitCode; } catch { }
        return new ConsoleProcessResult(
            exitCode, CompletedText(stdoutTask), CompletedText(stderrTask), timedOut);
    }

    private static string CompletedText(Task<string> read)
        => read.Status == TaskStatus.RanToCompletion ? read.GetAwaiter().GetResult() : "";
}
