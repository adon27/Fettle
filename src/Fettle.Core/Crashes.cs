using System.Diagnostics.Eventing.Reader;
using System.Globalization;

namespace Fettle.Core;

/// <summary>A time Windows itself stopped, with its stop code.</summary>
public sealed record Crash(DateTime Time, uint Code);
/// <summary>A program that crashed or stopped answering, and how often.</summary>
public sealed record AppFailure(string Program, int Count, DateTime Last);

/// <summary>Reads what Windows recorded about crashes, and says what each stop code usually points to.</summary>
public static class Crashes
{
    public const int AppLimit = 3;
    private sealed record Meaning(string Part, string Cause, string Next, params uint[] Codes);
    private static readonly Meaning[] Meanings =
    [
        new("cpu", "The processor or another part reported an error it could not correct. This usually is hardware, heat or firmware.", "Update the firmware from the laptop maker, clear the vents, then run the processor test. If it happens again, have the laptop checked.", 0x124, 0x9C, 0x101),
        new("memory", "Windows found its memory damaged. Faulty memory does this, and so can a bad driver.", "Run the memory test here, then Windows Memory Diagnostic overnight. If both pass, update your drivers.", 0x1A, 0x4E, 0x50, 0x12B, 0x19, 0xC2),
        new("storage", "Windows could not read something it needed from the drive.", "Back up your files now. Then run the drive test and look at the drive's condition.", 0x7A, 0x77, 0x24, 0x7B),
        new("gpu", "The graphics chip or its driver stopped answering.", "Install the graphics driver from the laptop maker, then run the graphics test.", 0x116, 0x117, 0x119, 0x113, 0xEA),
        new("devices", "A driver did not finish when the laptop went to sleep or woke up.", "Update the drivers from the laptop maker, Wi-Fi and graphics first.", 0x9F, 0xA0),
        new("devices", "A driver or a drive took too long to answer.", "Update the drivers and the drive's firmware from the laptop maker.", 0x133),
        new("devices", "A driver made a mistake.", "Undo the last driver or program you added before it began. Otherwise update the drivers from the laptop maker.", 0x0A, 0xD1, 0x3B, 0x7E, 0x1E, 0x139, 0xC4, 0xC9, 0x18, 0xBE, 0xFC),
        new("windows", "A part of Windows that must always run was stopped. Damaged system files or a failing drive can do this.", "Run the drive test. If it passes, repair Windows with \"sfc /scannow\" in a terminal opened as administrator.", 0xEF, 0xF4, 0xC000021A)
    ];
    private static readonly Meaning Unknown = new("windows", "This stop code has no single usual cause.", "Search Microsoft's documentation for the stop code, and update your drivers.");
    private static Meaning Explain(uint code) => Meanings.FirstOrDefault(m => m.Codes.Contains(code)) ?? Unknown;

    /// <summary>Windows may write one crash down twice, so records a few minutes apart with the same code count once.</summary>
    public static IReadOnlyList<Crash> Merge(IEnumerable<Crash> records)
    {
        var kept = new List<Crash>();
        foreach (var c in records.OrderBy(c => c.Time)) if (!kept.Any(k => k.Code == c.Code && (c.Time - k.Time).Duration() < TimeSpan.FromMinutes(10))) kept.Add(c);
        return kept;
    }

    public static IEnumerable<Issue> Issues(EventSummary e)
    {
        static string Day(DateTime t) => t.ToString("d MMM", CultureInfo.InvariantCulture);
        static string Times(int n) => n == 1 ? "once" : $"{n} times";
        foreach (var g in (e.Crashes ?? []).GroupBy(c => Explain(c.Code)))
        {
            var codes = string.Join(", ", g.Select(c => $"0x{c.Code:X}").Distinct());
            yield return new($"crash-{g.Key.Part}-{g.Key.Codes.FirstOrDefault():x}", g.Count() >= 3 ? Severity.Fail : Severity.Watch, g.Key.Part, $"Windows crashed {Times(g.Count())}",
                $"{g.Key.Cause} Stop code {codes}, latest {Day(g.Max(c => c.Time))}.", "Any crash of Windows in 30 days is watch. Three with the same kind of cause are a fail.", g.Key.Next);
        }
        if (e.GraphicsResets > 0)
            yield return new("graphics-reset", Severity.Watch, "gpu", "The graphics driver stopped and restarted", $"{e.GraphicsResets} in the last 30 days.", "Any graphics reset in 30 days is watch.", "Install the graphics driver from the laptop maker, then run the graphics test.");
        foreach (var a in (e.Programs ?? []).Where(a => a.Count >= AppLimit).OrderByDescending(a => a.Count).Take(3))
            yield return new($"app-{a.Program}", Severity.Watch, "programs", $"{a.Program} keeps failing", $"It crashed or stopped answering {Times(a.Count)} in the last 30 days, latest {Day(a.Last)}.",
                $"Watch from {AppLimit} failures of one program in 30 days.", "Update or reinstall this program. If many different programs fail, run the memory test.");
    }

    /// <summary>Unexpected stops without a stop code: the power went, or everything froze.</summary>
    internal static (IReadOnlyList<Crash> Crashes, int Sudden, int GraphicsResets, IReadOnlyList<AppFailure> Programs) Read()
    {
        var stops = Find("System", "Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41", r => Convert.ToUInt32(r.Properties[0].Value, CultureInfo.InvariantCulture));
        var blue = Find("System", "Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001", r => Code(r.Properties[0].Value?.ToString()));
        var programs = Find("Application", "(Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)", r => r.Properties[0].Value?.ToString() ?? "");
        return (Merge([.. stops.Where(s => s.Value != 0).Select(s => new Crash(s.Time, s.Value)), .. blue.Where(s => s.Value != 0).Select(s => new Crash(s.Time, s.Value))]),
            stops.Count(s => s.Value == 0), Find("System", "Provider[@Name='Display'] and EventID=4101", _ => 0).Count,
            [.. programs.Where(p => p.Value.Length > 0).GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase).Select(g => new AppFailure(g.Key, g.Count(), g.Max(x => x.Time)))]);
    }

    /// <summary>"0x0000009f (0x..., 0x...)" is stop code 0x9F.</summary>
    public static uint Code(string? text) => text?.Split(' ')[0] is { Length: > 2 } t && t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(t.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static List<(DateTime Time, T Value)> Find<T>(string log, string filter, Func<EventRecord, T> read)
    {
        using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, $"*[System[({filter}) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]") { ReverseDirection = true });
        var found = new List<(DateTime, T)>();
        while (found.Count < 500 && reader.ReadEvent() is { } record)
            using (record) if (record.TimeCreated is { } t && (typeof(T) == typeof(int) || record.Properties.Count > 0)) found.Add((t, read(record)));
        return found;
    }
}
