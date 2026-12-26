using Fettle.Core;
using DriveInfo = Fettle.Core.DriveInfo;

public sealed class HistoryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "fettle-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static readonly DateTime Now = new(2027, 3, 1, 12, 0, 0);
    static Snapshot Snap(double battery = 75, long? errors = 0, bool twin = false, int? cycles = 700) { DriveInfo d = new(0, "SSD", "NVMe", "SSD", 1000, "", "Healthy", errors is { } e ? new(0, 40, 100, 10, 5, 9, 1500, 400, 5, e) : null); return new(Now, false, new("L", "M", "F", "SECRET-SERIAL", true, "", "", "", null, null, true), new("C", 4, 8, 2300), new(16, 1, []), twin ? [d, d with { Number = 1 }] : [d], [], new("B", 100, battery, cycles), [], [], [], new(0, 0, 0, null, null), []); }
    static DayRecord Day(int ago, double? battery = 75, long? errors = 0, int used = 5, params TestResult[] tests) => new(Now.AddDays(-ago), Verdict.Healthy, battery, 700, null, 60, [new("SSD", 1000, used, errors, null, 1500)], [], tests);
    static TestResult Test(string id, string outcome, int ago) => new(id, id, outcome, "", Now.AddDays(-ago));
    static string[] Ids(Snapshot s, params DayRecord[] past) => [.. IssueEngine.Assess(s, [], null, past).Issues.Where(i => i.Id.StartsWith("trend")).Select(i => i.Id)];

    [Fact] public void Days_survive_a_restart()
    {
        new HistoryStore(_dir).Put(Day(1, tests: Test("cpu", "pass", 1))); var again = new HistoryStore(_dir);
        Assert.Equal(75, again.All.Single().BatteryPercent); Assert.Equal("SSD", again.All[0].Drives.Single().Name); Assert.Equal("cpu", again.LatestTests().Single().Id);
    }

    [Fact] public void One_entry_per_day_keeps_every_reading()
    {
        var s = new HistoryStore(_dir); s.Put(Day(0, errors: 3, tests: Test("cpu", "pass", 0)) with { PeakZoneC = 90 }); s.Put(Day(0, battery: 74, errors: null, tests: Test("memory", "pass", 0)));
        var d = s.All.Single(); Assert.Equal((74d, 90d, 3L), (d.BatteryPercent!.Value, d.PeakZoneC!.Value, d.Drives.Single().Errors!.Value)); Assert.Equal(2, d.Tests.Count);
        Assert.Empty(s.Before(Now)); Assert.Single(s.Before(Now.AddDays(1)));
    }

    [Fact] public void Newest_test_result_wins() { var s = new HistoryStore(_dir); s.Put(Day(5, tests: Test("cpu", "fail", 5))); s.Put(Day(2, tests: Test("cpu", "pass", 2))); Assert.Equal("pass", s.LatestTests().Single().Outcome); }

    [Fact] public void Damaged_lines_are_skipped_and_the_original_is_kept()
    {
        new HistoryStore(_dir).Put(Day(2)); var file = Path.Combine(_dir, "history.jsonl"); File.AppendAllText(file, "{\"time\":\"2027-0\nnull\n{}\n");
        var s = new HistoryStore(_dir); Assert.Single(s.All); s.Put(Day(0)); Assert.Equal(2, new HistoryStore(_dir).All.Count); Assert.Contains("2027-0\n", File.ReadAllText(file + ".damaged"));
    }

    [Fact] public void Two_windows_do_not_lose_each_others_days() { HistoryStore a = new(_dir), b = new(_dir); a.Put(Day(3)); b.Put(Day(2)); a.Put(Day(1)); Assert.Equal(3, new HistoryStore(_dir).All.Count); }

    [Fact] public void Old_days_are_dropped_and_clear_removes_all()
    {
        Directory.CreateDirectory(_dir); var s = new HistoryStore(_dir); s.Put(Day(0)); var line = File.ReadAllText(Path.Combine(_dir, "history.jsonl")).Trim();
        File.WriteAllLines(Path.Combine(_dir, "history.jsonl"), Enumerable.Range(1, 800).Select(i => line.Replace("2027-03-01", Now.AddDays(-i).ToString("yyyy-MM-dd"))));
        s.Put(Day(0)); Assert.Equal(HistoryStore.KeepDays, s.All.Count); Assert.Equal(Now, s.All[^1].Time); s.Clear(); Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact] public void No_serial_number_is_stored() { var s = Snap(); new HistoryStore(_dir).Put(DayRecord.From(s, IssueEngine.Assess(s, []), [], [], Now)); Assert.DoesNotContain("SECRET", File.ReadAllText(Path.Combine(_dir, "history.jsonl"))); }

    [Theory] [InlineData(30, 80, true)] [InlineData(30, 79, false)] [InlineData(3, 85, false)] [InlineData(200, 95, false)]
    public void Fast_battery_wear_is_found(int ago, double was, bool found) => Assert.Equal(found, Ids(Snap(75), Day(ago, was)).Contains("trend-battery"));

    [Fact] public void Rising_drive_errors_are_found()
    {
        Assert.Equal(["trend-SSD-data errors"], Ids(Snap(errors: 4), Day(20, errors: 0), Day(1, errors: 4)));
        Assert.Empty(Ids(Snap(errors: 4), Day(20, errors: 4))); Assert.Empty(Ids(Snap(errors: 4), Day(40, errors: 0))); Assert.Empty(Ids(Snap(errors: 4), Day(5, errors: null)));
        Assert.Empty(Ids(Snap(errors: null), Day(5))); Assert.Empty(Ids(Snap(errors: 4, twin: true), Day(5)));
    }

    [Fact] public void Changes_are_measured_from_the_oldest_day()
    {
        var c = Trends.Compare(Snap(75, cycles: 732), [Day(60, 80), Day(10, 77)]);
        Assert.Equal((80d, true), (c[0].Before, c[0].Worse)); Assert.Equal(("Battery cycles", 700d, 732d, false), (c[1].What, c[1].Before, c[1].Now, c[1].Worse)); Assert.Equal(2, c.Count);
        Assert.Empty(Trends.Compare(Snap(), []));
    }

    static Assessment With(params (string Id, Severity S)[] f) => new(Verdict.Watch, [.. f.Select(x => new Issue(x.Id, x.S, "", "", "", "", ""))], []);
    static string[] Fire(Dictionary<string, Settings.Known> k, Assessment a, double hours, bool quiet = false) => [.. Alerts.Check(k, a, Now.AddHours(hours), quiet, out _).Select(i => i.Id)];

    [Fact] public void Alerts_come_once_and_again_only_when_worse()
    {
        var k = new Dictionary<string, Settings.Known>();
        Assert.Empty(Fire(k, With(("a", Severity.Watch)), 0, quiet: true)); Assert.Empty(Fire(k, With(("a", Severity.Watch)), 1));
        Assert.Equal(["b"], Fire(k, With(("a", Severity.Watch), ("b", Severity.Watch)), 2)); Assert.Equal(["a"], Fire(k, With(("a", Severity.Fail)), 3));
        Assert.Empty(Fire(k, With(("a", Severity.Watch)), 4)); Assert.Empty(Fire(k, With(("a", Severity.Fail)), 5));
    }
    [Fact] public void Flapping_problems_do_not_nag()
    {
        var k = new Dictionary<string, Settings.Known>(); Assert.Single(Fire(k, With(("heat", Severity.Watch)), 0));
        for (var h = 1; h < 60; h += 2) { Assert.Empty(Fire(k, With(), h)); Assert.Empty(Fire(k, With(("heat", Severity.Watch)), h + 1)); }
        Assert.Empty(Fire(k, With(), 61)); Assert.Empty(Fire(k, With(), 100)); Assert.Single(Fire(k, With(("heat", Severity.Watch)), 101));
    }
    [Fact] public void A_known_problem_is_still_known_after_a_holiday() { var k = new Dictionary<string, Settings.Known>(); Assert.Single(Fire(k, With(("a", Severity.Watch)), 0)); Assert.Empty(Fire(k, With(("a", Severity.Watch)), 500)); }
    [Fact] public void Notes_and_own_tests_never_alert() => Assert.Empty(Fire([], With(("n", Severity.Info), ("test-cpu", Severity.Fail)), 0));
    [Fact] public void Settings_default_to_off_and_survive() { var s = Settings.Load(_dir); Assert.False(s.Watch); s.Watch = true; s.Alerted["a"] = new(Severity.Fail); s.Save(); Assert.Equal(Severity.Fail, Settings.Load(_dir).Alerted["a"].Severity); File.WriteAllText(Path.Combine(_dir, "settings.json"), "{bad"); Assert.False(Settings.Load(_dir).Watch); }
}
