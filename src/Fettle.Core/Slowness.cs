using System.Diagnostics;
using System.Globalization;
using System.Management;
using Microsoft.Win32;

namespace Fettle.Core;

/// <param name="CpuPercent">Share of the whole processor, 0 to 100.</param>
public sealed record ProgramUse(string Name, double CpuPercent, double MemoryGb);
/// <summary>What the laptop was busy with for a short while. Null means Windows did not say. Fettle's own work is left out.</summary>
public sealed record SlowReading(DateTime Time, double Seconds, double? CpuPercent, double? DriveBusyPercent, double? DriveMs, double? MemoryPercent, IReadOnlyList<ProgramUse> Programs, bool SavingPower, double? DaysOn, int Startups);
public sealed record CheckupReport(DateTime? Measured, IReadOnlyList<Issue> Speed, IReadOnlyList<Issue> Stability, IReadOnlyList<Issue> Other, SlowReading? Reading);

/// <summary>Finds what keeps a laptop busy, and sorts every finding by what the owner notices: slow, or unreliable.</summary>
public static class Slowness
{
    public const double CpuBusy = 50, OneProgram = 25, DriveBusy = 80, DriveSlowMs = 25, MemoryFull = 85, SmallMemoryGb = 6;
    public const int DaysOn = 14, ManyStartups = 8;
    private static string N(double v, int d = 0) => v.ToString("N" + d, CultureInfo.InvariantCulture);

    public static IReadOnlyList<Issue> Issues(Snapshot s, SlowReading r)
    {
        var found = new List<Issue>();
        void Add(string id, Severity severity, string part, string title, string evidence, string rule, string next) => found.Add(new("slow-" + id, severity, part, title, evidence, rule, next));
        var span = $"over {N(r.Seconds)} seconds";
        var top = r.Programs.OrderByDescending(p => p.CpuPercent).FirstOrDefault();
        if (top is not null && top.CpuPercent >= OneProgram)
            Add("program", Severity.Watch, "programs", $"{top.Name} is keeping the processor busy", $"It used {N(top.CpuPercent)}% of the whole processor {span}.", $"Watch when one program uses {N(OneProgram)}% or more while you leave the laptop alone.",
                Advice(top.Name) ?? "If you are not using it, close it. If it does this every time, update or uninstall it.");
        else if (r.CpuPercent >= CpuBusy)
            Add("cpu", Severity.Watch, "programs", "Many programs keep the processor busy", $"{N(r.CpuPercent.Value)}% in use {span}, mostly {Names(r.Programs.OrderByDescending(p => p.CpuPercent))}.", $"Watch from {N(CpuBusy)}% while you leave the laptop alone.", "Close what you do not need, and check again.");
        if (r.DriveBusyPercent >= DriveBusy && r.DriveMs >= DriveSlowMs)
            Add("drive", Severity.Watch, "storage", "The drive cannot keep up", $"Busy {N(r.DriveBusyPercent.Value)}% of the time, and each request took {N(r.DriveMs.Value)} ms {span}.", $"Watch when it is busy {N(DriveBusy)}% of the time and takes {N(DriveSlowMs)} ms or more per request.", "Wait for updates or scans to finish and check again. If it stays like this, run the drive test and look at the upgrade advice.");
        if (r.MemoryPercent >= MemoryFull)
            Add("memory", Severity.Watch, "memory", "Memory is nearly full", $"{N(r.MemoryPercent.Value)}% in use, most of it by {Names(r.Programs.OrderByDescending(p => p.MemoryGb), p => $" ({N(p.MemoryGb, 1)} GB)")}.", $"Watch from {N(MemoryFull)}%. Windows then moves memory to the drive, which is much slower.", "Close the largest programs or browser tabs. If you need them all, look at the upgrade advice.");
        else if (s.Memory.TotalGb is > 0 and < SmallMemoryGb)
            Add("small-memory", Severity.Watch, "memory", $"{N(s.Memory.TotalGb)} GB of memory is little for Windows", "A browser and one other program can fill it.", $"Watch below {N(SmallMemoryGb)} GB.", "Keep few programs open, and look at the upgrade advice.");
        var inside = s.Drives.Where(d => d.Bus is not ("USB" or "SD")).ToList();
        if (inside.Count > 0 && inside.All(d => d.Media == "HDD"))
            Add("hdd", Severity.Watch, "storage", "Windows runs from a hard disk", $"{inside[0].Name} is a spinning disk.", "Watch when there is no SSD inside.", "Replacing it with an SSD usually helps an older laptop the most. See the upgrade advice.");
        if (r.SavingPower) Add("power", Severity.Info, "power", "Windows is set to save power", "The power mode favours battery life over speed.", "Noted whenever this mode is on.", "For more speed, open Settings, System, Power, and choose Balanced or Best performance.");
        if (r.DaysOn >= DaysOn) Add("restart", Severity.Info, "windows", $"Windows has not restarted for {N(r.DaysOn.Value)} days", "Shutting down does not always count, because Windows keeps part of itself for a faster start.", $"Noted from {DaysOn} days.", "Choose Restart, not Shut down, and see whether it feels faster.");
        if (r.Startups >= ManyStartups) Add("startups", Severity.Info, "programs", $"{r.Startups} programs start with Windows", "Each one makes signing in slower and may stay open.", $"Noted from {ManyStartups}.", "Turn off the ones you do not need on the Clean-up page.");
        return found;
    }

