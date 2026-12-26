using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Fettle.Core;

/// <param name="Speeds">Work done per second, one value for each few seconds of load.</param>
/// <param name="Problem">Why this chip could not be tested, or null.</param>
/// <param name="Lost">True when the chip stopped answering during the test.</param>
public sealed record GraphicsRun(string Name, double Seconds, long Answers, long Wrong, double MemoryGb, long MemoryErrors, IReadOnlyList<double> Speeds, double? PeakC, bool Lost = false, string? Problem = null);

/// <summary>
/// Loads each graphics chip with calculations through Direct3D 11, which is part of Windows, and checks every answer.
/// It tests calculation and graphics memory. It draws nothing, so the video output is for the screen test.
/// </summary>
public static unsafe partial class GraphicsTest
{
    public const double HotC = 95, HeldLeast = 0.6;
    public static readonly TimeSpan PerChip = TimeSpan.FromSeconds(40);
    private const int Block = 128 << 20, Threads = 256 * 256;
    private const double Slice = 0.012; // seconds for each piece of work: short, so Windows stays usable and never thinks the chip hangs

    private const string Shaders = """
        cbuffer C : register(b0) { uint seed; uint rounds; uint2 spare; }
        RWByteAddressBuffer mem : register(u0);
        RWByteAddressBuffer result : register(u1);
        uint mix(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return x; }
        uint4 pattern(uint i) { return uint4(mix(i * 4 ^ seed), mix(i * 4 + 1 ^ seed), mix(i * 4 + 2 ^ seed), mix(i * 4 + 3 ^ seed)); }
        [numthreads(256, 1, 1)] void Fill(uint i : SV_DispatchThreadID) { mem.Store4(i * 16, pattern(i)); }
        [numthreads(256, 1, 1)] void Check(uint i : SV_DispatchThreadID)
        {
            uint4 bad = mem.Load4(i * 16) != pattern(i);
            if (any(bad)) result.InterlockedAdd(0, dot(bad, 1));
        }
        [numthreads(256, 1, 1)] void Burn(uint i : SV_DispatchThreadID)
        {
            uint a = mix(i ^ seed);
            float4 f = 0.5 + float4(a & 255, a >> 8 & 255, a >> 16 & 255, a >> 24) / 256;
            [loop] for (uint r = 0; r < rounds; r++) { a = mix(a + r); f = 0.5 + frac(f * f.yzwx + f.zwxy * 1.37); }
            result.Store2(i * 8, uint2(a, asuint(f.x + f.y + f.z + f.w)));
        }
        """;

    /// <param name="temperature">Latest temperature of the chip with this name, or null.</param>
    public static List<GraphicsRun> RunAll(TimeSpan each, Func<string, double?> temperature, Action<double, string> status, CancellationToken stop)
    {
        var chips = Chips(); var runs = new List<GraphicsRun>();
        try
        {
            for (var i = 0; i < chips.Count; i++)
            {
                var (at, name, memory) = chips[i]; var n = i;
                runs.Add(Load(at, name, memory, each, () => temperature(name), p => status((n + p) / chips.Count, $"Loading {name}{(chips.Count > 1 ? $", chip {n + 1} of {chips.Count}" : "")}. The screen may feel slow."), stop));
            }
        }
        finally { foreach (var c in chips) Marshal.Release(c.Adapter); }
        return runs;
    }

    public static TestResult Judge(IReadOnlyList<GraphicsRun> runs)
    {
        if (runs.Count == 0) return new("gpu", "Graphics", "watch", "No graphics chip that can run this test was found.", DateTime.Now);
        int worst = 0; var parts = new List<string>();
        foreach (var r in runs)
        {
            void At(int level) => worst = Math.Max(worst, level);
            if (r.Problem is not null) { At(1); parts.Add($"{r.Name}: could not be tested. {r.Problem}"); continue; }
            var text = $"{r.Name}: ";
            if (r.Lost) { At(2); text += $"stopped answering after {r.Seconds:N0} s. Update its driver, then test again. "; if (r.Answers == 0) { parts.Add(text.Trim()); continue; } }
            if (r.Wrong > 0 || r.MemoryErrors > 0) At(2);
            text += $"{r.Answers:N0} answers checked, {r.Wrong:N0} wrong. " + (r.MemoryGb > 0 ? $"{r.MemoryGb:0.##} GB of its memory checked, {r.MemoryErrors:N0} errors." : "Its memory could not be checked.");
            if (r.Answers == 0 || r.MemoryGb == 0) At(1);
            if (r.PeakC is { } c) { text += $" Peak {c:N0} °C."; if (c >= HotC) { At(1); text += " That is very hot. Clean the fan and vents."; } } else text += " No temperature was readable.";
            if (Held(r.Speeds) is { } h) { text += $" Held {h * 100:N0}% of its starting speed."; if (h < HeldLeast) { At(1); text += " It slowed down a lot, usually from heat or a power limit."; } }
            parts.Add(text);
        }
        return new("gpu", "Graphics", worst == 2 ? "fail" : worst == 1 ? "watch" : "pass", string.Join(" ", parts), DateTime.Now);
    }

