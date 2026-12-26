using Fettle.Core;
using Microsoft.Win32;

public class UpkeepTests
{
    [Fact] public void Winget_table_is_read_by_its_columns()
    {
        const string T = "\r   - \r   \\ \rName              Id             Version  Available Source\r\n------------------------------------------------------\r\nGit               Git.Git        2.55.0.5 2.56.1.2  winget\r\nPDF24 Creator 11  XPFD51H3VQZFM0 11.35.0  11.36.1   msstore\r\n微信 App          Tencent.WeChat < 3.9    4.0.1     winget\r\nBad               Cut.Off…       1        2         winget\r\n34 upgrades available.\r\n";
        var l = Upkeep.Winget(T); Assert.Equal(["Git.Git", "XPFD51H3VQZFM0", "Tencent.WeChat"], l.Select(x => x.Id)); Assert.Equal("微信 App", l[2].Name); Assert.Equal("2.55.0.5 to 2.56.1.2", l[0].Note); Assert.Equal("msstore", l[1].Source); Assert.All(l, x => Assert.False(x.Tick));
        Assert.Empty(Upkeep.Winget("")); Assert.Empty(Upkeep.Winget("No installed package found."));
    }
    [Theory]
    [InlineData("  ██████▒▒▒▒  12.0 MB / 24.0 MB", .5)] [InlineData("1,5 GB / 3,0 GB", .5)] [InlineData("512 KB / 1.00 MB", .5)] [InlineData("███  40%", .4)] [InlineData("\t12% complete.", .12)] [InlineData("Analyse: 100 % abgeschlossen", 1.0)] [InlineData("Starting package install...", null)] [InlineData("-", null)]
    public void Progress_is_read_in_any_language(string line, double? expected) => Assert.Equal(expected, Upkeep.Progress(line));

