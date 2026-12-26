using System.Globalization;

namespace Fettle.Core;

/// <summary>Turns readings into issues. Pure: the same input always gives the same findings, and each names its rule.</summary>
public static class IssueEngine
{
    public const double BatteryWatch = 80, BatteryFail = 50;
    public const int DriveWearWatch = 80, DriveWearFail = 100, DriveHotC = 70;
    public const double VolumeWatch = 10, VolumeFail = 3;
    public const double CpuHotC = 95, ZoneHotC = 90, MemoryPressure = 90;
    /// <summary>Heat and memory pressure need this many samples (2 s apart), so a short spike is not a finding.</summary>
    public const int SustainedSamples = 15;

    /// <summary>How long the samples really cover: they come every 2 seconds in the window and less often in the background.</summary>
    private static string Span(IReadOnlyList<LiveSample> h) => Math.Max((SustainedSamples - 1) * 2, (h[^1].Time - h[0].Time).TotalSeconds) is var s && s < 60 ? $"{F(s)} seconds" : $"{F(s / 60)} minutes";

    private static string F(double v, int decimals = 0) => v.ToString("N" + decimals, CultureInfo.InvariantCulture);

    public static Assessment Assess(Snapshot s, IReadOnlyList<LiveSample> history, IReadOnlyList<TestResult>? tests = null, IReadOnlyList<DayRecord>? past = null)
    {
        var issues = new List<Issue>();
        var skipped = new List<Unchecked>();
        Battery(s, issues, skipped);
        Drives(s, issues, skipped);
        Volumes(s, issues);
        Memory(s, history, issues);
        Heat(s, history, issues, skipped);
        Events(s, issues, skipped);
        foreach (var d in s.ProblemDevices)
            issues.Add(new($"device-{d.Name}-{d.Code}", Severity.Watch, "devices", $"{d.Name} has a driver problem",
                $"Windows reports device error code {d.Code}.", "Any device with an error code is worth a look.",
                "Open Device Manager, find this device and reinstall its driver from the laptop maker."));
        if (s.System.SecureBoot == false)
            issues.Add(new("secure-boot", Severity.Info, "firmware", "Secure Boot is off", "The firmware reports Secure Boot as disabled.",
                "Noted whenever it is off. It is a security setting, not a fault.",
                "Turn it on in the firmware settings unless you disabled it on purpose, for example for another operating system."));
        foreach (var t in tests ?? [])
            if (t.Outcome is "fail" or "watch")
                issues.Add(new("test-" + t.Id, t.Outcome == "fail" ? Severity.Fail : Severity.Watch, t.Id,
                    $"{t.Name} test: {(t.Outcome == "fail" ? "failed" : "needs a look")}", t.Summary,
                    "The latest result of a test you ran.", "Run the test again. If the result repeats, have this part checked."));

        if (past is not null) issues.AddRange(Trends.Issues(s, past));
        foreach (var e in s.ReadErrors) skipped.Add(new("windows", e, "Windows did not return this information."));
        var sorted = issues.OrderByDescending(i => i.Severity).ToList();
        var verdict = sorted.Any(i => i.Severity == Severity.Fail) ? Verdict.Fail
            : sorted.Any(i => i.Severity == Severity.Watch) ? Verdict.Watch : Verdict.Healthy;
        return new(verdict, sorted, skipped);
    }

    private static void Battery(Snapshot s, List<Issue> issues, List<Unchecked> skipped)
    {
        if (s.Battery is null)
        {
            if (s.System.IsLaptop) skipped.Add(new("battery", "Battery condition", "No battery was reported."));
            return;
        }
        if (s.Battery.CapacityPercent is not { } pct)
        {
            skipped.Add(new("battery", "Battery wear", "The battery does not report its design capacity."));
            return;
        }
        if (pct >= BatteryWatch) return;
        var cycles = s.Battery.Cycles is { } c ? $" after {c} charge cycles" : "";
        var failed = pct < BatteryFail;
        issues.Add(new("battery-wear", failed ? Severity.Fail : Severity.Watch, "battery",
            $"Battery holds {F(pct)}% of its original charge",
            $"{F(s.Battery.FullWh, 1)} Wh now, {F(s.Battery.DesignWh, 1)} Wh when new{cycles}.",
            $"Watch below {F(BatteryWatch)}%, fail below {F(BatteryFail)}%.",
            failed ? "Replace the battery." : "Usable, with shorter time away from the charger. Plan a replacement if that bothers you."));
    }

