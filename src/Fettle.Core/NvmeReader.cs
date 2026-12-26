using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fettle.Core;

/// <summary>Reads the NVMe SMART / health log through Windows' storage query. It only reads, and opens the drive with no data access.</summary>
public static partial class NvmeReader
{
    private const uint QueryProperty = 0x002D1400;
    private const int Header = 8, Specific = 40, LogSize = 512;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, nint overlapped);

    public static NvmeHealth? Read(int drive)
    {
        using var handle = CreateFile($@"\\.\PhysicalDrive{drive}", 0, 3, 0, 3, 0, 0);
        if (handle.IsInvalid) return null;
        var buffer = new byte[Header + Specific + LogSize];
        void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(offset), value);
        Put(0, 50);           // StorageDeviceProtocolSpecificProperty
        Put(8, 3);            // ProtocolTypeNvme
        Put(12, 2);           // NVMeDataTypeLogPage
        Put(16, 2);           // SMART / health information
        Put(24, Specific);    // data offset
        Put(28, LogSize);     // data length
        if (!DeviceIoControl(handle, QueryProperty, buffer, buffer.Length, buffer, buffer.Length, out var returned, 0)) return null;
        return returned < buffer.Length ? null : Parse(buffer.AsSpan(Header + Specific, LogSize));
    }

    public static NvmeHealth? Parse(ReadOnlySpan<byte> log)
    {
        if (log.Length < LogSize) return null;
        var kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        if (kelvin == 0) return null; // an all-zero log is a bridge that ignored the request
        return new(log[0], kelvin - 273, log[3], log[4], log[5],
            Math.Round(Counter(log, 48) * 512_000d / 1e12, 2),
            Counter(log, 128), Counter(log, 112), Counter(log, 144), Counter(log, 160));
    }

    // Counters are 128-bit; the low 64 bits are far beyond any real drive.
    private static long Counter(ReadOnlySpan<byte> log, int offset) =>
        (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(log[offset..]), long.MaxValue);
}
