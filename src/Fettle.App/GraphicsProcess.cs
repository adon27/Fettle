using System.Diagnostics;
using System.Text.Json;
using Fettle.Core;

namespace Fettle.App;

/// <summary>
/// Runs the graphics test in a second, short-lived Fettle. Graphics drivers keep memory after a test and can crash;
/// this way Windows takes the memory back, and a crash becomes a result instead of closing the app.
/// </summary>
internal static class GraphicsProcess
{
    public const string Argument = "--graphics-test";
    private sealed record Line(double Progress, string? Text, string? Chip, IReadOnlyList<GraphicsRun>? Runs);

    /// <summary>The second Fettle: writes one line of JSON per step. Ends by itself when nobody reads them any more.</summary>
    public static int Child()
    {
        using var output = Console.OpenStandardOutput();
        void Say(Line l)
        {
            try { output.Write([.. JsonSerializer.SerializeToUtf8Bytes(l), (byte)'\n']); output.Flush(); }
            catch (IOException) { Environment.Exit(1); } // Fettle was closed
        }
        var chip = ""; var last = 0L;
        // Console streams ignore a closed pipe, so also watch whether Fettle is still there.
        if (Parent() is { } fettle) { fettle.EnableRaisingEvents = true; fettle.Exited += (_, _) => Environment.Exit(1); }
        var runs = GraphicsTest.RunAll(GraphicsTest.PerChip, name => { chip = name; return null; }, (p, text) => { if (Environment.TickCount64 - last >= 400) { last = Environment.TickCount64; Say(new(p, text, chip, null)); } }, default);
        Say(new(1, null, null, runs));
        return 0;

        Process? Parent() { try { return Process.GetProcessById(int.Parse(Environment.GetCommandLineArgs()[2])); } catch (ArgumentException) { Environment.Exit(1); return null; } }
    }

    public static TestResult Run(Func<string, double?> temperature, Action<double, string> status, CancellationToken stop)
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{Argument} {Environment.ProcessId}") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
        using var _ = stop.Register(() => { try { p.Kill(); } catch (InvalidOperationException) { } });
        var peaks = new Dictionary<string, double>(); var chip = ""; IReadOnlyList<GraphicsRun>? runs = null; var clock = Stopwatch.StartNew();
        while (p.StandardOutput.ReadLine() is { } text)
        {
            Line? l; try { l = JsonSerializer.Deserialize<Line>(text); } catch (JsonException) { continue; } // cut off in the middle
            if (l?.Runs is not null) { runs = l.Runs; continue; }
            if (l?.Chip is not { Length: > 0 } name) continue;
            if (chip != name) { chip = name; clock.Restart(); }
            if (temperature(name) is { } c) peaks[name] = Math.Max(peaks.GetValueOrDefault(name), c);
            status(l.Progress, l.Text ?? "");
        }
        p.WaitForExit();
        stop.ThrowIfCancellationRequested();
        runs ??= [new(chip.Length > 0 ? chip : "Graphics", clock.Elapsed.TotalSeconds, 0, 0, 0, 0, [], null, Lost: true)];
        return GraphicsTest.Judge([.. runs.Select(r => peaks.TryGetValue(r.Name, out var c) ? r with { PeakC = c } : r)]);
    }
}
