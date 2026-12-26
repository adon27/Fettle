using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using Fettle.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Fettle.App;

/// <summary>
/// "Always open as administrator". Off unless switched on. Windows starts Fettle from two scheduled tasks of this person,
/// which only administrators can change. They take no arguments from outside and start only the installed Fettle.
/// </summary>
internal static partial class AlwaysAdmin
{
    public const string TurnOn = "--always-admin", Forget = "--forget-admin", FromTask = "--from-task";
    private const string Folder = "Fettle", Quiet = " in the background";
    private static readonly string Me = WindowsIdentity.GetCurrent().User!.Value;
    private static bool? _on;

    private static string Exe => Environment.ProcessPath!;
    /// <summary>Anything a normal program could replace must never start with administrator rights by itself.</summary>
    private static bool Installed => Exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why the switch cannot be used here. Null when it can.</summary>
    public static string? Hindrance => Data.Custom is not null ? null
        : !Installed ? "This only works with the installed Fettle."
        : !SamePerson() ? "Fettle is running under another account, so this cannot be set for you." : null;

    public static bool On => _on ??= Data.Custom is not null ? Trial() : Attempt<string>(() => (string)Path(Find("Open"))) is string p && p.Equals(Exe, StringComparison.OrdinalIgnoreCase);

    private static bool Trial() { using var k = Registry.CurrentUser.OpenSubKey(@"Software\FettleTrial"); return k?.GetValue("AlwaysAdmin") is 1; }

    public static void Recheck() => _on = null;

    /// <summary>Needs administrator rights, except in a rehearsal.</summary>
    public static void Set(bool on)
    {
        _on = null;
        if (Data.Custom is not null) { using var k = Registry.CurrentUser.CreateSubKey(@"Software\FettleTrial"); k.SetValue("AlwaysAdmin", on ? 1 : 0); return; }
        if (!on) { foreach (var kind in new[] { "Open", "Open" + Quiet }) Attempt<object>(() => { Tasks().DeleteTask(Name(kind), 0); return null; }); return; }
        if (Hindrance is { } why) throw new InvalidOperationException(why);
        dynamic root = Service().GetFolder("\\"), folder;
        try { folder = root.GetFolder(Folder); } catch (Exception e) when (Missing(e)) { folder = root.CreateFolder(Folder, null); }
        // 6: create or replace. 3: only while this person is signed in, so no password is stored.
        foreach (var kind in new[] { "Open", "Open" + Quiet }) folder.RegisterTask(Name(kind), Xml(kind != "Open"), 6, null, null, 3, Rules);
    }

    /// <summary>Removes the tasks of everyone who used the switch. For the uninstaller.</summary>
    public static int RemoveAll()
    {
        try
        {
            dynamic folder = Tasks(), all = folder.GetTasks(1);
            for (var i = (int)all.Count; i >= 1; i--) folder.DeleteTask((string)all.Item(i).Name, 0);
            Service().GetFolder("\\").DeleteFolder(Folder, 0);
            return 0;
        }
        catch (Exception e) when (Missing(e)) { return 0; }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { return 1; }
    }

    /// <summary>Hands over to the task. False when this Fettle should simply go on itself.</summary>
    public static bool Start(bool quiet, Func<bool> running)
    {
        if (Data.Custom is not null || SnapshotReader.IsElevated() || !On) return false;
        AllowSetForegroundWindow(-1); // otherwise the new window could open behind the others
        if (Attempt<object>(() => Find(quiet ? "Open" + Quiet : "Open").Run(null)) is null) return false;
        for (var i = 0; i < 100; i++) { if (running()) return true; Thread.Sleep(100); }
        return false;
    }

    // Full control for administrators and Windows. This person may look at the task and start it.
    private static string Rules => $"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{Me})";
    private static string Name(string kind) => $"{kind} {Me}";

    private static string Xml(bool quiet) => $"""
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Author>Fettle</Author><Description>Opens Fettle as administrator{(quiet ? Quiet : "")}. Switch it off in Fettle under Settings.</Description></RegistrationInfo>
          <Principals><Principal id="Me"><UserId>{Me}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings><MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>false</AllowHardTerminate><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority></Settings>
          <Actions Context="Me"><Exec><Command>"{SecurityElement.Escape(Exe)}"</Command><Arguments>{FromTask}{(quiet ? " --background" : "")}</Arguments></Exec></Actions>
        </Task>
        """;

