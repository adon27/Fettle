using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Fettle.Core;

/// <summary>Wi-Fi and Bluetooth tests. They talk only to your own router and listen for devices nearby. Nothing goes to the internet, and no names are kept.</summary>
public static unsafe partial class ConnectionTests
{
    public const int Asks = 100;
    public const double LossWatch = 5, SlowMs = 30, SpikeMs = 150, WeakDbm = -75;

    // ---- Wi-Fi ----------------------------------------------------------------------------------------------
    public static TestResult Wifi(Action<double, string> status, CancellationToken stop)
    {
        var cards = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && !n.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase)).ToList();
        if (cards.Count == 0) throw new InvalidOperationException("Windows shows no Wi-Fi adapter. It may be missing, or turned off in the firmware settings.");
        var card = cards.FirstOrDefault(n => n.OperationalStatus == OperationalStatus.Up) ?? throw new InvalidOperationException("Connect to a Wi-Fi network first, then start this test.");
        var ip = card.GetIPProperties();
        var router = ip.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any));
        var own = ip.UnicastAddresses.Select(u => u.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        if (router is null || own is null) throw new InvalidOperationException("This Wi-Fi network gives no router address to test against.");

        var times = new List<double?>(); var signals = new List<int>(); var id = Guid.Parse(card.Id);
        uint from = BitConverter.ToUInt32(own.GetAddressBytes()), to = BitConverter.ToUInt32(router.GetAddressBytes());
        var echo = IcmpCreateFile(); if (echo == -1) throw new InvalidOperationException("Windows did not allow the test to start.");
        try
        {
            for (var i = 0; i < Asks; i++)
            {
                status((double)i / Asks, "Asking your router 100 times. Stay where you normally use the laptop.");
                times.Add(Ask(echo, from, to));
                if (i % 10 == 0 && Signal(id) is { } s) signals.Add(s);
                if (stop.WaitHandle.WaitOne(100)) throw new OperationCanceledException();
            }
        }
        finally { IcmpCloseHandle(echo); }
        return JudgeWifi(times, signals.Count > 0 ? signals.Average() : null, card.Speed > 0 ? card.Speed / 1e6 : null);
    }

    public static TestResult JudgeWifi(IReadOnlyList<double?> times, double? dbm, double? mbps)
    {
        var got = times.Where(t => t is not null).Select(t => t!.Value).Order().ToList();
        if (got.Count == 0) throw new InvalidOperationException("Wi-Fi is connected, but the router did not answer. Some routers never do, so this says nothing about the adapter. Try another network.");
        double lost = 100d * (times.Count - got.Count) / times.Count, middle = got[got.Count / 2], high = got[Math.Min(got.Count - 1, (int)(got.Count * 0.95))];
        var weak = dbm < WeakDbm;
        var bad = lost >= LossWatch || middle > SlowMs || high > SpikeMs;
        var text = $"{got.Count} of {times.Count} requests answered by the router, usually in {middle:0.#} ms, the slowest in {high:0} ms." + (mbps is { } m ? $" Link speed {m:N0} Mbit/s." : "") + (dbm is { } d ? $" Signal {d:0} dBm{(weak ? ", which is weak" : "")}." : "")
            + (!bad ? "" : weak ? " Move closer to the router and repeat. If it stays bad, the antenna or adapter needs checking." : " The signal alone does not explain this. Repeat near the router or on another network, to tell the laptop from the network.");
        return new("wifi", "Wi-Fi", bad ? "watch" : "pass", text, DateTime.Now);
    }

    private static double? Ask(nint echo, uint from, uint to)
    {
        var reply = stackalloc byte[256]; var data = stackalloc byte[32]; new Span<byte>(data, 32).Clear();
        var t = Stopwatch.GetTimestamp();
        // The source address makes the question leave through Wi-Fi even when a cable is connected too.
        var n = IcmpSendEcho2Ex(echo, 0, 0, 0, from, to, data, 32, 0, reply, 256, 1000);
        return n > 0 && *(uint*)(reply + 4) == 0 ? Stopwatch.GetElapsedTime(t).TotalMilliseconds : null;
    }

    private static int? Signal(Guid card)
    {
        if (WlanOpenHandle(2, 0, out _, out var h) != 0) return null;
        try
        {
            if (WlanQueryInterface(h, card, 0x10000102, 0, out var size, out var data, 0) != 0) return null;
            try { return size >= 4 && *(int*)data is < 0 and > -120 and var v ? v : null; } finally { WlanFreeMemory(data); }
        }
        finally { WlanCloseHandle(h, 0); }
    }

    // ---- Bluetooth ------------------------------------------------------------------------------------------
    public static TestResult Bluetooth(Action<double, string> status, CancellationToken stop)
    {
        var size = 4;
        var find = BluetoothFindFirstRadio(size, out var radio);
        if (find == 0) throw new InvalidOperationException("No Bluetooth radio answered. Turn Bluetooth on in Windows first. If it is on, the adapter is missing or its driver is not working.");
        BluetoothFindRadioClose(find);
        try
        {
            var search = Task.Run(() => Search(radio));
            var clock = Stopwatch.StartNew();
            while (!search.IsCompleted)
            {
                status(Math.Min(0.99, clock.Elapsed.TotalSeconds / 11), "Listening for Bluetooth devices nearby. A phone with its Bluetooth settings open is enough.");
                if (stop.WaitHandle.WaitOne(300)) throw new OperationCanceledException();
            }
            var (connected, nearby) = search.GetAwaiter().GetResult();
            return JudgeBluetooth(connected, nearby);
        }
        finally { CloseHandle(radio); }
    }

    public static TestResult JudgeBluetooth(int connected, int nearby)
    {
        if (connected + nearby == 0) throw new InvalidOperationException("The Bluetooth radio is on, but no device was in reach, so there is no result. Open the Bluetooth settings on a phone, put it next to the laptop, and start again.");
        static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
        return new("bluetooth", "Bluetooth", "pass", "The radio works: " + (connected > 0 ? Count(connected, "connected device") : "") + (connected > 0 && nearby > 0 ? " and " : "") + (nearby > 0 ? $"{Count(nearby, connected > 0 ? "other" : "device")} heard nearby" : "") + ". Range and sound quality were not measured.", DateTime.Now);
    }

    private static (int, int) Search(nint radio)
    {
        var p = new BtSearch { Size = sizeof(BtSearch), Unknown = 1, Connected = 1, Inquiry = 1, Timeout = 8, Radio = radio };
        var d = new BtDevice { Size = sizeof(BtDevice) };
        var connected = new HashSet<ulong>(); var nearby = new HashSet<ulong>();
        var find = BluetoothFindFirstDevice(&p, &d);
        if (find == 0) return (0, 0);
        try { do (d.IsConnected != 0 ? connected : nearby).Add(d.Address); while (BluetoothFindNextDevice(find, &d) != 0); }
        finally { BluetoothFindDeviceClose(find); }
        return (connected.Count, nearby.Count);
    }

    private struct BtSearch { public int Size, Authenticated, Remembered, Unknown, Connected, Inquiry; public byte Timeout; public nint Radio; }
    private struct BtDevice { public int Size; public ulong Address; public uint Class; public int IsConnected, IsRemembered, IsPaired; public fixed ushort Seen[8]; public fixed ushort Used[8]; public fixed char Name[248]; }

    [LibraryImport("iphlpapi.dll")] private static partial nint IcmpCreateFile();
    [LibraryImport("iphlpapi.dll")] private static partial int IcmpCloseHandle(nint h);
    [LibraryImport("iphlpapi.dll")] private static partial uint IcmpSendEcho2Ex(nint h, nint done, nint routine, nint context, uint from, uint to, byte* data, ushort size, nint options, byte* reply, uint replySize, uint timeout);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanOpenHandle(uint version, nint reserved, out uint negotiated, out nint h);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanQueryInterface(nint h, in Guid card, uint what, nint reserved, out uint size, out nint data, nint type);
    [LibraryImport("wlanapi.dll")] private static partial void WlanFreeMemory(nint data);
    [LibraryImport("wlanapi.dll")] private static partial uint WlanCloseHandle(nint h, nint reserved);
    [LibraryImport("BluetoothApis.dll")] private static partial nint BluetoothFindFirstRadio(in int size, out nint radio);
    [LibraryImport("BluetoothApis.dll")] private static partial int BluetoothFindRadioClose(nint find);
    [LibraryImport("BluetoothApis.dll")] private static partial nint BluetoothFindFirstDevice(BtSearch* search, BtDevice* device);
    [LibraryImport("BluetoothApis.dll")] private static partial int BluetoothFindNextDevice(nint find, BtDevice* device);
    [LibraryImport("BluetoothApis.dll")] private static partial int BluetoothFindDeviceClose(nint find);
    [LibraryImport("kernel32.dll")] private static partial int CloseHandle(nint h);
}
