using Fettle.Core;

public sealed class PowerTestsTests
{
    static readonly DateTime T0 = new(2027, 1, 1, 9, 0, 0);
    static PowerReading R(double s, bool ac, double pct, double? w, double full = 40) => new(T0.AddSeconds(s), ac, pct, full * pct / 100, full, w);
    static List<PowerReading> Flat(double from, double secs, double pct, double? w) => [.. Enumerable.Range(0, (int)(secs / 5) + 1).Select(i => R(from + i * 5, true, pct, w))];
    static TestResult Charge(double pct, double? idle, double? busy) => PowerTests.JudgeCharger(Flat(0, 15, pct, idle), Flat(20, 45, pct, busy));

    [Theory]
    [InlineData(60, 30d, 12d, "pass", "up to 30 W")] [InlineData(88, 0d, 0d, "pass", "charge limit")] [InlineData(100, 0d, 0d, "pass", "it is full")]
    [InlineData(25, 0d, 0d, "watch", "did not charge")] [InlineData(60, 20d, -9d, "watch", "add 9 W")] [InlineData(50, 3d, 1d, "watch", "slowly")] [InlineData(60, null, null, "watch", "does not report")]
    public void Charger_is_judged(double pct, double? idle, double? busy, string outcome, string text) { var r = Charge(pct, idle, busy); Assert.Equal(outcome, r.Outcome); Assert.Contains(text, r.Summary); }

    [Fact] public void A_loose_plug_fails() { var busy = Flat(20, 45, 60, 0); busy[3] = busy[3] with { OnAc = false }; busy[6] = busy[6] with { OnAc = false }; var r = PowerTests.JudgeCharger(Flat(0, 15, 60, 20), busy); Assert.Equal("fail", r.Outcome); Assert.Contains("2 times", r.Summary); }

    sealed class Off(Action end) : IDisposable { public void Dispose() => end(); }
    /// <summary>Plays readings from a function of the elapsed seconds, five seconds apart.</summary>
    sealed class Play(Func<double, PowerReading?> at) { public double S; public bool Stop; public PowerReading? Read() => at(S); public bool Wait() { S += 5; return Stop; } }

    [Fact] public void Charger_test_loads_only_the_second_part_and_ends_the_load()
    {
        var on = new List<double>(); var p = new Play(s => R(s, true, 60, 20)); double off = 0;
        Assert.Equal("pass", PowerTests.Charger(p.Read, p.Wait, () => { on.Add(p.S); return new Off(() => off = p.S); }, (v, _) => Assert.InRange(v, 0, 1)).Outcome);
        Assert.Equal([15d], on); Assert.Equal(60, off);
        p = new Play(s => R(s, true, 60, 20)); off = 0;
        Assert.Throws<OperationCanceledException>(() => PowerTests.Charger(p.Read, p.Wait, () => { p.Stop = true; return new Off(() => off = 1); }, (_, _) => { })); Assert.Equal(1, off);
        Assert.Contains("Connect", Assert.Throws<InvalidOperationException>(() => PowerTests.Charger(() => R(0, false, 60, -9), () => false, () => new Off(() => { }), (_, _) => { })).Message);
    }

    // 10 W from a 40 Wh battery: 25 points an hour.
    static PowerReading Drain(double s, double from = 90, double w = 10) => R(s, s < 30, from - Math.Max(0, s - 30) / 3600 * w / 40 * 100, s < 30 ? 0 : -w);

    [Fact] public void Quick_test_waits_for_the_plug_then_measures()
    {
        var p = new Play(s => Drain(s)); var said = new List<string>(); var r = PowerTests.RunDown(false, p.Read, p.Wait, (_, t) => said.Add(t));
        Assert.Equal(("battery", "pass"), (r.Id, r.Outcome)); Assert.Contains("in 10 min", r.Summary); Assert.Contains("10.0 W", r.Summary); Assert.Contains("about 4 h 0 min", r.Summary); Assert.StartsWith("Unplug", said[0]); Assert.Equal(630, p.S);
    }
    [Fact] public void Full_test_stops_at_the_floor() { var p = new Play(s => Drain(s)); var last = 0d; var r = PowerTests.RunDown(true, p.Read, p.Wait, (v, _) => { Assert.InRange(v, 0, 1); last = v; }); Assert.Equal(("rundown", "pass"), (r.Id, r.Outcome)); Assert.Contains("From 90% to 10% in 3 h 12 min", r.Summary); Assert.True(last > 0.99); }

