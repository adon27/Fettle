using System.Globalization;
using System.Text.Json;

namespace Fettle.Core;

public enum Confidence { Unknown, Likely, Confirmed }
public enum Worth { No, Optional, Now }

/// <param name="Fits">What to buy. Null when Fettle does not know enough to say.</param>
/// <param name="Check">What the reader must check before spending money.</param>
public sealed record Advice(string Part, Worth Worth, Confidence Confidence, string Title, string Why, string? Fits, string Check, string Source, string? SourceUrl);

/// <param name="MaxGb">The most the maker lists. For models with soldered memory, the most the slot takes on top of it.</param>
public sealed record ModelMemory(int MaxGb, int Slots, string Type, int Speed, bool Soldered = false);
public sealed record ModelStorage(int Drives, string Layout, string? BesideNvme = null);
public sealed record ModelLimits(string Family, string Cpu, ModelMemory Memory, ModelStorage Storage, string Source, string Checked);

/// <summary>Says what is worth upgrading and what fits. Only maker documentation for the exact model earns "confirmed".</summary>
public static class UpgradeAdvisor
{
    private const double MemoryBusy = 80, LowSpace = 15;
    public static IReadOnlyList<ModelLimits> Models { get; } = Load();

    private static List<ModelLimits> Load()
    {
        using var stream = typeof(UpgradeAdvisor).Assembly.GetManifestResourceStream("models.json")!;
        return JsonSerializer.Deserialize<List<ModelLimits>>(stream, JsonSerializerOptions.Web)!;
    }

    /// <summary>The name must match exactly: "ThinkPad E14" and "ThinkPad E14 Gen 2" take different parts.</summary>
    public static ModelLimits? Find(Snapshot s) => Models.FirstOrDefault(m =>
        s.System.Family.Equals(m.Family, StringComparison.OrdinalIgnoreCase) && s.Cpu.Name.Contains(m.Cpu, StringComparison.OrdinalIgnoreCase));

    private static string N(double v, int d = 0) => v.ToString("N" + d, CultureInfo.InvariantCulture);

    public static IReadOnlyList<Advice> Advise(Snapshot s, IReadOnlyList<LiveSample> history)
    {
        var model = Find(s);
        return [.. new[] { Battery(s), Memory(s, history, model), Drive(s, model) }.OfType<Advice>().OrderByDescending(a => a.Worth)];
    }

    private static Advice? Battery(Snapshot s)
    {
        if (s.Battery is not { } b || b.CapacityPercent is not { } pct) return null;
        var state = $"It holds {N(pct)}% of its original charge" + (b.Cycles is { } c ? $" after {N(c)} cycles." : ".");
        if (pct >= IssueEngine.BatteryWatch)
            return new("battery", Worth.No, Confidence.Confirmed, "Keep your battery", state, null, "Nothing to buy.", "Read from the battery", null);
        var named = b.Name.Trim().Length >= 5;
        return new("battery", pct < IssueEngine.BatteryFail ? Worth.Now : Worth.Optional, named ? Confidence.Likely : Confidence.Unknown,
            pct < IssueEngine.BatteryFail ? "Replace the battery" : "A new battery would last longer",
            state + $" A new one stores about {N(b.DesignWh)} Wh; yours now stores {N(b.FullWh)} Wh.",
            named ? $"Battery reported as {b.Name.Trim()}, {N(b.DesignWh)} Wh" : null,
            "Match the part number printed on the battery itself. Makers often sell the same battery under several numbers.", "Read from the battery", null);
    }

