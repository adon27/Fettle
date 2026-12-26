using System.Globalization;
using System.Net;
using System.Text;

namespace Fettle.Core;

/// <summary>Builds a self-contained page: no scripts, no network, safe to email or print.</summary>
public static class ReportBuilder
{
    public static string Build(Snapshot s, Assessment a, IReadOnlyList<TestResult> tests, IReadOnlyList<Advice> upgrades, bool includeSerial, IReadOnlyList<Change>? changes = null)
    {
        static string E(string? t) => WebUtility.HtmlEncode(t ?? "");
        static string N(double v, int d = 0) => v.ToString("N" + d, CultureInfo.InvariantCulture);
        var b = new StringBuilder();
        var name = s.System.Family.Length > 0 ? $"{s.System.Maker} {s.System.Family}" : $"{s.System.Maker} {s.System.Model}";
        void Row(string k, string v) => b.Append($"<tr><th>{E(k)}</th><td>{E(v)}</td></tr>");
        b.Append("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>").Append(E($"Health record: {name}")).Append("</title><style>")
         .Append("@page{margin:16mm}body{font:14px/1.5 'Segoe UI',sans-serif;color:#0a0a0a;max-width:760px;margin:32px auto;padding:0 24px}h1{font-size:24px;margin:0}h2{font-size:16px;margin:28px 0 8px}p{margin:4px 0;overflow-wrap:anywhere}.m{color:#5a5f66}table{width:100%;border-collapse:collapse}th,td{text-align:left;vertical-align:top;padding:7px 0;border-top:1px solid #e3e6ea}th{font-weight:400;color:#5a5f66;width:34%;padding-right:16px}article{border-top:1px solid #e3e6ea;padding:10px 0;break-inside:avoid}b{font-weight:600}.v{font-size:18px;margin-top:12px}")
         .Append("</style><body><h1>").Append(E(name)).Append("</h1><p class=\"m\">")
         .Append(E($"Health record, checked {s.TakenAt.ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}")).Append("</p><p class=\"v\"><b>").Append(E(Headline(a))).Append("</b></p>");

        b.Append("<h2>Findings</h2>");
        if (a.Issues.Count == 0) b.Append("<p>Nothing was found in the parts that were checked.</p>");
        foreach (var i in a.Issues)
            b.Append($"<article><b>{E(Label(i.Severity))}: {E(i.Title)}</b><p>{E(i.Evidence)}</p><p class=\"m\">Rule: {E(i.Rule)}</p><p>{E(i.NextStep)}</p></article>");

        if (changes is { Count: > 0 })
        {
            b.Append("<h2>What changed</h2><table>");
            foreach (var c in changes) Row(c.What, $"{N(c.Before)}{c.Unit} on {c.Since.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}, {N(c.Now)}{c.Unit} now");
            b.Append("</table>");
        }
        b.Append("<h2>Tests</h2>");
        if (tests.Count == 0) b.Append("<p>No tests were run.</p>");
        else { b.Append("<table>"); foreach (var t in tests) Row(t.Name, $"{char.ToUpperInvariant(t.Outcome[0])}{t.Outcome[1..]} on {t.FinishedAt.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}. {t.Summary}"); b.Append("</table>"); }

        if (upgrades.Count > 0) b.Append("<h2>Upgrades</h2>");
        foreach (var u in upgrades)
            b.Append($"<article><b>{E(u.Title)}</b> <span class=\"m\">({E(u.Confidence.ToString().ToLowerInvariant())})</span><p>{E(u.Why)}</p>")
             .Append(u.Fits is null ? "" : $"<p>What fits: {E(u.Fits)}.</p>").Append($"<p>{E(u.Check)}</p><p class=\"m\">Source: {E(u.Source)}{(u.SourceUrl is null ? "" : ", " + E(u.SourceUrl))}</p></article>");

        b.Append("<h2>Hardware</h2><table>");
        Row("Model", $"{s.System.Maker} {s.System.Model}");
        if (includeSerial && s.System.Serial.Length > 0) Row("Serial number", s.System.Serial);
        Row("Processor", $"{s.Cpu.Name}, {s.Cpu.Cores} cores, {s.Cpu.Threads} threads");
        Row("Memory", $"{N(s.Memory.Modules.Sum(m => m.SizeGb))} GB: " + string.Join("; ", s.Memory.Modules.Select(m => $"{m.Maker} {m.Part} {N(m.SizeGb)} GB at {m.SpeedMts} MT/s")));
        foreach (var d in s.Drives)
            Row($"Drive {d.Number}", $"{d.Name}, {N(d.SizeGb)} GB {d.Bus} {d.Media}, {d.Health.ToLowerInvariant()}" + (d.Nvme is { } n ? $", {n.UsedPercent}% worn, {N(n.PowerOnHours)} hours, {N(n.MediaErrors)} data errors" : d.Sata is { } sata ? (sata.UsedPercent is { } u ? $", {u}% worn" : "") + (sata.PowerOnHours is { } h ? $", {N(h)} hours" : "") + (sata.Uncorrectable is { } bad ? $", {N(bad)} unreadable areas" : "") : ""));
        if (s.Battery is { } bat) Row("Battery", $"{N(bat.FullWh, 1)} of {N(bat.DesignWh, 1)} Wh" + (bat.CapacityPercent is { } p ? $" ({N(p, 1)}%)" : "") + (bat.Cycles is { } c ? $", {c} cycles" : ""));
        foreach (var g in s.Gpus) Row("Graphics", g.Name);
        Row("Windows", $"{s.System.Windows}, build {s.System.Build}");
        Row("Firmware", s.System.Bios);
        b.Append("</table><h2>What was not checked</h2>");
        if (a.NotChecked.Count == 0) b.Append("<p>Every automatic check returned a reading.</p>");
        else { b.Append("<table>"); foreach (var u in a.NotChecked) Row(u.What, u.Why); b.Append("</table>"); }
        return b.Append("<p class=\"m\" style=\"margin-top:28px\">Made with Fettle on this computer. This record is not signed, and it describes the hardware only at the time of the check.</p></body></html>").ToString();
    }

    public static string Label(Severity s) => s switch { Severity.Fail => "Fail", Severity.Watch => "Watch", _ => "Note" };

    public static string Headline(Assessment a)
    {
        int fail = a.Issues.Count(i => i.Severity == Severity.Fail), watch = a.Issues.Count(i => i.Severity == Severity.Watch);
        static string Things(int n) => n == 1 ? "1 thing" : $"{n} things";
        return fail > 0 ? $"{Things(fail)} need{(fail == 1 ? "s" : "")} fixing" + (watch > 0 ? $", {watch} to watch" : "")
            : watch > 0 ? $"Working, with {Things(watch)} to watch" : "No problems found in the parts checked";
    }
}
