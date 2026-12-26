namespace Fettle.Core;

public enum Severity { Info, Watch, Fail }
public enum Verdict { Healthy, Watch, Fail }

public sealed record SystemInfo(string Maker, string Model, string Family, string Serial, bool IsLaptop,
    string Windows, string Build, string Bios, DateTime? BiosDate, DateTime? LastBoot, bool? SecureBoot);
public sealed record CpuInfo(string Name, int Cores, int Threads, int BaseMhz);
public sealed record MemoryModule(string Maker, string Part, double SizeGb, int SpeedMts, string Slot);
public sealed record MemoryInfo(double TotalGb, int? Slots, IReadOnlyList<MemoryModule> Modules, string? Type = null, double? MaxGb = null);
public sealed record DriveInfo(int Number, string Name, string Bus, string Media, double SizeGb, string Firmware,
    string Health, NvmeHealth? Nvme, SataHealth? Sata = null);
/// <summary>SMART values of a SATA drive. Null means the drive does not report that value.</summary>
public sealed record SataHealth(int? UsedPercent, int? TemperatureC, long? PowerOnHours, long? Reallocated, long? Pending, long? Uncorrectable, long? LinkErrors);
public sealed record NvmeHealth(int CriticalWarning, int TemperatureC, int SparePercent, int SpareThreshold, int UsedPercent,
    double WrittenTb, long PowerOnHours, long PowerCycles, long UnsafeShutdowns, long MediaErrors);
public sealed record VolumeInfo(string Letter, string FileSystem, double SizeGb, double FreeGb);
public sealed record BatteryInfo(string Name, double DesignWh, double FullWh, int? Cycles)
{
    public double? CapacityPercent => DesignWh > 0 ? Math.Round(FullWh / DesignWh * 100, 1) : null;
}
public sealed record GpuInfo(string Name, string Driver);
public sealed record NetInfo(string Name, bool Wireless, bool Connected);
public sealed record ProblemDevice(string Name, int Code);
public sealed record EventSummary(int Hardware, int UnexpectedShutdowns, int DriveErrors, DateTime? LastDriveError, string? LastDriveMessage,
    IReadOnlyList<Crash>? Crashes = null, int GraphicsResets = 0, IReadOnlyList<AppFailure>? Programs = null);

public sealed record Snapshot(DateTime TakenAt, bool Elevated, SystemInfo System, CpuInfo Cpu, MemoryInfo Memory,
    IReadOnlyList<DriveInfo> Drives, IReadOnlyList<VolumeInfo> Volumes, BatteryInfo? Battery, IReadOnlyList<GpuInfo> Gpus,
    IReadOnlyList<NetInfo> Network, IReadOnlyList<ProblemDevice> ProblemDevices, EventSummary? Events,
    IReadOnlyList<string> ReadErrors, bool SensorDriver = false);

public sealed record SensorReading(string Hardware, string Type, string Name, double Value, string Unit);

/// <summary>One moment of live readings. Null always means "not available", never zero.</summary>
public sealed record LiveSample(DateTime Time, double? CpuLoad, double? CpuTempC, double? ZoneTempC, double? CpuMhz,
    bool Throttled, double MemoryUsedGb, double? GpuTempC, double? FanRpm, double? BatteryPercent, bool? OnAc,
    IReadOnlyList<SensorReading> Sensors)
{
    /// <summary>The CPU's own sensor when readable, otherwise the firmware's thermal zone.</summary>
    public double? BestTempC => CpuTempC ?? ZoneTempC;

    /// <summary>Core temperature of one graphics chip. Windows and the sensor library may write its name a little differently.</summary>
    public double? GpuTemperature(string chip)
    {
        static string Plain(string s) => string.Concat(s.Replace("(TM)", "").Replace("(R)", "").Where(char.IsLetterOrDigit)).ToUpperInvariant();
        var name = Plain(chip);
        return Sensors.FirstOrDefault(s => s.Type == "Temperature" && s.Name == "GPU Core" && Plain(s.Hardware) is { Length: > 0 } h && (h.Contains(name) || name.Contains(h)))?.Value;
    }
}

public sealed record Issue(string Id, Severity Severity, string Part, string Title, string Evidence, string Rule, string NextStep);
public sealed record Unchecked(string Part, string What, string Why, string? Needs = null);
public sealed record Assessment(Verdict Verdict, IReadOnlyList<Issue> Issues, IReadOnlyList<Unchecked> NotChecked);
public sealed record TestResult(string Id, string Name, string Outcome, string Summary, DateTime FinishedAt);