    private static Advice Memory(Snapshot s, IReadOnlyList<LiveSample> history, ModelLimits? model)
    {
        var have = s.Memory.Modules.Sum(m => m.SizeGb);
        double? use = history.Count >= IssueEngine.SustainedSamples && s.Memory.TotalGb > 0 ? history.Average(h => h.MemoryUsedGb) / s.Memory.TotalGb * 100 : null;
        var need = use is null ? "" : $" About {N(use.Value)}% is in use now" + (use >= MemoryBusy ? ", so more would help." : ", so more would not make today's work faster.");
        var worth = use >= MemoryBusy ? Worth.Now : Worth.Optional;
        var firmware = s.Memory.MaxGb;

        if (have <= 0) return new("memory", Worth.Optional, Confidence.Unknown, "Memory limit unknown", "Windows did not report the installed modules.", null, "Check the maker's manual for this model.", "Nothing reliable", null);

        if (model?.Memory is { } m)
        {
            var maker = s.System.Maker.Length > 3 ? s.System.Maker[0] + s.System.Maker[1..].ToLowerInvariant() : s.System.Maker;
            var source = $"{maker} specifications for {model.Family}";
            if (m.Soldered)
                return new("memory", worth, Confidence.Confirmed, $"The memory slot takes up to {m.MaxGb} GB",
                    $"You have {N(have)} GB. This model has some memory fixed to the board and one slot.{need}", $"One {m.Type}-{m.Speed} SO-DIMM, up to {m.MaxGb} GB",
                    "See what is in the slot first. You may already have the largest module.", source, model.Source);
            // The two sources must not contradict each other for the answer to count as confirmed.
            var clash = firmware is { } f && f < m.MaxGb;
            var note = clash ? $" The laptop's firmware reports a lower limit, {N(firmware!.Value)} GB." : "";
            var sure = clash ? Confidence.Likely : Confidence.Confirmed;
            if (have >= m.MaxGb)
                return new("memory", Worth.No, sure, $"Keep your {N(have)} GB of memory", $"{maker} lists {m.MaxGb} GB as the most for this model" + (firmware == m.MaxGb ? ", and the laptop's firmware agrees." : ".") + note + need, null,
                    $"{maker} says the limit is what it tested and that more may work. Fettle does not recommend buying untested memory.", source, model.Source);
            var open = m.Slots - s.Memory.Modules.Count;
            return new("memory", worth, sure, $"Memory can go up to {m.MaxGb} GB", $"You have {N(have)} GB in {s.Memory.Modules.Count} of {m.Slots} slot{(m.Slots == 1 ? "" : "s")}.{note}{need}",
                open > 0 ? $"One {m.Type}-{m.Speed} SO-DIMM, up to {m.MaxGb / m.Slots} GB, beside the one you have"
                         : m.Slots == 1 ? $"One {m.Type}-{m.Speed} SO-DIMM, up to {m.MaxGb} GB, in place of the current one" : $"Two {m.Type}-{m.Speed} SO-DIMMs, up to {m.MaxGb / m.Slots} GB each, in place of the current ones",
                clash ? "The two limits disagree. Ask the maker before buying." : "Buy from a shop that accepts returns, and check the type printed on your current module.", source, model.Source);
        }

        if (s.Memory.Type?.StartsWith("LPDDR", StringComparison.Ordinal) == true)
            return new("memory", Worth.No, Confidence.Likely, "The memory probably cannot be upgraded", $"This laptop uses {s.Memory.Type}, which is almost always soldered to the board.{need}", null, "The maker's manual for this model has the final answer.", "Memory type read from the laptop", null);
        if (firmware is not { } max)
            return new("memory", Worth.Optional, Confidence.Unknown, "Memory limit unknown", $"You have {N(have)} GB. The firmware does not report a limit, and this model is not in Fettle's list yet.{need}", null, "Check the maker's manual for this model.", "Nothing reliable", null);
        return have >= max
            ? new("memory", Worth.No, Confidence.Likely, $"Keep your {N(have)} GB of memory", $"The laptop's firmware reports {N(max)} GB as its limit.{need}", null, "Firmware can be wrong. The maker's manual for this model has the final answer.", "Read from the firmware", null)
            : new("memory", worth, Confidence.Likely, $"Memory may go up to {N(max)} GB", $"You have {N(have)} GB. The limit comes from the laptop's firmware.{need}", null, "Firmware can be wrong, and some memory may be soldered. Check the maker's manual before buying.", "Read from the firmware", null);
    }

    private static Advice Drive(Snapshot s, ModelLimits? model)
    {
        var inside = s.Drives.Where(d => d.Bus is not ("USB" or "SD")).ToList();
        var layout = model is null ? "" : $" This model takes: {char.ToLowerInvariant(model.Storage.Layout[0])}{model.Storage.Layout[1..]}.";
        var sure = model is null ? Confidence.Unknown : Confidence.Confirmed;
        var source = model is null ? "Read from the drive" : $"Maker's specifications for {model.Family}";
        const string Backup = "Back up first.";
        if (inside.Count == 0) return new("drive", Worth.Optional, Confidence.Unknown, "Internal drive not recognised", "Windows did not report an internal drive.", null, "Check the maker's manual for this model.", "Nothing reliable", null);

        var bad = inside.FirstOrDefault(d => d.Health is "Unhealthy" or "Warning" || d.Nvme is { } n && (n.CriticalWarning != 0 || n.UsedPercent >= IssueEngine.DriveWearWatch));
        if (bad is not null)
            return new("drive", Worth.Now, sure, "Replace the internal drive", $"{bad.Name} is failing or near the end of its rated life.{layout}", Same(bad), Backup + " Then match the size and connector of the drive you take out.", source, model?.Source);
        if (inside.FirstOrDefault(d => d.Media == "HDD") is { } disk)
            return new("drive", Worth.Now, sure, "Replace the hard disk with an SSD", $"{disk.Name} is a spinning disk. An SSD is usually the biggest speed gain for an older laptop.{layout}", disk.Bus == "SATA" ? "SATA SSD in the same size as the disk" : null, Backup + " Check the disk's thickness and connector.", source, model?.Source);

        var system = s.Volumes.FirstOrDefault(v => v.Letter == "C:");
        var low = system is { SizeGb: > 0 } && system.FreeGb / system.SizeGb * 100 < LowSpace;
        var space = system is null ? "" : $" C: has {N(system.FreeGb)} GB free.";
        if (model is { Storage: { BesideNvme: { } second, Drives: > 1 } } && inside.Count == 1 && inside[0].Bus == "NVMe")
            return new("drive", low ? Worth.Now : Worth.Optional, sure, "There may be room for a second drive", $"Your {inside[0].Name} is healthy, so it can stay.{space}{layout}", second,
                "Open the laptop and look first. Windows cannot see an empty bay, or whether its cable and bracket are fitted.", source, model.Source);
        return low
            ? new("drive", Worth.Now, sure, "A larger drive would help", $"The drive is healthy but short of space.{space}{layout}", Same(inside[0]), Backup + " Check the size and connector of the current drive.", source, model?.Source)
            : new("drive", Worth.No, Confidence.Confirmed, inside.Count == 1 ? "Keep your internal drive" : "Keep your internal drives", $"No problem is reported.{space}", null, "Nothing to buy.", "Read from the drive", null);
    }

    private static string? Same(DriveInfo d) => d.Bus switch { "NVMe" => "M.2 NVMe SSD, same length as the current one", "SATA" => "SATA SSD, same size as the current drive", _ => null };
}
