using System.Diagnostics;
using System.Text.Json;
using Fettle.Core;

namespace Fettle.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--export", var path]) return Export(path);
        if (args is ["--check", var folder]) return Check(folder);
        if (args is [GraphicsProcess.Argument, _]) return GraphicsProcess.Child();
        if (args is [Maintenance.CleanerArgument, var what, .. var kinds]) { var done = 1; var t = new Thread(() => done = Maintenance.CleanerChild(what == "delete", kinds)); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(); return done; }
        if (args is [AppUpdater.Argument, var pipe, .. var apps]) return AppUpdater.Child(pipe, apps);
        if (args is [AlwaysAdmin.Forget]) { AlwaysAdmin.Set(false); return AlwaysAdmin.On ? 1 : 0; }
        if (args is [AlwaysAdmin.Forget, "all"]) return AlwaysAdmin.RemoveAll();
        var elevated = SnapshotReader.IsElevated();
        // Any program can set these for this person. An administrator's window must not follow them.
        if (elevated) foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(n => n.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)).ToList()) Environment.SetEnvironmentVariable(name, null);
        if (args is [FanGuard.Argument]) return FanGuard.Child();
        ApplicationConfiguration.Initialize();
        var background = args.Contains("--background");
        var single = SingleInstance.Take(args.Contains("--replace"), background);
        if (single is null) return 0;
        if (!elevated && !args.Contains(AlwaysAdmin.FromTask) && !args.Contains("--replace") && AlwaysAdmin.On)
        {
            single.Dispose();
            if (AlwaysAdmin.Start(background, SingleInstance.Running)) return 0;
            if ((single = SingleInstance.Take(false, background)) is null) return 0;
        }
        using var one = single;
        if (elevated && args.Contains(AlwaysAdmin.TurnOn))
            try { AlwaysAdmin.Set(true); }
            catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException) { MessageBox.Show("Fettle could not set this up, so it will open normally next time.\n\n" + e.Message, "Fettle", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        // The uninstaller looks for this name.
        using var running = new Mutex(false, Data.Custom is null ? "FettleRunning" : "FettleRunningTest");
        using var form = new MainForm(background);
        single.OnShow(form.ShowFromElsewhere);
        Application.Run(form);
        return 0;
    }

    /// <summary>Reads this laptop once and writes what worked and what did not, for testing on other models.</summary>
    private static int Check(string folder)
    {
        var errors = new List<string>(); var history = new List<LiveSample>(); Snapshot? s = null; string? web = null; var clock = Stopwatch.StartNew(); double first = 0;
        // Whatever goes wrong on an unknown laptop is the very thing this file is for.
        void Try(string what, Action act) { try { act(); } catch (Exception e) { errors.Add($"{what}: {e.GetType().Name}: {e.Message}"); } }
        Try("Window", () => web = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString());
        Try("Hardware", () => { s = SnapshotReader.Read(null); first = clock.Elapsed.TotalSeconds; });
        Try("Live readings", () =>
        {
            using var live = new LiveReader();
            for (var i = 0; i < 5; i++) { history.Add(live.Read()); Thread.Sleep(1500); }
            if (s is not null && live.ReadBattery() is { } b) s = s with { Battery = SnapshotReader.Read(b).Battery };
        });
        var text = s is null ? "Nothing could be read.\n" + string.Join("\n", errors) : SelfCheck.Text(Application.ProductVersion.Split('+')[0], s, history, first, web, errors);
        var name = string.Concat($"{s?.System.Maker} {s?.System.Model}".Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, $"{name} {DateTime.Now:yyyy-MM-dd HHmmss}{(s?.Elevated == true ? " admin" : "")}.txt"), text);
        return errors.Count == 0 && s is not null ? 0 : 1;
    }

    /// <summary>Writes one real reading to a file, without the serial number, for working on the interface in a browser.</summary>
    private static int Export(string path)
    {
        using var live = new LiveReader();
        var read = Task.Run(() => SnapshotReader.Read(null));
        var history = new List<LiveSample>();
        for (var i = 0; i < 16; i++) { history.Add(live.Read()); Thread.Sleep(1500); }
        var s = read.Result;
        s = s with { Battery = live.ReadBattery() is { } b ? b with { Cycles = SnapshotReader.Read(b).Battery?.Cycles } : null, System = s.System with { Serial = "" } };
        File.WriteAllText(path, JsonSerializer.Serialize(Session.State(s, history, []), Session.Json));
        return 0;
    }
}
