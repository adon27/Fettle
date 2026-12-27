using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fettle.Core;

/// <param name="Errors">Data errors of an NVMe drive, or unreadable areas of a SATA drive. Null when it could not be read.</param>
public sealed record DriveRecord(string Name, double SizeGb, int? UsedPercent, long? Errors, long? Reallocated, long? Hours);
public sealed record PastFinding(string Id, Severity Severity, string Title);

/// <summary>One day on this laptop. Holds no serial number.</summary>
public sealed record DayRecord(DateTime Time, Verdict Verdict, double? BatteryPercent, int? Cycles, double? PeakCpuC, double? PeakZoneC,
    IReadOnlyList<DriveRecord> Drives, IReadOnlyList<PastFinding> Findings, IReadOnlyList<TestResult> Tests)
{
    public static DayRecord From(Snapshot s, Assessment a, IReadOnlyList<LiveSample> live, IReadOnlyList<TestResult> tests, DateTime now) => new(now, a.Verdict,
        s.Battery?.CapacityPercent is { } p ? Math.Round(p, 1) : null, s.Battery?.Cycles, live.Max(x => x.CpuTempC), live.Max(x => x.ZoneTempC), Of(s),
        [.. a.Issues.Select(i => new PastFinding(i.Id, i.Severity, i.Title))], tests);

    internal static IReadOnlyList<DriveRecord> Of(Snapshot s) => [.. s.Drives.Select(d => new DriveRecord(d.Name, Math.Round(d.SizeGb), d.Nvme?.UsedPercent ?? d.Sata?.UsedPercent,
        d.Nvme?.MediaErrors ?? (d.Sata is { } x && (x.Pending ?? x.Uncorrectable) is not null ? (x.Pending ?? 0) + (x.Uncorrectable ?? 0) : null), d.Sata?.Reallocated, d.Nvme?.PowerOnHours ?? d.Sata?.PowerOnHours))];

    /// <summary>Joins two checks from the same day. The later one wins, but a reading only the earlier one had is kept.</summary>
    public DayRecord After(DayRecord earlier)
    {
        static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);
        var drives = Drives.Select(d => earlier.Drive(d) is { } e ? d with { UsedPercent = d.UsedPercent ?? e.UsedPercent, Errors = d.Errors ?? e.Errors, Reallocated = d.Reallocated ?? e.Reallocated, Hours = d.Hours ?? e.Hours } : d).ToList();
        drives.AddRange(earlier.Drives.Where(e => !Drives.Any(d => d.Name == e.Name && d.SizeGb == e.SizeGb)));
        return this with
        {
            BatteryPercent = BatteryPercent ?? earlier.BatteryPercent, Cycles = Cycles ?? earlier.Cycles, PeakCpuC = Max(PeakCpuC, earlier.PeakCpuC), PeakZoneC = Max(PeakZoneC, earlier.PeakZoneC),
            Drives = drives, Tests = [.. Tests, .. earlier.Tests.Where(e => !Tests.Any(t => t.Id == e.Id))]
        };
    }

    /// <summary>The same drive on this day. Two identical drives cannot be told apart, so they are never compared.</summary>
    public DriveRecord? Drive(DriveRecord d) => Drives.Where(x => x.Name == d.Name && x.SizeGb == d.SizeGb).ToList() is [var one] ? one : null;
}

/// <summary>One line of JSON per day, only on this computer.</summary>
public sealed class HistoryStore
{
    public const int KeepDays = 730;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    private readonly string _path;
    private readonly object _gate = new();
    private List<DayRecord> _days;

    public HistoryStore(string folder) { _path = Path.Combine(folder, "history.jsonl"); _days = Load(); }

    public IReadOnlyList<DayRecord> All { get { lock (_gate) return [.. _days]; } }
    public IReadOnlyList<DayRecord> Before(DateTime now) { lock (_gate) return [.. _days.Where(d => d.Time.Date < now.Date)]; }
    /// <summary>The latest result of each test, so a restart does not forget them.</summary>
    public IReadOnlyList<TestResult> LatestTests() { lock (_gate) return [.. _days.SelectMany(d => d.Tests).GroupBy(t => t.Id).Select(g => g.MaxBy(t => t.FinishedAt)!)]; }

