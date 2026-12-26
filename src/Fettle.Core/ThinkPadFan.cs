using System.Diagnostics;
using LibreHardwareMonitor.PawnIo;
using Microsoft.Win32;

namespace Fettle.Core;

/// <summary>
/// The fans of ThinkPads, through the embedded controller and PawnIO. The registers and the list of models that
/// differ come from Linux' thinkpad_acpi driver. Reading the speed only reads. The two registers for the fan level
/// and for choosing between two fans are the only ones ever written, and only once somebody chooses a speed.
/// </summary>
public sealed class ThinkPadFan : IDisposable, IFanControl
{
    private const byte Data = 0x62, Command = 0x66, OutputFull = 1, InputFull = 2, ReadCommand = 0x80, SpeedRegister = 0x84,
        WriteCommand = 0x81, LevelRegister = 0x2F, WhichRegister = 0x31, AutoBit = 0x80, FullBit = 0x40;
    // Firmware families where register 0x84 is not a plain speed, or that have no fan.
    private static readonly string[] Different = ["R1F", "N2U", "R0R", "R15", "R10", "N2L", "R0T", "R1D", "R0V", "H3", "J4", "N1O", "R0Q", "8F", "R00", "R12", "R13", "N4D", "N4C"];

    private readonly Func<byte, byte> _read;
    private readonly Action<byte, byte> _write;
    private readonly Action _close;
    private readonly Mutex? _lock;

    internal ThinkPadFan(Func<byte, byte> read, Action<byte, byte> write, Action close, Mutex? shared) => (_read, _write, _close, _lock) = (read, write, close, shared);

