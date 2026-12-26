using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Fettle.Core;

/// <summary>Charging starts below Start and stops at Stop. Not On means the battery charges to 100%.</summary>
public sealed record ChargeLimit(bool On, int Start, int Stop);
/// <param name="Mode">"limit", "rest" (the charger runs the laptop, the battery idles) or "full" (one full charge, then back to Return).</param>
public sealed record ChargePlan(string Mode, ChargeLimit? Return);

/// <summary>What the battery really does, whatever was asked for.</summary>
public static class Charging
{
    public const int LowestRest = 50, HighestStop = 95, LowestStop = 50, Gap = 5;

    /// <summary>The limit that leaves the battery alone at its present charge. Null when it is too low to rest: a nearly empty battery ages, and leaves nothing for a power cut.</summary>
    public static ChargeLimit? Rest(double percent) => percent < LowestRest ? null : new(true, Math.Min((int)percent, HighestStop) - Gap, Math.Min((int)percent, HighestStop));
    public static ChargeLimit? Limit(int stop) => stop is >= LowestStop and <= HighestStop ? new(true, stop - Gap, stop) : null;

    /// <summary>One full charge is over once it is reached or the charger is taken out.</summary>
    public static bool FullIsDone(double? percent, bool onAc) => !onAc || percent >= 99;

    public static string Now(PowerReading r) => (r.OnAc, r.Watts) switch
    {
        (false, _) => "Running on the battery.",
        (true, null) => "Plugged in. The battery does not report whether it charges.",
        (true, > 0.5) => $"Charging with {r.Watts!.Value.ToString("N0", CultureInfo.InvariantCulture)} W.",
        (true, < -0.5) => "Plugged in, but the battery still helps. The charger may be too weak.",
        _ => "The charger runs the laptop. The battery is resting."
    };

    /// <summary>The program each maker offers for this, for laptops that Fettle cannot control.</summary>
    public static string? MakersApp(string maker) => new (string Maker, string App)[]
    {
        ("lenovo", "Lenovo Vantage"), ("dell", "Dell Power Manager or Dell Optimizer"), ("hp", "the BIOS settings, under Battery Health Manager"), ("hewlett", "the BIOS settings, under Battery Health Manager"), ("asus", "MyASUS"), ("acer", "AcerSense or Acer Care Center"),
        ("samsung", "Samsung Settings"), ("micro-star", "MSI Center"), ("msi", "MSI Center"), ("lg", "LG's own settings app"), ("microsoft", "the Surface app"), ("huawei", "PC Manager"), ("honor", "PC Manager"), ("framework", "the BIOS settings")
    }.FirstOrDefault(m => maker.StartsWith(m.Maker, StringComparison.OrdinalIgnoreCase)).App;
}

/// <summary>
/// Charge limit of ThinkPads, through Lenovo's own power driver and the settings Lenovo Vantage uses. The driver's
/// commands come from the open-source projects LBM and BatteryLimit (see THIRD_PARTY_NOTICES.md).
/// </summary>
/// <param name="send">Sends one command with one number to the driver and returns its answer.</param>
public sealed partial class ThinkPadCharging(IRegistry registry, Func<uint, uint, uint> send)
{
    public const string Settings = @"HKLM\SOFTWARE\WOW6432Node\Lenovo\PWRMGRV\ConfKeys\Data";
    private const uint Mode = 0x22261C, SetStart = 0x222630, SetStop = 0x222638, Battery1 = 0x100, ByLimit = 0x101;
    private const string StartName = "ChargeStartPercentage", StopName = "ChargeStopPercentage", StartOn = "ChargeStartControl", StopOn = "ChargeStopControl";

    /// <summary>Lenovo keeps one key for each battery. With two batteries it is not clear which one a command reaches, so Fettle leaves those alone.</summary>
    private string? Key() => registry.Keys(Settings).Select(k => $@"{Settings}\{k}").Where(k => registry.Get(k, StartName) is int && registry.Get(k, StopName) is int).ToList() is [var one] ? one : null;

    /// <returns>Null when this laptop has no such setting.</returns>
    public ChargeLimit? Read() => Key() is { } k ? new(registry.Get(k, StopOn) is int s && s != 0, (int)registry.Get(k, StartName)!, (int)registry.Get(k, StopName)!) : null;

    /// <summary>Sets the limit in both places. When any part is refused, everything goes back to how it was.</summary>
    public void Apply(ChargeLimit wanted)
    {
        if (wanted.On && (wanted.Start < 40 || wanted.Stop > 99 || wanted.Stop - wanted.Start < Charging.Gap)) throw new ArgumentException("This charge limit is outside Lenovo's range.");
        var key = Key() ?? throw new InvalidOperationException("This laptop has no charge limit that Fettle can set.");
        var before = Read()!;
        try
        {
            Write(key, wanted);
            if (Read() is not { } now || now.On != wanted.On || wanted.On && now != wanted) throw new InvalidOperationException("The setting did not stay.");
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException or Win32Exception or System.Security.SecurityException)
        {
            try { Write(key, before); } catch (Exception again) when (again is InvalidOperationException or UnauthorizedAccessException or IOException or Win32Exception or System.Security.SecurityException) { throw new InvalidOperationException($"The charge limit could not be set, and the old one could not be put back. Open Lenovo Vantage and check it. ({e.Message})"); }
            throw new InvalidOperationException($"The laptop refused this charge limit, so the old one was kept. ({e.Message})");
        }
    }

    private void Write(string key, ChargeLimit l)
    {
        // The driver goes first: when it refuses, Lenovo's settings were never touched.
        if (l.On) { Command(Mode, ByLimit); Command(SetStop, Battery1 | (uint)l.Stop); Command(SetStart, Battery1 | (uint)l.Start); }
        // Both limits must be cleared before the mode, or the old stop value keeps working.
        else { Command(SetStop, 0); Command(SetStart, 0); Command(Mode, 0); }
        if (l.On) { registry.Set(key, StartName, l.Start); registry.Set(key, StopName, l.Stop); }
        registry.Set(key, StartOn, l.On ? 1 : 0); registry.Set(key, StopOn, l.On ? 1 : 0);
    }
    private void Command(uint code, uint value) { if ((send(code, value) & 0x80000000) != 0) throw new InvalidOperationException("Lenovo's driver said no."); }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint create, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeviceIoControl(SafeFileHandle device, uint code, in uint input, int inputSize, out uint output, int outputSize, out int returned, nint overlapped);
    private static SafeFileHandle Open() => CreateFile(@"\\.\IBMPmDrv", 0x80000000, 3, 0, 3, 0, 0);
    public static bool DriverPresent() { using var h = Open(); return !h.IsInvalid; }
    public static uint Driver(uint code, uint value)
    {
        using var h = Open();
        if (h.IsInvalid) throw new Win32Exception();
        if (!DeviceIoControl(h, code, value, 4, out var answer, 4, out var returned, 0)) throw new Win32Exception();
        return returned == 4 ? answer : throw new InvalidOperationException("Lenovo's driver gave no answer.");
    }
}

/// <summary>Remembers what the person chose, also when Fettle is closed during a full charge.</summary>
public sealed class ChargeMemory(string folder)
{
    private string File => Path.Combine(folder, "charging.json");
    public ChargePlan? Plan { get { try { return JsonSerializer.Deserialize<ChargePlan>(System.IO.File.ReadAllText(File)); } catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; } } }
    public void Save(ChargePlan p) => Files.Replace(File, JsonSerializer.Serialize(p));
}
