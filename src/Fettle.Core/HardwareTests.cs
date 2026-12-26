using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Fettle.Core;

/// <summary>Tests that run on their own. None of them writes to a drive.</summary>
public static class HardwareTests
{
    /// <summary>Loads every thread with a calculation whose answer is known, and compares.</summary>
    public static TestResult Processor(TimeSpan duration, Func<LiveSample?> latest, int baseMhz, Action<double> progress, CancellationToken stop)
    {
        long rounds = 0, errors = 0;
        var expected = Work(1);
        var clock = Stopwatch.StartNew();
        var threads = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() =>
        {
            while (clock.Elapsed < duration && !stop.IsCancellationRequested)
            {
                if (Work(1) != expected) Interlocked.Increment(ref errors);
                Interlocked.Increment(ref rounds);
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }).ToList();
        threads.ForEach(t => t.Start());

        var samples = new Dictionary<DateTime, LiveSample>();
        var began = DateTime.Now;
        while (clock.Elapsed < duration && !stop.IsCancellationRequested)
        {
            if (latest() is { } s && s.Time > began.AddSeconds(2)) samples[s.Time] = s;
            progress(Math.Min(1, clock.Elapsed / duration));
            stop.WaitHandle.WaitOne(500);
        }
        threads.ForEach(t => t.Join());
        stop.ThrowIfCancellationRequested();
        return JudgeProcessor([.. samples.Values], baseMhz, rounds, errors, duration);
    }

    public static TestResult JudgeProcessor(IReadOnlyList<LiveSample> samples, int baseMhz, long rounds, long errors, TimeSpan duration)
    {
        var die = samples.Any(s => s.CpuTempC is not null);
        var peak = samples.Max(s => die ? s.CpuTempC : s.ZoneTempC);
        // The second half shows what the cooling can sustain, after the short boost ends.
        var held = samples.Skip(samples.Count / 2).Average(s => s.CpuMhz);
        var hot = peak >= (die ? IssueEngine.CpuHotC : IssueEngine.ZoneHotC);
        var slow = held is not null && baseMhz > 0 && held < baseMhz * 0.9;
        var text = $"{rounds:N0} calculations, {errors} wrong, in {duration.TotalSeconds:N0} s."
            + (peak is null ? " No temperature was readable." : $" Peak {peak:N0} °C ({(die ? "processor sensor" : "firmware thermal zone")}).")
            + (held is null ? "" : $" Held {held / 1000:N1} GHz; rated base is {baseMhz / 1000d:N1} GHz.");
        return new("cpu", "Processor", errors > 0 || rounds == 0 ? "fail" : hot || slow ? "watch" : "pass", text, DateTime.Now);
    }

