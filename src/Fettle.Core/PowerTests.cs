using System.Runtime.InteropServices;
using System.Text.Json;

namespace Fettle.Core;

/// <param name="Watts">Power into the battery when positive, out of it when negative. Null when the battery does not say.</param>
public sealed record PowerReading(DateTime Time, bool OnAc, double? Percent, double? Wh, double? FullWh, double? Watts);

/// <summary>Asks Windows for the state of the battery. Needs no administrator rights.</summary>
public static partial class PowerReader
{
    [LibraryImport("powrprof.dll")]
    private static unsafe partial int CallNtPowerInformation(int level, void* input, int inputSize, void* output, int outputSize);
    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct State
    {
        public byte AcOnLine, BatteryPresent, Charging, Discharging;
        public fixed byte Spare[4];
        public uint MaxCapacity, RemainingCapacity;
        public int Rate;
        public uint EstimatedTime, Alert1, Alert2;
    }

    /// <returns>Null when there is no battery.</returns>
    public static unsafe PowerReading? Read()
    {
        State s;
        return CallNtPowerInformation(5, null, 0, &s, sizeof(State)) != 0 || s.BatteryPresent == 0 ? null
            : From(DateTime.Now, s.AcOnLine != 0, s.Charging != 0 || s.Discharging != 0, s.MaxCapacity, s.RemainingCapacity, s.Rate);
    }

    internal static PowerReading From(DateTime time, bool ac, bool flowing, uint max, uint left, int rate)
    {
        // Some batteries report only a percentage: their "capacity" is then a small number and not mWh.
        var known = max is > 1000 and < 1_000_000 && left <= max * 1.2;
        return new(time, ac, max > 0 && left != uint.MaxValue ? Math.Min(100, 100d * left / max) : null, known ? left / 1000d : null, known ? max / 1000d : null,
            !known || rate is int.MinValue or -1 || Math.Abs((long)rate) > 300_000 ? null : flowing ? rate / 1000d : 0);
    }

    /// <summary>Keeps this laptop and its screen awake until disposed. Must end on the thread that began it.</summary>
    public static IDisposable StayAwake() { SetThreadExecutionState(0x80000003); return new Awake(); }
    private sealed class Awake : IDisposable { public void Dispose() => SetThreadExecutionState(0x80000000); }
}

/// <summary>Charger and battery tests. Reading, waiting and load come from outside, so the rules can be tested without a battery.</summary>
public static class PowerTests
{
    public const double Floor = 10, SuddenDrop = 5, TooWeakW = 2, LowCharge = 40, NearlyFull = 80;
    public static readonly TimeSpan Quick = TimeSpan.FromMinutes(10), Least = TimeSpan.FromMinutes(5), Idle = TimeSpan.FromSeconds(15), Load = TimeSpan.FromSeconds(45), Asleep = TimeSpan.FromMinutes(1), Unplug = TimeSpan.FromMinutes(3);
    private const string NoBattery = "Windows does not report a battery.";

    /// <param name="wait">Pauses between readings, and returns true when the test should stop.</param>
    /// <param name="load">Starts full processor load, and ends it when disposed.</param>
    public static TestResult Charger(Func<PowerReading?> read, Func<bool> wait, Func<IDisposable> load, Action<double, string> status)
    {
        var first = read() ?? throw new InvalidOperationException(NoBattery);
        if (!first.OnAc) throw new InvalidOperationException("Connect the charger first, then start this test.");
        var idle = Collect(Idle, 0); List<PowerReading> busy;
        using (load()) busy = Collect(Load, Idle / (Idle + Load));
        return JudgeCharger(idle, busy);

        List<PowerReading> Collect(TimeSpan time, double from)
        {
            var list = new List<PowerReading>(); DateTime? began = null;
            while (true)
            {
                if (read() is not { } r) throw new InvalidOperationException(NoBattery);
                list.Add(r); began ??= r.Time;
                if (r.Time - began >= time) return list;
                status(from + (r.Time - began.Value) / (Idle + Load), from == 0 ? "Checking the charger with the laptop at rest. Leave it connected." : "Checking the charger under full load. Leave it connected.");
                if (wait()) throw new OperationCanceledException();
            }
        }
    }