    private static dynamic Service() { dynamic s = Activator.CreateInstance(Type.GetTypeFromCLSID(new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd"))!)!; s.Connect(); return s; }
    private static dynamic Tasks() => Service().GetFolder("\\" + Folder);
    private static dynamic Find(string kind) => Tasks().GetTask(Name(kind));
    private static string Path(dynamic task) => ((string)task.Definition.Actions.Item(1).Path).Trim('"');
    private static bool Missing(Exception e) => e is FileNotFoundException or DirectoryNotFoundException;
    private static T? Attempt<T>(Func<T?> read) where T : class { try { return read(); } catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { return null; } }

    /// <summary>False when somebody else's administrator password was used.</summary>
    public static bool SamePerson()
    {
        if (!WTSQuerySessionInformationW(0, -1, 5, out var name, out _)) return false;
        try { return string.Equals(Marshal.PtrToStringUni(name), Environment.UserName, StringComparison.OrdinalIgnoreCase); } finally { WTSFreeMemory(name); }
    }

    /// <summary>Starts this Fettle again without administrator rights, with the rights of this person's desktop.</summary>
    public static Process StartNormally(IEnumerable<string> args)
    {
        if (GetShellWindow() is var shell && shell == 0 || GetWindowThreadProcessId(shell, out var id) == 0) throw new Win32Exception("The desktop is not running.");
        using var desktop = OpenProcess(0x1000, false, id); // may only ask about it
        Check(!desktop.IsInvalid); Check(OpenProcessToken(desktop, 0x0002 | 0x0008, out var token)); // copy, look
        using (token)
        {
            using (var who = new WindowsIdentity(token.DangerousGetHandle()))
                if (who.User?.Value != Me || new WindowsPrincipal(who).IsInRole(WindowsBuiltInRole.Administrator)) throw new Win32Exception("The desktop has other rights.");
            Check(DuplicateTokenEx(token, 0x018B, 0, 2, 1, out var copy));
            using (copy)
            {
                var start = new Startup { Size = Marshal.SizeOf<Startup>() };
                var command = (string.Join(' ', new[] { Exe }.Concat(args).Select(a => $"\"{a}\"")) + "\0").ToCharArray();
                Check(CreateProcessWithTokenW(copy, 0, Exe, command, 0, 0, Environment.SystemDirectory, ref start, out var p));
                CloseHandle(p.Thread);
                try { return Process.GetProcessById(p.ProcessId); } finally { CloseHandle(p.Process); }
            }
        }
    }

    private static void Check(bool ok) { if (!ok) throw new Win32Exception(); }

    [StructLayout(LayoutKind.Sequential)] private struct Startup { public int Size; nint _a, _b, _c; int _d, _e, _f, _g, _h, _i, _j, _k; short _l, _m; nint _n, _o, _p, _q; }
    [StructLayout(LayoutKind.Sequential)] private struct Started { public nint Process, Thread; public int ProcessId, ThreadId; }
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AllowSetForegroundWindow(int process);
    [LibraryImport("user32")] private static partial nint GetShellWindow();
    [LibraryImport("user32")] private static partial int GetWindowThreadProcessId(nint window, out int process);
    [LibraryImport("kernel32", SetLastError = true)] private static partial SafeProcessHandle OpenProcess(int access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("advapi32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool OpenProcessToken(SafeProcessHandle process, int access, out SafeAccessTokenHandle token);
    [LibraryImport("advapi32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DuplicateTokenEx(SafeAccessTokenHandle token, int access, nint security, int level, int type, out SafeAccessTokenHandle copy);
    [LibraryImport("advapi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessWithTokenW(SafeAccessTokenHandle token, int logon, string file, [In, Out] char[] command, int flags, nint environment, string folder, ref Startup start, out Started started);
    [LibraryImport("wtsapi32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WTSQuerySessionInformationW(nint server, int session, int what, out nint text, out int size);
    [LibraryImport("wtsapi32")] private static partial void WTSFreeMemory(nint memory);
}
