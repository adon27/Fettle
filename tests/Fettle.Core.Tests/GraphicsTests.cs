using Fettle.Core;

public sealed class GraphicsTests
{
    static GraphicsRun Run(long wrong = 0, long mem = 0, double? c = 70, double end = 95, bool lost = false, string? problem = null, double gb = 1) => new("Chip", 40, 1000, wrong, gb, mem, [100, 100, 98, 96, 95, 95, end, end], c, lost, problem);

    [Fact] public void Good_chip_passes() { var r = GraphicsTest.Judge([Run(), Run(c: null)]); Assert.Equal(("gpu", "pass"), (r.Id, r.Outcome)); Assert.Contains("Peak 70 °C", r.Summary); Assert.Contains("Held 95%", r.Summary); Assert.Contains("No temperature", r.Summary); }
    [Fact] public void Errors_fail() { Assert.Equal("fail", GraphicsTest.Judge([Run(), Run(wrong: 1)]).Outcome); Assert.Equal("fail", GraphicsTest.Judge([Run(mem: 1), Run()]).Outcome); Assert.Equal("fail", GraphicsTest.Judge([Run(lost: true)]).Outcome); }
    [Fact] public void Doubt_is_watch() { foreach (var r in new[] { Run(c: 95), Run(end: 50), Run(problem: "x"), Run(gb: 0) }) Assert.Equal("watch", GraphicsTest.Judge([r]).Outcome); Assert.Equal("watch", GraphicsTest.Judge([]).Outcome); }
    [Fact] public void Short_runs_claim_nothing_about_speed() => Assert.Null(GraphicsTest.Held([1, 2, 3]));

    // These two really run, on the software renderer that is part of Windows.
    [Fact] public void Software_renderer_gives_right_answers()
    {
        var seen = new List<double>(); var r = GraphicsTest.Load(0, "Software", 0, TimeSpan.FromSeconds(3), () => 50, seen.Add, default);
        Assert.Null(r.Problem); Assert.False(r.Lost); Assert.Equal((0L, 0L, 0.125, 50d), (r.Wrong, r.MemoryErrors, r.MemoryGb, r.PeakC)); Assert.True(r.Answers > 65536); Assert.All(seen, v => Assert.InRange(v, 0, 1));
    }
    [Fact] public void Damage_is_found() { var r = GraphicsTest.Load(0, "Software", 0, TimeSpan.FromSeconds(2), () => null, _ => { }, default, damage: true); Assert.True(r.Wrong > 0, "answers"); Assert.True(r.MemoryErrors >= 4, "memory"); Assert.Equal(0, r.MemoryErrors % 4); }
    [Fact] public void It_stops_when_asked() { using var c = new CancellationTokenSource(500); Assert.Throws<OperationCanceledException>(() => GraphicsTest.Load(0, "Software", 0, TimeSpan.FromSeconds(30), () => null, _ => { }, c.Token)); }

    [Fact] public void Temperature_is_matched_to_the_right_chip()
    {
        var s = new LiveSample(DateTime.Now, null, null, null, null, false, 0, 61, null, null, null, [new("AMD Radeon RX 640", "Temperature", "GPU Core", 61, "°C"), new("Intel(R) UHD Graphics", "Load", "GPU Core", 9, "%")]);
        Assert.Equal(61, s.GpuTemperature("AMD Radeon (TM) RX 640")); Assert.Null(s.GpuTemperature("Intel(R) UHD Graphics"));
    }
}