    private List<DayRecord> Load()
    {
        if (!File.Exists(_path)) return [];
        var days = new List<DayRecord>(); var damaged = false;
        foreach (var line in File.ReadAllLines(_path).Where(l => l.Length > 0))
            try { if (JsonSerializer.Deserialize<DayRecord>(line, Json) is { Drives: not null, Findings: not null, Tests: not null } d) days.Add(d); else damaged = true; } catch (JsonException) { damaged = true; }
        // The next save rewrites the file, so keep the original when part of it could not be read.
        if (damaged) File.Copy(_path, _path + ".damaged", true);
        return [.. days.OrderBy(d => d.Time)];
    }

    public void Put(DayRecord day)
    {
        lock (_gate)
        {
            // Another window may have saved since: read again, so nothing it wrote is lost.
            _days = Load();
            var today = _days.FirstOrDefault(d => d.Time.Date == day.Time.Date);
            if (today is not null) { _days.Remove(today); day = day.After(today); }
            _days = [.. _days.Append(day).OrderBy(d => d.Time).TakeLast(KeepDays)];
            Files.Replace(_path, string.Concat(_days.Select(d => JsonSerializer.Serialize(d, Json) + "\n")));
        }
    }

    public void Clear() { lock (_gate) { _days = []; File.Delete(_path); File.Delete(_path + ".damaged"); } }
}

public static class Files
{
    /// <summary>Writes beside the file and swaps, so a crash or power cut never leaves half a file.</summary>
    public static void Replace(string path, string text)
    {
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // A folder that points elsewhere could make an administrator's Fettle write into a protected place.
        if (folder.LinkTarget is not null) throw new IOException("Fettle's folder is a link to another place, so nothing was saved.");
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }
}

/// <param name="Worse">True when the change is for the worse, false when it is normal use.</param>
public sealed record Change(string What, string Unit, double Before, DateTime Since, double Now, bool Worse);

/// <summary>Compares today with earlier days. Pure, like the issue engine.</summary>
public static class Trends
{
    public const double BatteryDrop = 5;
    public const int BatteryDays = 90, BatteryMinDays = 7, ErrorDays = 30;
    private static string D(DateTime t) => t.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    private static string N(double v) => v.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Each value against the oldest day that has it. Only what changed is returned.</summary>
    public static IReadOnlyList<Change> Compare(Snapshot s, IReadOnlyList<DayRecord> past)
    {
        var list = new List<Change>();
        void Add(string what, string unit, double? now, Func<DayRecord, double?> then, Func<double, double, bool> worse, double least = 1)
        {
            if (now is { } n && past.FirstOrDefault(p => then(p) is not null) is { } first && then(first) is { } b && Math.Abs(n - b) >= least) list.Add(new(what, unit, b, first.Time, n, worse(b, n)));
        }
        Add("Battery charge compared with new", "%", s.Battery?.CapacityPercent, p => p.BatteryPercent, (b, n) => n < b);
        Add("Battery cycles", "", s.Battery?.Cycles, p => p.Cycles, (_, _) => false);
        foreach (var d in Single(DayRecord.Of(s)))
        {
            Add($"{d.Name}, rated life used", "%", d.UsedPercent, p => p.Drive(d)?.UsedPercent, (b, n) => n > b);
            Add($"{d.Name}, data errors", "", d.Errors, p => p.Drive(d)?.Errors, (b, n) => n > b);
            Add($"{d.Name}, areas replaced", "", d.Reallocated, p => p.Drive(d)?.Reallocated, (b, n) => n > b);
            Add($"{d.Name}, hours powered on", "", d.Hours, p => p.Drive(d)?.Hours, (_, _) => false);
        }
        return list;
    }

    private static IEnumerable<DriveRecord> Single(IReadOnlyList<DriveRecord> all) => all.Where(d => all.Count(x => x.Name == d.Name && x.SizeGb == d.SizeGb) == 1);

