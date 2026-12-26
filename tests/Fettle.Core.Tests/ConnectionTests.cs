using Fettle.Core;

public sealed class ConnectionRules
{
    static TestResult Wifi(int lost, double ms, double? dbm = -50) => ConnectionTests.JudgeWifi([.. Enumerable.Range(0, 100).Select(i => i < lost ? (double?)null : ms)], dbm, 866);
    [Theory] [InlineData(0, 4, -50d, "pass", "Link speed 866")] [InlineData(4, 4, -80d, "pass", "weak")] [InlineData(5, 4, -50d, "watch", "does not explain")] [InlineData(20, 4, -82d, "watch", "Move closer")] [InlineData(0, 60, null, "watch", "60 ms")]
    public void Wifi_is_judged(int lost, double ms, double? dbm, string outcome, string text) { var r = Wifi(lost, ms, dbm); Assert.Equal(outcome, r.Outcome); Assert.Contains(text, r.Summary); }
    [Fact] public void Spikes_are_found() => Assert.Equal("watch", ConnectionTests.JudgeWifi([.. Enumerable.Range(0, 100).Select(i => (double?)(i % 10 == 0 ? 400 : 3))], null, null).Outcome);
    [Fact] public void Silence_is_no_result() { Assert.Throws<InvalidOperationException>(() => Wifi(100, 0)); Assert.Throws<InvalidOperationException>(() => ConnectionTests.JudgeBluetooth(0, 0)); }
    [Fact] public void Bluetooth_counts_devices() { Assert.Contains("1 connected device and 2 others heard", ConnectionTests.JudgeBluetooth(1, 2).Summary); Assert.Contains("works: 1 device heard nearby", ConnectionTests.JudgeBluetooth(0, 1).Summary); Assert.Contains("works: 2 connected devices.", ConnectionTests.JudgeBluetooth(2, 0).Summary); }

    // Sockets 1 (USB-C) and 2 are pairs of a USB 2 and a USB 3 port. Port 7 is the camera, inside.
    static List<RawPort> Ports(int s1 = 0, int s13 = 0, int s2 = 0) => [new("H", 1, true, true, "H", 13, s1, s1 == 1 ? 480 : 0), new("H", 13, true, true, "H", 1, s13, s13 == 1 ? 5000 : 0), new("H", 2, true, false, "H", 14, s2, s2 == 1 ? 480 : 0), new("H", 14, true, false, "H", 2, 0, 0), new("H", 7, false, false, "H", 0, 1, 480)];
    static UsbWatch Watch(params List<RawPort>[] steps) { var w = new UsbWatch(); foreach (var s in steps) w.Update(s); return w; }

    [Fact] public void A_socket_is_two_ports_and_inside_devices_do_not_count() { var w = Watch(Ports()); Assert.Equal(2, w.Sockets.Count); Assert.Single(w.Sockets, s => s.TypeC); Assert.DoesNotContain(w.Sockets, s => s.InUse); }
    [Fact] public void Sockets_are_remembered_after_unplugging()
    {
        var w = Watch(Ports(), Ports(s13: 1), Ports(), Ports(s2: 1), Ports()); Assert.All(w.Sockets, s => Assert.True(s.Worked && !s.InUse));
        var r = w.Judge(true); Assert.Equal("pass", r.Outcome); Assert.Contains("2 USB sockets worked (5 Gbit/s, 480 Mbit/s).", r.Summary);
    }
    [Fact] public void Trouble_and_the_users_word_count()
    {
        Assert.Equal("fail", Watch(Ports(s1: 1), Ports(s2: 4)).Judge(true).Outcome); Assert.Equal("watch", Watch(Ports(s1: 1), Ports(s2: 2), Ports()).Judge(true).Outcome);
        Assert.Equal("pass", Watch(Ports(s1: 1), Ports(s2: 2), Ports(s2: 1)).Judge(true).Outcome); Assert.Equal("fail", Watch(Ports(s1: 1)).Judge(false).Outcome);
        Assert.Contains("firmware lists 2", Watch(Ports(s1: 1)).Judge(true).Summary); Assert.Throws<InvalidOperationException>(() => Watch(Ports()).Judge(true)); Assert.Contains("0 USB sockets worked.", Watch(Ports()).Judge(false).Summary);
    }
    [Fact] public void Real_ports_can_be_read() { foreach (var p in UsbPorts.Read()) { Assert.InRange(p.Port, 1, 255); Assert.InRange(p.Status, 0, 10); } }
}
