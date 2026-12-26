using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Fettle.Core;

namespace Fettle.App;

/// <summary>Connects the clean-up rules to this computer. With FETTLE_DATA set it is a rehearsal: it works on a copy of the keys and removes no app.</summary>
internal sealed partial class WindowsCleanup
{
    public static bool Trial => Data.Custom is not null;
    private static bool Admin => Trial ? Environment.GetEnvironmentVariable("FETTLE_ADMIN") != "0" : SnapshotReader.IsElevated();
    private readonly Cleanup _rules = new(new WindowsRegistry(Trial ? @"Software\FettleTrial\Registry" : null), Data.Folder, Admin);
    private readonly SemaphoreSlim _one = new(1);

    /// <summary>How many programs start with Windows.</summary>
    public int Startups => _rules.Startups().Count;

    public object Scan()
    {
        var j = _rules.Journal(); var (mine, all) = (Installed(false), Admin ? Installed(true) : new([], []));
        return new
        {
            admin = Admin, trial = Trial, otherAccount = !Trial && !SamePerson(),
            tweaks = CleanupCatalog.Tweaks.Select(t => new { t.Id, t.Group, t.Title, t.Effect, t.Tick, t.NeedsAdmin, done = _rules.Done(t) }),
            startups = _rules.Startups(), apps = mine.Apps, everyone = all.Apps, kept = mine.Kept, trials = Trials(), updates = UpdateGuard.Problems(Real),
            lowLatency = LowLatency(), last = j.Last, undo = j.Settings.Select(s => s.Tweak).Distinct().Count() + j.Startups.Count, removed = j.Apps.Select(a => a.Name).Distinct()
        };
    }

    public object Apply(string[] tweaks, string[] startups, string[] apps, bool everyone, Action<CleanupStep> step)
    {
        if (!_one.Wait(0)) throw new InvalidOperationException("A clean-up is already running.");
        try
        {
            if (!Trial && !SamePerson()) throw new InvalidOperationException("Fettle is running under another account than the one signed in, so it would change the wrong one.");
            if (everyone && !Admin) throw new InvalidOperationException("Removing apps for everyone needs administrator rights.");
            var before = UpdateGuard.Problems(Real);
            var r = _rules.Apply(tweaks, startups, DateTime.Now, step); var changed = r.Changed; var failed = r.Failed.ToList();
            foreach (var a in Installed(everyone).Apps.Where(a => apps.Contains(a.Id)))
            {
                step(new("app:" + a.Id, "working"));
                try { if (!Trial) PowerShell(Cleanup.RemoveScript(a.Id, everyone), TimeSpan.FromMinutes(5)); _rules.Removed(a.Name, everyone, DateTime.Now); changed++; step(new("app:" + a.Id, "done")); }
                catch (InvalidOperationException e) { failed.Add($"{a.Name}: {e.Message}"); step(new("app:" + a.Id, "failed", e.Message)); }
            }
            step(new("check", "working"));
            // Nothing on the list concerns Windows Update. This proves it on this very computer.
            var broken = UpdateGuard.Problems(Real).Except(before).ToList();
            return new { changed, failed, broken, scan = Scan() };
        }
        finally { _one.Release(); }
    }

    public object Undo()
    {
        if (!_one.Wait(0)) throw new InvalidOperationException("A clean-up is already running.");
        try { var r = _rules.Undo(); return new { undone = true, r.Changed, r.Failed, scan = Scan() }; } finally { _one.Release(); }
    }

    /// <summary>The real settings, also in a rehearsal. Only read.</summary>
    private static readonly WindowsRegistry Real = new();

    private static List<string> Trials()
    {
        const string Key = @"\Microsoft\Windows\CurrentVersion\Uninstall";
        return [.. new[] { @"HKLM\SOFTWARE" + Key, @"HKLM\SOFTWARE\WOW6432Node" + Key, @"HKCU\Software" + Key }.SelectMany(k => Real.Keys(k).Select(n => Real.Get($@"{k}\{n}", "DisplayName") as string)).OfType<string>().Where(CleanupCatalog.Trial).Distinct().Order()];
    }

    private static AppList Installed(bool everyone) => Cleanup.Match(PowerShell(Cleanup.ListScript(everyone && !Trial), TimeSpan.FromMinutes(1)).Split('\n'));

    private static string PowerShell(string script, TimeSpan limit)
    {
        var home = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
        var start = new ProcessStartInfo(Path.Combine(home, "powershell.exe")) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = home };
        // Fettle may be running as administrator, so only Windows' own modules may load.
        start.Environment["PSModulePath"] = Path.Combine(home, "Modules");
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue'; " + script)) }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync(); var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(limit)) { p.Kill(true); throw new InvalidOperationException("Windows took too long to answer."); }
        if (p.ExitCode != 0) throw new InvalidOperationException(error.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "Windows refused.");
        return output.Result;
    }

    /// <summary>Whether Windows' Low Latency Profile is on. Fettle only looks: Windows has no official switch for it.</summary>
    private static string LowLatency()
    {
        ulong stamp = 0;
        return RtlQueryFeatureConfiguration(60716524, 1, ref stamp, out var f) == 0 ? (f.State >> 4 & 3) switch { 2 => "on", 1 => "off", _ => "unknown" } : "unknown";
    }

    /// <summary>False when somebody else's administrator password was used: "current user" would then be the wrong person.</summary>
    private static bool SamePerson()
    {
        if (!WTSQuerySessionInformation(0, -1, 5, out var name, out _)) return true;
        try { return string.Equals(Marshal.PtrToStringUni(name), Environment.UserName, StringComparison.OrdinalIgnoreCase); } finally { WTSFreeMemory(name); }
    }

    private struct Feature { public uint Id, State, Payload; }
    [LibraryImport("ntdll.dll")] private static partial int RtlQueryFeatureConfiguration(uint id, uint type, ref ulong stamp, out Feature feature);
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformation(nint server, int session, int what, out nint text, out int bytes);
    [LibraryImport("wtsapi32.dll")] private static partial void WTSFreeMemory(nint memory);
}