    public static IEnumerable<Issue> Issues(Snapshot s, IReadOnlyList<DayRecord> past)
    {
        double Age(DayRecord p) => (s.TakenAt.Date - p.Time.Date).TotalDays;
        if (s.Battery?.CapacityPercent is { } now && past.FirstOrDefault(p => p.BatteryPercent is not null && Age(p) is >= BatteryMinDays and <= BatteryDays) is { BatteryPercent: { } was } then && was - now >= BatteryDrop)
            yield return new("trend-battery", Severity.Watch, "battery", "The battery is wearing quickly", $"{N(was)}% of its original charge on {D(then.Time)}, {N(now)}% now.",
                $"Watch when it loses {N(BatteryDrop)} points or more within {BatteryDays} days.", "Avoid heat and leaving it at 100% for days. If it keeps falling, plan a replacement.");
        foreach (var d in Single(DayRecord.Of(s)))
        {
            var recent = past.Where(p => Age(p) is > 0 and <= ErrorDays).Select(p => (p.Time, Old: p.Drive(d))).Where(p => p.Old is not null).ToList();
            foreach (var (kind, value, get) in new (string, long?, Func<DriveRecord, long?>)[] { ("data errors", d.Errors, x => x.Errors), ("replaced areas", d.Reallocated, x => x.Reallocated) })
                if (value is { } v && recent.Where(p => get(p.Old!) is not null).OrderBy(p => get(p.Old!)).ThenByDescending(p => p.Time).FirstOrDefault() is { Old: { } low } from && v > get(low))
                    yield return new($"trend-{d.Name}-{kind}", Severity.Watch, "storage", $"{d.Name} is getting worse", $"{N(get(low)!.Value)} {kind} on {D(from.Time)}, {N(v)} now.",
                        $"Watch when the count rises within {ErrorDays} days.", "Back up this drive now. If the count rises again, replace it.");
        }
    }
}

public sealed class Settings
{
    public bool Watch { get; set; }
    public Dictionary<string, Known> Alerted { get; set; } = [];
    /// <param name="Gone">When it was first noticed to be gone, or null while it is there.</param>
    public sealed record Known(Severity Severity, DateTime? Gone = null);

    private string _path = "";
    public static Settings Load(string folder)
    {
        var path = Path.Combine(folder, "settings.json"); Settings? s = null;
        try { if (File.Exists(path)) s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)); } catch (JsonException) { } // unreadable settings fall back to the defaults, which are all off
        s ??= new(); s.Alerted ??= []; s._path = path; return s;
    }
    public void Save() => Files.Replace(_path, JsonSerializer.Serialize(this));
}

/// <summary>Decides what deserves a notification: only problems that are new, or worse than when they were last seen.</summary>
public static class Alerts
{
    public static readonly TimeSpan Forget = TimeSpan.FromHours(24);

    /// <param name="quiet">The findings are on screen, so remember them without notifying.</param>
    public static IReadOnlyList<Issue> Check(Dictionary<string, Settings.Known> known, Assessment a, DateTime now, bool quiet, out bool changed)
    {
        changed = false;
        var present = a.Issues.Where(i => i.Severity >= Severity.Watch && !i.Id.StartsWith("test-", StringComparison.Ordinal)).ToList();
        // A problem that comes and goes stays known for a day after it was seen to be gone, so it cannot nag.
        // Time while Fettle was not running does not count: a known problem is still known after a holiday.
        foreach (var (id, k) in known.Where(k => !present.Any(i => i.Id == k.Key)).ToList())
            if (k.Gone is null) { known[id] = k with { Gone = now }; changed = true; }
            else if (now - k.Gone > Forget) { known.Remove(id); changed = true; }
        var fresh = new List<Issue>();
        foreach (var i in present)
        {
            var seen = known.GetValueOrDefault(i.Id);
            if (seen is null || i.Severity > seen.Severity) { if (!quiet) fresh.Add(i); }
            else if (seen.Gone is null) continue;
            known[i.Id] = new(seen is not null && seen.Severity > i.Severity ? seen.Severity : i.Severity);
            changed = true;
        }
        return fresh;
    }
}
