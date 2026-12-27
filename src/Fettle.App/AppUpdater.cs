using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Fettle.Core;
using Microsoft.Win32.SafeHandles;

namespace Fettle.App;

/// <summary>
/// Updates apps with winget, silently. Windows asks for permission once: for a second, windowless Fettle that
/// updates the chosen apps, reports each step through a pipe, and ends. It installs only what its command line names.
/// </summary>
internal static partial class AppUpdater
{
    public const string Argument = "--update-apps";
    private const string ForAll = "machine";
    private const int NeedsNormalUser = unchecked((int)0x8A150056), Msi = unchecked((int)0x8A150049), NoAnswer = unchecked((int)0x80072EE2);

    public static void Run(UpkeepItem[] apps, bool admin, bool trial, Action<UpkeepStep> step, Func<bool> stop)
    {
        // Apps of this user alone need no permission, and would end up owned by the administrator with it.
        var helped = apps.Where(a => a.Kind != "user").ToList(); var own = apps.Where(a => a.Kind == "user").ToList();
        if (helped.Count > 0 && admin && !trial) Together(helped, (a, ready) => { var s = Update(a, step, ready, helper: true); if (s.State == "refused") lock (own) own.Add(a); else step(s); }, stop);
        else if (helped.Count > 0) own.AddRange(Helped(helped, trial, step, stop));
        if (own.Count > 0 && admin && !trial && !stop()) { Helped(own, trial, step, stop, normal: true); return; }
        Together(own, (a, ready) => step(trial ? Pretend(a, step, ready) : Update(a, step, ready)), stop);
    }

    /// <summary>
    /// Three downloads at a time. An app that is downloaded makes room for the next download, and winget itself
    /// lets the installers go one after another, because two at once can break each other.
    /// </summary>
    private static void Together(IReadOnlyList<UpkeepItem> apps, Action<UpkeepItem, Action> update, Func<bool> stop)
    {
        using var downloads = new SemaphoreSlim(3); using var all = new SemaphoreSlim(6); var running = new List<Task>();
        foreach (var a in apps)
        {
            all.Wait(); downloads.Wait();
            if (stop()) break;
            if (running.Count > 0) Thread.Sleep(500); // two wingets started at once can trip over each other
            running.Add(Task.Factory.StartNew(() =>
            {
                var given = 0; void Ready() { if (Interlocked.Exchange(ref given, 1) == 0) downloads.Release(); }
                try { update(a, Ready); } finally { Ready(); all.Release(); }
            }, TaskCreationOptions.LongRunning));
        }
        Task.WaitAll([.. running]);
    }