    [Fact] public void A_bar_that_is_moved_letter_by_letter_reads_as_a_whole()
    {
        var s = new ConsoleScreen(60, 5); s.Write("\x1b[?25l\x1b[2J\x1b[m\x1b[HFound Git\r\n  \x1b[38;2;1;2;3m██▒▒  12.0 MB / 24.0 MB"); Assert.Equal(.5, Upkeep.Progress(s.Line)); Assert.Equal("12.0 MB of 24.0 MB", Upkeep.Amount(s.Line));
        s.Write("\x1b[2;10H8"); s.Write("\x1b]0;title\a"); Assert.Equal(.75, Upkeep.Progress(s.Line)); // only one digit is sent
        Assert.Equal(1, Upkeep.Progress("24.0 MB / 24.0 MB")); s.Write("\r\x1b[KDone\r\n1\r\n2\r\n3\r\n4\r\n5"); Assert.Equal(["1", "2", "3", "4", "5"], s.Lines);
    }
    [Fact] public void Only_microsofts_own_catalogues_are_used()
    {
        const string W = "{\"Arg\":\"https://cdn.winget.microsoft.com/cache\",\"Identifier\":\"Microsoft.Winget.Source_8wekyb3d8bbwe\",\"Name\":\"winget\"}", S = "{\"Arg\":\"https://storeedgefd.dsx.mp.microsoft.com/v9.0\",\"Identifier\":\"StoreEdgeFD\",\"Name\":\"msstore\"}";
        Assert.Equal(["msstore", "winget"], Upkeep.OfficialSources(S + "\r\n" + W + "\r\n").Order());
        foreach (var bad in new[] { W.Replace("https", "http"), W.Replace("cdn.winget.microsoft.com", "cdn.winget.microsoft.com.evil.example"), W.Replace("_8wekyb3d8bbwe", "_x"), W.Replace("\"winget\"", "\"other\""), "junk", "{broken" }) Assert.Empty(Upkeep.OfficialSources(bad));
        Assert.True(Upkeep.HasInstaller("  Installer SHA256: " + new string('a', 64))); Assert.False(Upkeep.HasInstaller("No applicable installer found")); Assert.True(Upkeep.IsWindowsPackage("  Installer Type: msix\r\n  x")); Assert.False(Upkeep.IsWindowsPackage("Installer Type: wix"));
        Assert.Equal("nodejs.org", Upkeep.Host("Downloading https://nodejs.org/dist/x.msi")); Assert.Null(Upkeep.Host("http://a.b/"));
    }
    [Fact] public void A_cleanup_reports_what_it_really_freed()
    {
        const ulong MB = 1 << 20; Assert.Equal((true, "Freed 100 MB."), DiskCleaner.Outcome(100 * MB, 0)); Assert.False(DiskCleaner.Outcome(980 * MB, 975 * MB).Ok); Assert.StartsWith("Freed 60 MB. 40 MB is still there.", DiskCleaner.Outcome(100 * MB, 40 * MB).Text); Assert.True(DiskCleaner.Outcome(0, 0).Ok);
    }
    [Fact] public void Reads_the_error_number_of_a_package()
    {
        Assert.False(Upkeep.WingetEnd(Upkeep.ErrorCode("Deployment failed with HRESULT: 0x80073D02, The package could not be installed"))!.Value.Ok); Assert.Equal(unchecked((int)0x80004005), Upkeep.ErrorCode("Something else")); Assert.NotNull(Upkeep.WingetEnd(unchecked((int)0x80072EE2)));
    }
    [Fact] public void Silence_is_not_an_answer()
    {
        Assert.False(Upkeep.Answered(0, "\r   - \r   \\ \r\n")); Assert.False(Upkeep.Answered(unchecked((int)0xC0000005), "No installed package found")); Assert.False(Upkeep.Answered(1, "")); Assert.True(Upkeep.Answered(0, "No installed package found matching input criteria.")); Assert.True(Upkeep.Answered(unchecked((int)0x8A150014), "No installed package found"));
    }
    [Fact] public void Only_package_names_reach_the_updater() { Assert.True(Upkeep.IsPackage("Microsoft.VCRedist.2015+.x64")); foreach (var bad in new[] { "--override", "a b", "a\"b", "a|b", "" }) Assert.False(Upkeep.IsPackage(bad)); Assert.True(Upkeep.WingetEnd(unchecked((int)0x8A150109))!.Value.Ok); Assert.Null(Upkeep.WingetEnd(5)); }
    [Fact] public void Windows_own_cleaner_deletes_only_what_it_is_pointed_at()
    {
        var dir = Directory.CreateTempSubdirectory().FullName; var root = @"Software\FettleTrial\Test" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "a.tmpx"), new byte[300_000]); File.WriteAllText(Path.Combine(dir, "keep.txt"), "x");
            using var caches = Registry.CurrentUser.CreateSubKey(root); using (var k = caches.CreateSubKey("Mine")) { k.SetValue("", "{C0E13E61-0CC6-11d1-BBB6-0060978B2AE6}"); k.SetValue("Folder", dir); k.SetValue("FileList", "*.tmpx"); k.SetValue("Flags", 0); }
            ulong? Run(bool delete, string name = "Mine") { ulong? r = null; Exception? x = null; var t = new Thread(() => { try { r = DiskCleaner.Run(caches, name, Path.GetPathRoot(dir)!, delete, _ => true); } catch (Exception e) { x = e; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); return x is null ? r : throw x; }
            Assert.True(Run(false) >= 300_000); Assert.True(File.Exists(Path.Combine(dir, "a.tmpx")));
            Assert.True(Run(true) >= 300_000); Assert.False(File.Exists(Path.Combine(dir, "a.tmpx"))); Assert.True(File.Exists(Path.Combine(dir, "keep.txt")));
            Assert.Null(Run(false, "Missing"));
        }
        finally { Directory.Delete(dir, true); Registry.CurrentUser.DeleteSubKeyTree(root, false); }
    }
    [Fact] public void Downloads_and_reset_files_are_never_offered() => Assert.DoesNotContain(DiskCleaner.Kinds, k => k.Key is "DownloadsFolder" or "Windows ESD installation files" or "Language Pack" or "User file versions" || k.Tick && k.Key is "Recycle Bin" or "Previous Installations");

    const string Bat = ThinkPadCharging.Settings + @"\ABC";
    static (CleanupTests.Fake R, List<(uint, uint)> Sent, ThinkPadCharging C) Pad(Func<uint, uint, uint>? answer = null)
    {
        var r = new CleanupTests.Fake(); r.Set(Bat, "ChargeStartPercentage", 85); r.Set(Bat, "ChargeStopPercentage", 90); r.Set(Bat, "ChargeStartControl", 1); r.Set(Bat, "ChargeStopControl", 1);
        var sent = new List<(uint, uint)>(); return (r, sent, new(r, (c, v) => { sent.Add((c, v)); return answer?.Invoke(c, v) ?? 0; }));
    }
    [Fact] public void Charge_limit_is_sent_to_the_driver_and_saved()
    {
        var (r, sent, c) = Pad(); Assert.Equal(new ChargeLimit(true, 85, 90), c.Read()); c.Apply(new(true, 75, 80));
        Assert.Equal([(0x22261Cu, 0x101u), (0x222638u, 0x150u), (0x222630u, 0x14Bu)], sent); Assert.Equal(new ChargeLimit(true, 75, 80), c.Read());
        sent.Clear(); c.Apply(new(false, 0, 0)); Assert.Equal([(0x222638u, 0u), (0x222630u, 0u), (0x22261Cu, 0u)], sent); Assert.Equal(new ChargeLimit(false, 75, 80), c.Read());
    }
    [Fact] public void A_refused_limit_leaves_the_old_one()
    {
        var (r, sent, c) = Pad((code, v) => v == 0x150 ? 0x80000000 : 0); Assert.Throws<InvalidOperationException>(() => c.Apply(new(true, 75, 80)));
        Assert.Equal(new ChargeLimit(true, 85, 90), c.Read()); Assert.Equal((0x222630u, 0x155u), sent[^1]);
        foreach (var bad in new[] { new ChargeLimit(true, 30, 80), new(true, 80, 82), new(true, 90, 100) }) Assert.Throws<ArgumentException>(() => c.Apply(bad));
        r.Set(ThinkPadCharging.Settings + @"\DEF", "ChargeStartPercentage", 1); r.Set(ThinkPadCharging.Settings + @"\DEF", "ChargeStopPercentage", 1); Assert.Null(c.Read());
    }
    [Fact] public void Resting_keeps_the_present_charge_within_safe_bounds()
    {
        Assert.Null(Charging.Rest(49)); Assert.Equal(new ChargeLimit(true, 45, 50), Charging.Rest(50)); Assert.Equal(new ChargeLimit(true, 83, 88), Charging.Rest(88.7)); Assert.Equal(new ChargeLimit(true, 90, 95), Charging.Rest(100));
        Assert.Null(Charging.Limit(100)); Assert.Null(Charging.Limit(20)); Assert.Equal(75, Charging.Limit(80)!.Start);
        Assert.True(Charging.FullIsDone(50, false)); Assert.False(Charging.FullIsDone(98, true)); Assert.True(Charging.FullIsDone(99, true)); Assert.Equal("Lenovo Vantage", Charging.MakersApp("LENOVO")); Assert.Null(Charging.MakersApp("Nobody"));
        Assert.Contains("resting", Charging.Now(new(DateTime.Now, true, 88, 30, 34, 0))); Assert.Contains("too weak", Charging.Now(new(DateTime.Now, true, 88, 30, 34, -9)));
    }
}
