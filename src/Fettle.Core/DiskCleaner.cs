using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Fettle.Core;

/// <summary>A kind of file that Windows' own Disk Cleanup can remove. Only kinds on this list are ever offered.</summary>
public sealed record CleanKind(string Key, string Name, string Note, bool Tick, bool NeedsAdmin = false);

/// <summary>Runs the cleaners behind Windows' Disk Cleanup, one by one. They measure and delete; Fettle only asks and shows.</summary>
public static class DiskCleaner
{
    public const string Caches = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";
    // Left out on purpose: the Downloads folder, the files for resetting the PC, language packs and offline files.
    public static IReadOnlyList<CleanKind> Kinds { get; } =
    [
        new("Temporary Files", "Temporary files", "Left behind by programs that no longer need them.", true),
        new("Internet Cache Files", "Temporary internet files", "Of older Windows parts. Your browsers keep their own.", true),
        new("Thumbnail Cache", "Thumbnails", "Windows makes them again, so folders of pictures open slower once.", true),
        new("D3D Shader Cache", "Graphics cache", "Games and apps build it again.", true),
        new("Delivery Optimization Files", "Copies of downloaded updates", "Kept to share with other computers.", true, true),
        new("Update Cleanup", "Replaced Windows updates", "Installed updates can then not be uninstalled any more. This can take many minutes.", false, true),
        new("Windows Defender", "Old Windows Security files", "Protection stays on.", true, true),
        new("Windows Upgrade Log Files", "Upgrade logs", "Only useful when an upgrade failed.", true, true),
        new("Setup Log Files", "Setup logs", "Only useful when setup failed.", true, true),
        new("Temporary Setup Files", "Temporary setup files", "", true, true),
        new("Device Driver Packages", "Old driver versions", "You can then not go back to an older driver.", false, true),
        new("Windows Error Reporting Files", "Error reports", "Keep them while you are looking into a crash.", false, true),
        new("System error memory dump files", "Crash memory dumps", "Keep them while you are looking into a crash.", false, true),
        new("System error minidump files", "Small crash dumps", "Keep them while you are looking into a crash.", false, true),
        new("Previous Installations", "Previous Windows version", "You can then not go back to it.", false, true),
        new("Recycle Bin", "Recycle Bin", "Everything in it is gone for good. Look through it first.", false)
    ];

    /// <summary>What a clean-up really achieved, from the sizes before and after it.</summary>
    public static (bool Ok, string Text) Outcome(ulong before, ulong after)
    {
        static string Size(ulong b) => b >= 1UL << 30 ? FormattableString.Invariant($"{b / (double)(1 << 30):0.0} GB") : b >= 1 << 20 ? $"{b >> 20} MB" : $"{Math.Max(1, b >> 10)} KB";
        var freed = before > after ? before - after : 0; const string Why = "Windows' cleaner cannot remove files that are in use or whose path is too long.";
        if (after <= Math.Max(before / 20, 1 << 20)) return (true, freed == 0 ? "Nothing was left to remove." : $"Freed {Size(freed)}.");
        return freed <= before / 20 ? (false, $"{Size(after)} is still there. {Why}") : (true, $"Freed {Size(freed)}. {Size(after)} is still there. {Why}");
    }

    [ComImport, Guid("8FCE5227-04DA-11d1-A004-00805F8ABE06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICleaner
    {
        [PreserveSig] int Initialize(nint key, [MarshalAs(UnmanagedType.LPWStr)] string volume, out nint name, out nint description, ref uint flags);
        [PreserveSig] int GetSpaceUsed(out ulong bytes, IProgress callback);
        [PreserveSig] int Purge(ulong bytes, IProgress callback);
        [PreserveSig] int ShowProperties(nint window);
        [PreserveSig] int Deactivate(out uint flags);
    }
    [ComImport, Guid("02b7e3ba-4db3-11d2-b2d9-00c04f8eec8c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICleaner2
    {
        [PreserveSig] int Initialize(nint key, [MarshalAs(UnmanagedType.LPWStr)] string volume, out nint name, out nint description, ref uint flags);
        [PreserveSig] int GetSpaceUsed(out ulong bytes, IProgress callback);
        [PreserveSig] int Purge(ulong bytes, IProgress callback);
        [PreserveSig] int ShowProperties(nint window);
        [PreserveSig] int Deactivate(out uint flags);
        [PreserveSig] int InitializeEx(nint key, [MarshalAs(UnmanagedType.LPWStr)] string volume, [MarshalAs(UnmanagedType.LPWStr)] string keyName, out nint name, out nint description, out nint button, ref uint flags);
    }
    [ComVisible(true), Guid("6E793361-73C6-11D0-8469-00AA00442901"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgress
    {
        [PreserveSig] int ScanProgress(ulong used, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string? status);
        [PreserveSig] int PurgeProgress(ulong freed, ulong left, uint flags, [MarshalAs(UnmanagedType.LPWStr)] string? status);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Listener(Func<ulong, bool> freed) : IProgress
    {
        private const int Abort = unchecked((int)0x80004004);
        public int ScanProgress(ulong used, uint flags, string? status) => freed(0) ? 0 : Abort;
        public int PurgeProgress(ulong done, ulong left, uint flags, string? status) => freed(done) ? 0 : Abort;
    }

    /// <summary>Measures one kind of file, and deletes it when asked. Must run on an STA thread.</summary>
    /// <param name="freed">Gets the bytes freed so far, and returns false to stop.</param>
    /// <returns>Bytes found. Null when Windows has no such cleaner here, or it has nothing to do.</returns>
    public static ulong? Run(RegistryKey caches, string name, string volume, bool delete, Func<ulong, bool> freed)
    {
        using var key = caches.OpenSubKey(name);
        if (key?.GetValue("") is not string id || !Guid.TryParse(id, out var guid) || Type.GetTypeFromCLSID(guid) is not { } type) return null;
        nint title = 0, text = 0, button = 0; object? com = null;
        try
        {
            com = Activator.CreateInstance(type);
            var listener = new Listener(freed); uint flags = 1; int hr;
            if (com is ICleaner2 two) hr = two.InitializeEx(key.Handle.DangerousGetHandle(), volume, name, out title, out text, out button, ref flags);
            else if (com is ICleaner one) hr = one.Initialize(key.Handle.DangerousGetHandle(), volume, out title, out text, ref flags);
            else return null;
            if (hr != 0) return null; // S_FALSE: nothing to clean on this volume
            var cleaner = (ICleaner)com;
            hr = cleaner.GetSpaceUsed(out var bytes, listener);
            if (hr < 0) return null;
            if (delete && bytes > 0) { hr = cleaner.Purge(bytes, listener); if (hr < 0 && hr != unchecked((int)0x80004004) && hr != unchecked((int)0x80030100)) Marshal.ThrowExceptionForHR(hr); } // STG_E_NOMOREFILES is a normal end
            cleaner.Deactivate(out _);
            return bytes;
        }
        finally { foreach (var p in new[] { title, text, button }) Marshal.FreeCoTaskMem(p); if (com is not null) Marshal.FinalReleaseComObject(com); }
    }
}