    /// <summary>The last quarter against the best of the first half. Null when the run was too short to tell.</summary>
    internal static double? Held(IReadOnlyList<double> s) => s.Count < 4 ? null : Math.Min(1, s.TakeLast(Math.Max(1, s.Count / 4)).Average() / s.Take(s.Count / 2).Max());

    // ---- Direct3D 11 ----------------------------------------------------------------------------------------
    [LibraryImport("dxgi.dll")] private static partial int CreateDXGIFactory1(in Guid id, out nint factory);
    [LibraryImport("d3d11.dll")] private static partial int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, int* levels, int count, uint sdk, out nint device, out int level, out nint context);
    [LibraryImport("d3dcompiler_47.dll")] private static partial int D3DCompile(byte* source, nint size, nint name, nint defines, nint include, [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags, uint effect, out nint code, out nint errors);

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDesc { public fixed char Name[128]; public uint Vendor, Device, Sub, Revision; public nuint Dedicated, DedicatedSystem, Shared; public long Luid; public uint Flags; }
    private struct BufferDesc { public int Bytes, Usage, Bind, Cpu, Misc, Stride; }
    private struct ViewDesc { public int Format, Dimension, First, Count, Flags, Unused; }
    private struct Mapped { public nint Data; public uint Row, Depth; }
    private struct Box { public uint Left, Top, Front, Right, Bottom, Back; }

    private static nint Slot(nint o, int i) => (*(nint**)o)[i];
    private static void Ok(int hr) { if (hr < 0) throw new COMException("Direct3D reported an error.", hr); }

    private static List<(nint Adapter, string Name, long Memory)> Chips()
    {
        var list = new List<(nint, string, long)>();
        if (CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out var factory) < 0) return list;
        nint a;
        for (var i = 0u; ((delegate* unmanaged<nint, uint, nint*, int>)Slot(factory, 12))(factory, i, &a) >= 0; i++)
        {
            AdapterDesc d;
            // Windows' own software renderer is not a chip.
            if (((delegate* unmanaged<nint, AdapterDesc*, int>)Slot(a, 10))(a, &d) < 0 || (d.Flags & 2) != 0 || d.Vendor == 0x1414) { Marshal.Release(a); continue; }
            list.Add((a, new string(d.Name).Trim(), (long)d.Dedicated));
        }
        Marshal.Release(factory);
        return list;
    }

    /// <param name="adapter">0 uses Windows' software renderer, for tests.</param>
    /// <param name="damage">For tests: spoils one answer and one block of memory.</param>
    internal static GraphicsRun Load(nint adapter, string name, long dedicated, TimeSpan duration, Func<double?> temperature, Action<double> progress, CancellationToken stop, bool damage = false)
    {
        var owned = new List<nint>(); nint Own(nint o) { owned.Add(o); return o; }
        nint device = 0, context = 0, constants = 0; long answers = 0, wrong = 0, memoryErrors = 0; double? peak = null; var speeds = new List<double>(); var memory = new List<(nint Buffer, nint View)>();
        var clock = new Stopwatch();
        GraphicsRun Done(bool lost = false, string? problem = null) => new(name, clock.Elapsed.TotalSeconds, answers, wrong, memory.Count * (double)Block / (1 << 30), memoryErrors, speeds, peak, lost, problem);
        try
        {
            var levels = stackalloc int[] { 0xb000 };
            if (D3D11CreateDevice(adapter, adapter == 0 ? 5 : 0, 0, 0, levels, 1, 7, out device, out _, out context) < 0) return Done(problem: "It does not support Direct3D 11.");

            nint fill = Shader("Fill"), check = Shader("Check"), burn = Shader("Burn");
            constants = Buffer(16, 4, 0);
            var output = Buffer(Threads * 8, 0x80, 0x20); var outputView = View(output, Threads * 8);
            var errors = Buffer(16, 0x80, 0x20); var errorView = View(errors, 16);
            nint[] back = [Staging(Threads * 8), Staging(Threads * 8)]; var errorBack = Staging(16);
            // Half of its own memory at most, so other programs keep theirs. Built-in graphics borrow from the main memory.
            var want = dedicated >= 512L << 20 ? Math.Min(dedicated / 2, 1L << 30) : adapter == 0 ? Block : 256L << 20;
            for (long got = 0; got + Block <= want; got += Block)
            {
                if (TryBuffer(Block, 0x80, 0x20, 0, 0, out var b) < 0) break;
                memory.Add((Own(b), View(b, Block)));
            }

            // Find how much work fits in one slice.
            uint rounds = 8; double took = 0;
            for (var tries = 0; tries < 24; tries++)
            {
                stop.ThrowIfCancellationRequested();
                Burn(rounds); Read(back[0], output, 4, _ => { });
                var t = Stopwatch.GetTimestamp(); Burn(rounds); Read(back[0], output, 4, _ => { }); took = Stopwatch.GetElapsedTime(t).TotalSeconds;
                if (took >= Slice / 2 || rounds >= 1 << 20) break;
                rounds *= 2;
            }
            rounds = (uint)Math.Clamp(rounds * Slice / Math.Max(took, 1e-6), 4, 1 << 20);

            // Every run repeats the same work, so every answer must match the first. The whole numbers are also worked out on the processor.
            var expected = new byte[Threads * 8];
            Burn(rounds); Read(back[0], output, expected.Length, s => s.CopyTo(expected));
            var first = 0L;
            Parallel.For(0, Threads / 64, i => { if (BitConverter.ToUInt32(expected, i * 64 * 8) != Whole((uint)i * 64, rounds)) Interlocked.Increment(ref first); });
            wrong += first; answers += Threads;
            if (damage) expected[80] ^= 1;

            clock.Start(); var seed = 1u; var window = Math.Min(5, duration.TotalSeconds / 8);
            while (clock.Elapsed < duration)
            {
                MemoryPass(seed++);
                var from = clock.Elapsed.TotalSeconds; var runs = 0; var told = 0d;
                // Two pieces of work are always queued, so the chip never waits for the comparison.
                Queue(0);
                while (clock.Elapsed.TotalSeconds - from < window && clock.Elapsed < duration)
                {
                    Queue(++runs % 2); Compare((runs - 1) % 2);
                    if (clock.Elapsed.TotalSeconds - told < 0.5) continue;
                    told = clock.Elapsed.TotalSeconds;
                    stop.ThrowIfCancellationRequested();
                    if (temperature() is { } c) peak = Math.Max(peak ?? 0, c);
                    progress(Math.Min(1, clock.Elapsed / duration));
                }
                var speed = runs / (clock.Elapsed.TotalSeconds - from);
                Compare(runs % 2);
                if (runs > 0) speeds.Add(speed);
            }
            return Done();

            void Queue(int i) { Burn(rounds); Copy(back[i], output); }
            void Compare(int i) => Map(back[i], Threads * 8, got =>
            {
                answers += Threads;
                if (got.SequenceEqual(expected)) return;
                for (var k = 0; k < Threads; k++) if (!got.Slice(k * 8, 8).SequenceEqual(expected.AsSpan(k * 8, 8))) wrong++;
            });
            void Burn(uint r) { Set(0x5eed, r); Views(0, outputView); Go(burn, Threads / 256); }
            void MemoryPass(uint s)
            {
                Set(s * 0x9e3779b9, 0);
                // Write everything before checking, so the check reads memory and not a cache.
                foreach (var m in memory) { Views(m.View, 0); Go(fill, Block / 16 / 256); }
                if (damage && memory.Count > 0) { var zero = stackalloc uint[4]; var box = new Box { Right = 16, Bottom = 1, Back = 1 }; Update(memory[0].Buffer, zero, &box); }
                var none = stackalloc uint[4]; Update(errors, none, null);
                foreach (var m in memory) { Views(m.View, errorView); Go(check, Block / 16 / 256); }
                Read(errorBack, errors, 4, b => memoryErrors += BitConverter.ToUInt32(b));
            }
        }
        catch (COMException) when (device != 0)
        {
            var reason = ((delegate* unmanaged<nint, int>)Slot(device, 39))(device);
            return reason < 0 && clock.IsRunning ? Done(lost: true) : Done(problem: $"Direct3D reported an error{(reason < 0 ? $" (0x{reason:X8})" : "")}.");
        }
        finally
        {
            // Direct3D frees memory late: detach everything, release it, then flush.
            if (context != 0) ((delegate* unmanaged<nint, void>)Slot(context, 110))(context);
            for (var i = owned.Count - 1; i >= 0; i--) Marshal.Release(owned[i]);
            if (context != 0) { ((delegate* unmanaged<nint, void>)Slot(context, 111))(context); Marshal.Release(context); }
            if (device != 0) Marshal.Release(device);
        }

        nint Shader(string entry)
        {
            var source = Encoding.ASCII.GetBytes(Shaders); nint code, problems;
            fixed (byte* p = source) { var hr = D3DCompile(p, source.Length, 0, 0, 0, entry, "cs_5_0", 1 << 13 | 1 << 15, 0, out code, out problems); if (problems != 0) Marshal.Release(problems); Ok(hr); }
            nint shader;
            try { Ok(((delegate* unmanaged<nint, nint, nint, nint, nint*, int>)Slot(device, 18))(device, ((delegate* unmanaged<nint, nint>)Slot(code, 3))(code), ((delegate* unmanaged<nint, nint>)Slot(code, 4))(code), 0, &shader)); }
            finally { Marshal.Release(code); }
            return Own(shader);
        }
        int TryBuffer(int bytes, int bind, int misc, int usage, int cpu, out nint made)
        {
            var d = new BufferDesc { Bytes = bytes, Usage = usage, Bind = bind, Cpu = cpu, Misc = misc }; nint b = 0;
            var hr = ((delegate* unmanaged<nint, BufferDesc*, nint, nint*, int>)Slot(device, 3))(device, &d, 0, &b); made = b; return hr;
        }
        nint Buffer(int bytes, int bind, int misc) { Ok(TryBuffer(bytes, bind, misc, 0, 0, out var b)); return Own(b); }
        nint Staging(int bytes) { Ok(TryBuffer(bytes, 0, 0, 3, 0x20000, out var b)); return Own(b); }
        nint View(nint buffer, int bytes)
        {
            var d = new ViewDesc { Format = 39, Dimension = 1, Count = bytes / 4, Flags = 1 }; nint v;
            Ok(((delegate* unmanaged<nint, nint, ViewDesc*, nint*, int>)Slot(device, 8))(device, buffer, &d, &v)); return Own(v);
        }
        void Update(nint buffer, void* data, Box* box) => ((delegate* unmanaged<nint, nint, uint, Box*, void*, uint, uint, void>)Slot(context, 48))(context, buffer, 0, box, data, 0, 0);
        void Set(uint seed, uint rounds)
        {
            var c = stackalloc uint[] { seed, rounds, 0, 0 };
            Update(constants, c, null); var b = constants; ((delegate* unmanaged<nint, uint, uint, nint*, void>)Slot(context, 71))(context, 0, 1, &b);
        }
        void Views(nint a, nint b) { var v = stackalloc nint[] { a, b }; ((delegate* unmanaged<nint, uint, uint, nint*, uint*, void>)Slot(context, 68))(context, 0, 2, v, null); }
        void Go(nint shader, int groups)
        {
            ((delegate* unmanaged<nint, nint, nint, uint, void>)Slot(context, 69))(context, shader, 0, 0);
            ((delegate* unmanaged<nint, uint, uint, uint, void>)Slot(context, 41))(context, (uint)groups, 1, 1);
        }
        void Copy(nint to, nint from) => ((delegate* unmanaged<nint, nint, nint, void>)Slot(context, 47))(context, to, from);
        void Map(nint buffer, int bytes, Reader use)
        {
            Mapped m; Ok(((delegate* unmanaged<nint, nint, uint, int, uint, Mapped*, int>)Slot(context, 14))(context, buffer, 0, 1, 0, &m));
            try { use(new((void*)m.Data, bytes)); } finally { ((delegate* unmanaged<nint, nint, uint, void>)Slot(context, 15))(context, buffer, 0); }
        }
        void Read(nint to, nint from, int bytes, Reader use) { Copy(to, from); Map(to, bytes, use); }
    }

    private delegate void Reader(ReadOnlySpan<byte> bytes);

    private static uint Mix(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; return x ^ x >> 16; }
    private static uint Whole(uint i, uint rounds) { var a = Mix(i ^ 0x5eed); for (var r = 0u; r < rounds; r++) a = Mix(a + r); return a; }
}
