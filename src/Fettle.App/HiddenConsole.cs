using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Fettle.Core;
using Microsoft.Win32.SafeHandles;

namespace Fettle.App;

/// <summary>Runs a console tool in a console nobody sees. winget shows its progress only when it has one.</summary>
internal static partial class HiddenConsole
{
    private const short Width = 160, Height = 60;

    public static (int Code, IReadOnlyList<string> Lines) Run(string file, string[] args, Action<string> line, TimeSpan limit)
    {
        Check(CreatePipe(out var inRead, out var inWrite, 0, 0)); Check(CreatePipe(out var outRead, out var outWrite, 0, 0));
        using var typed = inWrite; using var written = outRead;
        nint console;
        using (inRead) using (outWrite) Marshal.ThrowExceptionForHR(CreatePseudoConsole(Width | Height << 16, inRead, outWrite, 0, out console));
        var screen = new ConsoleScreen(Width, Height); Task? reading = null; var open = true; nint list = 0;
        void Close() { if (open) { open = false; ClosePseudoConsole(console); } }
        try
        {
            nint size = 0; InitializeProcThreadAttributeList(0, 1, 0, ref size); list = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(list, 1, 0, ref size)); Check(UpdateProcThreadAttribute(list, 0, 0x20016, console, nint.Size, 0, 0));
            // Without empty handles of its own the tool would write to Fettle's output instead.
            var start = new Startup { Size = Marshal.SizeOf<Startup>(), Flags = 0x100, List = list };
            var command = $"\"{file}\" {string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}\0".ToCharArray();
            Check(CreateProcessW(file, command, 0, 0, false, 0x80000, 0, Environment.SystemDirectory, ref start, out var p));
            CloseHandle(p.Thread); using var process = new SafeWaitHandle(p.Process, true);
            reading = Task.Run(() =>
            {
                using var stream = new FileStream(written, FileAccess.Read, 1); var bytes = new byte[8192]; var text = new char[8192]; var utf8 = Encoding.UTF8.GetDecoder(); var last = "";
                try { while (stream.Read(bytes, 0, bytes.Length) is > 0 and var n) { screen.Write(text.AsSpan(0, utf8.GetChars(bytes, 0, n, text, 0))); if (screen.Line != last) line(last = screen.Line); } } catch (IOException) { }
            });
            using var ended = new ManualResetEvent(false) { SafeWaitHandle = process };
            if (!ended.WaitOne(limit)) { TerminateProcess(process, 1); throw new InvalidOperationException("The installer took too long."); }
            Check(GetExitCodeProcess(process, out var code));
            Close(); reading.Wait(TimeSpan.FromSeconds(10));
            return (code, [.. screen.Lines]);
        }
        finally { Close(); if (list != 0) { DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); } }
    }

    private static void Check(bool ok) { if (!ok) throw new Win32Exception(); }

    [StructLayout(LayoutKind.Sequential)]
    private struct Startup { public int Size; nint _a, _b, _c; int _d, _e, _f, _g, _h, _i, _j; public int Flags; short _k, _l; nint _m, _n, _o, _p; public nint List; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Started { public nint Process, Thread; public int ProcessId, ThreadId; }

    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, nint security, int size);
    [LibraryImport("kernel32")] private static partial int CreatePseudoConsole(int size, SafeFileHandle input, SafeFileHandle output, int flags, out nint console);
    [LibraryImport("kernel32")] private static partial void ClosePseudoConsole(nint console);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateProcThreadAttribute(nint list, int flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [LibraryImport("kernel32")] private static partial void DeleteProcThreadAttributeList(nint list);
    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateProcessW(string file, [In, Out] char[] command, nint process, nint thread, [MarshalAs(UnmanagedType.Bool)] bool inherit, int flags, nint environment, string folder, ref Startup start, out Started started);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetExitCodeProcess(SafeWaitHandle process, out int code);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TerminateProcess(SafeWaitHandle process, int code);
}