    /// <summary>Has the helper update these. Returns the ones whose installers refuse to run as administrator.</summary>
    private static List<UpkeepItem> Helped(List<UpkeepItem> apps, bool trial, Action<UpkeepStep> step, Func<bool> stop, bool normal = false)
    {
        var name = "Fettle-" + Guid.NewGuid().ToString("N"); var rules = new PipeSecurity();
        foreach (var who in new[] { WindowsIdentity.GetCurrent().User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) }) rules.AddAccessRule(new(who, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, rules);
        step(new(apps[0].Id, "working", null, normal ? "Preparing" : "Waiting for your permission"));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = !trial, Verb = trial ? "" : "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var a in new[] { Argument, name }.Concat(apps.Select(a => $"{a.Source}|{a.Kind}|{a.Id}"))) start.ArgumentList.Add(a);
        Process helper;
        try { helper = normal ? AlwaysAdmin.StartNormally(start.ArgumentList) : Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) when (normal) { foreach (var a in apps) step(new(a.Id, "failed", null, "This app must be updated without administrator rights. Update it in the app itself.")); return []; }
        catch (System.ComponentModel.Win32Exception) { foreach (var a in apps) step(new(a.Id, "failed", null, "Not updated, because permission was not given.")); return []; }
        using var _ = helper; var open = apps.ToDictionary(a => a.Id); var again = new List<UpkeepItem>();
        try
        {
            using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(60))) pipe.WaitForConnectionAsync(wait.Token).GetAwaiter().GetResult();
            // Another program that guessed the name must not be able to answer.
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var id) || id != helper.Id) throw new IOException();
            using var asked = new System.Threading.Timer(_ => { if (stop()) try { pipe.WriteByte(1); } catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { } }, null, 300, 300);
            using var lines = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            while (lines.ReadLine() is { } text)
            {
                if (JsonSerializer.Deserialize<UpkeepStep>(text) is not { } s || !open.TryGetValue(s.Id, out var app)) continue;
                if (s.State != "working") open.Remove(s.Id);
                if (s.State == "refused") again.Add(app); else step(s);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException) { }
        if (!stop()) foreach (var a in open.Values) step(new(a.Id, "failed", null, "The updater stopped before this app."));
        return again;
    }

    /// <summary>The second Fettle. It ends when the first one does, after the app it is busy with.</summary>
    public static int Child(string name, string[] apps)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { pipe.Connect(10_000); } catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return 1; }
        var stopped = false; var gate = new object();
        void Say(UpkeepStep s) { lock (gate) try { pipe.Write([.. JsonSerializer.SerializeToUtf8Bytes(s), (byte)'\n']); } catch (IOException) { stopped = true; } }
        _ = Task.Run(() => { try { pipe.ReadByte(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } stopped = true; });
        var chosen = apps.Select(a => a.Split('|', 3)).Where(p => p.Length == 3 && Upkeep.IsPackage(p[2])).Select(p => new UpkeepItem(p[2], "", "", false, Kind: p[1], Source: p[0])).ToList();
        Together(chosen, (a, ready) => Say(Data.Custom is not null ? Pretend(a, Say, ready) : Update(a, Say, ready, helper: SnapshotReader.IsElevated())), () => stopped);
        return 0;
    }

    private static UpkeepStep Pretend(UpkeepItem app, Action<UpkeepStep> step, Action downloaded)
    {
        for (var p = 0; p < 10; p++) { step(new(app.Id, "working", p / 10d, $"Rehearsal, {p * 5} MB of 50 MB")); Thread.Sleep(100); }
        downloaded(); step(new(app.Id, "working", null, "Rehearsal, installing")); lock (Rehearsal) Thread.Sleep(700);
        return new(app.Id, "done", 1, "Rehearsal, nothing was changed");
    }

    private static readonly object Rehearsal = new();
    private static readonly Lazy<IReadOnlySet<string>> Official = new(Sources, LazyThreadSafetyMode.PublicationOnly);

    /// <summary>The catalogues Microsoft runs, as they are set up on this laptop. Anything else is never used.</summary>
    internal static IReadOnlySet<string> Sources() => Upkeep.OfficialSources(Maintenance.Tool(Winget(), ["source", "export", "--disable-interactivity"], null, TimeSpan.FromMinutes(1)).Output);

    private static UpkeepStep Update(UpkeepItem app, Action<UpkeepStep> step, Action downloaded, bool helper = false)
    {
        try
        {
            var winget = Winget(); var custom = false; var byFile = false;
            if (!Official.Value.Contains(app.Source)) return new(app.Id, "failed", null, "This app does not come from Microsoft's own catalogue, so Fettle does not install it.");
            for (var tries = 0; ; tries++)
            {
                var (code, lines) = Once(winget, app, custom, step, downloaded);
                if (code == 0) return new(app.Id, "done", 1);
                if (code == NoAnswer && !byFile) { byFile = true; if (ByFile(winget, app, step, downloaded, helper) is { } end) return end; continue; }
                if (tries < 2 && !Upkeep.Answered(code, string.Join('\n', lines))) { Thread.Sleep(1500); continue; }
                if (helper && code == NeedsNormalUser) return new(app.Id, "refused");
                // Some installers go for "just me" unless told, and then refuse because the app is there for everyone.
                if (code == Msi && app.Kind == ForAll && !custom) { custom = true; continue; }
                if (code == unchecked((int)0x8A150102) && tries < 20) { step(new(app.Id, "working", null, "Waiting for another installer to finish")); Thread.Sleep(15_000); continue; }
                return Upkeep.WingetEnd(code) is { } known ? new(app.Id, known.Ok ? "done" : "failed", known.Ok ? 1 : null, known.Text)
                    : new(app.Id, "failed", null, lines.LastOrDefault(l => Upkeep.Sentence(l) && !l.Contains(":\\"))?.Trim() ?? $"The installer ended with error 0x{code:X8}.");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or COMException) { return new(app.Id, "failed", null, e.Message); }
    }

    /// <summary>
    /// Windows' own download service cannot reach some servers from some laptops. winget has another way for installers,
    /// but not for Windows packages. So winget downloads the same file, checks it, and Windows installs it from there.
    /// </summary>
    /// <returns>Null when the app is not a Windows package, or could not be downloaded this way either.</returns>
    private static UpkeepStep? ByFile(string winget, UpkeepItem app, Action<UpkeepStep> step, Action downloaded, bool helper)
    {
        var admin = helper || SnapshotReader.IsElevated();
        // Windows installs a package for the account that asks. With another administrator's password that is the wrong one.
        if (admin && !AlwaysAdmin.SamePerson()) return null;
        var folder = new DirectoryInfo(Path.Combine(admin ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) : Path.GetTempPath(), "Fettle-" + Guid.NewGuid().ToString("N")));
        try
        {
            if (!admin) folder.Create();
            else
            {
                // Nobody else may swap the file between winget's check and the installation.
                var rules = new DirectorySecurity(); rules.SetAccessRuleProtection(true, false);
                foreach (var who in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid }) rules.AddAccessRule(new(new SecurityIdentifier(who, null), FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                folder.Create(rules);
            }
            if (Once(winget, app, false, step, downloaded, folder.FullName).Item1 != 0) return null;
            if (folder.EnumerateFiles().FirstOrDefault(f => f.Extension.ToLowerInvariant() is ".msix" or ".msixbundle" or ".appx" or ".appxbundle") is not { } file) return null;
            var package = Path.Combine(folder.FullName, "package" + file.Extension); file.MoveTo(package);
            step(new(app.Id, "working", null, "Installing"));
            var script = $"$ProgressPreference='SilentlyContinue'; try {{ Add-AppxPackage -Path '{package.Replace("'", "''")}' -ErrorAction Stop; 'DONE' }} catch {{ $_.Exception.Message }}";
            var (_, output) = Maintenance.Tool(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), ["-NoProfile", "-NonInteractive", "-Command", script], null, TimeSpan.FromMinutes(30));
            if (output.Trim() == "DONE") return new(app.Id, "done", 1);
            var code = Upkeep.ErrorCode(output); return Upkeep.WingetEnd(code) is { } known ? new(app.Id, known.Ok ? "done" : "failed", known.Ok ? 1 : null, known.Text) : new(app.Id, "failed", null, $"Windows could not install the package. Error 0x{code:X8}.");
        }
        finally { try { folder.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static (int, IReadOnlyList<string>) Once(string winget, UpkeepItem app, bool custom, Action<UpkeepStep> step, Action downloaded, string? folder = null)
    {
        var args = new List<string> { "upgrade", "--id", app.Id, "--exact", "--source", app.Source, "--silent", "--include-unknown", "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity" };
        if (folder is not null) args = ["download", "--id", app.Id, "--exact", "--source", app.Source, "--download-directory", folder, "--skip-dependencies", "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity"];
        else if (app.Kind == ForAll) args.AddRange(["--scope", ForAll]);
        if (custom) args.AddRange(["--custom", "ALLUSERS=1"]);
        var gate = new object(); var clock = Stopwatch.StartNew(); long since = 0, said = -1000, heard = 0; var installing = false; var ended = false; var phase = "Installing"; string? host = null;
        step(new(app.Id, "working", null, "Preparing"));
        void Line(string line)
        {
            lock (gate)
            {
                var share = Upkeep.Progress(line); var amount = Upkeep.Amount(line);
                if (share is null)
                {
                    host = Upkeep.Host(line) ?? host;
                    // After the download winget says itself whether it installs or waits for its turn.
                    if (installing && Upkeep.Sentence(line) && line.Trim().TrimEnd('.', '…') is { Length: < 90 } now && now != phase) { phase = now; since = clock.ElapsedMilliseconds; }
                    return;
                }
                if (amount is not null && share >= 1) { if (!installing) { installing = true; since = clock.ElapsedMilliseconds; downloaded(); } return; }
                if (amount is null && installing) { step(new(app.Id, "working", share < 1 ? share : null, phase)); return; }
                installing = false; heard = clock.ElapsedMilliseconds;
                if (clock.ElapsedMilliseconds - said < 150) return;
                said = clock.ElapsedMilliseconds; step(new(app.Id, "working", share, amount is null ? "Downloading" : $"Downloading{(host is null ? "" : $" from {host}")}, {amount}"));
            }
        }
        // Installers do not say how far they are. The time shows that something is still happening.
        using var tick = new System.Threading.Timer(_ => { lock (gate) if (installing) { var t = TimeSpan.FromMilliseconds(clock.ElapsedMilliseconds - since); step(new(app.Id, "working", null, $"{phase}, {(t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min " : "")}{t.Seconds} s")); }
            // Windows can wait a minute for a silent server before it tries another way.
            else if (!ended && clock.ElapsedMilliseconds - heard is > 8000 and var quiet) step(new(app.Id, "working", null, $"Waiting for {host ?? "the download"}, {quiet / 1000} s")); }, null, 1000, 1000);
        try { return HiddenConsole.Run(winget, [.. args], Line, TimeSpan.FromMinutes(90)); } finally { lock (gate) { installing = false; ended = true; } }
    }

    private static readonly List<SafeFileHandle> Locked = [];
    private static readonly string WingetLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe");

    /// <summary>
    /// Windows keeps the winget command in a folder that any program of the user can write to. Since it may run with
    /// administrator rights here, it must really be Windows' link into the protected folder of the Store apps.
    /// </summary>
    internal static string Winget()
    {
        lock (Locked) if (Locked.Count > 0) return WingetLink;
        var path = WingetLink;
        // As administrator the link stays open without sharing, so nobody can swap it between this check and its use.
        var admin = SnapshotReader.IsElevated(); var link = CreateFileW(path, admin ? 0x81u : 0, admin ? 1 : 7, 0, 3, 0x02200000, 0); using var closing = admin ? null : link; var data = new byte[16384];
        if (link.IsInvalid || !DeviceIoControl(link, 0x900A8, 0, 0, data, data.Length, out var n, 0)) throw new InvalidOperationException("Windows' package manager (winget) is not available for this account. Install \"App Installer\" from the Microsoft Store.");
        var parts = BitConverter.ToUInt32(data) == 0x8000001B && n > 12 ? Encoding.Unicode.GetString(data, 12, n - 12).Split('\0') : [];
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WindowsApps\Microsoft.DesktopAppInstaller_");
        if (parts.Length < 3 || parts[0] != "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe" || !parts[2].StartsWith(home, StringComparison.OrdinalIgnoreCase) || parts[2].Contains("..")) throw new InvalidOperationException("The winget command on this laptop is not Windows' own, so Fettle does not use it.");
        if (admin) lock (Locked) Locked.Add(link);
        return path;
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial SafeFileHandle CreateFileW(string name, uint access, int share, nint security, int how, uint flags, nint template);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeviceIoControl(SafeFileHandle file, uint code, nint input, int inputSize, [Out] byte[] output, int size, out int read, nint overlapped);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int id);
}