    private static void Drives(Snapshot s, List<Issue> issues, List<Unchecked> skipped)
    {
        foreach (var d in s.Drives)
        {
            var id = "drive-" + d.Number;
            void Add(string kind, Severity sev, string title, string evidence, string rule, string next) =>
                issues.Add(new($"{id}-{kind}", sev, id, title, evidence, rule, next));

            if (d.Health is "Unhealthy" or "Warning")
                Add("status", d.Health == "Unhealthy" ? Severity.Fail : Severity.Watch, $"{d.Name} reports a problem",
                    $"Windows lists this drive as {d.Health.ToLowerInvariant()}.", "Windows' own drive status: warning is watch, unhealthy is fail.",
                    "Back up this drive now, then replace it.");
            if (d.Sata is { } a) { Sata(d.Name, a, Add); continue; }
            if (d.Nvme is not { } n)
            {
                var admin = d.Bus is "SATA" or "USB" && !s.Elevated;
                skipped.Add(new(id, $"Wear and error counts for {d.Name}", admin ? "Windows only allows this with administrator rights."
                    : d.Bus == "USB" ? "The drive or its USB adapter did not return health data." : "The drive did not return its health log.", admin ? "admin" : null));
                continue;
            }
            if (n.CriticalWarning != 0)
                Add("critical", Severity.Fail, $"{d.Name} has raised a critical warning", $"NVMe critical warning flags: 0x{n.CriticalWarning:X2}.",
                    "Any critical warning flag is a fail.", "Back up this drive now, then replace it.");
            if (n.UsedPercent >= DriveWearWatch)
                Add("wear", n.UsedPercent >= DriveWearFail ? Severity.Fail : Severity.Watch, $"{d.Name} has used {n.UsedPercent}% of its rated life",
                    $"{F(n.WrittenTb, 1)} TB written over {F(n.PowerOnHours)} hours.", $"Watch from {DriveWearWatch}%, fail from {DriveWearFail}% of rated wear.",
                    "Keep backups current and plan a replacement.");
            if (n.MediaErrors > 0)
                Add("media", Severity.Watch, $"{d.Name} has recorded data errors", $"{F(n.MediaErrors)} media or data integrity errors.",
                    "Any media error is watch.", "Back up this drive and check whether the count rises.");
            if (n.TemperatureC >= DriveHotC)
                Add("hot", Severity.Watch, $"{d.Name} is hot", $"{n.TemperatureC} °C when checked.", $"Watch from {DriveHotC} °C.",
                    "Check the laptop's vents and any drive heatsink.");
        }
    }

    private static void Sata(string name, SataHealth a, Action<string, Severity, string, string, string, string> add)
    {
        if (a.UsedPercent >= DriveWearWatch)
            add("wear", a.UsedPercent >= DriveWearFail ? Severity.Fail : Severity.Watch, $"{name} has used {a.UsedPercent}% of its rated life",
                a.PowerOnHours is { } h ? $"Powered on for {F(h)} hours." : "Reported by the drive.", $"Watch from {DriveWearWatch}%, fail from {DriveWearFail}% of rated wear.", "Keep backups current and plan a replacement.");
        if (a.Pending > 0 || a.Uncorrectable > 0)
            add("media", Severity.Watch, $"{name} has areas it cannot read", $"{F(a.Pending ?? 0)} waiting to be replaced, {F(a.Uncorrectable ?? 0)} beyond repair.",
                "Any unreadable area is watch.", "Back up this drive now and check whether the counts rise.");
        else if (a.Reallocated > 0)
            add("worn", Severity.Info, $"{name} has replaced worn areas", $"{F(a.Reallocated.Value)} areas moved to spare space.",
                "Noted whenever the count is above zero. A steady count is normal ageing.", "Check again in a month. If it rises, plan a replacement.");
        if (a.TemperatureC >= DriveHotC)
            add("hot", Severity.Watch, $"{name} is hot", $"{a.TemperatureC} °C when checked.", $"Watch from {DriveHotC} °C.", "Give the drive some air and check it again.");
    }

    private static void Volumes(Snapshot s, List<Issue> issues)
    {
        foreach (var v in s.Volumes.Where(v => v.SizeGb > 0))
        {
            var free = v.FreeGb / v.SizeGb * 100;
            if (free < VolumeWatch)
                issues.Add(new("space-" + v.Letter, free < VolumeFail ? Severity.Fail : Severity.Watch, "storage", $"{v.Letter} is nearly full",
                    $"{F(v.FreeGb, 1)} GB free of {F(v.SizeGb)} GB ({F(free, 1)}%).", $"Watch below {F(VolumeWatch)}% free, fail below {F(VolumeFail)}%.",
                    "Remove or move large files. Windows needs free space for updates and paging."));
        }
    }

