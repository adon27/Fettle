using System.Runtime.InteropServices;

namespace Fettle.Core;

/// <summary>Windows Update through its own interface. Downloads and installs only what was chosen, and reports real progress.</summary>
public static class WindowsUpdates
{
    [ComVisible(true), Guid("8c3f1cdd-6173-4591-aebd-a56a53ca77c1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IDownloadStep { void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args); }
    [ComVisible(true), Guid("77254866-9f5b-4c8e-b9e2-c77a8530d64b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IDownloadEnd { void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args); }
    [ComVisible(true), Guid("e01402d5-f8da-43ba-a012-38894bd048f1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IInstallStep { void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args); }
    [ComVisible(true), Guid("45f4f6f3-d602-4f98-9a8a-3efa152ad2d3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface IInstallEnd { void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args); }
    [ComVisible(true), Guid("88aee058-d4b0-4725-a2f1-814a67ae964c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] public interface ISearchEnd { void Invoke([MarshalAs(UnmanagedType.IUnknown)] object job, [MarshalAs(UnmanagedType.IUnknown)] object args); }
    /// <summary>Windows insists on being given someone to call. The progress itself is asked for, which is simpler.</summary>
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Nobody : IDownloadStep, IDownloadEnd, IInstallStep, IInstallEnd, ISearchEnd
    {
        void IDownloadStep.Invoke(object job, object args) { } void IDownloadEnd.Invoke(object job, object args) { } void IInstallStep.Invoke(object job, object args) { } void IInstallEnd.Invoke(object job, object args) { } void ISearchEnd.Invoke(object job, object args) { }
    }
    private const string Wanted = "IsInstalled=0 and IsHidden=0 or IsInstalled=0 and IsHidden=0 and DeploymentAction='OptionalInstallation'";
    private static dynamic Session() { dynamic s = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true)!)!; s.ClientApplicationID = "Fettle"; return s; }
    public static bool RestartNeeded() { try { dynamic i = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.SystemInfo", true)!)!; return i.RebootRequired; } catch (Exception e) when (e is COMException or TypeLoadException) { return false; } }

    private static dynamic Find(dynamic session, bool online, Func<bool> stop)
    {
        dynamic searcher = session.CreateUpdateSearcher(); searcher.Online = online;
        dynamic job = searcher.BeginSearch(Wanted, new UnknownWrapper(new Nobody()), null);
        while (!(bool)job.IsCompleted) { if (stop()) { job.RequestAbort(); throw new OperationCanceledException(); } Thread.Sleep(200); }
        return searcher.EndSearch(job).Updates;
    }

    public static IReadOnlyList<UpkeepItem> Search(bool online, Func<bool> stop)
    {
        var list = new List<UpkeepItem>();
        foreach (dynamic u in Find(Session(), online, stop))
        {
            var driver = (int)u.Type == 2; var optional = (int)u.DeploymentAction == 4 || !(bool)u.AutoSelectOnWebSites; var bytes = (long)(decimal)u.MaxDownloadSize;
            list.Add(new((string)u.Identity.UpdateID, (string)u.Title, driver ? "A driver. Only install it if you know the device or have a problem with it." : optional ? "Optional." : "", !driver && !optional,
                // For big updates Windows adds up every variant it could need, which says nothing about the real download.
                bytes < 4L << 30 ? bytes : 0, true, driver ? Text(() => u.DriverClass) is { Length: > 0 } c ? c : "Driver" : ""));
        }
        return [.. list.DistinctBy(u => u.Id).OrderByDescending(u => u.Tick)];
    }
    private static string Text(Func<object?> read) { try { return read()?.ToString() ?? ""; } catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return ""; } }

    /// <summary>Installs one update after the other. Needs administrator rights.</summary>
    /// <param name="stop">Ends a download at once. An installation that has begun is always finished.</param>
    public static void Install(IReadOnlyCollection<string> ids, Action<UpkeepStep> step, Func<bool> stop)
    {
        dynamic session = Session();
        var left = ids.ToHashSet();
        foreach (dynamic u in Find(session, false, stop))
        {
            var id = (string)u.Identity.UpdateID;
            if (!left.Remove(id)) continue;
            if (stop()) return;
            try
            {
                step(new(id, "working", null, "Preparing"));
                if (!(bool)u.EulaAccepted) u.AcceptEula();
                dynamic one = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl", true)!)!; one.Add(u);
                if (!(bool)u.IsDownloaded)
                {
                    dynamic loader = session.CreateUpdateDownloader(); loader.Updates = one;
                    dynamic job = loader.BeginDownload(new UnknownWrapper(new Nobody()), new UnknownWrapper(new Nobody()), null);
                    while (!(bool)job.IsCompleted) { if (stop()) job.RequestAbort(); step(new(id, "working", (int)job.GetProgress().PercentComplete / 100d, "Downloading")); Thread.Sleep(500); }
                    if ((int)loader.EndDownload(job).ResultCode is not (2 or 3)) { if (stop()) return; step(new(id, "failed", null, "The download did not finish.")); continue; }
                }
                dynamic installer = session.CreateUpdateInstaller(); installer.Updates = one; installer.AllowSourcePrompts = false;
                dynamic work = installer.BeginInstall(new UnknownWrapper(new Nobody()), new UnknownWrapper(new Nobody()), null);
                while (!(bool)work.IsCompleted) { step(new(id, "working", (int)work.GetProgress().PercentComplete / 100d, "Installing")); Thread.Sleep(500); }
                dynamic r = installer.EndInstall(work);
                step((int)r.ResultCode is 2 or 3 ? new(id, "done", 1, (bool)r.RebootRequired ? "Restart Windows to finish" : null) : new(id, "failed", null, $"Windows Update reported error 0x{(int)r.GetUpdateResult(0).HResult:X8}."));
            }
            catch (COMException e) { step(new(id, "failed", null, $"Windows Update reported error 0x{e.HResult:X8}.")); }
        }
        foreach (var id in left) step(new(id, "failed", null, "Windows no longer offers this update."));
    }
}
