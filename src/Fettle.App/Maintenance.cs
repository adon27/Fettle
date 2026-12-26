using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.Json;
using Fettle.Core;
using Microsoft.Win32;

namespace Fettle.App;

/// <summary>Runs Windows' own tools for the Maintenance page, one job at a time. With FETTLE_DATA set it looks, but only pretends to change things.</summary>
internal sealed class Maintenance
{
    public const string CleanerArgument = "--disk-cleaner";
    private static bool Trial => Data.Custom is not null;
    private static bool Admin => Trial ? Environment.GetEnvironmentVariable("FETTLE_ADMIN") != "0" : SnapshotReader.IsElevated();
    private readonly SemaphoreSlim _one = new(1);
    private readonly Dictionary<string, IReadOnlyList<UpkeepItem>> _seen = [];
    private volatile bool _stop;
    public bool Busy => _one.CurrentCount == 0;
    public void Stop() => _stop = true;

    public object Scan(string part)
    {
        var items = part switch
        {
            "apps" => Apps(),
            "windows" => WindowsUpdates.Search(true, () => false),
            "disk" => Cleaner(false, [.. DiskCleaner.Kinds.Where(k => Admin || !k.NeedsAdmin).Select(k => k.Key)], _ => { }),
            "drives" => Volumes(),
            _ => throw new ArgumentException("Unknown list.")
        };
        lock (_seen) _seen[part] = items;
        return new { part, admin = Admin, trial = Trial, items, restart = part == "windows" && WindowsUpdates.RestartNeeded(), more = part == "disk" && !Admin };
    }

    /// <summary>Only what the last scan listed can be chosen, so the page cannot ask for anything else.</summary>
    public object Run(string part, string[] ids, Action<UpkeepStep> step)
    {
        if (!_one.Wait(0)) throw new InvalidOperationException("Something else is still running.");
        try
        {
            _stop = false;
            UpkeepItem[] chosen; lock (_seen) chosen = [.. _seen.GetValueOrDefault(part, []).Where(i => ids.Contains(i.Id) && !i.Blocked)];
            if (chosen.Length == 0) throw new ArgumentException("Nothing was chosen.");
            if (chosen.Any(c => c.NeedsAdmin) && !Admin) throw new InvalidOperationException("This needs administrator rights.");
            // A laptop that dies half way through an update may not start again.
            if (part == "windows" && !Trial && PowerReader.Read() is { OnAc: false }) throw new InvalidOperationException("Connect the charger first. Updates must not stop half way.");
            using var awake = PowerReader.StayAwake();
            if (part == "apps") AppUpdater.Run(chosen, Admin, Trial, step, () => _stop);
            else if (Trial) Pretend(chosen, step);
            else if (part == "windows") WindowsUpdates.Install([.. chosen.Select(c => c.Id)], step, () => _stop);
            else if (part == "disk") Cleaner(true, [.. chosen.Select(c => c.Id)], step);
            else foreach (var c in chosen) { if (_stop) break; Optimise(c, step); }
            return new { stopped = _stop, trial = Trial, restart = part == "windows" && WindowsUpdates.RestartNeeded() };
        }
        finally { _one.Release(); }
    }

    private void Pretend(UpkeepItem[] items, Action<UpkeepStep> step)
    {
        foreach (var i in items) { for (var p = 0; p <= 10; p++) { if (_stop) return; step(new(i.Id, "working", p / 10d, "Rehearsal")); Thread.Sleep(120); } step(new(i.Id, "done", 1, "Rehearsal, nothing was changed")); }
    }