    private static void Memory(Snapshot s, IReadOnlyList<LiveSample> history, List<Issue> issues)
    {
        if (s.Memory.Modules.Count == 1)
        {
            var m = s.Memory.Modules[0];
            var free = s.Memory.Slots > 1;
            issues.Add(new("memory-single", Severity.Info, "memory", "Memory runs from a single module",
                $"One {F(m.SizeGb)} GB module" + (s.Memory.Slots is { } n ? $"; the firmware reports {n} slot{(n == 1 ? "" : "s")}." : "."),
                "Noted when only one module is present. It is not a fault.",
                free ? "A second matching module can raise memory speed, mainly for integrated graphics."
                     : "No free slot is reported. See the upgrade advice before buying memory."));
        }
        if (s.Memory.TotalGb <= 0 || history.Count < SustainedSamples) return;
        var last = history.TakeLast(SustainedSamples).ToList();
        var used = last.Average(h => h.MemoryUsedGb) / s.Memory.TotalGb * 100;
        if (used >= MemoryPressure)
            issues.Add(new("memory-pressure", Severity.Watch, "memory", "Memory is nearly full",
                $"{F(used)}% in use on average over the last {Span(last)}.", $"Watch from {F(MemoryPressure)}% sustained.",
                "Close heavy programs. If this is normal use for you, add memory."));
    }

    private static void Heat(Snapshot s, IReadOnlyList<LiveSample> history, List<Issue> issues, List<Unchecked> skipped)
    {
        if (history.Count == 0) return;
        var needs = !s.SensorDriver ? "driver" : !s.Elevated ? "admin" : null;
        var why = needs switch { "driver" => "Needs the PawnIO sensor driver and administrator rights.", "admin" => "Needs administrator rights.", _ => null };
        if (history.All(h => h.CpuTempC is null))
            skipped.Add(new("cpu", "The processor's own temperature sensors", (why ?? "The sensor driver is installed, but returned no reading.")
                + (history.Any(h => h.ZoneTempC is not null) ? " The firmware's thermal zone is shown instead." : ""), needs));
        if (history.All(h => h.FanRpm is null)) skipped.Add(new("fan", "Fan speed", why ?? "This model does not report it in a way Fettle can read.", needs));

        var recent = history.TakeLast(SustainedSamples).ToList();
        if (recent.Count < SustainedSamples) return;
        var die = recent.All(h => h.CpuTempC is not null);
        if (die || recent.All(h => h.ZoneTempC is not null))
        {
            var avg = recent.Average(h => die ? h.CpuTempC!.Value : h.ZoneTempC!.Value);
            var limit = die ? CpuHotC : ZoneHotC;
            if (avg >= limit)
                issues.Add(new("heat", Severity.Watch, "cpu", "The laptop is running very hot",
                    $"{(die ? "Processor" : "Firmware thermal zone")} averaged {F(avg)} °C over {Span(recent)}.",
                    $"Watch from {F(limit)} °C sustained.", "Clear the vents and fan, and use a hard surface. If it stays hot, the thermal paste may need replacing."));
        }
        if (recent.All(h => h.Throttled))
            issues.Add(new("throttle", Severity.Watch, "cpu", "Windows is slowing the processor to cool it",
                $"Thermal limiting was active for {Span(recent)}.", "Watch when limiting is sustained.",
                "Clear the vents and fan, then run the processor test again."));
    }

    private static void Events(Snapshot s, List<Issue> issues, List<Unchecked> skipped)
    {
        if (s.Events is not { } e) { skipped.Add(new("windows", "Windows error history", "The system event log could not be read.")); return; }
        if (e.Hardware > 0)
            issues.Add(new("whea", Severity.Watch, "cpu", "Windows recorded hardware errors", $"{e.Hardware} in the last 30 days.",
                "Any hardware error (WHEA) in 30 days is watch.", "Update the firmware, then run the processor and memory tests."));
        issues.AddRange(Crashes.Issues(e));
        if (e.UnexpectedShutdowns > 0)
            issues.Add(new("power-loss", Severity.Watch, "power", "The laptop lost power or froze", $"{e.UnexpectedShutdowns} unexpected shutdowns in the last 30 days.",
                "Any unexpected shutdown in 30 days is watch.", "Check the charger and battery, and whether it happens under load or heat."));
        if (e.DriveErrors > 0)
            issues.Add(new("drive-events", Severity.Watch, "storage", "Windows recorded drive errors",
                $"{e.DriveErrors} in the last 30 days" + (e.LastDriveError is { } t ? $", latest {t.ToString("d MMM", CultureInfo.InvariantCulture)}" : "") + $". {e.LastDriveMessage}".TrimEnd(),
                "Any drive error in 30 days is watch.",
                "Windows can renumber drives, so match the date to what was plugged in. For a USB drive, try another cable or port first."));
    }
}
