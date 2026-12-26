using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Security.Principal;
using Microsoft.Win32;

namespace Fettle.Core;

/// <summary>Reads what the machine is. Each part fails on its own, so one broken provider never hides the rest.</summary>
public static class SnapshotReader
{
    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static Snapshot Read(BatteryInfo? battery)
    {
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        T Try<T>(string what, T fallback, Func<T> read)
        {
            try { return read(); }
            catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or EventLogException or IOException or FormatException or InvalidCastException or OverflowException)
            { errors.Add(what); return fallback; }
        }
        // The providers are independent and slow, so they run side by side.
        var system = Task.Run(() => Try("System details", new SystemInfo("", "Unknown model", "", "", false, "", "", "", null, null, null), ReadSystem));
        var cpu = Task.Run(() => Try("Processor details", new CpuInfo("Unknown processor", 0, 0, 0), ReadCpu));
        var memory = Task.Run(() => Try("Memory details", new MemoryInfo(0, null, []), ReadMemory));
        var drives = Task.Run(() => Try<IReadOnlyList<DriveInfo>>("Drive details", [], ReadDrives));
        var volumes = Task.Run(() => Try<IReadOnlyList<VolumeInfo>>("Volumes", [], ReadVolumes));
        var gpus = Task.Run(() => Try<IReadOnlyList<GpuInfo>>("Graphics details", [], () =>
            [.. Query("SELECT Name,DriverVersion FROM Win32_VideoController").Select(o => new GpuInfo(S(o, "Name"), S(o, "DriverVersion")))]));
        var net = Task.Run(() => Try<IReadOnlyList<NetInfo>>("Network adapters", [], () =>
            [.. Query("SELECT InterfaceDescription,State,NdisPhysicalMedium,MediaConnectState FROM MSFT_NetAdapter WHERE HardwareInterface=TRUE", @"root\StandardCimv2")
                .Select(o => new NetInfo(S(o, "InterfaceDescription"), I(o, "NdisPhysicalMedium") == 9, I(o, "MediaConnectState") == 1))]));
        var devices = Task.Run(() => Try<IReadOnlyList<ProblemDevice>>("Device problems", [], () =>
            [.. Query("SELECT Name,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode<>0")
                // 22 is "disabled by the user" and 45 is "not connected": neither is a fault.
                .Select(o => new ProblemDevice(S(o, "Name") is { Length: > 0 } n ? n : "Unknown device", I(o, "ConfigManagerErrorCode") ?? 0)).Where(d => d.Code is not (22 or 45))]));
        var events = Task.Run(() => Try<EventSummary?>("Windows error history", null, ReadEvents));
        var cycles = Task.Run(() => { try { return Query("SELECT CycleCount FROM BatteryCycleCount", @"root\wmi").Select(o => I(o, "CycleCount")).FirstOrDefault(); } catch (ManagementException) { return null; } });
        Task.WaitAll(system, cpu, memory, drives, volumes, gpus, net, devices, events, cycles);

