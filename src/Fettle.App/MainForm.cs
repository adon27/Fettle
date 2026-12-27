using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Fettle.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Fettle.App;

internal sealed class MainForm : Form
{
    private const string Origin = "https://fettle.app";
    private WebView2? _web;
    private readonly Session _session = new();

    private readonly NotifyIcon _tray = new() { Text = "Fettle is watching this laptop" };
    private bool _quit, _startHidden, _explained, _alerted;

    public MainForm(bool background)
    {
        _startHidden = background;
        Text = "Fettle";
        ClientSize = new Size(LogicalToDeviceUnits(1280), LogicalToDeviceUnits(820));
        MinimumSize = new Size(LogicalToDeviceUnits(420), LogicalToDeviceUnits(560));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x0A, 0x0B, 0x0B);
        Icon = Mark.Icon(32); _tray.Icon = Mark.Icon(SystemInformation.SmallIconSize.Width);
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Fettle", null, (_, _) => Reopen());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Reopen(); };
        _tray.BalloonTipClicked += (_, _) => Reopen();
        _session.Event += (name, data) => Post(new { @event = name, data });
        _session.Alert += found => OnWindow(() =>
        {
            _alerted = true; var i = found[0]; // the most serious one
            _tray.ShowBalloonTip(10_000, i.Title, found.Count == 1 ? $"{i.Evidence}\n{i.NextStep}" : $"{i.Evidence}\nAnd {found.Count - 1} more. Open Fettle to see them.", i.Severity == Severity.Fail ? ToolTipIcon.Error : ToolTipIcon.Warning);
        });
        _ = Handle; // lets readings reach this window before it is shown
        _session.Background = background;
        _tray.Visible = _session.Watching;
        _session.Start();
    }

    /// <summary>The page exists only while the window does. Its browser processes are most of Fettle's memory.</summary>
    protected override async void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible || _web is not null) return;
        var web = _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(web);
        try { await Begin(web); }
        catch (Exception) when (_web != web) { } // closed again before it had opened
        catch (Exception x) when (x is WebView2RuntimeNotFoundException or COMException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Fettle could not open its window. It needs the Microsoft Edge WebView2 Runtime.\n\n" + x.Message, "Fettle", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Quit();
        }
    }

    private async Task ClosePage()
    {
        if (_web is not { } web) return;
        _web = null; Controls.Remove(web); web.Dispose(); // also lets go of the camera and microphone
        await Task.Delay(2000);
        if (_web is null) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }

    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(value && !_startHidden);

    private void Quit() { _quit = true; if (_startHidden) Application.Exit(); else Close(); }

    private void OnWindow(Action act) { try { BeginInvoke(act); } catch (InvalidOperationException) { } } // the window is closing

    public void ShowFromElsewhere() => OnWindow(Reopen);

    private void Reopen()
    {
        _startHidden = false; _session.Background = false;
        if (_alerted && _web is not null && _session.Current() is { } data) Post(new { @event = "state", data = new { state = data, alerted = true } });
        _alerted = false;
        Show(); if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_session.Working && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; _quit = false;
            MessageBox.Show(this, "Fettle is still updating or cleaning up. Wait until it is done, or press Stop on the Maintenance page.", "Fettle", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!_quit && _session.Watching && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; Hide(); _session.Background = true;
            _ = ClosePage();
            if (!_explained) { _explained = true; _tray.ShowBalloonTip(5000, "Fettle is still watching", "It will tell you if something new goes wrong. To stop it, right-click this icon and choose Quit.", ToolTipIcon.None); }
        }
        base.OnFormClosing(e);
    }

    private (FormWindowState State, Rectangle Bounds)? _before;
    /// <summary>Covers the taskbar too, and afterwards puts the window back as it was, maximised or not.</summary>
    private void FullScreen(bool on)
    {
        if (on == _before.HasValue) return;
        if (on)
        {
            _before = (WindowState, WindowState == FormWindowState.Normal ? Bounds : RestoreBounds);
            // A window that is already maximised would keep clear of the taskbar.
            WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.None; WindowState = FormWindowState.Maximized;
        }
        else
        {
            var (state, bounds) = _before!.Value; _before = null;
            WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.Sizable; Bounds = bounds; WindowState = state;
        }
    }

    /// <summary>On a large window everything grows a little, so the page fills it and stays readable from the same distance.</summary>
    private void FitPage()
    {
        if (_web?.CoreWebView2 is null || WindowState == FormWindowState.Minimized) return;
        var scale = Math.Min(ClientSize.Width / (double)LogicalToDeviceUnits(1900), ClientSize.Height / (double)LogicalToDeviceUnits(980));
        var zoom = Math.Round(Math.Clamp(scale, 1, 2) * 20) / 20;
        if (Math.Abs(_web.ZoomFactor - zoom) > .001) _web.ZoomFactor = zoom;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        FitPage();
        _session.Minimized = WindowState == FormWindowState.Minimized;
        if (_web?.CoreWebView2 is { } core) core.MemoryUsageTargetLevel = _session.Minimized ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    // Edge gives up administrator rights for its own processes, so this folder must stay open to the user. What the page may ask for is limited in OnMessage and Session.
    private static string DataFolder => Path.Combine(Data.Folder, SnapshotReader.IsElevated() ? "WebViewAdmin" : "WebView");

    private async Task Begin(WebView2 web)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, DataFolder);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.SetVirtualHostNameToFolderMapping("fettle.app", Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin + "/", StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            // Only the maker pages in our own model list may open, and in the user's browser.
            if (UpgradeAdvisor.Models.Any(m => m.Source == e.Uri)) Browse(e.Uri);
        };
        core.PermissionRequested += (_, e) => e.State = e.Uri.StartsWith(Origin + "/", StringComparison.Ordinal) && e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone
            ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        core.ContainsFullScreenElementChanged += (_, _) => FullScreen(core.ContainsFullScreenElement);
        core.WebMessageReceived += OnMessage;
        // Keys such as F11 should work without clicking into the page first.
        core.NavigationCompleted += (_, _) => { if (ActiveForm == this) web.Focus(); };
        FitPage();
        core.Navigate(Origin + "/index.html");
    }

    private void Post(object message)
    {
        var json = JsonSerializer.Serialize(message, Session.Json);
        try { BeginInvoke(() => _web?.CoreWebView2?.PostWebMessageAsJson(json)); }
        catch (InvalidOperationException) { } // the window is closing
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin + "/", StringComparison.Ordinal)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var id = doc.RootElement.GetProperty("id").GetInt32();
        try
        {
            var command = doc.RootElement.GetProperty("cmd").GetString()!;
            var args = doc.RootElement.GetProperty("args");
            var data = command switch
            {
                "saveReport" => await SaveReport(args.GetProperty("serial").GetBoolean()),
                "elevate" => Elevate(args),
                "alwaysAdmin" => await OpenAsAdmin(args),
                "installDriver" => await InstallDriver(args),
                _ => await _session.Handle(command, args)
            };
            _tray.Visible = _session.Watching;
            Post(new { id, data });
        }
        catch (Exception ex) { Post(new { id, error = ex.Message }); }
    }

    private async Task<object?> SaveReport(bool serial)
    {
        var html = _session.Report(serial);
        using var dialog = new SaveFileDialog { Title = "Save health record", FileName = $"Health record {DateTime.Now:yyyy-MM-dd}", Filter = "PDF document|*.pdf|Web page|*.html" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        if (dialog.FilterIndex == 2) await File.WriteAllTextAsync(dialog.FileName, html);
        else await Pdf(html, dialog.FileName);
        return new { path = dialog.FileName };
    }

    private async Task Pdf(string html, string path)
    {
        using var page = new WebView2 { Size = new Size(800, 1000), Location = new Point(-5000, 0) };
        Controls.Add(page);
        try
        {
            await page.EnsureCoreWebView2Async(_web!.CoreWebView2.Environment);
            page.CoreWebView2.Settings.IsScriptEnabled = false;
            var ready = new TaskCompletionSource();
            page.CoreWebView2.NavigationCompleted += (_, _) => ready.TrySetResult();
            page.CoreWebView2.NavigateToString(html);
            await ready.Task;
            if (!await page.CoreWebView2.PrintToPdfAsync(path)) throw new IOException("The PDF could not be written. Is the file open in another program?");
        }
        finally { Controls.Remove(page); }
    }

    /// <summary>Installs PawnIO with Windows' own package manager, which checks the file's hash. Runs only from the button that explains it.</summary>
    private async Task<object?> InstallDriver(JsonElement args)
    {
        if (!ThinkPadFan.DriverInstalled())
        {
            try
            {
                // Fettle may already be running as administrator, so only Windows' own winget and Microsoft's own catalogue.
                string? winget = null; try { winget = await Task.Run(AppUpdater.Winget); } catch (InvalidOperationException) { }
                if (winget is null) throw new System.ComponentModel.Win32Exception();
                if (!(await Task.Run(AppUpdater.Sources)).Contains("winget")) throw new InvalidOperationException("Microsoft's app catalogue is not set up on this laptop, so Fettle does not install the driver from it. Get it from pawnio.eu.");
                using var p = Process.Start(new ProcessStartInfo(winget, "install --id namazso.PawnIO --exact --source winget --accept-source-agreements --accept-package-agreements --disable-interactivity") { CreateNoWindow = true, UseShellExecute = false })!;
                await p.WaitForExitAsync();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Browse("https://pawnio.eu/");
                throw new InvalidOperationException("Windows' package manager is not available here. The driver's own page is open in your browser. Install it, then restart Fettle as administrator.");
            }
        }
        if (!ThinkPadFan.DriverInstalled()) throw new InvalidOperationException("The driver was not installed. Nothing else changed.");
        return Elevate(args);
    }

    private async Task<object?> OpenAsAdmin(JsonElement args)
    {
        var on = args.GetProperty("on").GetBoolean();
        if (Data.Custom is not null || SnapshotReader.IsElevated())
            try { AlwaysAdmin.Set(on); } catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { throw new InvalidOperationException("Windows did not allow this. Nothing changed."); }
        else if (on) { if (AlwaysAdmin.Hindrance is { } why) throw new InvalidOperationException(why); Elevate(args, " " + AlwaysAdmin.TurnOn); }
        else
            try { using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, AlwaysAdmin.Forget) { UseShellExecute = true, Verb = "runas" })!; await p.WaitForExitAsync(); AlwaysAdmin.Recheck(); }
            catch (System.ComponentModel.Win32Exception) { } // declined in the Windows prompt
        return _session.Current();
    }

    /// <summary>Opens a page in the user's browser. Through the desktop, so the browser does not get Fettle's administrator rights.</summary>
    private static void Browse(string page) { using var _ = Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{page}\""); }

    private object? Elevate(JsonElement args, string more = "")
    {
        if (_session.Working) throw new InvalidOperationException("Wait until the maintenance is done.");
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--replace" + more) { UseShellExecute = true, Verb = "runas" }); }
        catch (System.ComponentModel.Win32Exception) { return null; } // declined in the Windows prompt
        _session.Reopen(args.TryGetProperty("page", out var page) ? page.GetString() : null);
        BeginInvoke(Quit);
        return null;
    }

    protected override void Dispose(bool disposing) { if (disposing) { _tray.Visible = false; _tray.Dispose(); _session.Dispose(); _web?.Dispose(); } base.Dispose(disposing); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var dark = 1;
        _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // Dark title bar. Older Windows versions ignore it.
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
