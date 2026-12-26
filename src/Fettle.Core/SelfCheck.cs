using System.Text;

namespace Fettle.Core;

/// <summary>Says which readings a laptop gave and which it did not, for testing Fettle on other models. Holds no serial number and no names of people, networks or files.</summary>
public static class SelfCheck
{
    /// <param name="seconds">How long the first full reading took.</param>
    public static string Text(string version, Snapshot s, IReadOnlyList<LiveSample> live, double seconds, string? webView, IReadOnlyList<string> errors)
    {
        var b = new StringBuilder(); var last = live.LastOrDefault();
        void Row(string what, string? value) => b.AppendLine($"{(value is null ? "MISSING" : "ok     ")}  {what,-20} {value}".TrimEnd());
        string? Of<T>(IEnumerable<T> items, Func<T, string> text) => string.Join("; ", items.Select(text)) is { Length: > 0 } t ? t : null;
        string? Unit(double? v, string unit) => v is { } x ? FormattableString.Invariant($"{x:0.#} {unit}") : null;

        b.AppendLine($"Fettle {version} on {s.System.Maker} {s.System.Family} ({s.System.Model})").AppendLine($"{s.System.Windows}, build {s.System.Build}, BIOS {s.System.Bios}");
        b.AppendLine($"Administrator: {(s.Elevated ? "yes" : "no")}, sensor driver: {(s.SensorDriver ? "yes" : "no")}, first reading: {FormattableString.Invariant($"{seconds:0.0}")} s").AppendLine();
        Row("Laptop recognised", s.System.IsLaptop ? "yes" : null);
        Row("Window (WebView2)", webView);
        Row("Processor", s.Cpu.Cores > 0 ? $"{s.Cpu.Name}, {s.Cpu.Cores} cores, {s.Cpu.Threads} threads" : null);
        Row("Memory", s.Memory.TotalGb > 0 ? $"{Unit(s.Memory.TotalGb, "GB")} {s.Memory.Type}, {s.Memory.Modules.Count} modules, {s.Memory.Slots?.ToString() ?? "unknown"} slots" : null);
        Row("Drives", Of(s.Drives, d => $"{d.Name} ({d.Bus}, {d.Health}, wear data: {(d.Nvme is not null || d.Sata is not null ? "yes" : "no")})"));
        Row("Graphics", Of(s.Gpus, g => $"{g.Name}, driver {g.Driver}"));
        Row("Network", Of(s.Network, n => n.Name));
        Row("Battery", s.Battery is { } p ? $"{Unit(p.CapacityPercent, "%") ?? "unknown"} of new, {p.Cycles?.ToString() ?? "unknown"} cycles" : null);
        Row("Secure Boot state", s.System.SecureBoot switch { true => "on", false => "off", _ => null });
        Row("Windows error log", s.Events is null ? null : "readable");
        Row("Processor load", Unit(last?.CpuLoad, "%"));
        Row("Processor speed", Unit(last?.CpuMhz, "MHz"));
        Row("Processor temp.", Unit(last?.CpuTempC, "°C"));
        Row("Thermal zone", Unit(last?.ZoneTempC, "°C"));
        Row("Graphics temp.", Unit(last?.GpuTempC, "°C"));
        Row("Fan", Unit(last?.FanRpm, "RPM"));
        Row("Battery level", Unit(last?.BatteryPercent, "%"));
        b.AppendLine();
        foreach (var e in s.ReadErrors.Select(e => $"could not be read: {e}").Concat(errors)) b.AppendLine($"ERROR    {e}");
        var a = IssueEngine.Assess(s, live, []);
        b.AppendLine($"Verdict: {a.Verdict}");
        foreach (var i in a.Issues) b.AppendLine($"  {i.Severity}: {i.Title}. {i.Evidence}");
        foreach (var u in a.NotChecked) b.AppendLine($"  not checked: {u.What}. {u.Why}");
        return b.ToString();
    }
}