    /// <summary>Whom each app is installed for decides which installer fits and whether it needs permission.</summary>
    private static IReadOnlyList<UpkeepItem> Apps()
    {
        var winget = AppUpdater.Winget(); var official = AppUpdater.Sources();
        // Several wingets started in the same moment can end without a word. Silence must not read as "up to date".
        string Answer(params string[] args)
        {
            for (var tries = 1; ; tries++)
            {
                var (code, output) = Tool(winget, args, null, TimeSpan.FromMinutes(3));
                if (Upkeep.Answered(code, output)) return output;
                if (tries == 3) throw new InvalidOperationException("Windows' package manager did not answer. Look again in a moment.");
                Thread.Sleep(tries * 700);
            }
        }
        IReadOnlyList<UpkeepItem> Ask(params string[] more) => Upkeep.Winget(Answer(["upgrade", "--include-unknown", "--disable-interactivity", "--accept-source-agreements", .. more]));
        if (official.Count == 0) throw new InvalidOperationException("Microsoft's app catalogues are not set up on this laptop, so Fettle does not look elsewhere.");
        var all = Ask(); if (all.Count == 0) return all;
        var user = Task.Run(() => Ask("--scope", "user")); Thread.Sleep(300); var machine = Task.Run(() => Ask("--scope", "machine"));
        var mine = user.GetAwaiter().GetResult().Select(a => a.Id).ToHashSet(); var everyone = machine.GetAwaiter().GetResult().Select(a => a.Id).ToHashSet();
        string About(UpkeepItem a, params string[] more) => Answer(["show", "--id", a.Id, "--exact", "--source", a.Source, "--disable-interactivity", "--accept-source-agreements", .. more]);
        bool Has(UpkeepItem a, params string[] more) => Upkeep.HasInstaller(About(a, more));
        var portable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Packages");
        UpkeepItem Own(UpkeepItem a)
        {
            if (Directory.Exists(portable) && Directory.EnumerateDirectories(portable, a.Id + "_*").Any() && Has(a) && !Has(a, "--installer-type", "zip") && !Has(a, "--installer-type", "portable"))
                return a with { Kind = "user", Blocked = true, Note = a.Note + ". You have the zip version, and the maker now offers only an installer. To move over, uninstall it and install the new one." };
            // Some apps are listed for one user, but their update is for the whole laptop and needs permission.
            return a with { Kind = Upkeep.IsWindowsPackage(About(a)) || !Has(a, "--scope", "user") && Has(a, "--scope", "machine") ? "" : "user" };
        }
        return [.. all.Where(a => official.Contains(a.Source)).AsParallel().AsOrdered().WithDegreeOfParallelism(3).Select(a => everyone.Contains(a.Id) ? a with { Kind = "machine" } : mine.Contains(a.Id) ? Own(a) : a)];
    }

