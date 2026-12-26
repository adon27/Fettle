using Fettle.Core;

public class SelfCheckTests
{
    static readonly Snapshot Bare = new(new(2027, 1, 1), false, new("ACER", "X1", "Swift", "SECRET123", false, "Windows 10", "19045", "1.0", null, null, null), new("Unknown processor", 0, 0, 0), new(0, null, []), [], [], null, [], [], [], null, ["Drive details"]);

    [Fact] public void An_unreadable_laptop_gives_missing_and_never_zero()
    {
        var t = SelfCheck.Text("1.0", Bare, [], 2.5, null, ["Window: gone"]);
        Assert.Equal(17, t.Split('\n').Count(l => l.StartsWith("MISSING"))); Assert.DoesNotContain("ok  ", t); Assert.Contains("ERROR    could not be read: Drive details", t); Assert.Contains("ERROR    Window: gone", t);
    }
    [Fact] public void The_serial_number_is_never_in_it() => Assert.DoesNotContain("SECRET123", SelfCheck.Text("1.0", Bare, [], 1, "1", []));
    [Fact] public void Readings_are_shown_with_units()
    {
        var s = Bare with { Cpu = new("AMD Ryzen 5", 6, 12, 2100), Battery = new("b", 50, 40, null), System = Bare.System with { IsLaptop = true } };
        var t = SelfCheck.Text("1.0", s, [new(DateTime.Now, 12.34, 61, null, 2100, false, 4, null, null, 80, true, [])], 1, "159.0", []);
        Assert.Contains("61 °C", t); Assert.Contains("12.3 %", t); Assert.Contains("80 % of new, unknown cycles", t); Assert.Contains("MISSING  Fan", t);
    }
}
