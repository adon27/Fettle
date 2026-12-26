using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fettle.Core;

/// <summary>
/// Reads SMART from SATA drives, also behind most USB adapters, with the standard SCSI/ATA translation (SAT).
/// Windows requires administrator rights for this request. Only the three read commands below are ever sent.
/// </summary>
public static partial class SataReader
{
    private const uint ScsiPassThrough = 0x0004D004, ReadWrite = 0xC0000000;
    private const int Header = 56, Sense = 32, Sector = 512, DataAt = Header + Sense;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);

    // ATA PASS-THROUGH (16): PIO data-in, one 512-byte sector from the drive.
    internal static byte[] IdentifyCommand() => [0x85, 0x08, 0x0E, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0xEC, 0];
    internal static byte[] SmartCommand() => [0x85, 0x08, 0x0E, 0, 0xD0, 0, 1, 0, 0, 0, 0x4F, 0, 0xC2, 0, 0xB0, 0];
    /// <summary>READ LOG EXT, device statistics (04h), page 7: solid state device statistics.</summary>
    internal static byte[] WearCommand() => [0x85, 0x09, 0x0E, 0, 0, 0, 1, 0, 0x04, 0, 0x07, 0, 0, 0x40, 0x2F, 0];

    public static SataHealth? Read(int drive)
    {
        if (!Environment.Is64BitProcess) return null; // the request layout below is the 64-bit one
        using var handle = CreateFile($@"\\.\PhysicalDrive{drive}", ReadWrite, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) return null;
        if (Send(handle, IdentifyCommand()) is not { } id || !SupportsSmart(id) || Send(handle, SmartCommand()) is not { } smart) return null;
        return Parse(smart, SupportsLogs(id) ? Send(handle, WearCommand()) : null);
    }

    private static byte[]? Send(SafeFileHandle handle, byte[] cdb)
    {
        var b = new byte[DataAt + Sector];
        BinaryPrimitives.WriteUInt16LittleEndian(b, Header);
        b[6] = (byte)cdb.Length; b[7] = Sense; b[8] = 1; // data in
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12), Sector);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16), 5); // seconds
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(24), DataAt);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(32), Header);
        cdb.CopyTo(b, 36);
        return DeviceIoControl(handle, ScsiPassThrough, b, b.Length, b, b.Length, out var got, 0) && b[2] == 0 && got >= b.Length ? b[DataAt..] : null;
    }

    private static int Word(ReadOnlySpan<byte> id, int n) => BinaryPrimitives.ReadUInt16LittleEndian(id[(n * 2)..]);
    // Bits 15:14 of these words must read 01 for the rest to mean anything.
    internal static bool SupportsSmart(ReadOnlySpan<byte> id) => id.Length == Sector && (Word(id, 83) & 0xC000) == 0x4000 && (Word(id, 82) & 1) != 0 && (Word(id, 85) & 1) != 0;
    internal static bool SupportsLogs(ReadOnlySpan<byte> id) => (Word(id, 84) & 0xC020) == 0x4020;

    public static SataHealth? Parse(ReadOnlySpan<byte> smart, ReadOnlySpan<byte> wear)
    {
        if (smart.Length < Sector) return null;
        byte sum = 0; foreach (var x in smart[..Sector]) sum += x;
        if (sum != 0 || smart[..Sector].IndexOfAnyExcept((byte)0) < 0) return null; // damaged, or an adapter that ignored the request
        var raw = new Dictionary<byte, ReadOnlyMemory<byte>>();
        for (var i = 0; i < 30; i++) { var a = smart.Slice(2 + i * 12, 12); if (a[0] != 0) raw[a[0]] = a.Slice(5, 6).ToArray(); }
        if (raw.Count == 0) return null;
        long? Value(byte id) => raw.TryGetValue(id, out var v) ? BinaryPrimitives.ReadUInt32LittleEndian(v.Span) : null;
        var hours = Value(9); var temp = raw.TryGetValue(194, out var t) ? t.Span[0] : raw.TryGetValue(190, out t) ? t.Span[0] : 0;
        int? used = null;
        // Page 7, offset 8: bit 63 supported, bit 62 valid, low byte the percentage used. Makers' own wear attributes differ too much to trust.
        if (wear.Length >= 16 && wear[2] == 7 && (wear[15] & 0xC0) == 0xC0) used = wear[8];
        return new(used, temp is > 0 and < 100 ? temp : null, hours < 200_000 ? hours : null, Value(5), Value(197), Value(198), Value(199));
    }
}