    private static List<UpkeepItem> Volumes()
    {
        var disks = new Dictionary<string, string>();
        try
        {
            using var drives = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId,MediaType,BusType FROM MSFT_PhysicalDisk"); var media = drives.Get().Cast<System.Management.ManagementBaseObject>().ToDictionary(d => $"{d["DeviceId"]}", d => Convert.ToInt32(d["MediaType"]));
            using var parts = new System.Management.ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT DriveLetter,DiskNumber FROM MSFT_Partition");
            foreach (var p in parts.Get()) if (Convert.ToChar(p["DriveLetter"]) is var c && char.IsLetter(c)) disks[$"{c}:"] = media.GetValueOrDefault($"{p["DiskNumber"]}") switch { 3 => "hdd", 4 => "ssd", _ => "" };
        }
        catch (System.Management.ManagementException) { }
        var last = new Dictionary<string, DateTime>();
        try
        {
            using var log = new EventLogReader(new EventLogQuery("Application", PathType.LogName, "*[System[Provider[@Name='Microsoft-Windows-Defrag'] and EventID=258]]") { ReverseDirection = true });
            for (var i = 0; i < 50 && log.ReadEvent() is { } e; i++) using (e) foreach (var d in disks.Keys) if (e.Properties.Count > 1 && $"{e.Properties[1].Value}".Contains($"({d})") && e.TimeCreated is { } t) last.TryAdd(d, t);
        }
        catch (EventLogException) { }
        return [.. System.IO.DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat is "NTFS" or "ReFS").Select(d => d.Name[..2]).Select(d => new UpkeepItem(d, disks.GetValueOrDefault(d) switch { "ssd" => $"{d} SSD", "hdd" => $"{d} hard disk", _ => d },
            (disks.GetValueOrDefault(d) switch { "ssd" => "Tells the SSD which space is free (TRIM). It is not defragmented without need, because that only wears it.", "hdd" => "Puts the pieces of files back together. This can take hours.", _ => "Windows picks what suits this drive." })
            + (last.TryGetValue(d, out var t) ? $" Last done {t.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}." : ""), false, NeedsAdmin: true, Kind: disks.GetValueOrDefault(d, "")))];
    }

    private void Optimise(UpkeepItem volume, Action<UpkeepStep> step)
    {
        step(new(volume.Id, "working", null, "Starting"));
        var (code, output) = Tool(Path.Combine(Environment.SystemDirectory, "defrag.exe"), [volume.Id, "/O", "/U"], line => { if (Upkeep.Progress(line) is { } p) step(new(volume.Id, "working", p, line.Split(':')[0].Trim() is { Length: > 3 and < 40 } name && !name.Contains('%') ? name : null)); }, TimeSpan.FromHours(12), () => _stop);
        if (_stop && code != 0) return;
        step(code == 0 ? new(volume.Id, "done", 1) : new(volume.Id, "failed", null, output.Split('\r', '\n').Select(l => l.Trim()).LastOrDefault(Upkeep.Sentence) ?? $"Windows reported error {code}."));
    }

    /// <summary>Runs a console tool and hands over each line as it is written, also those that a tool overwrites to move its bar.</summary>
    internal static (int Code, string Output) Tool(string file, string[] args, Action<string>? line, TimeSpan limit, Func<bool>? stop = null)
    {
        var start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = Environment.SystemDirectory };
        foreach (var a in args) start.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(start)!; } catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException(file == "winget" ? "Windows' package manager (winget) is not available here. Install \"App Installer\" from the Microsoft Store." : "Windows could not start its own tool."); }
        using var _ = p; p.StandardInput.Close();
        var all = new StringBuilder(); var now = new StringBuilder(); var last = 0L;
        void End() { var text = now.ToString().Trim(); now.Clear(); if (text.Length > 0 && line is not null && (Environment.TickCount64 - last > 150 || Upkeep.Progress(text) is null or 1)) { last = Environment.TickCount64; line(text); } }
        var reading = Task.Run(() => { int c; while ((c = p.StandardOutput.Read()) >= 0) { if (c == 0) continue; all.Append((char)c); if (c is '\r' or '\n' or '\b') End(); else now.Append((char)c); } End(); });
        var clock = Stopwatch.StartNew();
        while (!p.WaitForExit(200)) if (clock.Elapsed > limit || stop?.Invoke() == true) { p.Kill(true); if (stop?.Invoke() != true) throw new InvalidOperationException("Windows took too long to answer."); }
        reading.Wait(TimeSpan.FromSeconds(10));
        return (p.ExitCode, all.ToString());
    }

    // ---- disk clean-up ----------------------------------------------------------
    // Windows' cleaners are old plug-ins. They run in a second Fettle, so a crash in one of them cannot close the app.
    private sealed record Line(string Id, ulong? Bytes, ulong Freed, string State, string? Why = null);

    public static int CleanerChild(bool delete, string[] keys)
    {
        using var output = Console.OpenStandardOutput(); var stopped = false; var last = 0L;
        void Say(Line l) { try { output.Write([.. JsonSerializer.SerializeToUtf8Bytes(l), (byte)'\n']); output.Flush(); } catch (IOException) { stopped = true; } }
        // Closing the input is how Fettle says stop, and it also happens when Fettle ends.
        new Thread(() => { while (Console.In.Read() >= 0) { } stopped = true; }) { IsBackground = true }.Start();
        using var caches = Registry.LocalMachine.OpenSubKey(DiskCleaner.Caches);
        if (caches is null) return 1;
        foreach (var key in keys.Where(k => DiskCleaner.Kinds.Any(x => x.Key == k)))
        {
            if (stopped) return 0;
            Say(new(key, null, 0, "working"));
            try
            {
                var bytes = DiskCleaner.Run(caches, key, Path.GetPathRoot(Environment.SystemDirectory)!, delete, done => { if (Environment.TickCount64 - last > 200) { last = Environment.TickCount64; Say(new(key, null, done, "working")); } return !stopped; });
                if (!delete || stopped) { Say(new(key, bytes ?? 0, 0, stopped ? "stopped" : "done")); continue; }
                // Windows' cleaners do not say when files stay behind, so measure again instead of believing them.
                var left = DiskCleaner.Run(caches, key, Path.GetPathRoot(Environment.SystemDirectory)!, false, _ => !stopped) ?? 0;
                var (ok, text) = DiskCleaner.Outcome(bytes ?? 0, left);
                Say(new(key, bytes ?? 0, 0, ok ? "done" : "failed", text));
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidCastException or UnauthorizedAccessException or IOException) { Say(new(key, null, 0, "failed", e.Message)); }
        }
        return 0;
    }

    private List<UpkeepItem> Cleaner(bool delete, string[] keys, Action<UpkeepStep> step)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { CleanerArgument, delete ? "delete" : "look" }.Concat(keys)) start.ArgumentList.Add(a);
        Dictionary<string, long> sizes; lock (_seen) sizes = _seen.GetValueOrDefault("disk", []).ToDictionary(i => i.Id, i => i.Bytes);
        using var p = Process.Start(start)!; var found = new List<UpkeepItem>(); var ended = new HashSet<string>(); string? now = null;
        using var watch = new System.Threading.Timer(_ => { if (_stop && delete) try { p.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { } }, null, 300, 300);
        while (p.StandardOutput.ReadLine() is { } text)
        {
            Line? l; try { l = JsonSerializer.Deserialize<Line>(text); } catch (JsonException) { continue; }
            if (l is null) continue;
            now = l.Id; if (l.State != "working") ended.Add(l.Id);
            if (l.State == "done" && l.Bytes > 0 && DiskCleaner.Kinds.First(k => k.Key == l.Id) is var k) found.Add(new(k.Key, k.Name, k.Note, k.Tick, (long)l.Bytes.Value, k.NeedsAdmin));
            if (l.State != "stopped") step(new(l.Id, l.State, l.State == "done" ? 1 : sizes.GetValueOrDefault(l.Id) is > 0 and var all && l.Freed > 0 ? Math.Min(1, l.Freed / (double)all) : null, l.Why));
        }
        p.WaitForExit();
        if (p.ExitCode != 0 && delete && now is not null && !ended.Contains(now)) step(new(now, "failed", null, "Windows' cleaner stopped working."));
        return found;
    }

    /// <summary>Drivers of the drive controllers. Drive firmware itself is read with the hardware.</summary>
    public static object Controllers()
    {
        using var q = new System.Management.ManagementObjectSearcher("SELECT DeviceName,DriverVersion,DriverDate,DriverProviderName FROM Win32_PnPSignedDriver WHERE DeviceClass='SCSIADAPTER' OR DeviceClass='HDC'");
        return q.Get().Cast<System.Management.ManagementBaseObject>().Where(d => d["DeviceName"] is string).Select(d => new { name = (string)d["DeviceName"], version = d["DriverVersion"] as string, maker = d["DriverProviderName"] as string,
            // Microsoft dates all its own drivers 2006 on purpose, so that date says nothing.
            date = d["DriverProviderName"] as string != "Microsoft" && d["DriverDate"] is string t ? System.Management.ManagementDateTimeConverter.ToDateTime(t) : (DateTime?)null }).DistinctBy(d => d.name).ToList();
    }
}

