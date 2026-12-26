using System.Diagnostics;
using Fettle.Core;

namespace Fettle.App;

/// <summary>
/// A second, windowless Fettle that runs only while a fan speed is chosen. It hears from the first one every few
/// seconds. When that stops, because Fettle crashed, hung or was ended, it makes the fans automatic again.
/// </summary>
internal sealed class FanGuard
{
    public const string Argument = "--fan-guard";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private readonly object _gate = new();
    private Process? _child;

    /// <summary>True once the guard is ready.</summary>
    public bool Start()
    {
        if (Data.Custom is not null) return true;
        lock (_gate)
        {
            if (Beat()) return true;
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, WorkingDirectory = Environment.SystemDirectory };
            start.ArgumentList.Add(Argument);
            try { _child = Process.Start(start)!; } catch (System.ComponentModel.Win32Exception) { return false; }
            var ready = _child.StandardOutput.ReadLineAsync();
            return ready.Wait(TimeSpan.FromSeconds(15)) && ready.Result == "ready" && Beat();
        }
    }

    public bool Beat() => Data.Custom is not null || Say('.');

    /// <summary>Call after the fans are automatic again.</summary>
    public void End() { lock (_gate) { Say('q'); _child?.Dispose(); _child = null; } }

    private bool Say(char what)
    {
        lock (_gate)
            try { if (_child is null || _child.HasExited) return false; _child.StandardInput.Write(what); _child.StandardInput.Flush(); return true; }
            catch (Exception e) when (e is IOException or InvalidOperationException) { return false; }
    }

    public static int Child()
    {
        using var fan = ThinkPadFan.TryOpen(); if (fan?.Level() is null) return 1;
        using var input = Console.OpenStandardInput(); using (var output = Console.OpenStandardOutput()) output.Write("ready\n"u8);
        var one = new byte[1];
        while (true)
        {
            var read = input.ReadAsync(one, 0, 1); int n;
            try { n = read.Wait(Patience) ? read.Result : 0; } catch (AggregateException) { n = 0; }
            if (n == 1 && one[0] == 'q') return 0;
            if (n == 1) continue;
            for (var i = 0; i < 50; i++) { if (fan.SetLevel(FanCare.Auto)) return 0; Thread.Sleep(200); }
            return 2;
        }
    }
}

/// <summary>For rehearsals: remembers the level and changes nothing.</summary>
internal sealed class PretendFan : IFanControl
{
    private int _level;
    public int? Level() => _level;
    public bool SetLevel(int level) { _level = level; return true; }
    public bool HasSecond => false;
    public IReadOnlyList<int> Levels => [4, 7, FanCare.Full];
    public double? ReadSecond() => null;
}