    [Theory] [InlineData(6, "watch")] [InlineData(15, "fail")] [InlineData(3, "pass")]
    public void A_sudden_drop_is_found(double drop, string outcome) { var p = new Play(s => Drain(s, s > 300 ? 90 - drop : 90)); Assert.Equal(outcome, PowerTests.RunDown(false, p.Read, p.Wait, (_, _) => { }).Outcome); }
    [Fact] public void A_gauge_that_falls_faster_than_the_power_drawn_is_found() { var p = new Play(s => Drain(s) with { Watts = s < 30 ? 0 : -6 }); var r = PowerTests.RunDown(true, p.Read, p.Wait, (_, _) => { }); Assert.Equal("watch", r.Outcome); Assert.Contains("holds less", r.Summary); }

    [Fact] public void Stopping_early_needs_five_minutes()
    {
        TestResult Run(double end, Func<double, PowerReading> after) { var p = new Play(s => s > end ? after(s) : Drain(s)); return PowerTests.RunDown(true, p.Read, p.Wait, (_, _) => { }); }
        Assert.Contains("charger was connected", Run(400, s => Drain(s) with { OnAc = true }).Summary); Assert.Contains("slept", Run(400, s => R(s + 3600, false, 70, -10)).Summary);
        Assert.Contains("at least 5", Assert.Throws<InvalidOperationException>(() => Run(200, s => Drain(s) with { OnAc = true })).Message);
        var q = new Play(s => Drain(s)); Assert.Contains("you stopped", PowerTests.RunDown(true, q.Read, () => { q.S += 5; return q.S > 500; }, (_, _) => { }).Summary);
        q = new Play(s => Drain(s)); Assert.Throws<OperationCanceledException>(() => PowerTests.RunDown(true, q.Read, () => { q.S += 5; return q.S > 100; }, (_, _) => { }));
    }
    [Fact] public void It_does_not_start_on_a_low_battery_or_a_plug_left_in()
    {
        Assert.Contains("20%", Assert.Throws<InvalidOperationException>(() => PowerTests.RunDown(true, () => R(0, false, 15, -9), () => false, (_, _) => { })).Message);
        var p = new Play(s => R(s, true, 80, 0)); Assert.Contains("still connected", Assert.Throws<InvalidOperationException>(() => PowerTests.RunDown(true, p.Read, p.Wait, (_, _) => { })).Message);
    }

    [Fact] public void Unknown_values_stay_unknown()
    {
        var r = PowerReader.From(T0, false, true, 100, 55, -1); Assert.Equal((55d, null, null, null), (r.Percent, r.Wh, r.FullWh, r.Watts)); Assert.Null(PowerReader.From(T0, false, true, 40000, 20000, int.MinValue).Watts);
        Assert.Equal(-9.5, PowerReader.From(T0, false, true, 40000, 20000, -9500).Watts); Assert.Equal(0, PowerReader.From(T0, true, false, 40000, 20000, 0).Watts); Assert.Null(PowerReader.From(T0, true, false, 0, 0, 0).Percent);
    }

    [Fact] public void A_laptop_that_dies_leaves_a_result()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fettle-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var m = new RunMarker(dir); Assert.Null(m.Take(T0)); m.Put("rundown", R(0, false, 43, -9)); Assert.Null(m.Take(T0.AddHours(-1))); Assert.Null(m.Take(T0.AddHours(1)));
            m.Put("rundown", R(0, false, 43, -9)); var r = m.Take(T0.AddMinutes(5)); Assert.Equal("fail", r!.Outcome); Assert.Contains("43%", r.Summary); Assert.Null(m.Take(T0.AddMinutes(5)));
        }
        finally { Directory.Delete(dir, true); }
    }
}
