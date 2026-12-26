using Fettle.Core;

public sealed class CleanupTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "fettle-test-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    static readonly DateTime Now = new(2027, 1, 1);

    /// <summary>A registry that exists only in the test.</summary>
    internal sealed class Fake : IRegistry
    {
        public readonly Dictionary<(string, string), object> All = []; public string? Refuse;
        static (string, string) K(string p, string n) => (p.ToUpperInvariant(), n.ToUpperInvariant());
        public object? Get(string p, string n) => All.GetValueOrDefault(K(p, n));
        public void Set(string p, string n, object v) { if (n == Refuse) throw new UnauthorizedAccessException("refused"); All[K(p, n)] = v; Names_.Add((p, n)); }
        public void Delete(string p, string n) => All.Remove(K(p, n));
        readonly HashSet<(string, string)> Names_ = [];
        public IReadOnlyList<string> Names(string p) => [.. Names_.Where(x => x.Item1 == p && All.ContainsKey(K(x.Item1, x.Item2))).Select(x => x.Item2)];
        public IReadOnlyList<string> Keys(string p) => [.. Names_.Where(x => x.Item1.StartsWith(p + @"\", StringComparison.OrdinalIgnoreCase)).Select(x => x.Item1[(p.Length + 1)..].Split('\\')[0]).Distinct()];
        public Dictionary<(string, string), string> Copy() => All.ToDictionary(k => k.Key, k => k.Value is byte[] b ? Convert.ToHexString(b) : k.Value.ToString()!);
    }
    const string UserRun = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", AllRun = @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run", UserSwitch = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    static readonly string[] Every = [.. CleanupCatalog.Tweaks.Select(t => t.Id)];
    static Fake Filled()
    {
        var r = new Fake(); r.Set(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 2); r.Set(@"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 1);
        r.Set(UserRun, "Spotify", "\"C:\\Users\\x y\\Spotify.exe\" --min"); r.Set(UserRun, "Fettle", "x"); r.Set(UserRun, "Notes", @"C:\Program Files\N\notes.exe /q"); r.Set(AllRun, "SecurityHealth", @"%windir%\system32\SecurityHealthSystray.exe"); r.Set(UserSwitch, "Notes", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        return r;
    }

    [Fact] public void Undo_puts_everything_back_exactly()
    {
        var r = Filled(); var before = r.Copy(); var c = new Cleanup(r, _dir, true); var ids = c.Startups().Select(s => s.Id).ToList();
        var done = c.Apply(Every, ids, Now); Assert.Empty(done.Failed); Assert.Equal(Every.Length + 3, done.Changed); Assert.All(CleanupCatalog.Tweaks, t => Assert.True(c.Done(t))); Assert.DoesNotContain(c.Startups(), s => s.Enabled);
        c.Apply(Every, ids, Now); // a second click must not overwrite the saved old values
        var undone = new Cleanup(r, _dir, true).Undo(); Assert.Empty(undone.Failed); Assert.Equal(done.Changed, undone.Changed); Assert.Equal(before, r.Copy()); Assert.Empty(c.Journal().Settings); Assert.Empty(c.Journal().Startups);
    }
    [Fact] public void Without_admin_nothing_for_the_whole_computer_changes()
    {
        var r = Filled(); var c = new Cleanup(r, _dir, false); var result = c.Apply(Every, [.. c.Startups().Select(s => s.Id)], Now);
        Assert.Contains(result.Failed, f => f.Contains("administrator")); Assert.Equal(2, r.Get(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start")); Assert.DoesNotContain(r.All.Keys, k => k.Item1.Contains(@"\POLICIES\")); Assert.True(c.Startups().Single(s => s.Name == "SecurityHealth").Enabled);
        Assert.Equal(0, r.Get(@"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled"));
    }
    [Fact] public void Only_what_was_chosen_changes() { var r = Filled(); var c = new Cleanup(r, _dir, true); Assert.Equal(2, c.Apply(["diagtrack", "nonsense"], ["user|Spotify", "user|Missing"], Now).Changed); Assert.True(c.Startups().Single(s => s.Name == "Notes").Enabled); Assert.Equal(1, r.Get(@"HKCU\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled")); }
    [Fact] public void Undo_respects_later_changes() { var r = Filled(); var c = new Cleanup(r, _dir, true); c.Apply(["diagtrack"], [], Now); r.Set(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 3); c.Undo(); Assert.Equal(3, r.Get(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start")); }
    [Fact] public void An_edited_journal_cannot_reach_other_keys()
    {
        var r = Filled(); var before = r.Copy(); Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "cleanup.json"), """{"Settings":[{"Tweak":"HKLM\\SOFTWARE\\Evil","Index":0,"Was":1},{"Tweak":"diagtrack","Index":7,"Was":1},{"Tweak":"diagtrack","Index":-1,"Was":1}],"Startups":[{"Id":"..\\evil|x","Was":"00"},{"Id":"user","Was":null},{"Id":null,"Was":"ZZ"}],"Apps":[]}""");
        new Cleanup(r, _dir, true).Undo(); Assert.Equal(before, r.Copy());
        File.WriteAllText(Path.Combine(_dir, "cleanup.json"), "{bad"); Assert.Empty(new Cleanup(r, _dir, true).Journal().Settings); Assert.True(File.Exists(Path.Combine(_dir, "cleanup.json.damaged")));
    }
    [Fact] public void A_refused_value_is_reported_and_can_still_be_undone() { var r = Filled(); var before = r.Copy(); r.Refuse = "HttpAcceptLanguageOptOut"; var c = new Cleanup(r, _dir, true); Assert.Contains("refused", Assert.Single(c.Apply(["ad-id"], [], Now).Failed)); c.Undo(); Assert.Equal(before, r.Copy()); }
    [Fact] public void Unexpected_values_are_left_alone() { var r = Filled(); r.Set(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", "text"); var c = new Cleanup(r, _dir, true); Assert.Single(c.Apply(["diagtrack"], [], Now).Failed); Assert.Equal("text", r.Get(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start")); }

    [Fact] public void Startup_list_is_read_like_task_manager()
    {
        var s = new Cleanup(Filled(), _dir, true).Startups(); Assert.Equal(["Spotify", "Notes", "SecurityHealth"], s.Select(x => x.Name)); Assert.Equal(["Spotify.exe", "notes.exe", "SecurityHealthSystray.exe"], s.Select(x => x.Program));
        Assert.Equal([true, false, false], s.Select(x => x.Tick)); Assert.All(s, x => Assert.True(x.Enabled)); Assert.Equal([false, false, true], s.Select(x => x.NeedsAdmin));
    }
    [Fact] public void Catalog_is_sound()
    {
        Assert.Equal(Every.Length, Every.Distinct().Count()); Assert.Equal(CleanupCatalog.Apps.Count, CleanupCatalog.Apps.Select(a => a.Package.ToLowerInvariant()).Distinct().Count());
        Assert.All(CleanupCatalog.Tweaks, t => { Assert.Contains(t.Group, new[] { "privacy", "ads", "speed" }); Assert.NotEmpty(t.Values); Assert.All(t.Values, v => Assert.Matches(@"^HK(CU|LM)\\", v.Path)); });
        foreach (var never in new[] { "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.WindowsTerminal", "Microsoft.DesktopAppInstaller", "Microsoft.SecHealthUI", "Microsoft.Xbox.TCUI", "Microsoft.XboxIdentityProvider", "MicrosoftWindows.Client.CBS" }) Assert.DoesNotContain(CleanupCatalog.Apps, a => a.Package == never);
        Assert.All(CleanupCatalog.Apps, a => Assert.Matches(@"^[A-Za-z0-9.\-]+$", a.Package));
    }
    [Fact] public void Apps_are_matched_and_needed_ones_left_alone()
    {
        const string P = "_8wekyb3d8bbwe";
        var l = Cleanup.Match([$"A|Store|Microsoft.BingNews_4.1_x64_{P}", $"A|Store|Microsoft.BingNews_4.2_x64_{P}", $"A|Store|Microsoft.WindowsAlarms_1.0_x64_{P}", $"A|Store|Microsoft.BingNewsPlus_1.0_x64_{P}", $"A|Store|Microsoft.WindowsStore_1.0_x64_{P}", "A|Store|Some.Game_1.0_x64__abc123", "A|Developer|Tool.Menu_1.0_x64__abc123",
            "A|Store|Microsoft.Paint'; evil", "", "junk", $"S|Microsoft.WindowsStore{P}|Microsoft Store", "S|Some.Game_abc123|My | Game", "S|Tool.Menu_abc123|Tool"]);
        Assert.Equal(["News", "Clock", "My | Game"], l.Apps.Select(x => x.Name)); Assert.Equal([true, false, false], l.Apps.Select(x => x.Tick)); Assert.Equal(["Microsoft Store", "Tool"], l.Kept);
        foreach (var no in new[] { "Microsoft.WindowsStore", "x'; evil", "", "Microsoft.HEVCVideoExtension", "AppUp.IntelGraphicsExperience", "MicrosoftWindows.Client.CBS" }) Assert.Throws<ArgumentException>(() => Cleanup.RemoveScript(no, true));
        Assert.DoesNotContain("AllUsers", Cleanup.RemoveScript("Microsoft.BingNews", false)); Assert.Contains("ProvisionedPackage", Cleanup.RemoveScript("Some.Game", true));
        Assert.All(CleanupCatalog.Apps, a => Assert.False(CleanupCatalog.Kept(a.Package)));
    }
    [Fact] public void Nothing_on_the_list_concerns_windows_update()
    {
        Assert.All(CleanupCatalog.Tweaks.SelectMany(t => t.Values), v => Assert.False(UpdateGuard.Concerns(v.Path), v.Path)); Assert.True(UpdateGuard.Concerns(@"HKLM\SYSTEM\CurrentControlSet\Services\wuauserv"));
        var r = Filled(); var c = new Cleanup(r, _dir, true); c.Apply(Every, [], Now); Assert.Empty(UpdateGuard.Problems(r)); Assert.Equal(1, r.Get(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry"));
        r.Set(@"HKLM\SYSTEM\CurrentControlSet\Services\wuauserv", "Start", 4); r.Set(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate", 1); Assert.Equal(2, UpdateGuard.Problems(r).Count);
    }
    [Fact] public void A_stricter_setting_from_before_is_left_alone() { var r = Filled(); r.Set(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0); var c = new Cleanup(r, _dir, true); c.Apply(["diagnostics"], [], Now); Assert.Equal(0, r.Get(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry")); Assert.True(c.Done(CleanupCatalog.Tweaks.First(t => t.Id == "diagnostics"))); }
    [Fact] public void Every_step_reports_its_start_and_end()
    {
        var r = Filled(); r.Refuse = "HttpAcceptLanguageOptOut"; var s = new List<CleanupStep>(); new Cleanup(r, _dir, true).Apply(["ad-id", "diagtrack"], ["user|Spotify"], Now, s.Add);
        Assert.Equal(["tweak:diagtrack working", "tweak:diagtrack done", "tweak:ad-id working", "tweak:ad-id failed", "startup:user|Spotify working", "startup:user|Spotify done"], s.Select(x => $"{x.Id} {x.State}"));
    }
}