    public static bool DriverInstalled()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (key is not null) return true;
        }
        return false;
    }

    public static bool Supports(string maker, string family, string bios) =>
        maker.Equals("LENOVO", StringComparison.OrdinalIgnoreCase) && family.StartsWith("ThinkPad", StringComparison.OrdinalIgnoreCase)
        && bios.Length >= 5 && !Different.Any(p => bios.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    public static ThinkPadFan? TryOpen()
    {
        if (!SnapshotReader.IsElevated() || !DriverInstalled()) return null;
        try
        {
            var product = SnapshotReader.Query("SELECT Vendor,Version FROM Win32_ComputerSystemProduct").FirstOrDefault();
            var bios = SnapshotReader.Query("SELECT SMBIOSBIOSVersion FROM Win32_BIOS").FirstOrDefault();
            if (product is null || bios is null || !Supports(SnapshotReader.S(product, "Vendor"), SnapshotReader.S(product, "Version"), SnapshotReader.S(bios, "SMBIOSBIOSVersion"))) return null;
            var ec = new LpcAcpiEc();
            var firmware = SnapshotReader.S(bios, "SMBIOSBIOSVersion");
            var fan = new ThinkPadFan(ec.ReadPort, ec.WritePort, ec.Close, new Mutex(false, @"Global\Access_EC")) { HasSecond = Dual(firmware) };
            if (Measured(firmware) is { } levels) fan.Levels = levels;
            return fan; // the lock other hardware tools use too
        }
        catch (Exception) { return null; } // the fan is optional; every other reading still works
    }

    public double? Read() => Held<double?>(Speed);

    private T? Held<T>(Func<T?> act)
    {
        var held = false;
        try
        {
            try { held = _lock?.WaitOne(200) ?? true; } catch (AbandonedMutexException) { held = true; }
            return held ? act() : default;
        }
        catch (Exception) { return default; }
        finally { if (held) _lock?.ReleaseMutex(); }
    }

    private double? Speed()
    {
        for (var attempt = 0; attempt < 3; attempt++)
            // The low byte comes first: reading it makes the controller hold the matching high byte.
            if (Register(SpeedRegister) is { } low && Register(SpeedRegister + 1) is { } high && (high << 8 | low) is var rpm and < 10_000) return rpm;
        return null;
    }

    // ---- control ------------------------------------------------------------------
    // Models where Linux sets a second fan by itself. Elsewhere that register is never touched: a controller without
    // one may answer as if it had two, and a second fan that is not set simply stays automatic.
    private static readonly string[] TwoFans = ["N1D", "N1E", "N1T", "N1U", "N2C", "N2N", "N2E", "N2O", "N30", "N37"];
    public bool HasSecond { get; internal set; }
    public IReadOnlyList<int> Levels { get; internal set; } = [1, 2, 3, 4, 5, 6, 7, FanCare.Full];
    /// <summary>Measured on a ThinkPad E14 (20RA, firmware R16): 1 to 3 stop the fan, 5 to 7 are the same speed.</summary>
    internal static IReadOnlyList<int>? Measured(string bios) => bios.StartsWith("R16", StringComparison.OrdinalIgnoreCase) ? [4, 7, FanCare.Full] : null;
    internal static bool Dual(string bios) => TwoFans.Any(p => bios.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    public int? Level() => Held<int?>(() => Again(LevelRegister) is { } v ? Meaning(v) : null);
    private static int? Meaning(byte v) => (v & FullBit) != 0 ? FanCare.Full : (v & AutoBit) != 0 ? FanCare.Auto : v <= 7 ? v : null;

    /// <summary>Sets every fan, and reads back whether the controller took it.</summary>
    public bool SetLevel(int level)
    {
        // The lower bits are Linux' safety net: a controller that ignores the mode bit still runs the fan.
        var value = level switch { FanCare.Auto => (byte)(AutoBit | 4), FanCare.Full => (byte)(FullBit | 7), >= 1 and <= 7 => (byte)level, _ => throw new ArgumentOutOfRangeException(nameof(level)) };
        return Held<bool?>(() =>
        {
            var ok = true;
            if (HasSecond) { ok = Select(true) && Put(value, level); Select(false); }
            return Put(value, level) && ok;
        }) == true;
    }

    public double? ReadSecond() => HasSecond ? Held<double?>(() => { try { return Select(true) ? Speed() : null; } finally { Select(false); } }) : null;

    private bool Put(byte value, int level)
    {
        for (var i = 0; i < 4; i++) { if (Write(LevelRegister, value) && Again(LevelRegister) is { } now && Meaning(now) == level) return true; Thread.Sleep(15); }
        return false;
    }
    /// <summary>Windows talks to the controller too, so one question may go unanswered.</summary>
    private byte? Again(byte address) { for (var i = 0; i < 6; i++) { if (Register(address) is { } v) return v; Thread.Sleep(15); } return null; }
    private bool Select(bool second)
    {
        for (var i = 0; i < 3; i++)
        {
            if (Again(WhichRegister) is not { } v) continue;
            var want = (byte)(second ? v | 1 : v & 0xFE); if (v == want || Write(WhichRegister, want)) return true;
        }
        return false;
    }

    private bool Write(byte address, byte value)
    {
        if (!Until(s => (s & (InputFull | OutputFull)) == 0)) return false;
        _write(Command, WriteCommand);
        if (!Until(s => (s & InputFull) == 0)) return false;
        _write(Data, address);
        if (!Until(s => (s & InputFull) == 0)) return false;
        _write(Data, value);
        return Until(s => (s & InputFull) == 0);
    }

    private byte? Register(byte address)
    {
        // A waiting byte belongs to Windows. Leave it alone and try again later.
        if (!Until(s => (s & (InputFull | OutputFull)) == 0)) return null;
        _write(Command, ReadCommand);
        if (!Until(s => (s & InputFull) == 0)) return null;
        _write(Data, address);
        return Until(s => (s & OutputFull) != 0) ? _read(Data) : null;
    }

    private bool Until(Func<byte, bool> ready)
    {
        var clock = Stopwatch.StartNew();
        do { if (ready(_read(Command))) return true; Thread.SpinWait(200); } while (clock.ElapsedMilliseconds < 25);
        return false;
    }

    public void Dispose() { _close(); _lock?.Dispose(); }
}