    public static TestResult JudgeCharger(IReadOnlyList<PowerReading> idle, IReadOnlyList<PowerReading> busy)
    {
        List<PowerReading> all = [.. idle, .. busy];
        var drops = all.Zip(all.Skip(1)).Count(p => p.First.OnAc && !p.Second.OnAc);
        var percent = all[^1].Percent; var full = all[^1].FullWh;
        var best = all.Max(r => r.Watts);
        // The first seconds under load are left out: the battery reports a few seconds late.
        var settled = busy.Where(r => r.Watts is not null && r.Time - busy[0].Time > TimeSpan.FromSeconds(10)).Select(r => r.Watts!.Value).Order().ToList();
        double? held = settled.Count > 0 ? settled[settled.Count / 2] : null;
        TestResult Say(string outcome, string text) => new("charger", "Charger", outcome, text, DateTime.Now);

        if (drops > 0) return Say("fail", $"The charger dropped out {(drops == 1 ? "once" : $"{drops} times")} during the test. If nobody touched the plug, try another charger, then have the socket checked.");
        if (held <= -TooWeakW) return Say("watch", $"Under full load the battery had to add {-held:N0} W, so the charger could not keep up. Check that it is the one made for this laptop.");
        var level = percent is { } p ? $" at {p:N0}%" : "";
        var steady = held is null ? "The charger stayed connected. The battery does not report power, so its strength could not be checked." : "The charger stayed connected and carried full load without help from the battery.";
        if (best is > 0.5)
            return percent < NearlyFull && full is { } f && best < f * 0.15 ? Say("watch", $"{steady} But the battery charged slowly: {best:N1} W at most{level}.") : Say("pass", $"{steady} The battery charged at up to {best:N0} W{level}.");
        if (best is null) return Say(held is null ? "watch" : "pass", steady);
        return percent < LowCharge ? Say("watch", $"{steady} But the battery did not charge{level}. Look for a charge limit in the maker's settings. If there is none, the battery or charger needs checking.")
            : Say("pass", $"{steady} The battery was not charging{level}, " + (percent >= 95 ? "because it is full." : "which is normal with a charge limit, so charging itself was not checked."));
    }

    /// <param name="full">True to run down to <see cref="Floor"/>, false for ten minutes.</param>
    public static TestResult RunDown(bool full, Func<PowerReading?> read, Func<bool> wait, Action<double, string> status, Action<PowerReading>? each = null)
    {
        var r = read() ?? throw new InvalidOperationException(NoBattery);
        if (r.Percent is not { } now) throw new InvalidOperationException("The battery does not report its charge.");
        if (now < Floor + 10) throw new InvalidOperationException($"Charge the battery to at least {Floor + 10:N0}% first.");
        for (var asked = r.Time; r.OnAc; r = read() ?? throw new InvalidOperationException(NoBattery))
        {
            if (r.Time - asked > Unplug) throw new InvalidOperationException("The charger was still connected after 3 minutes, so the test did not start.");
            status(0, "Unplug the charger now. The test starts by itself.");
            if (wait()) throw new OperationCanceledException();
        }

        List<PowerReading> list = [r]; string? early = null;
        while (true)
        {
            each?.Invoke(r);
            var time = r.Time - list[0].Time;
            if (full ? r.Percent <= Floor : time >= Quick) break;
            status(full ? Math.Clamp((list[0].Percent!.Value - (r.Percent ?? 100)) / (list[0].Percent!.Value - Floor), 0, 1) : time / Quick,
                $"{Long(time)} on battery, {r.Percent:N0}% left" + (r.Watts < 0 ? $", using {-r.Watts:N1} W" : "") + ". Use the laptop as usual, and keep the charger out.");
            var stopped = wait();
            if (!stopped)
            {
                r = read() ?? throw new InvalidOperationException(NoBattery);
                if (r.OnAc) early = "the charger was connected";
                else if (r.Time - list[^1].Time > Asleep) early = "the laptop slept";
                else { list.Add(r); continue; }
            }
            if (list[^1].Time - list[0].Time >= Least) { early ??= "you stopped it"; break; }
            if (stopped) throw new OperationCanceledException();
            throw new InvalidOperationException($"The test ended because {early}. It needs at least {Least.TotalMinutes:N0} minutes on battery.");
        }
        return JudgeRunDown(full, list, early);
    }

