using System.Management;
using LibreHardwareMonitor.Hardware;

namespace Fettle.Core;

/// <summary>Live sensors. Not thread-safe: use it from one loop.</summary>
public sealed class LiveReader : IDisposable
{
    private readonly Computer _computer = new() { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsMotherboardEnabled = true, IsControllerEnabled = true, IsBatteryEnabled = true };

    private readonly ThinkPadFan? _fan;

    /// <summary>Null when the fans of this laptop cannot be controlled here.</summary>
    public IFanControl? Fans => _fan;

    public LiveReader() { _computer.Open(); _fan = ThinkPadFan.TryOpen(); }
    public void Dispose() { _fan?.Dispose(); _computer.Close(); }

    private IEnumerable<IHardware> All() => _computer.Hardware.SelectMany(h => h.SubHardware.Prepend(h));

    public BatteryInfo? ReadBattery()
    {
        var b = All().FirstOrDefault(h => h.HardwareType == HardwareType.Battery);
        if (b is null) return null;
        b.Update();
        double Wh(string name) => (b.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Energy && s.Name == name)?.Value ?? 0) / 1000d;
        return new(b.Name, Wh("Designed Capacity"), Wh("Fully-Charged Capacity"), null);
    }

    public LiveSample Read()
    {
        var hardware = All().ToList();
        foreach (var h in hardware) h.Update();
        double? Find(Func<IHardware, bool> hw, SensorType type, params string[] names) => names
            .Select(n => hardware.Where(hw).SelectMany(h => h.Sensors).FirstOrDefault(s => s.SensorType == type && s.Name == n)?.Value)
            .FirstOrDefault(v => v is not null && float.IsFinite(v.Value));
        static bool Cpu(IHardware h) => h.HardwareType == HardwareType.Cpu;
        static bool Gpu(IHardware h) => h.HardwareType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel;

        var (zone, throttled) = Zone();
        var die = Find(Cpu, SensorType.Temperature, "CPU Package", "Core (Tctl/Tdie)", "Core Max");
        var fan = hardware.SelectMany(h => h.Sensors).Where(s => s.SensorType == SensorType.Fan && s.Value > 0).Max(s => (double?)s.Value) ?? _fan?.Read();
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        return new(DateTime.Now, Find(Cpu, SensorType.Load, "CPU Total"), die > 0 ? die : null, zone, Clock(), throttled,
            Find(h => h.Name == "Total Memory", SensorType.Data, "Memory Used") ?? 0, Find(Gpu, SensorType.Temperature, "GPU Core"), fan,
            Find(h => h.HardwareType == HardwareType.Battery, SensorType.Level, "Charge Level"),
            power.PowerLineStatus switch { System.Windows.Forms.PowerLineStatus.Online => true, System.Windows.Forms.PowerLineStatus.Offline => false, _ => null },
            fan is { } rpm && _fan is not null ? [.. Useful(hardware), new("ThinkPad embedded controller", "Fan", "Fan", rpm, "RPM")] : Useful(hardware));
    }

    private static List<SensorReading> Useful(List<IHardware> hardware)
    {
        var list = new List<SensorReading>();
        foreach (var h in hardware)
            foreach (var s in h.Sensors)
            {
                if (s.Value is not { } v || !float.IsFinite(v)) continue;
                var unit = s.SensorType switch
                {
                    SensorType.Temperature => "°C", SensorType.Clock => "MHz", SensorType.Load or SensorType.Level => "%", SensorType.Fan => "RPM",
                    SensorType.Power => "W", SensorType.Voltage => "V", SensorType.Data => "GB", SensorType.SmallData => "MB", _ => null
                };
                // Without the driver, CPU and Intel GPU power read exactly 0 W. That is "unknown", not a measurement.
                if (unit is null || (v == 0 && s.SensorType is SensorType.Power or SensorType.Temperature or SensorType.Clock or SensorType.Fan && v == 0) || s.Name.StartsWith("D3D", StringComparison.Ordinal)) continue;
                list.Add(new(h.Name, s.SensorType.ToString(), s.Name, Math.Round(v, 2), unit));
            }
        return list;
    }

    private static (double?, bool) Zone()
    {
        try
        {
            var zones = SnapshotReader.Query("SELECT HighPrecisionTemperature,ThrottleReasons FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            var temps = zones.Select(z => SnapshotReader.D(z, "HighPrecisionTemperature") / 10 - 273.15).Where(t => t is > 1 and < 130).ToList();
            return (temps.Count > 0 ? Math.Round(temps.Max(), 1) : null, zones.Any(z => SnapshotReader.D(z, "ThrottleReasons") > 0));
        }
        catch (ManagementException) { return (null, false); }
    }

    private static double? Clock()
    {
        try
        {
            var o = SnapshotReader.Query("SELECT PercentProcessorPerformance,ProcessorFrequency FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'").FirstOrDefault();
            var mhz = o is null ? 0 : SnapshotReader.D(o, "ProcessorFrequency") * SnapshotReader.D(o, "PercentProcessorPerformance") / 100;
            return mhz > 0 ? Math.Round(mhz) : null;
        }
        catch (ManagementException) { return null; }
    }
}
