using Fettle.Core;
using DriveInfo = Fettle.Core.DriveInfo;

public class UpgradeTests
{
    static readonly NvmeHealth Good = new(0, 40, 100, 10, 1, 9, 1500, 400, 5, 0);
    static Snapshot Snap(string family = "ThinkPad E14", string cpu = "Intel Core i7", double[]? gb = null, double? max = 16, string? type = "DDR4", double full = 45, double design = 45, string battery = "5B10W138", double free = 400, DriveInfo[]? drives = null) =>
        new(DateTime.Now, false, new("LENOVO", "20RA", family, "", true, "", "", "", null, null, true), new(cpu, 4, 8, 2300),
            new(16, null, [.. (gb ?? [16]).Select(g => new MemoryModule("S", "M", g, 2667, "A"))], type, max),
            drives ?? [new(0, "SSD", "NVMe", "SSD", 1000, "", "Healthy", Good)], [new("C:", "NTFS", 1000, free)], new(battery, design, full, 700), [], [], [], null, []);
    static List<LiveSample> Used(double gb) => [.. Enumerable.Repeat(new LiveSample(DateTime.Now, 5, 50, null, 2000, false, gb, null, null, 90, true, []), IssueEngine.SustainedSamples)];
    static Advice Get(Snapshot s, string part, double used = 6) => UpgradeAdvisor.Advise(s, Used(used)).Single(a => a.Part == part);

    [Fact] public void Every_model_entry_is_complete_and_sourced()
    {
        Assert.NotEmpty(UpgradeAdvisor.Models);
        Assert.Equal(UpgradeAdvisor.Models.Count, UpgradeAdvisor.Models.Select(m => (m.Family, m.Cpu)).Distinct().Count());
        Assert.All(UpgradeAdvisor.Models, m =>
        {
            Assert.StartsWith("https://psref.lenovo.com/", m.Source); Assert.True(DateOnly.TryParse(m.Checked, out _));
            Assert.InRange(m.Memory.MaxGb, 4, 256); Assert.InRange(m.Memory.Slots, 1, 4); Assert.InRange(m.Memory.Speed, 1600, 9600);
            Assert.InRange(m.Storage.Drives, 1, 4); Assert.Equal(m.Storage.Drives > 1, m.Storage.BesideNvme is not null); Assert.NotEmpty(m.Storage.Layout);
        });
    }

    [Theory]
    [InlineData("ThinkPad E14", "Intel", 16)] [InlineData("ThinkPad E14 Gen 2", "Intel", 32)] [InlineData("ThinkPad E14 Gen 2", "AMD Ryzen", null)]
    [InlineData("ThinkPad E14 Gen 3", "Intel", null)] [InlineData("ThinkPad", "Intel", null)]
    public void Only_the_exact_model_matches(string family, string cpu, int? max) => Assert.Equal(max, UpgradeAdvisor.Find(Snap(family, cpu))?.Memory.MaxGb);

    [Fact] public void Full_memory_is_kept_even_when_busy()
    {
        var a = Get(Snap(), "memory", used: 15);
        Assert.Equal((Worth.No, Confidence.Confirmed, (string?)null), (a.Worth, a.Confidence, a.Fits)); Assert.Contains("firmware agrees", a.Why);
    }

    [Fact] public void Single_slot_replaces_and_two_slots_add()
    {
        Assert.Equal("One DDR4-2666 SO-DIMM, up to 16 GB, in place of the current one", Get(Snap(gb: [8]), "memory").Fits);
        Assert.Equal("One DDR4-2400 SO-DIMM, up to 16 GB, beside the one you have", Get(Snap("ThinkPad T480", gb: [8], max: 32), "memory").Fits);
        Assert.StartsWith("Two DDR4-2400", Get(Snap("ThinkPad T480", gb: [8, 8], max: 32), "memory").Fits);
    }

