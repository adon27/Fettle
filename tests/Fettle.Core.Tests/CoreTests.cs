using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Fettle.Core;

public class CoreTests
{
    static readonly NvmeHealth GoodLog = new(0, 45, 100, 10, 3, 12, 2000, 300, 5, 0);
    static Snapshot Snap(BatteryInfo? battery = null, NvmeHealth? nvme = null, string health = "Healthy", double freeGb = 200, EventSummary? events = null, bool? secureBoot = true, int modules = 2, IReadOnlyList<ProblemDevice>? devices = null) =>
        new(new(2026, 12, 26, 10, 0, 0), false, new("Lenovo", "20RA", "ThinkPad E14", "PF-SECRET", true, "Windows 11", "26200", "1.31", null, null, secureBoot),
            new("Test CPU", 4, 8, 2300), new(16, 2, [.. Enumerable.Range(0, modules).Select(i => new MemoryModule("Samsung", "M471", 8, 2667, "A" + i))]),
            [new(0, "Test SSD", "NVMe", "SSD", 1000, "1", health, nvme ?? GoodLog)], [new("C:", "NTFS", 1000, freeGb)],
            battery ?? new("Bat", 50, 48, 20), [], [], devices ?? [], events ?? new(0, 0, 0, null, null), []);
    static LiveSample Live(double? cpu = 60, double? zone = null, double mem = 6, double? mhz = 2800, bool throttled = false, double? fan = 2000) =>
        new(DateTime.Now, 20, cpu, zone, mhz, throttled, mem, null, fan, 90, true, []);
    static List<LiveSample> Many(LiveSample s, int n = IssueEngine.SustainedSamples) => [.. Enumerable.Repeat(s, n)];

    [Fact] public void Healthy_machine_has_no_findings()
    {
        var a = IssueEngine.Assess(Snap(), Many(Live()));
        Assert.Equal(Verdict.Healthy, a.Verdict); Assert.Empty(a.Issues); Assert.Empty(a.NotChecked);
    }

    [Theory]
    [InlineData(80, null)] [InlineData(79.9, Severity.Watch)] [InlineData(50, Severity.Watch)] [InlineData(49.9, Severity.Fail)]
    public void Battery_limits(double full, Severity? expected) =>
        Assert.Equal(expected, IssueEngine.Assess(Snap(new("B", 100, full, 700)), []).Issues.SingleOrDefault(i => i.Id == "battery-wear")?.Severity);

    [Fact] public void Unknown_design_capacity_is_not_checked_rather_than_failed()
    {
        var a = IssueEngine.Assess(Snap(new("B", 0, 40, null)), []);
        Assert.DoesNotContain(a.Issues, i => i.Part == "battery"); Assert.Contains(a.NotChecked, u => u.Part == "battery");
    }

    [Theory]
    [InlineData(79, null)] [InlineData(80, Severity.Watch)] [InlineData(100, Severity.Fail)]
    public void Drive_wear_limits(int used, Severity? expected) =>
        Assert.Equal(expected, IssueEngine.Assess(Snap(nvme: GoodLog with { UsedPercent = used }), []).Issues.SingleOrDefault()?.Severity);

    [Fact] public void Drive_warnings_are_found()
    {
        Assert.Equal(Verdict.Fail, IssueEngine.Assess(Snap(nvme: GoodLog with { CriticalWarning = 4 }), []).Verdict);
        Assert.Equal(Verdict.Watch, IssueEngine.Assess(Snap(nvme: GoodLog with { MediaErrors = 1 }), []).Verdict);
        Assert.Equal(Verdict.Fail, IssueEngine.Assess(Snap(health: "Unhealthy"), []).Verdict);
    }

    [Theory]
    [InlineData(100, null)] [InlineData(99, Severity.Watch)] [InlineData(29, Severity.Fail)]
    public void Free_space_limits(double free, Severity? expected) =>
        Assert.Equal(expected, IssueEngine.Assess(Snap(freeGb: free), []).Issues.SingleOrDefault()?.Severity);

    [Fact] public void Short_heat_spike_is_not_a_finding()
    {
        var h = Many(Live(cpu: 60)); h[^1] = Live(cpu: 100);
        Assert.Empty(IssueEngine.Assess(Snap(), h).Issues);
        Assert.Empty(IssueEngine.Assess(Snap(), Many(Live(cpu: 100), 5)).Issues);
        Assert.Contains(IssueEngine.Assess(Snap(), Many(Live(cpu: 96))).Issues, i => i.Id == "heat");
    }

    [Fact] public void Missing_cpu_sensor_uses_the_zone_and_says_so()
    {
        var a = IssueEngine.Assess(Snap(), Many(Live(cpu: null, zone: 91)));
        Assert.Contains("Firmware thermal zone", a.Issues.Single(i => i.Id == "heat").Evidence);
        Assert.Contains(a.NotChecked, u => u.Part == "cpu");
    }