    public static CheckupReport Report(Snapshot s, Assessment a, SlowReading? r)
    {
        var slow = r is null ? [] : Issues(s, r);
        var all = a.Issues.Where(i => i.Id != "memory-pressure" || !slow.Any(x => x.Id == "slow-memory")).Concat(slow).OrderByDescending(i => i.Severity).ToList();
        return new(r?.Time, [.. all.Where(Speed)], [.. all.Where(Stability)], [.. all.Where(i => !Speed(i) && !Stability(i))], r);
    }
    private static bool Is(Issue i, params string[] starts) => starts.Any(x => i.Id.StartsWith(x, StringComparison.Ordinal));
    private static bool Speed(Issue i) => Is(i, "slow-", "memory-pressure", "heat", "throttle", "space-", "test-cpu");
    private static bool Stability(Issue i) => Is(i, "crash-", "app-", "graphics-reset", "power-loss", "whea", "drive-", "device-", "test-memory", "test-drive", "test-gpu", "test-charger", "test-battery", "test-rundown");

    private static string Names(IEnumerable<ProgramUse> p, Func<ProgramUse, string>? more = null) => string.Join(", ", p.Take(3).Select(x => x.Name + more?.Invoke(x)));

    // ---- reading ---------------------------------------------------------------

    /// <summary>One reading of Windows' counters. They only mean something as the difference between two.</summary>
    public sealed record Counters(double Time, IReadOnlyDictionary<int, (string Name, int Parent, double Cpu, double MemoryBytes)> Programs);
    public sealed record DriveCounters(double Time, double Idle, double Wait, double Count, double Frequency);

