using System.Text.Json;
using System.Text.Json.Serialization;
using Fettle.Core;

namespace Fettle.App;

/// <summary>Holds the readings and test results for this run. Nothing leaves the computer.</summary>
internal sealed class Session : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    private const int Keep = 300; // ten minutes at one sample every two seconds
    private static readonly HashSet<string> Manual = ["keyboard", "screen", "speakers", "microphone", "camera", "touchpad"];

    private readonly object _gate = new();
    private readonly List<LiveSample> _history = [];
    private readonly Dictionary<string, TestResult> _tests = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<BatteryInfo?> _battery = new();
    private CancellationTokenSource? _test;
    private Snapshot? _snapshot;
    private Thread? _loop;

    private static readonly TimeSpan BackgroundCheck = TimeSpan.FromHours(1);
    private readonly HistoryStore _store = new(Data.Folder);
    private readonly Settings _settings = Settings.Load(Data.Folder);
    private string? _sensorError;
    private volatile bool _background;

    private readonly RunMarker _marker = new(Data.Folder);
    private string? _running;
    private SlowReading? _slow;
    private string? _page;
    /// <summary>The page to open again after a restart as administrator.</summary>
    public void Reopen(string? page) => _page = page;
    private void Remember(string? page) { LastRun run; lock (_gate) run = new(_slow, [.. _history], page); Try(() => run.Save(Data.Folder)); }
    private UsbWatch _usb = new();
    private readonly WindowsCleanup _cleanup = new();
    private readonly Maintenance _maintenance = new();
    private readonly BatteryCare _care = new();
    private readonly FanGuard _guard = new();
    private volatile FanCare? _fans;
    private object Fans() => new { state = _fans?.State, hot = FanCare.HotC, cool = FanCare.CoolC };
    private static double? Warmest(LiveSample? s) => s is null || (s.CpuTempC ?? s.ZoneTempC) is not { } t ? null : Math.Max(t, s.GpuTempC ?? 0);
    private void Power(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e) { if (e.Mode == Microsoft.Win32.PowerModes.Suspend) { if (_fans?.Pause(true) != false) _guard.End(); } else if (e.Mode == Microsoft.Win32.PowerModes.Resume) _fans?.Pause(false); }

    private void KeepFans(LiveSample sample)
    {
        if (_fans is not { } fans) return;
        if (fans.Manual && !_guard.Beat()) { if (!_guard.Start()) fans.Stop("Fettle's safety guard stopped, so the fans are automatic again."); }
        fans.Tick(Warmest(sample), sample.FanRpm);
    }

    /// <summary>Updates or a clean-up are running, so Fettle should not be closed.</summary>
    public bool Working => _maintenance.Busy;

    public Session()
    {
        foreach (var t in _store.LatestTests()) _tests[t.Id] = t;
        var last = LastRun.Load(Data.Folder, DateTime.Now);
        (_slow, _page) = (last.Checkup, last.Page); _history.AddRange(last.Recent.TakeLast(Keep));
        Try(() => { if (_marker.Take(DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64)) is { } died) _tests[died.Id] = died; });
    }

    public event Action<string, object>? Event;
    /// <summary>Problems that are new or worse, found while the window was closed.</summary>
    public event Action<IReadOnlyList<Issue>>? Alert;

    /// <summary>Set while the window is minimised, when nobody can see a new finding.</summary>
    public volatile bool Minimized;
    public bool Watching => _settings.Watch;
    /// <summary>With the window closed, readings slow down and the hardware is checked again every hour.</summary>
    public bool Background { get => _background; set => _background = value; }

    public void Start()
    {
        _loop = new Thread(Loop) { IsBackground = true, Name = "Sensors" };
        _loop.Start();
    }

    private void Loop()
    {
        try
        {
            using var live = new LiveReader();
            _battery.TrySetResult(live.ReadBattery());
            var turn = 0;
            if ((Data.Custom is null ? live.Fans : new PretendFan()) is { } control) { _fans = new(control); Microsoft.Win32.SystemEvents.PowerModeChanged += Power; }
            try { while (!_stop.IsCancellationRequested)
            {
                var sample = live.Read(); KeepFans(sample);
                lock (_gate) { _history.Add(sample); if (_history.Count > Keep) _history.RemoveAt(0); }
                if (Background && (_snapshot is null || DateTime.Now - _snapshot.TakenAt > BackgroundCheck)) Recheck(live.ReadBattery());
                try { _care.Tick(sample.BatteryPercent, sample.OnAc); } catch (InvalidOperationException) { } // tried again with the next reading
                var assessment = Assess();
                if (assessment is not null) Notify(assessment);
                if (!Background) Event?.Invoke("live", new { sample, assessment, advice = Advise(), fans = Fans() });
                if (++turn % 150 == 0) Save(); // keeps the day's highest temperature
                _stop.Token.WaitHandle.WaitOne(Background && _fans?.Manual != true ? 10_000 : 2_000);
            } }
            finally { Handback(); } // while the controller can still be reached
        }
        catch (Exception e)
        {
            // The rest of the app still works without live sensors, so say what happened and carry on.
            _battery.TrySetResult(null);
            _sensorError = e.Message;
            Event?.Invoke("sensorError", new { message = e.Message });
        }
    }

    // Without readings nobody would notice heat, so the fans go back to the laptop first.
    private void Handback() { Microsoft.Win32.SystemEvents.PowerModeChanged -= Power; if (_fans?.Stop(null) != false) _guard.End(); _fans = null; } // an unconfirmed guard finishes the job itself

    private Assessment? Assess() { lock (_gate) return _snapshot is null ? null : IssueEngine.Assess(_snapshot, _history, [.. _tests.Values], Past()); }

    private IReadOnlyList<DayRecord> Past() => _store.Before(_snapshot!.TakenAt);

    private IReadOnlyList<Advice>? Advise() { lock (_gate) return _snapshot is null ? null : UpgradeAdvisor.Advise(_snapshot, _history); }

    private void Recheck(BatteryInfo? battery)
    {
        var fresh = SnapshotReader.Read(battery);
        lock (_gate) _snapshot = fresh;
        Save();
    }

    private void Notify(Assessment a)
    {
        if (!_settings.Watch) return;
        IReadOnlyList<Issue> fresh; bool changed;
        lock (_settings) { fresh = Alerts.Check(_settings.Alerted, a, DateTime.Now, !Background && !Minimized, out changed); if (changed) Try(_settings.Save); }
        if (fresh.Count > 0) Alert?.Invoke(fresh);
    }

    private void Save()
    {
        lock (_gate)
            if (_snapshot is not null && Assess() is { } a) { var day = DayRecord.From(_snapshot, a, _history, [.. _tests.Values.Where(t => t.FinishedAt.Date == DateTime.Now.Date)], DateTime.Now); Try(() => _store.Put(day)); }
    }

    // A full or read-only disk must not stop the readings.
    private void Try(Action write) { try { write(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Event?.Invoke("saveError", new { message = e.Message }); } }

    public object? Current() { lock (_gate) return _snapshot is null ? null : State(_snapshot, [.. _history], [.. _tests.Values], Past(), _store.All, new { watch = _settings.Watch, autostart = Autostart.On, alwaysAdmin = AlwaysAdmin.On, noAlwaysAdmin = AlwaysAdmin.Hindrance, version = System.Windows.Forms.Application.ProductVersion.Split('+')[0], developer = System.Windows.Forms.Application.CompanyName }, _sensorError, _running, _slow); }

    public static object State(Snapshot s, IReadOnlyList<LiveSample> history, IReadOnlyList<TestResult> tests, IReadOnlyList<DayRecord>? past = null, IReadOnlyList<DayRecord>? days = null, object? settings = null, string? sensorError = null, string? running = null, SlowReading? slow = null)
    {
        var a = IssueEngine.Assess(s, history, tests, past);
        return new { snapshot = s, history, tests, assessment = a, advice = UpgradeAdvisor.Advise(s, history), days = days ?? [], changes = Trends.Compare(s, past ?? []), settings, sensorError, running, checkup = Slowness.Report(s, a, slow) };
    }

    public async Task<object?> Handle(string command, JsonElement args)
    {
        string[] Ids(string name) => [.. args.GetProperty(name).EnumerateArray().Select(x => x.GetString()!)];
        switch (command)
        {
            case "load":
            case "refresh":
                if (_snapshot is null || command == "refresh")
                {
                    var battery = await _battery.Task;
                    var fresh = await Task.Run(() => SnapshotReader.Read(battery));
                    lock (_gate) _snapshot = fresh;
                    Save();
                }
                return Current();
            case "page":
                (var page, _page) = (_page, null);
                return page;
            case "settings":
                var watch = args.GetProperty("watch").GetBoolean();
                lock (_settings) { _settings.Watch = watch; if (!watch) _settings.Alerted.Clear(); _settings.Save(); }
                Autostart.Set(watch && args.GetProperty("autostart").GetBoolean());
                return Current();
            case "clearHistory":
                _store.Clear();
                lock (_gate) { _tests.Clear(); _slow = null; }
                Try(() => LastRun.Clear(Data.Folder));
                Save();
                return Current();
            case "test":
                return await Run(args.GetProperty("id").GetString()!);
            case "cancel":
                _test?.Cancel();
                return null;
            case "cleanup":
                return await Task.Run(_cleanup.Scan);
            case "cleanupApply":
                var (tweaks, startups, apps, everyone) = (Ids("tweaks"), Ids("startups"), Ids("apps"), args.GetProperty("everyone").GetBoolean());
                return await Task.Run(() => _cleanup.Apply(tweaks, startups, apps, everyone, step => Event?.Invoke("cleanup", step)));
            case "upkeep":
                var list = args.GetProperty("part").GetString()!;
                return await Task.Run(() => _maintenance.Scan(list));
            case "upkeepRun":
                var (part, ids) = (args.GetProperty("part").GetString()!, Ids("ids"));
                return await Task.Run(() => _maintenance.Run(part, ids, s => Event?.Invoke("upkeep", new { part, s.Id, s.State, s.Value, s.Text })));
            case "upkeepStop":
                _maintenance.Stop();
                return null;
            case "fans":
                return Fans();
            case "fanSet":
                var speed = args.GetProperty("level").GetInt32();
                await Task.Run(() =>
                {
                    var fans = _fans ?? throw new InvalidOperationException("The fans of this laptop cannot be controlled here.");
                    if (speed != FanCare.Auto && !_guard.Start()) throw new InvalidOperationException("Fettle's safety guard did not start, so nothing was changed.");
                    LiveSample? now; lock (_gate) now = _history.LastOrDefault();
                    fans.Set(speed, Warmest(now)); if (speed == FanCare.Auto) _guard.End();
                });
                return Fans();
            case "controllers":
                return await Task.Run(Maintenance.Controllers);
            case "charge":
                return await Task.Run(() => _care.State(_snapshot?.System.Maker ?? ""));
            case "chargeSet":
                var (mode, limit) = (args.GetProperty("mode").GetString()!, args.GetProperty("stop").GetInt32());
                return await Task.Run(() => { _care.Set(mode, limit); return _care.State(_snapshot?.System.Maker ?? ""); });
            case "installedApps":
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
                return null;
            case "cleanupUndo":
                return await Task.Run(_cleanup.Undo);
            case "usb":
                if (args.GetProperty("start").GetBoolean()) _usb = new();
                var usb = _usb;
                await Task.Run(() => { var ports = UsbPorts.Read(); lock (usb) usb.Update(ports); });
                lock (usb) return usb.Sockets.Select(s => new { s.TypeC, s.InUse, s.Worked, s.Trouble, speed = UsbWatch.Speed(s.Mbps) });
            case "result":
                var id = args.GetProperty("id").GetString()!;
                if (id == "usb") lock (_usb) return Save(_usb.Judge(args.GetProperty("pass").GetBoolean()));
                if (!Manual.Contains(id)) throw new ArgumentException("Unknown test.");
                var ok = args.GetProperty("pass").GetBoolean();
                return Save(new(id, char.ToUpperInvariant(id[0]) + id[1..], ok ? "pass" : "fail", ok ? "Checked by hand: works." : "Checked by hand: has a problem.", DateTime.Now));
            default:
                throw new ArgumentException("Unknown command.");
        }
    }

    // What slowed the laptop down belongs in the record while it is still true.
    private Assessment WithSpeed(Assessment a) => _slow is not { } r || DateTime.Now - r.Time > TimeSpan.FromHours(1) ? a : a with { Issues = [.. a.Issues.Concat(Slowness.Issues(_snapshot!, r)).OrderByDescending(i => i.Severity)] };

    public string Report(bool serial)
    {
        lock (_gate)
        {
            if (_snapshot is null) throw new InvalidOperationException("The hardware is still being read.");
            var tests = _tests.Values.ToList();
            return ReportBuilder.Build(_snapshot, WithSpeed(IssueEngine.Assess(_snapshot, _history, tests, Past())), tests, UpgradeAdvisor.Advise(_snapshot, _history), serial, Trends.Compare(_snapshot, Past()));
        }
    }

    private object Save(TestResult r)
    {
        lock (_gate) _tests[r.Id] = r;
        Save();
        return new { result = r, assessment = Assess() };
    }

    private async Task<object?> Run(string id)
    {
        if (_test is not null) throw new InvalidOperationException("Another test is running.");
        using var cancel = _test = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _running = id;
        var last = 0L;
        void Progress(double p) => Status(p, null);
        void Status(double p, string? text)
        {
            if (Environment.TickCount64 - last < 200) return;
            last = Environment.TickCount64;
            Event?.Invoke("progress", new { id, value = p, text });
        }
        TestResult? Watch() { var r = Slowness.Measure(TimeSpan.FromSeconds(20), _snapshot?.Memory.TotalGb ?? 0, _snapshot?.System.LastBoot, _cleanup.Startups, Progress, cancel.Token); lock (_gate) _slow = r; Remember(null); return null; }
        LiveSample? Latest() { lock (_gate) return _history.LastOrDefault(); }
        TestResult RunDown(bool full)
        {
            using var awake = PowerReader.StayAwake();
            var saved = DateTime.MinValue;
            try
            {
                return PowerTests.RunDown(full, PowerReader.Read, () => cancel.Token.WaitHandle.WaitOne(2000), Status,
                    r => { if (r.Time - saved > TimeSpan.FromSeconds(20)) { saved = r.Time; Try(() => _marker.Put(id, r)); } });
            }
            finally { Try(_marker.Clear); }
        }
        try
        {
            var baseMhz = _snapshot?.Cpu.BaseMhz ?? 0;
            var free = GC.GetGCMemoryInfo() is var m ? m.TotalAvailableMemoryBytes - (long)((Latest()?.MemoryUsedGb ?? 8) * (1L << 30)) : 0;
            // Leave at least half of the free memory alone, so the test never pushes Windows into paging.
            var bytes = Math.Clamp(free / 2, 256L << 20, 4L << 30);
            var result = await Task.Factory.StartNew(() => id switch
            {
                "slow" => Watch(),
                "cpu" => HardwareTests.Processor(TimeSpan.FromSeconds(60), Latest, baseMhz, Progress, cancel.Token),
                "memory" => HardwareTests.Memory(bytes, Progress, cancel.Token),
                "drive" => HardwareTests.Drive(Progress, cancel.Token),
                "gpu" => GraphicsProcess.Run(name => Latest()?.GpuTemperature(name), Status, cancel.Token),
                "wifi" => ConnectionTests.Wifi(Status, cancel.Token),
                "bluetooth" => ConnectionTests.Bluetooth(Status, cancel.Token),
                "charger" => PowerTests.Charger(PowerReader.Read, () => cancel.Token.WaitHandle.WaitOne(1000), HardwareTests.Load, Status),
                "battery" => RunDown(false),
                "rundown" => RunDown(true),
                _ => throw new ArgumentException("Unknown test.")
            }, cancel.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return result is null ? new { result, assessment = Assess() } : Save(result);
        }
        catch (OperationCanceledException) { return null; }
        finally
        {
            _test = null; _running = null;
            // The window may have been closed and opened again meanwhile. Its new page did not start this test, so tell it.
            if (Current() is { } data) Event?.Invoke("state", new { state = data, alerted = false });
        }
    }

    public void Dispose() { _stop.Cancel(); _loop?.Join(3000); Try(_marker.Clear); Save(); Remember(_page); }
}