    /// <summary>Full load on every thread until disposed. Used to see what the charger can carry.</summary>
    public static IDisposable Load() => new Burn();
    private sealed class Burn : IDisposable
    {
        private volatile bool _end;
        private readonly List<Thread> _threads;
        public Burn()
        {
            _threads = [.. Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() => { while (!_end) Work(1); }) { IsBackground = true, Priority = ThreadPriority.BelowNormal })];
            _threads.ForEach(t => t.Start());
        }
        public void Dispose() { _end = true; _threads.ForEach(t => t.Join()); }
    }

    private static ulong Work(ulong seed)
    {
        double f = 1.000001;
        for (var i = 0; i < 2_000_000; i++)
        {
            seed ^= seed << 13; seed ^= seed >> 7; seed ^= seed << 17;
            f = Math.Sqrt(f * 1.0000001 + (seed & 0xFF));
        }
        return seed ^ BitConverter.DoubleToUInt64Bits(f);
    }

    private const int Block = 64 << 20;

    /// <summary>Writes and reads back five patterns over free memory. Memory in use by Windows cannot be reached.</summary>
    /// <param name="corrupt">For tests: may damage a block between the write and the check.</param>
    public static unsafe TestResult Memory(long bytes, Action<double> progress, CancellationToken stop, Action<nint>? corrupt = null)
    {
        var blocks = new List<nint>();
        long bad = 0;
        try
        {
            for (long i = 0; i < Math.Max(1, bytes / Block); i++)
            {
                stop.ThrowIfCancellationRequested();
                try { blocks.Add((nint)NativeMemory.Alloc(Block)); } catch (OutOfMemoryException) { break; }
            }
            ulong[] patterns = [0, ulong.MaxValue, 0xAAAAAAAAAAAAAAAA, 0x5555555555555555, 0x0123456789ABCDEF];
            var steps = patterns.Length * blocks.Count * 2;
            var done = 0;
            foreach (var pattern in patterns)
            {
                // Write everything before checking, so the check reads memory and not the processor's cache.
                for (var i = 0; i < blocks.Count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    new Span<ulong>((void*)blocks[i], Block / 8).Fill(pattern + (ulong)i);
                    progress((double)++done / steps);
                }
                if (blocks.Count > 0) corrupt?.Invoke(blocks[0]);
                for (var i = 0; i < blocks.Count; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var span = new ReadOnlySpan<ulong>((void*)blocks[i], Block / 8);
                    while (span.IndexOfAnyExcept(pattern + (ulong)i) is >= 0 and var at) { bad++; span = span[(at + 1)..]; }
                    progress((double)++done / steps);
                }
            }
        }
        finally { foreach (var b in blocks) NativeMemory.Free((void*)b); }
        var gb = blocks.Count * (double)Block / (1L << 30);
        return new("memory", "Memory", bad > 0 ? "fail" : blocks.Count == 0 ? "watch" : "pass",
            $"{gb:N1} GB of free memory tested with 5 patterns, {bad:N0} errors. Memory in use by Windows was not tested.", DateTime.Now);
    }

    /// <summary>Reads existing Windows files around the disk cache. Nothing is written.</summary>
    public static TestResult Drive(Action<double> progress, CancellationToken stop, string? folder = null, long limit = 1L << 30)
    {
        const FileOptions NoBuffering = (FileOptions)0x20000000;
        var root = folder ?? Environment.SystemDirectory;
        var files = new DirectoryInfo(root).EnumerateFiles("*", new System.IO.EnumerationOptions { IgnoreInaccessible = true })
            .Where(f => f.Length >= 4 << 20 && (f.Attributes & (FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Offline)) == 0)
            .OrderByDescending(f => f.Length).Take(200).ToList();
        long total = Math.Min(limit, files.Sum(f => f.Length)), read = 0;
        var errors = 0; var worst = 0d; var timer = new Stopwatch();
        var buffer = GC.AllocateUninitializedArray<byte>((1 << 20) + 4096, pinned: true);
        var offset = (int)((4096 - Marshal.UnsafeAddrOfPinnedArrayElement(buffer, 0) % 4096) % 4096);
        foreach (var f in files)
        {
            if (read >= total) break;
            try
            {
                using var h = File.OpenHandle(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, NoBuffering | FileOptions.SequentialScan);
                for (long at = 0; read < total; )
                {
                    stop.ThrowIfCancellationRequested();
                    var before = timer.Elapsed;
                    timer.Start(); var n = RandomAccess.Read(h, buffer.AsSpan(offset, 1 << 20), at); timer.Stop();
                    worst = Math.Max(worst, (timer.Elapsed - before).TotalMilliseconds);
                    if (n == 0) break;
                    at += n; read += n; progress(Math.Min(1, (double)read / total));
                    if (n < 1 << 20) break;
                }
            }
            catch (UnauthorizedAccessException) { }
            // Locked files are normal in Windows; only device-level failures count against the drive.
            catch (IOException e) when ((e.HResult & 0xFFFF) is 23 or 483 or 1117) { errors++; }
            catch (IOException) { }
        }
        if (read == 0) return new("drive", "System drive", errors > 0 ? "fail" : "watch", $"No file could be read; {errors} device read errors.", DateTime.Now);
        return new("drive", "System drive", errors > 0 ? "fail" : "pass",
            $"Read {read / 1e9:N1} GB at {read / 1e6 / timer.Elapsed.TotalSeconds:N0} MB/s with {errors} device read errors. Slowest 1 MB read {worst:N0} ms. Nothing was written.", DateTime.Now);
    }
}