    public static TestResult JudgeRunDown(bool full, IReadOnlyList<PowerReading> list, string? early)
    {
        PowerReading a = list[0], b = list[^1]; var time = b.Time - a.Time;
        // Power as the battery reports it, added up over time. Checked against the fall of its own gauge below.
        double? drawn = list.All(r => r.Watts is not null) ? list.Zip(list.Skip(1)).Sum(p => -(p.First.Watts!.Value + p.Second.Watts!.Value) / 2 * (p.Second.Time - p.First.Time).TotalHours) : null;
        var fell = a.Wh - b.Wh;
        var used = fell is > 0.3 ? fell : drawn is > 0 ? drawn : null;
        var watts = used / time.TotalHours;
        double drop = 0, at = 0;
        foreach (var (x, y) in list.Zip(list.Skip(1))) if (x.Percent - y.Percent is { } d && d > drop) (drop, at) = (d, x.Percent!.Value);

        var text = $"From {a.Percent:N0}% to {b.Percent:N0}% in {Long(time)}." + (watts is > 0 ? $" The laptop used {watts:N1} W on average." : "")
            + (watts is > 0 && b.FullWh is { } f ? $" At that rate a full charge lasts about {Long(TimeSpan.FromHours(f / watts.Value))}." : "") + (early is null ? "" : $" Ended early because {early}.");
        var outcome = "pass";
        if (drop >= SuddenDrop) { outcome = drop >= 2 * SuddenDrop ? "fail" : "watch"; text += $" The charge fell {drop:N0} points at once at {at:N0}%, which is a sign of a weak cell."; }
        else if (fell is { } g && drawn is > 0 && a.FullWh is { } whole && g > whole * 0.2 && g > drawn * 1.25) { outcome = "watch"; text += $" The gauge lost {g:N1} Wh but only {drawn:N1} Wh reached the laptop, so the battery holds less than it reports."; }
        return new(full ? "rundown" : "battery", full ? "Full battery run-down" : "Battery on its own", outcome, text, DateTime.Now);
    }

    private static string Long(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return $"{t.TotalSeconds:N0} s";
        var minutes = (int)Math.Round(t.TotalMinutes);
        return minutes < 100 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min";
    }
}

/// <summary>Remembers how far a battery test got, so a laptop that dies in the middle leaves a result behind.</summary>
public sealed class RunMarker(string folder)
{
    private sealed record Mark(string Id, double Percent, DateTime Time);
    private readonly string _path = Path.Combine(folder, "battery-test.json");

    public void Put(string id, PowerReading r) { if (r.Percent is { } p) Files.Replace(_path, JsonSerializer.Serialize(new Mark(id, p, r.Time))); }
    public void Clear() => File.Delete(_path);

    /// <param name="booted">When Windows started. A marker from before that means the laptop went off during the test.</param>
    public TestResult? Take(DateTime booted)
    {
        if (!File.Exists(_path)) return null;
        Mark? m; try { m = JsonSerializer.Deserialize<Mark>(File.ReadAllText(_path)); } catch (JsonException) { m = null; }
        Clear();
        return m is null || booted <= m.Time ? null : new(m.Id, m.Id == "rundown" ? "Full battery run-down" : "Battery on its own", "fail",
            $"The laptop went off during the test, with {m.Percent:N0}% showing. Unless you turned it off yourself, the battery can no longer be trusted.", DateTime.Now);
    }
}