/// <summary>Charge limit of this laptop, when Fettle knows a safe way to set it.</summary>
internal sealed class BatteryCare
{
    private static bool Trial => Data.Custom is not null;
    private readonly object _gate = new();
    private readonly ChargeMemory _memory = new(Data.Folder);
    private readonly ThinkPadCharging? _control;

    public BatteryCare()
    {
        var real = new WindowsRegistry();
        if (!ThinkPadCharging.DriverPresent() || new ThinkPadCharging(real, ThinkPadCharging.Driver).Read() is not { } now) return;
        if (!Trial) { _control = new(real, ThinkPadCharging.Driver); return; }
        // A rehearsal starts with the real values, in its own key, and a driver that does nothing.
        var copy = new WindowsRegistry(@"Software\FettleTrial\Registry"); var key = ThinkPadCharging.Settings + @"\0";
        if (copy.Get(key, "ChargeStopPercentage") is null) { copy.Set(key, "ChargeStartPercentage", now.Start); copy.Set(key, "ChargeStopPercentage", now.Stop); copy.Set(key, "ChargeStartControl", now.On ? 1 : 0); copy.Set(key, "ChargeStopControl", now.On ? 1 : 0); }
        _control = new(copy, (_, _) => 0);
    }

    public object State(string maker)
    {
        lock (_gate)
        {
            var p = PowerReader.Read(); var limit = _control?.Read();
            return new { battery = p is not null, can = _control is not null, limit, mode = limit is { On: false } && _memory.Plan?.Mode != "full" ? "off" : _memory.Plan?.Mode ?? "limit", now = p is null ? null : Charging.Now(p), percent = p?.Percent, onAc = p?.OnAc, app = Charging.MakersApp(maker), canRest = p?.Percent >= Charging.LowestRest };
        }
    }

    public void Set(string mode, int stop)
    {
        lock (_gate)
        {
            if (_control?.Read() is not { } now) throw new InvalidOperationException("Fettle cannot set a charge limit on this laptop.");
            var wanted = mode switch
            {
                "limit" => Charging.Limit(stop) ?? throw new ArgumentException("Choose a limit from the list."),
                "rest" => Charging.Rest(PowerReader.Read()?.Percent ?? 0) ?? throw new InvalidOperationException($"Charge to {Charging.LowestRest}% first. Resting a nearly empty battery wears it."),
                "full" or "off" => now with { On = false },
                "back" => _memory.Plan?.Return ?? Charging.Limit(80)!,
                _ => throw new ArgumentException("Unknown choice.")
            };
            var back = mode is "full" or "rest" ? _memory.Plan is { Mode: "full" or "rest", Return: { } r } ? r : now : null;
            _control.Apply(wanted);
            _memory.Save(new(mode == "back" ? "limit" : mode, back));
        }
    }

    /// <summary>Puts the old limit back once a single full charge is over.</summary>
    public void Tick(double? percent, bool? onAc)
    {
        if (_control is null || onAc is not { } ac || !Charging.FullIsDone(percent, ac)) return;
        lock (_gate) if (_memory.Plan is { Mode: "full", Return: { } r }) { _control.Apply(r); _memory.Save(new("limit", null)); }
    }
}