    [Fact] public void Notes_do_not_change_the_verdict()
    {
        var a = IssueEngine.Assess(Snap(secureBoot: false, modules: 1), []);
        Assert.Equal(2, a.Issues.Count); Assert.Equal(Verdict.Healthy, a.Verdict);
    }

    [Fact] public void Events_devices_pressure_and_tests_are_reported()
    {
        var a = IssueEngine.Assess(Snap(events: new(1, 1, 2, new(2026, 11, 29), "controller error"), devices: [new("Card", 28)]), Many(Live(mem: 15, throttled: true)),
            [new("keyboard", "Keyboard", "fail", "Marked by hand.", DateTime.Now), new("screen", "Screen", "pass", "", DateTime.Now)]);
        Assert.Equal(Verdict.Fail, a.Verdict);
        foreach (var id in new[] { "whea", "power-loss", "drive-events", "device-Card-28", "memory-pressure", "throttle", "test-keyboard" }) Assert.Contains(a.Issues, i => i.Id == id);
        Assert.DoesNotContain(a.Issues, i => i.Id == "test-screen");
        Assert.Equal(Severity.Fail, a.Issues[0].Severity);
    }

    [Fact] public void Nvme_log_is_decoded()
    {
        var log = new byte[512];
        BinaryPrimitives.WriteUInt16LittleEndian(log.AsSpan(1), 318); log[3] = 100; log[4] = 10; log[5] = 7;
        BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(48), 2_000_000); BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(128), 1234); BinaryPrimitives.WriteUInt64LittleEndian(log.AsSpan(160), 2);
        var h = NvmeReader.Parse(log)!;
        Assert.Equal((45, 7, 1.02, 1234L, 2L), (h.TemperatureC, h.UsedPercent, h.WrittenTb, h.PowerOnHours, h.MediaErrors));
        Assert.Null(NvmeReader.Parse(new byte[512])); Assert.Null(NvmeReader.Parse(new byte[8]));
    }

    [Fact] public void Memory_test_passes_and_catches_a_flipped_bit()
    {
        Assert.Equal("pass", HardwareTests.Memory(1, _ => { }, default).Outcome);
        var bad = HardwareTests.Memory(1, _ => { }, default, p => Marshal.WriteByte(p, 4096, (byte)(Marshal.ReadByte(p, 4096) ^ 1)));
        Assert.Equal("fail", bad.Outcome); Assert.Contains("5 errors", bad.Summary);
    }

    [Fact] public void Processor_test_runs_and_can_be_cancelled()
    {
        Assert.Equal("pass", HardwareTests.Processor(TimeSpan.FromSeconds(1), () => null, 2300, _ => { }, default).Outcome);
        Assert.Throws<OperationCanceledException>(() => HardwareTests.Processor(TimeSpan.FromSeconds(5), () => null, 2300, _ => { }, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(80, 2800, 0, "pass")] [InlineData(96, 2800, 0, "watch")] [InlineData(80, 1500, 0, "watch")] [InlineData(80, 2800, 1, "fail")]
    public void Processor_judgement(double temp, double mhz, long errors, string expected) =>
        Assert.Equal(expected, HardwareTests.JudgeProcessor(Many(Live(cpu: temp, mhz: mhz)), 2300, 100, errors, TimeSpan.FromSeconds(60)).Outcome);

    [Fact] public void Drive_test_reads_without_changing_files()
    {
        var dir = Directory.CreateTempSubdirectory("fettle-test-");
        try
        {
            var file = Path.Combine(dir.FullName, "a.bin"); var data = new byte[5 << 20]; new Random(1).NextBytes(data); File.WriteAllBytes(file, data);
            Assert.Equal("pass", HardwareTests.Drive(_ => { }, default, dir.FullName).Outcome);
            Assert.Equal(data, File.ReadAllBytes(file)); Assert.Single(dir.GetFiles());
        }
        finally { dir.Delete(true); }
    }

    [Fact] public void Report_hides_serial_by_default_and_escapes_text()
    {
        var s = Snap(devices: [new("<script>x</script>", 28)]); var a = IssueEngine.Assess(s, []);
        var html = ReportBuilder.Build(s, a, [], [], false);
        Assert.DoesNotContain("PF-SECRET", html); Assert.DoesNotContain("<script", html); Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("PF-SECRET", ReportBuilder.Build(s, a, [], [], true));
    }

    [Fact] public void Headline_uses_the_right_grammar()
    {
        Assert.Equal("Working, with 1 thing to watch", ReportBuilder.Headline(IssueEngine.Assess(Snap(new("B", 100, 70, 1)), [])));
        Assert.Equal("1 thing needs fixing", ReportBuilder.Headline(IssueEngine.Assess(Snap(new("B", 100, 40, 1)), [])));
    }
}