    [Fact] public void Memory_is_worth_it_only_under_pressure()
    {
        Assert.Equal(Worth.Optional, Get(Snap(gb: [8]), "memory", used: 6).Worth); Assert.Equal(Worth.Now, Get(Snap(gb: [8]), "memory", used: 14).Worth);
    }

    [Fact] public void Conflicting_sources_are_never_confirmed()
    {
        var a = Get(Snap("ThinkPad T480", gb: [8], max: 16), "memory");
        Assert.Equal(Confidence.Likely, a.Confidence); Assert.Contains("lower limit", a.Why); Assert.Contains("disagree", a.Check);
    }

    [Fact] public void Unlisted_models_are_never_confirmed_or_told_what_memory_to_buy()
    {
        foreach (var s in new[] { Snap("Other", gb: [8], max: 32), Snap("Other", gb: [8], max: null), Snap("Other", type: "LPDDR5", gb: [8], max: 32), Snap("Other", gb: []) })
        { var a = Get(s, "memory"); Assert.NotEqual(Confidence.Confirmed, a.Confidence); Assert.Null(a.Fits); Assert.Null(a.SourceUrl); }
        Assert.Equal(Worth.No, Get(Snap("Other", type: "LPDDR5", gb: [8], max: 32), "memory").Worth);
    }

    [Fact] public void Soldered_model_asks_to_check_the_slot()
    {
        var a = Get(Snap("ThinkPad T14 Gen 1", gb: [8, 8], max: 48), "memory");
        Assert.Contains("up to 32 GB", a.Fits); Assert.Contains("already have", a.Check);
    }

    [Theory] [InlineData(40, Worth.No)] [InlineData(34, Worth.Optional)] [InlineData(20, Worth.Now)]
    public void Battery_advice_follows_wear(double full, Worth expected) => Assert.Equal(expected, Get(Snap(full: full), "battery").Worth);

    [Fact] public void Battery_without_a_part_number_names_no_part() { var a = Get(Snap(full: 20, battery: ""), "battery"); Assert.Null(a.Fits); Assert.Equal(Confidence.Unknown, a.Confidence); }

    [Fact] public void Second_drive_is_offered_only_where_the_model_has_room()
    {
        var a = Get(Snap(), "drive"); Assert.Equal("2.5-inch SATA drive", a.Fits); Assert.Equal(Worth.Optional, a.Worth); Assert.Contains("look first", a.Check);
        Assert.Equal(Worth.Now, Get(Snap(free: 50), "drive").Worth);
        Assert.Equal(Worth.No, Get(Snap("ThinkPad T480"), "drive").Worth); Assert.Equal(Worth.No, Get(Snap("Other"), "drive").Worth);
        Assert.Equal(Worth.No, Get(Snap(drives: [new(0, "A", "NVMe", "SSD", 1, "", "Healthy", Good), new(1, "B", "SATA", "SSD", 1, "", "Healthy", null)]), "drive").Worth);
    }

    [Fact] public void Failing_and_spinning_drives_come_first()
    {
        Assert.Equal("Replace the internal drive", Get(Snap(drives: [new(0, "A", "NVMe", "SSD", 1, "", "Healthy", Good with { UsedPercent = 90 })]), "drive").Title);
        Assert.Equal("Replace the hard disk with an SSD", Get(Snap("Other", drives: [new(0, "A", "SATA", "HDD", 1, "", "Healthy", null)]), "drive").Title);
        Assert.Equal(Confidence.Unknown, Get(Snap(drives: [new(1, "U", "USB", "SSD", 1, "", "Healthy", null)]), "drive").Confidence);
    }

    [Fact] public void Report_includes_upgrades()
    {
        var s = Snap(); var html = ReportBuilder.Build(s, IssueEngine.Assess(s, []), [], UpgradeAdvisor.Advise(s, []), false);
        Assert.Contains("Keep your 16 GB of memory", html); Assert.Contains("(confirmed)", html);
    }
}
