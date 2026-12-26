using System.Buffers.Binary;
using Fettle.Core;
using DriveInfo = Fettle.Core.DriveInfo;

public class SensorTests
{
    static byte[] Smart(params (byte Id, long Raw)[] rows)
    {
        var b = new byte[512];
        for (var i = 0; i < rows.Length; i++) { b[2 + i * 12] = rows[i].Id; BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2 + i * 12 + 5), (uint)rows[i].Raw); b[2 + i * 12 + 9] = (byte)(rows[i].Raw >> 32); }
        b[511] = (byte)-b.Sum(x => x);
        return b;
    }
    static byte[] Wear(byte used, byte flags = 0xC0) { var b = new byte[512]; b[2] = 7; b[8] = used; b[15] = flags; return b; }

    [Fact] public void Smart_values_are_read() =>
        Assert.Equal(new SataHealth(12, 38, 4321, 3, 1, 2, 7), SataReader.Parse(Smart((5, 3), (9, 4321), (194, 38 | 20 << 16), (197, 1), (198, 2), (199, 7)), Wear(12)));

    [Fact] public void Missing_values_stay_unknown() => Assert.Equal(new SataHealth(null, null, 10, null, null, null, null), SataReader.Parse(Smart((9, 10)), null));

    [Theory] [InlineData(0x80)] [InlineData(0x40)] [InlineData(0)]
    public void Wear_needs_both_valid_flags(byte flags) => Assert.Null(SataReader.Parse(Smart((9, 1)), Wear(50, flags))!.UsedPercent);

    [Fact] public void Damaged_or_ignored_replies_are_rejected()
    {
        var bad = Smart((9, 10)); bad[20] ^= 1;
        Assert.Null(SataReader.Parse(bad, null)); Assert.Null(SataReader.Parse(new byte[512], null)); Assert.Null(SataReader.Parse(new byte[100], null));
        Assert.False(SataReader.SupportsSmart(new byte[512])); Assert.False(SataReader.SupportsSmart(Enumerable.Repeat((byte)0xFF, 512).ToArray()));
    }

    [Fact] public void Drive_commands_only_ever_read()
    {
        byte[][] all = [SataReader.IdentifyCommand(), SataReader.SmartCommand(), SataReader.WearCommand()];
        Assert.All(all, c => { Assert.Equal(16, c.Length); Assert.Equal(0x85, c[0]); Assert.Equal(4, c[1] >> 1 & 15); Assert.Equal(0x0E, c[2]); }); // PIO, from the drive
        Assert.Equal([0xEC, 0xB0, 0x2F], all.Select(c => (int)c[14])); // identify, SMART, read log
        Assert.Equal(0xD0, all[1][4]); // SMART: read data
    }

    /// <summary>A pretend controller that follows the real handshake and records every command it receives.</summary>
    sealed class Controller(int rpm)
    {
        public readonly List<(byte Port, byte Value)> Writes = [];
        public bool Stuck, Foreign; byte _status, _out; bool _address;
        public byte Read(byte port) { if (port == 0x66) return (byte)(_status | (Stuck ? 2 : 0) | (Foreign ? 1 : 0)); _status &= 0xFE; return _out; }
        public void Write(byte port, byte value)
        {
            Writes.Add((port, value));
            if (port == 0x66) { _address = value == 0x80; return; }
            if (_address) { _out = value == 0x84 ? (byte)rpm : (byte)(rpm >> 8); _status |= 1; _address = false; }
        }
        public ThinkPadFan Fan() => new(Read, Write, () => { }, null);
    }

    [Theory] [InlineData(3214, 3214d)] [InlineData(0, 0d)] [InlineData(65535, null)]
    public void Fan_speed_is_read(int rpm, double? expected) => Assert.Equal(expected, new Controller(rpm).Fan().Read());

    /// <summary>A controller with real registers. It may have a second fan, chosen by register 0x31.</summary>
    sealed class Registers(bool two)
    {
        public readonly byte[] R = new byte[256]; public readonly byte[] Levels = [0x84, 0x84]; public readonly List<byte> Written = []; byte _status, _out, _command, _at; int _step;
        public byte Read(byte port) { if (port == 0x66) return _status; _status &= 0xFE; return _out; }
        public void Write(byte port, byte value)
        {
            if (port == 0x66) { _command = value; _step = 1; return; }
            var second = (R[0x31] & 1) == 1; var rpm = second && !two ? 65535 : second ? 2200 : 2500;
            if (_command == 0x80 && _step == 1) { _out = value switch { 0x84 => (byte)rpm, 0x85 => (byte)(rpm >> 8), 0x2F => Levels[second ? 1 : 0], _ => R[value] }; _status |= 1; _step = 0; }
            else if (_command == 0x81 && _step == 1) { _at = value; _step = 2; }
            else if (_command == 0x81 && _step == 2) { Written.Add(_at); if (_at == 0x2F) Levels[second ? 1 : 0] = value; else R[_at] = value; _step = 0; }
        }
        public ThinkPadFan Fan() => new(Read, Write, () => { }, null) { HasSecond = two };
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Fan_levels_reach_every_fan_and_nothing_else(bool two)
    {
        var c = new Registers(two); var f = c.Fan(); Assert.Equal(FanCare.Auto, f.Level()); Assert.Empty(c.Written);
        foreach (var (level, value) in new[] { (3, 3), (7, 7), (FanCare.Full, 0x47), (FanCare.Auto, 0x84) })
        {
            Assert.True(f.SetLevel(level)); Assert.Equal(level, f.Level()); Assert.Equal(value, c.Levels[0]); Assert.Equal(two ? value : 0x84, c.Levels[1]); Assert.Equal(0, c.R[0x31]);
        }
        Assert.Equal(two, f.HasSecond); Assert.Equal(two ? 2200d : null, f.ReadSecond()); Assert.Equal(2500d, f.Read()); Assert.All(c.Written, w => Assert.Contains(w, two ? new byte[] { 0x2F, 0x31 } : [0x2F])); Assert.True(ThinkPadFan.Dual("N2CET50W")); Assert.False(ThinkPadFan.Dual("R16ET45W"));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.SetLevel(-1));
    }

    sealed class Fake : IFanControl { public int Now; public int Writes; public bool Dead; public int? Level() => Dead ? null : Now; public bool SetLevel(int l) { if (Dead) return false; Writes++; Now = l; return true; } public bool HasSecond => false; public IReadOnlyList<int> Levels { get; init; } = [1, 2, 3, 4, 5, 6, 7, 8]; public double? ReadSecond() => null; }
    [Fact] public void Slow_fans_give_way_to_heat_and_come_back()
    {
        var f = new Fake(); var c = new FanCare(f); c.Tick(95); Assert.Equal(0, f.Writes); // untouched until chosen
        c.Set(2, 50); Assert.Equal(2, f.Now); c.Tick(84); Assert.Equal(2, f.Now); c.Tick(85); Assert.Equal(FanCare.Auto, f.Now); Assert.True(c.State.Hot);
        c.Tick(75); Assert.Equal(FanCare.Auto, f.Now); c.Tick(70); Assert.Equal(2, f.Now); Assert.False(c.State.Hot);
        f.Now = 5; c.Tick(60); Assert.Equal(2, f.Now); // somebody else changed it
        c.Set(FanCare.Full, 60); c.Tick(95); Assert.Equal(FanCare.Full, f.Now); c.Set(FanCare.Auto, 60); Assert.Equal(FanCare.Auto, f.Now);
        Assert.Throws<ArgumentException>(() => c.Set(9, 50)); Assert.Throws<ArgumentException>(() => c.Set(-1, 50));
    }
    [Fact] public void A_speed_that_stops_the_fan_is_given_up()
    {
        var f = new Fake(); var c = new FanCare(f); c.Set(1, 50); c.Tick(50, 1200); for (var i = 0; i < 4; i++) c.Tick(50, 0); Assert.Equal(1, f.Now); c.Tick(50, null); c.Tick(50, 0); Assert.Equal(FanCare.Auto, f.Now); Assert.False(c.Manual);
        Assert.Equal(2, c.State.Levels[0]); Assert.Equal([4, 7, 8], ThinkPadFan.Measured("R16ET45W")); Assert.Throws<InvalidOperationException>(() => new FanCare(new Fake { Levels = [4, 7, 8] }).Set(2, 50)); Assert.Contains("stands still", c.State.Problem); Assert.Throws<InvalidOperationException>(() => c.Set(1, 50)); c.Set(2, 50); Assert.Equal(2, f.Now); c.Tick(50, 2000); Assert.True(c.Manual);
    }
    [Fact] public void Fans_are_automatic_without_a_temperature_or_an_answer()
    {
        var f = new Fake(); var c = new FanCare(f); c.Set(3, 50); c.Tick(null); c.Tick(null); Assert.Equal(3, f.Now); c.Tick(null); Assert.Equal(FanCare.Auto, f.Now); Assert.True(c.State.Blind); c.Tick(50); Assert.Equal(3, f.Now);
        c.Pause(true); Assert.Equal(FanCare.Auto, f.Now); c.Tick(50); Assert.Equal(FanCare.Auto, f.Now); c.Pause(false); c.Tick(50); Assert.Equal(3, f.Now);
        f.Dead = true; for (var i = 0; i < 3; i++) c.Tick(50); Assert.False(c.Manual); Assert.NotNull(c.State.Problem);
        Assert.Throws<InvalidOperationException>(() => c.Set(3, 50)); Assert.False(c.Manual);
        f.Dead = false; c.Set(3, null); Assert.Equal(FanCare.Auto, f.Now); // no reading yet: safe first
    }

    [Fact] public void Fan_reader_only_sends_the_read_command()
    {
        var c = new Controller(2500); c.Fan().Read();
        Assert.Equal([(0x66, 0x80), (0x62, 0x84), (0x66, 0x80), (0x62, 0x85)], c.Writes.Select(w => ((int)w.Port, (int)w.Value)));
    }

    [Fact] public void Busy_controller_is_left_alone()
    {
        foreach (var c in new[] { new Controller(2500) { Stuck = true }, new Controller(2500) { Foreign = true } }) { Assert.Null(c.Fan().Read()); Assert.Empty(c.Writes); }
    }

    [Theory]
    [InlineData("LENOVO", "ThinkPad E14", "R16ET45W (1.31 )", true)] [InlineData("LENOVO", "ThinkPad L390", "R10ET50W", false)]
    [InlineData("LENOVO", "IdeaPad 5", "R16ET45W", false)] [InlineData("Dell Inc.", "ThinkPad E14", "R16ET45W", false)] [InlineData("LENOVO", "ThinkPad E14", "", false)]
    public void Fan_reader_refuses_other_machines(string maker, string family, string bios, bool ok) => Assert.Equal(ok, ThinkPadFan.Supports(maker, family, bios));

    static Assessment Assess(bool elevated, bool driver, SataHealth? sata, LiveSample? live = null) => IssueEngine.Assess(
        new(DateTime.Now, elevated, new("LENOVO", "20RA", "ThinkPad E14", "", true, "", "", "", null, null, true), new("Intel", 4, 8, 2300), new(16, 1, []),
            [new(1, "Portable", "USB", "SSD", 1000, "", "Healthy", null, sata)], [], new("B", 50, 50, 1), [], [], [], new(0, 0, 0, null, null), [], driver),
        [live ?? new(DateTime.Now, 5, null, 60, 2000, false, 6, null, null, 90, true, [])]);

    [Theory] [InlineData(false, false, "admin", "driver")] [InlineData(true, false, null, "driver")] [InlineData(false, true, "admin", "admin")] [InlineData(true, true, null, null)]
    public void Unchecked_items_say_what_would_unlock_them(bool elevated, bool driver, string? drive, string? sensors)
    {
        var u = Assess(elevated, driver, null).NotChecked;
        Assert.Equal(drive, u.Single(x => x.Part == "drive-1").Needs); Assert.Equal(sensors, u.Single(x => x.Part == "cpu").Needs); Assert.Equal(sensors, u.Single(x => x.Part == "fan").Needs);
    }

    [Fact] public void Nothing_is_left_unchecked_when_all_is_read() =>
        Assert.Empty(Assess(true, true, new(5, 35, 100, 0, 0, 0, 0), new(DateTime.Now, 5, 55, 60, 2000, false, 6, null, 0, 90, true, [])).NotChecked);

    [Fact] public void Sata_problems_become_findings()
    {
        string[] Ids(SataHealth h) => [.. Assess(true, true, h).Issues.Where(i => i.Part == "drive-1").Select(i => $"{i.Id}:{i.Severity}")];
        Assert.Empty(Ids(new(5, 35, 100, 0, 0, 0, 0))); Assert.Empty(Ids(new(null, null, null, null, null, null, null)));
        Assert.Equal(["drive-1-wear:Fail", "drive-1-media:Watch"], Ids(new(100, 35, 100, 9, 2, 0, 0)));
        Assert.Equal(["drive-1-worn:Info"], Ids(new(5, 35, 100, 9, 0, 0, 0)));
    }
}