        var cycleCount = cycles.Result is > 0 ? cycles.Result : null;
        return new(DateTime.Now, IsElevated(), system.Result, cpu.Result, memory.Result, drives.Result, volumes.Result,
            battery is null ? null : battery with { Cycles = cycleCount }, gpus.Result, net.Result, devices.Result, events.Result, [.. errors], ThinkPadFan.DriverInstalled());
    }

    internal static List<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2")
    {
        using var searcher = new ManagementObjectSearcher(scope, wql, new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(15) });
        using var results = searcher.Get();
        return [.. results.Cast<ManagementBaseObject>()];
    }
    internal static string S(ManagementBaseObject o, string p) => Convert.ToString(o[p], CultureInfo.InvariantCulture)?.Trim() ?? "";
    internal static int? I(ManagementBaseObject o, string p) => o[p] is null ? null : Convert.ToInt32(o[p], CultureInfo.InvariantCulture);
    internal static double D(ManagementBaseObject o, string p) => o[p] is null ? 0 : Convert.ToDouble(o[p], CultureInfo.InvariantCulture);
    private static DateTime? Date(ManagementBaseObject o, string p) => S(o, p) is { Length: > 0 } d ? ManagementDateTimeConverter.ToDateTime(d) : null;

    private static SystemInfo ReadSystem()
    {
        var pc = Query("SELECT Manufacturer,Model,PCSystemType FROM Win32_ComputerSystem")[0];
        var product = Query("SELECT Version FROM Win32_ComputerSystemProduct")[0];
        var bios = Query("SELECT SMBIOSBIOSVersion,ReleaseDate,SerialNumber FROM Win32_BIOS")[0];
        var os = Query("SELECT Caption,BuildNumber,LastBootUpTime FROM Win32_OperatingSystem")[0];
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
        return new(S(pc, "Manufacturer"), S(pc, "Model"), S(product, "Version"), S(bios, "SerialNumber"), I(pc, "PCSystemType") == 2,
            S(os, "Caption").Replace("Microsoft ", ""), S(os, "BuildNumber"), S(bios, "SMBIOSBIOSVersion"), Date(bios, "ReleaseDate"),
            Date(os, "LastBootUpTime"), key?.GetValue("UEFISecureBootEnabled") is int v ? v == 1 : null);
    }

    private static CpuInfo ReadCpu()
    {
        var all = Query("SELECT Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed FROM Win32_Processor");
        return new(S(all[0], "Name").Replace("(R)", "").Replace("(TM)", ""), all.Sum(o => I(o, "NumberOfCores") ?? 0),
            all.Sum(o => I(o, "NumberOfLogicalProcessors") ?? 0), I(all[0], "MaxClockSpeed") ?? 0);
    }

    private static MemoryInfo ReadMemory()
    {
        var modules = Query("SELECT Manufacturer,PartNumber,Capacity,ConfiguredClockSpeed,DeviceLocator,SMBIOSMemoryType FROM Win32_PhysicalMemory");
        var type = modules.Select(o => I(o, "SMBIOSMemoryType")).FirstOrDefault() switch { 24 => "DDR3", 26 => "DDR4", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => null };
        var list = modules.Select(o => new MemoryModule(S(o, "Manufacturer"), S(o, "PartNumber"), D(o, "Capacity") / (1L << 30), I(o, "ConfiguredClockSpeed") ?? 0, S(o, "DeviceLocator"))).ToList();
        var arrays = Query("SELECT MemoryDevices,MaxCapacityEx FROM Win32_PhysicalMemoryArray");
        var slots = arrays.Sum(o => I(o, "MemoryDevices") ?? 0);
        var max = arrays.Sum(o => D(o, "MaxCapacityEx")) / (1 << 20); // reported in KB
        var total = D(Query("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem")[0], "TotalPhysicalMemory") / (1L << 30);
        return new(Math.Round(total, 1), slots > 0 ? slots : null, list, type, max is >= 1 and <= 1024 ? max : null);
    }

    private static List<DriveInfo> ReadDrives()
    {
        static string Bus(int? b) => b switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", 8 => "RAID", 12 => "SD", 13 => "MMC", _ => "Other" };
        var admin = IsElevated();
        return [.. Query("SELECT DeviceId,FriendlyName,BusType,MediaType,Size,FirmwareVersion,HealthStatus FROM MSFT_PhysicalDisk", @"root\Microsoft\Windows\Storage")
            .Select(o =>
            {
                var number = int.Parse(S(o, "DeviceId"), CultureInfo.InvariantCulture);
                var bus = Bus(I(o, "BusType"));
                return new DriveInfo(number, S(o, "FriendlyName"), bus, I(o, "MediaType") switch { 3 => "HDD", 4 => "SSD", _ => "Drive" }, D(o, "Size") / 1e9,
                    S(o, "FirmwareVersion"), I(o, "HealthStatus") switch { 0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown" },
                    bus == "NVMe" ? NvmeReader.Read(number) : null, bus is "SATA" or "USB" && admin ? SataReader.Read(number) : null);
            }).OrderBy(d => d.Number)];
    }

    private static List<VolumeInfo> ReadVolumes() =>
        [.. Query("SELECT DeviceID,FileSystem,Size,FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3")
            .Select(o => new VolumeInfo(S(o, "DeviceID"), S(o, "FileSystem"), D(o, "Size") / 1e9, D(o, "FreeSpace") / 1e9))];

    private static EventSummary ReadEvents()
    {
        static List<(DateTime? Time, string? Text)> Find(string filter)
        {
            var xpath = $"*[System[{filter} and (Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true });
            var found = new List<(DateTime?, string?)>();
            while (found.Count < 1000 && reader.ReadEvent() is { } record)
                using (record) found.Add((record.TimeCreated, found.Count == 0 ? record.FormatDescription() : null));
            return found;
        }
        var drive = Find("Provider[@Name='disk']"); var (crashes, sudden, resets, programs) = Crashes.Read();
        return new(Find("Provider[@Name='Microsoft-Windows-WHEA-Logger']").Count, sudden,
            drive.Count, drive.FirstOrDefault().Time, drive.FirstOrDefault().Text?.Trim(), crashes, resets, programs);
    }
}
