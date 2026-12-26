using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fettle.Core;

/// <summary>One port as a hub reports it. A blue USB socket is two of these: one for USB 2 and one for USB 3.</summary>
/// <param name="Status">0 empty, 1 working, anything else a failure code from Windows.</param>
public sealed record RawPort(string Hub, int Port, bool Outer, bool TypeC, string CompanionHub, int Companion, int Status, double Mbps);

/// <summary>One socket on the laptop during a test.</summary>
public sealed record UsbSocket(string Id, bool TypeC, bool InUse, bool Worked, double Mbps, int Trouble);

/// <summary>Reads the laptop's own USB ports from Windows. Only asks; it changes nothing and needs no administrator rights.</summary>
public static unsafe partial class UsbPorts
{
    private static readonly Guid Hubs = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");
    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_List_SizeW")] private static partial int ListSize(out int length, in Guid kind, nint device, int flags);
    [LibraryImport("cfgmgr32.dll", EntryPoint = "CM_Get_Device_Interface_ListW")] private static partial int List(in Guid kind, nint device, char* buffer, int length, int flags);
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)] private static partial SafeFileHandle Open(string name, uint access, uint share, nint security, uint how, uint flags, nint template);
    [LibraryImport("kernel32.dll")] private static partial int DeviceIoControl(SafeFileHandle h, uint code, byte* input, int inputSize, byte* output, int outputSize, out int got, nint overlapped);

    public static List<RawPort> Read()
    {
        var ports = new List<RawPort>();
        if (ListSize(out var length, Hubs, 0, 0) != 0 || length <= 1) return ports;
        var names = new char[length];
        fixed (char* p = names) if (List(Hubs, 0, p, length, 0) != 0) return ports;
        var buffer = stackalloc byte[1024];
        // Only the hubs inside the laptop: a hub you plugged in counts as one device on its socket.
        foreach (var name in new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(n => n.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase)))
        {
            using var h = Open(name, 0x40000000, 2, 0, 3, 0, 0);
            if (h.IsInvalid || !Ask(258, 0, 1024)) continue;
            var count = buffer[6]; var hub = Plain(name);
            for (var i = 1; i <= count; i++)
            {
                if (!Ask(274, i, 1024)) continue;
                int speed = buffer[23], state = *(int*)(buffer + 31);
                uint fast = Ask(279, i, 16) ? *(uint*)(buffer + 12) : 0;
                uint flags = 0; var other = 0; var otherHub = "";
                if (Ask(278, i, 1024)) { flags = *(uint*)(buffer + 8); other = *(ushort*)(buffer + 14); otherHub = Plain(new string((char*)(buffer + 16))); }
                ports.Add(new(hub, i, (flags & 1) != 0, (flags & 8) != 0, otherHub.Length > 0 ? otherHub : hub, other, state, state != 1 ? 0 : (fast & 4) != 0 ? 10000 : (fast & 1) != 0 || speed == 3 ? 5000 : speed == 2 ? 480 : speed == 1 ? 12 : 1.5));
            }

            bool Ask(int function, int port, int size)
            {
                new Span<byte>(buffer, 1024).Clear(); *(int*)buffer = port;
                if (function == 279) { *(int*)(buffer + 4) = 16; *(int*)(buffer + 8) = 7; }
                return DeviceIoControl(h, (uint)(0x220000 | function << 2), buffer, size, buffer, size, out _, 0) != 0;
            }
        }
        return ports;
    }

    private static string Plain(string s) => s.TrimStart('\\', '?', '.').ToUpperInvariant();
}

/// <summary>Follows the sockets while the user plugs something into each one.</summary>
public sealed class UsbWatch
{
    private readonly Dictionary<string, UsbSocket> _sockets = [];
    public IReadOnlyList<UsbSocket> Sockets => [.. _sockets.Values];

    public void Update(IReadOnlyList<RawPort> ports)
    {
        foreach (var g in ports.Where(p => p.Outer).GroupBy(Socket))
        {
            var old = _sockets.GetValueOrDefault(g.Key);
            var trouble = g.Select(p => p.Status).FirstOrDefault(s => s is >= 2 and <= 6);
            var now = g.Where(p => p.Status == 1).ToList();
            _sockets[g.Key] = new(g.Key, g.Any(p => p.TypeC), now.Count > 0, old?.Worked == true || now.Count > 0, Math.Max(old?.Mbps ?? 0, now.Count > 0 ? now.Max(p => p.Mbps) : 0),
                now.Count > 0 ? 0 : trouble != 0 ? trouble : old?.Trouble ?? 0); // a device that works on the second try clears the trouble
        }
    }

    private static string Socket(RawPort p)
    {
        var own = $"{p.Hub}:{p.Port:000}"; if (p.Companion == 0) return own;
        var other = $"{p.CompanionHub}:{p.Companion:000}";
        return string.CompareOrdinal(own, other) <= 0 ? own : other;
    }

    /// <param name="fine">What the user saw: true when every socket reacted.</param>
    public TestResult Judge(bool fine)
    {
        var all = Sockets; var worked = all.Where(s => s.Worked).ToList();
        if (fine && worked.Count == 0) throw new InvalidOperationException("Nothing was plugged in during the test, so there is no result.");
        var text = $"{worked.Count} USB socket{(worked.Count == 1 ? "" : "s")} worked" + (worked.Count > 0 ? $" ({string.Join(", ", worked.Select(s => Speed(s.Mbps)))})" : "") + ".";
        if (all.Any(s => s.Trouble == 4)) return Say("fail", " One socket drew too much current and Windows switched it off. Look for bent or dirty contacts.");
        if (!fine) return Say("fail", " You reported one that does not work. Clean it, try another device, then have the socket checked.");
        if (all.Any(s => s.Trouble != 0)) return Say("watch", " In one socket the device was not recognised. Try another device there.");
        return Say("pass", all.Count > worked.Count ? $" The firmware lists {all.Count}, which can include sockets this model does not have." : "");
        TestResult Say(string outcome, string more) => new("usb", "USB ports", outcome, text + more, DateTime.Now);
    }

    public static string Speed(double mbps) => mbps >= 10000 ? "10 Gbit/s or more" : mbps >= 1000 ? $"{mbps / 1000:0} Gbit/s" : $"{mbps:0.#} Mbit/s";
}
