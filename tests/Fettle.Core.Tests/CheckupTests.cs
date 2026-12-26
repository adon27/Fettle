using Fettle.Core;

public class CheckupTests
{
    static readonly DateTime Now = new(2026, 12, 26, 10, 0, 0);
    static Snapshot Snap(double total = 16, string media = "SSD", EventSummary? events = null) => new(Now, false, new("Lenovo", "20RA", "ThinkPad E14", "", true, "Windows 11", "26200", "1", null, null, true),
        new("CPU", 4, 8, 2300), new(total, 2, [new("S", "M", 8, 2667, "A"), new("S", "M", 8, 2667, "B")]), [new(0, "Disk", "SATA", media, 500, "1", "Healthy", null)], [new("C:", "NTFS", 500, 300)], null, [], [], [], events ?? new(0, 0, 0, null, null), []);
    static SlowReading Calm => new(Now, 20, 6, 3, 1, 50, [new("Google Chrome", 3, 2), new("Windows desktop", 1, .1)], false, 2, 3);
    static string[] Ids(SlowReading r, Snapshot? s = null) => [.. Slowness.Issues(s ?? Snap(), r).Select(i => i.Id)];

    [Fact] public void A_calm_laptop_has_no_findings() => Assert.Empty(Ids(Calm));
    [Fact] public void Missing_readings_are_no_findings() => Assert.Empty(Ids(new(Now, 20, null, null, null, null, [], false, null, 0)));
    [Fact] public void One_busy_program_is_named_instead_of_a_general_finding()
    {
        var r = Calm with { CpuPercent = 90, Programs = [new("Windows Security", 60, .3)] };
        var i = Assert.Single(Slowness.Issues(Snap(), r)); Assert.Equal("slow-program", i.Id); Assert.Contains("Windows Security", i.Title); Assert.Contains("scanning", i.NextStep);
        Assert.Equal(["slow-cpu"], Ids(Calm with { CpuPercent = 50 }));
    }
    [Fact] public void Limits()
    {
        Assert.Empty(Ids(Calm with { DriveBusyPercent = 100, DriveMs = 2 })); Assert.Equal(["slow-drive"], Ids(Calm with { DriveBusyPercent = 80, DriveMs = 25 }));
        Assert.Empty(Ids(Calm with { MemoryPercent = 84.9 })); Assert.Equal(["slow-memory"], Ids(Calm with { MemoryPercent = 85 }));
        Assert.Equal(["slow-small-memory"], Ids(Calm, Snap(total: 3.9))); Assert.Equal(["slow-hdd"], Ids(Calm, Snap(media: "HDD")));
        Assert.Equal(["slow-power", "slow-restart", "slow-startups"], Ids(Calm with { SavingPower = true, DaysOn = 14, Startups = 8 }));
    }
    [Fact] public void Use_is_the_difference_and_leaves_fettle_out()
    {
        Slowness.Counters C(double t, double chrome, double fettle, double page) => new(t, new Dictionary<int, (string, int, double, double)> { [0] = ("Idle", 0, 1e9, 0), [5] = ("chrome", 1, chrome, 1L << 30), [6] = ("chrome", 5, 0, 1L << 30), [7] = ("Fettle", 1, fettle, 9), [8] = ("msedgewebview2", 7, page, 9), [9] = ("msedgewebview2", 8, page, 9) });
        var (busy, programs) = Slowness.Compare(C(0, 100, 0, 0), C(1000, 2100, 900, 900), 4, 7);
        Assert.Equal(50, busy); var p = Assert.Single(programs); Assert.Equal(("chrome", 50d, 2d), (p.Name, p.CpuPercent, p.MemoryGb)); Assert.Null(Slowness.Compare(null, null, 4, 7).Busy);
        Assert.Equal((90d, 10d), Slowness.Compare(new Slowness.DriveCounters(0, 0, 0, 0, 1000), new(1000, 100, 200, 20, 1000))); Assert.Equal((0d, 0d), Slowness.Compare(new Slowness.DriveCounters(0, 0, 0, 0, 1000), new(1000, 1000, 0, 0, 1000)));
    }
    [Fact] public void Crashes_are_counted_once_and_explained()
    {
        Assert.Equal(0x9Fu, Crashes.Code("0x0000009f (0x0000000000000003, 0xffff)")); Assert.Equal(0u, Crashes.Code(null)); Assert.Equal(0u, Crashes.Code("junk"));
        var c = Crashes.Merge([new(Now, 0x124), new(Now.AddMinutes(2), 0x124), new(Now.AddDays(1), 0x124), new(Now, 0x1A)]); Assert.Equal(3, c.Count);
        var i = Crashes.Issues(new(0, 0, 0, null, null, c, 1, [new("game.exe", 3, Now), new("ok.exe", 2, Now)])).ToList();
        Assert.Equal(["Windows crashed 2 times", "Windows crashed once"], i.Take(2).Select(x => x.Title).Order()); Assert.Contains(i, x => x.Part == "memory" && x.Evidence.Contains("0x1A")); Assert.Contains(i, x => x.Id == "graphics-reset"); Assert.Contains(i, x => x.Title == "game.exe keeps failing"); Assert.DoesNotContain(i, x => x.Title.Contains("ok.exe"));
        Assert.Contains(Crashes.Issues(new(0, 0, 0, null, null, [new(Now, 0xABCDE)])), x => x.Evidence.Contains("0xABCDE"));
        Assert.Equal(Severity.Fail, Crashes.Issues(new(0, 0, 0, null, null, [new(Now, 0xD1), new(Now, 0x0A), new(Now, 0x3B)])).Single().Severity);
    }
    [Fact] public void The_report_sorts_findings_and_shows_full_memory_once()
    {
        var s = Snap(events: new(0, 1, 0, null, null, [new(Now, 0x116)])); var a = IssueEngine.Assess(s, [.. Enumerable.Repeat(new LiveSample(Now, 5, 50, null, 2000, false, 15.5, null, 2000, 90, true, []), IssueEngine.SustainedSamples)]);
        Assert.Contains(a.Issues, i => i.Id == "memory-pressure"); var r = Slowness.Report(s, a, Calm with { MemoryPercent = 96 });
        Assert.Equal(["slow-memory"], r.Speed.Select(i => i.Id)); Assert.Equal(["crash-gpu-116", "power-loss"], r.Stability.Select(i => i.Id).Order()); Assert.Null(Slowness.Report(s, a, null).Measured);
        Assert.Equal(a.Issues.Count, r.Speed.Count + r.Stability.Count + r.Other.Count);
    }
    [Fact] public void A_restart_continues_with_the_last_check_and_fresh_readings()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.Null(LastRun.Load(dir, Now).Checkup);
            LiveSample At(int minutes) => new(Now.AddMinutes(-minutes), 5, null, 50, 2000, false, 8, null, null, 90, true, [new("CPU", "Load", "Core #1", 4, "%")]);
            new LastRun(Calm, [At(30), At(9), At(0)], "sensors").Save(dir);
            var r = LastRun.Load(dir, Now); Assert.Equal(2, r.Recent.Count); Assert.Equal("Core #1", r.Recent[0].Sensors[0].Name); Assert.Equal("sensors", r.Page); Assert.Equal(Calm.Programs, r.Checkup!.Programs); Assert.Equal(Now, r.Checkup.Time);
            Assert.NotNull(LastRun.Load(dir, Now.AddDays(5)).Checkup); Assert.Empty(LastRun.Load(dir, Now.AddDays(5)).Recent);
            foreach (var bad in new[] { "{", "null", "{}", "[]" }) { File.WriteAllText(Path.Combine(dir, "last.json"), bad); Assert.Empty(LastRun.Load(dir, Now).Recent); }
            LastRun.Clear(dir); Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}