    public static SlowReading Measure(TimeSpan time, double totalGb, DateTime? started, int startups, Action<double> progress, CancellationToken stop)
    {
        var (p1, d1) = (ReadPrograms(), ReadDrive());
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < time) { stop.ThrowIfCancellationRequested(); progress(clock.Elapsed / time); stop.WaitHandle.WaitOne(250); }
        var (p2, d2) = (ReadPrograms(), ReadDrive());
        var (busy, programs) = Compare(p1, p2, Environment.ProcessorCount, Environment.ProcessId);
        double? available = Try(() => (double?)SnapshotReader.D(SnapshotReader.Query("SELECT AvailableBytes FROM Win32_PerfRawData_PerfOS_Memory")[0], "AvailableBytes"));
        var (drive, ms) = Compare(d1, d2);
        return new(DateTime.Now, clock.Elapsed.TotalSeconds, busy, drive, ms, available is { } free && totalGb > 0 ? Math.Clamp(100 - free / (1L << 30) / totalGb * 100, 0, 100) : null,
            [.. programs.Select(p => p with { Name = Friendly(p.Name) })], SavesPower(), started is { } t ? (DateTime.Now - t).TotalDays : null, startups);
    }

    /// <summary>Adds up the processes of each program. Fettle and the processes it started are left out.</summary>
    public static (double? Busy, IReadOnlyList<ProgramUse> Programs) Compare(Counters? a, Counters? b, int threads, int self)
    {
        if (a is null || b is null || b.Time <= a.Time) return (null, []);
        var own = new HashSet<int> { self };
        while (b.Programs.Where(p => own.Contains(p.Value.Parent) && own.Add(p.Key)).ToList().Count > 0) { }
        var whole = (b.Time - a.Time) * threads;
        double Used(int id, (string Name, int Parent, double Cpu, double MemoryBytes) p) => Math.Max(0, p.Cpu - (a.Programs.TryGetValue(id, out var old) && old.Name == p.Name ? old.Cpu : 0)) / whole * 100;
        var others = b.Programs.Where(p => p.Key != 0 && !own.Contains(p.Key)).ToList();
        var use = others.GroupBy(p => p.Value.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProgramUse(g.Key, Math.Min(100, g.Sum(p => Used(p.Key, p.Value))), g.Sum(p => p.Value.MemoryBytes) / (1L << 30))).ToList();
        return (Math.Min(100, use.Sum(u => u.CpuPercent)), [.. use.OrderByDescending(u => u.CpuPercent).Take(6).Union(use.OrderByDescending(u => u.MemoryGb).Take(6))]);
    }

    public static (double? Busy, double? Ms) Compare(DriveCounters? a, DriveCounters? b) => a is null || b is null || b.Time <= a.Time || b.Frequency <= 0 ? (null, null)
        : (Math.Clamp(100 - (b.Idle - a.Idle) / (b.Time - a.Time) * 100, 0, 100), b.Count > a.Count ? (b.Wait - a.Wait) / b.Frequency / (b.Count - a.Count) * 1000 : 0);

    private static T? Try<T>(Func<T?> read) { try { return read(); } catch (Exception e) when (e is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentOutOfRangeException) { return default; } }

    private static Counters? ReadPrograms() => Try(() =>
    {
        var rows = SnapshotReader.Query("SELECT Name,IDProcess,CreatingProcessID,PercentProcessorTime,WorkingSetPrivate,Timestamp_Sys100NS FROM Win32_PerfRawData_PerfProc_Process");
        var map = new Dictionary<int, (string, int, double, double)>();
        foreach (var r in rows) if (SnapshotReader.S(r, "Name") is var n && n != "_Total") map[(int)SnapshotReader.D(r, "IDProcess")] = (n.Split('#')[0], (int)SnapshotReader.D(r, "CreatingProcessID"), SnapshotReader.D(r, "PercentProcessorTime"), SnapshotReader.D(r, "WorkingSetPrivate"));
        return rows.Count == 0 ? null : new Counters(SnapshotReader.D(rows[0], "Timestamp_Sys100NS"), map);
    });

    private static DriveCounters? ReadDrive() => Try(() =>
    {
        var letter = Path.GetPathRoot(Environment.SystemDirectory)![..2];
        var r = SnapshotReader.Query("SELECT Name,PercentIdleTime,Timestamp_Sys100NS,AvgDisksecPerTransfer,AvgDisksecPerTransfer_Base,Frequency_PerfTime FROM Win32_PerfRawData_PerfDisk_PhysicalDisk").FirstOrDefault(d => SnapshotReader.S(d, "Name").Split(' ').Contains(letter));
        return r is null ? null : new DriveCounters(SnapshotReader.D(r, "Timestamp_Sys100NS"), SnapshotReader.D(r, "PercentIdleTime"), SnapshotReader.D(r, "AvgDisksecPerTransfer"), SnapshotReader.D(r, "AvgDisksecPerTransfer_Base"), SnapshotReader.D(r, "Frequency_PerfTime"));
    });

    private static bool SavesPower()
    {
        const string Saver = "a1841308-3541-4fab-bc81-f71556f20b4a", Efficient = "961cc777-2547-4f9d-8174-7d86181b8a7a";
        using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
        var overlay = k?.GetValue(PowerReader.Read()?.OnAc == false ? "ActiveOverlayDcPowerScheme" : "ActiveOverlayAcPowerScheme") as string;
        return Saver.Equals(k?.GetValue("ActivePowerScheme") as string, StringComparison.OrdinalIgnoreCase) || Efficient.Equals(overlay, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Dictionary<string, (string Name, string? Advice)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng"] = ("Windows Security", "It is probably scanning. Leave the laptop on for an hour and check again. Do not turn it off."),
        ["TiWorker"] = ("Windows Update", "Windows is installing updates. Let it finish, restart, and check again."),
        ["TrustedInstaller"] = ("Windows Update", "Windows is installing updates. Let it finish, restart, and check again."),
        ["SearchIndexer"] = ("Windows Search", "It is making a list of your files. It ends by itself, often within a few hours."),
        ["svchost"] = ("Windows services", "Windows is doing its own work, often updates. Let it finish, restart, and check again."),
        ["System"] = ("Windows itself", "Drivers run under this name. If it stays high, update the drivers from the laptop maker."),
        ["CompatTelRunner"] = ("Windows compatibility check", "It ends by itself within an hour."),
        ["Memory Compression"] = ("Memory compression", "Windows is short of memory. Close large programs."),
        ["dwm"] = ("Windows desktop", null), ["explorer"] = ("File Explorer", null), ["msedge"] = ("Microsoft Edge", null), ["msedgewebview2"] = ("Web parts of other apps", null), ["chrome"] = ("Google Chrome", null), ["firefox"] = ("Firefox", null), ["Code"] = ("Visual Studio Code", null)
    };
    public static string Friendly(string process) => Known.TryGetValue(process, out var k) ? k.Name : process;
    private static string? Advice(string name) => Known.Values.FirstOrDefault(k => k.Name == name).Advice;
}
