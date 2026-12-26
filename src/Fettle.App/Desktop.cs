using System.Drawing.Drawing2D;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Fettle.App;

internal static class Data
{
    /// <summary>Where history and settings live. FETTLE_DATA moves everything elsewhere, so trying the app out leaves the real history alone.</summary>
    public static string? Custom { get; } = Environment.GetEnvironmentVariable("FETTLE_DATA") is { Length: > 0 } d ? d : null;
    public static string Folder { get; } = Custom ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fettle");
}

/// <summary>Starts Fettle quietly at sign-in, through the current user's own Run key.</summary>
internal static class Autostart
{
    private static string Key => Data.Custom is null ? @"Software\Microsoft\Windows\CurrentVersion\Run" : @"Software\FettleTrial";
    public static bool On { get { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("Fettle") is string; } }
    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (on) k.SetValue("Fettle", $"\"{Environment.ProcessPath}\" --background"); else k.DeleteValue("Fettle", false);
    }
}

/// <summary>Keeps one Fettle per person. Opening it again brings the first one back from the background.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private bool _mine;

    private SingleInstance(Mutex mutex, EventWaitHandle show, bool mine) => (_mutex, _show, _mine) = (mutex, show, mine);

    private static string Id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Data.Folder.ToUpperInvariant())))[..16];
    public static bool Running() { if (!EventWaitHandle.TryOpenExisting($@"Local\Fettle-{Id}-show", out var h)) return false; h.Dispose(); return true; }

    /// <returns>Null when another Fettle is running and has been asked to show itself.</returns>
    public static SingleInstance? Take(bool replace, bool quiet)
    {
        var id = Id;
        // Fettle may run as administrator while this copy does not, so allow this person's account by name.
        var me = WindowsIdentity.GetCurrent().User!;
        var ms = new MutexSecurity(); ms.AddAccessRule(new(me, MutexRights.FullControl, AccessControlType.Allow));
        var es = new EventWaitHandleSecurity(); es.AddAccessRule(new(me, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        var mutex = MutexAcl.Create(false, $@"Local\Fettle-{id}", out _, ms);
        var show = EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, $@"Local\Fettle-{id}-show", out _, es);
        bool mine;
        // After "restart as administrator" the old window needs a moment to close.
        try { mine = mutex.WaitOne(replace ? 15_000 : 0); } catch (AbandonedMutexException) { mine = true; }
        if (mine) return new(mutex, show, true);
        if (!quiet) show.Set();
        mutex.Dispose(); show.Dispose();
        return null;
    }

    public void OnShow(Action show) => ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, -1, false);
    /// <summary>Must run on the thread that took it.</summary>
    public void Release() { if (_mine) { _mine = false; _mutex.ReleaseMutex(); } }
    public void Dispose() { Release(); _mutex.Dispose(); _show.Dispose(); }
}

internal static class Mark
{
    public static Icon Icon(int size)
    {
        using var b = new Bitmap(size, size);
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.ScaleTransform(size / 24f, size / 24f);
            using var plate = new SolidBrush(Color.FromArgb(0x0F, 0x10, 0x10)); using var line = new SolidBrush(Color.FromArgb(0xEC, 0xEE, 0xEE));
            g.FillRectangle(plate, 0, 0, 24, 24); g.FillRectangle(line, 4, 5, 16, 11); g.FillRectangle(line, 2, 17, 20, 2.5f);
            using var pen = new Pen(Color.FromArgb(0x0F, 0x10, 0x10), 2); g.DrawLines(pen, [new PointF(8.5f, 10.3f), new(11, 12.8f), new(15.7f, 7.8f)]);
        }
        var handle = b.GetHicon();
        try { using var i = System.Drawing.Icon.FromHandle(handle); return (Icon)i.Clone(); } finally { DestroyIcon(handle); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
