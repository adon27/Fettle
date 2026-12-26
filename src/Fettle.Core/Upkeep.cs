using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Fettle.Core;

/// <summary>One line of a list on the Maintenance page.</summary>
public sealed record UpkeepItem(string Id, string Name, string Note, bool Tick, long Bytes = 0, bool NeedsAdmin = false, string Kind = "", string Source = "", bool Blocked = false);
/// <summary>State is working, done or failed. Value goes from 0 to 1, and is null while the tool does not say.</summary>
public sealed record UpkeepStep(string Id, string State, double? Value = null, string? Text = null);

/// <summary>Understands what Windows' own tools print. They are translated, so only numbers and columns count, never words.</summary>
public static partial class Upkeep
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_\-]*$")] private static partial Regex PackageId();
    [GeneratedRegex(@"([\d.,]+)\s*([KMG]?B)\s*/\s*([\d.,]+)\s*([KMG]?B)")] private static partial Regex Sizes();
    [GeneratedRegex(@"(\d{1,3})(?:[.,]\d+)?\s?%")] private static partial Regex Percents();

    /// <summary>The table of "winget upgrade": a line of dashes, and above it the headings that show where the columns begin.</summary>
    public static IReadOnlyList<UpkeepItem> Winget(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r').Split('\r')[^1].TrimEnd()).ToList(); var found = new List<UpkeepItem>();
        for (var at = 1; at < lines.Count; at++)
        {
            if (lines[at].Length < 20 || lines[at].Any(c => c != '-')) continue;
            var starts = Starts(lines[at - 1]);
            if (starts.Count != 5) continue;
            foreach (var line in lines.Skip(at + 1).TakeWhile(l => l.Length > 0))
            {
                var c = Enumerable.Range(0, 5).Select(i => Cut(line, starts[i], i < 4 ? starts[i + 1] : int.MaxValue)).ToList();
                // The closing sentence and names that were cut short do not fit the columns.
                if (!PackageId().IsMatch(c[1]) || !PackageId().IsMatch(c[4]) || c[3].Length == 0 || c[3].Contains(' ') || found.Any(f => f.Id == c[1])) continue;
                found.Add(new(c[1], c[0], $"{c[2]} to {c[3]}", false, Source: c[4]));
            }
        }
        return found;
    }
    private static List<int> Starts(string head) { var s = new List<int>(); var at = 0; for (var i = 0; i < head.Length; i++) { if (head[i] != ' ' && (i == 0 || head[i - 1] == ' ')) s.Add(at); at += Width(head[i]); } return s; }
    /// <summary>Chinese, Japanese and Korean letters take two places in a console.</summary>
    private static int Width(char c) => c is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\uA4CF' or >= '\uAC00' and <= '\uD7A3' or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE6F' or >= '\uFF00' and <= '\uFF60' ? 2 : 1;
    private static string Cut(string line, int from, int to) { var b = new StringBuilder(); var at = 0; foreach (var c in line) { if (at >= from && at < to) b.Append(c); at += Width(c); } return b.ToString().Trim(); }

    /// <summary>Reads "12.0 MB / 30.0 MB" or "40%" from a line of any tool. Null when it holds neither.</summary>
    public static double? Progress(string line)
    {
        if (Sizes().Match(line) is { Success: true } m && Size(m.Groups[1].Value, m.Groups[2].Value) is { } done && Size(m.Groups[3].Value, m.Groups[4].Value) is > 0 and { } all) return Math.Clamp(done / all, 0, 1);
        return Percents().Match(line) is { Success: true } p ? Math.Min(1, int.Parse(p.Groups[1].Value, CultureInfo.InvariantCulture) / 100d) : null;
    }
    private static double? Size(string number, string unit) => double.TryParse(number.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v * unit switch { "KB" => 1 << 10, "MB" => 1 << 20, "GB" => 1 << 30, _ => 1 } : null;

    [GeneratedRegex(@"https://([A-Za-z0-9.\-]+)")] private static partial Regex Address();
    /// <summary>The site in the address a tool names.</summary>
    public static string? Host(string line) => Address().Match(line) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>Reads "winget source export". Only Microsoft's two catalogues count, and only with Microsoft's own addresses.</summary>
    public static IReadOnlySet<string> OfficialSources(string export)
    {
        var found = new HashSet<string>();
        foreach (var line in export.Split('\n'))
            try
            {
                if (!line.TrimStart().StartsWith('{')) continue;
                using var d = System.Text.Json.JsonDocument.Parse(line); string? Get(string n) => d.RootElement.TryGetProperty(n, out var v) ? v.GetString() : null;
                if ((Get("Name"), Get("Arg"), Get("Identifier")) is ("winget", "https://cdn.winget.microsoft.com/cache", "Microsoft.Winget.Source_8wekyb3d8bbwe") or ("msstore", "https://storeedgefd.dsx.mp.microsoft.com/v9.0", "StoreEdgeFD")) found.Add(Get("Name")!);
            }
            catch (System.Text.Json.JsonException) { }
        return found;
    }
    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")] private static partial Regex Fingerprint();
    [GeneratedRegex(@":\s*(msix|appx)\s*$", RegexOptions.Multiline)] private static partial Regex WindowsPackage();
    /// <summary>"winget show" ends well even when no installer fits. Then the fingerprint of the file is missing.</summary>
    public static bool HasInstaller(string show) => Fingerprint().IsMatch(show);
    /// <summary>Packages that Windows itself installs, often for the whole laptop.</summary>
    public static bool IsWindowsPackage(string show) => WindowsPackage().IsMatch(show.Replace("\r", ""));
    /// <summary>Whether winget really answered. When it dies it prints nothing, and that says nothing about updates.</summary>
    public static bool Answered(int code, string output) => (code == 0 || unchecked((uint)code) >> 16 == 0x8A15) && output.Split('\r', '\n').Any(Sentence);
    public static bool IsPackage(string id) => PackageId().IsMatch(id);
    /// <summary>The "12.0 MB of 30.0 MB" of a line.</summary>
    public static string? Amount(string line) => Sizes().Match(line) is { Success: true } m ? $"{m.Groups[1].Value} {m.Groups[2].Value} of {m.Groups[3].Value} {m.Groups[4].Value}" : null;
    /// <summary>The first Windows error number in a message, or "unspecified error".</summary>
    public static int ErrorCode(string message) => ErrorNumber().Match(message) is { Success: true } m ? unchecked((int)Convert.ToUInt32(m.Groups[1].Value, 16)) : unchecked((int)0x80004005);
    [GeneratedRegex("0x([0-9A-Fa-f]{8})")] private static partial Regex ErrorNumber();

    /// <summary>What winget's own error numbers mean for the user. Null for the rest.</summary>
    public static (bool Ok, string Text)? WingetEnd(int code) => unchecked((uint)code) switch
    {
        0x8A150109 => (true, "Restart Windows to finish."),
        0x8A15010A => (false, "Restart Windows first, then try again."),
        0x80072EE2 => (false, "The download server did not answer. Try again later."),
        0x8A150101 or 0x8A150111 or 0x80073D02 => (false, "The app is open. Close it, then try again."),
        0x8A15002B => (false, "winget has no update that fits this copy of the app. Update it in the app itself."),
        0x8A150056 => (false, "This installer refuses administrator rights. Open Fettle normally to update this app."),
        0x80070005 => (false, "Windows denied access. Restart Windows, then try again."),
        0x8A150011 => (false, "The downloaded file did not match the catalogue, so it was not installed."),
        0x8A15010C => (false, "The installation was cancelled."),
        0x8A150049 => (false, "Windows' installer refused this update. Nothing was changed."),
        _ => null
    };

    /// <summary>Whether a line is a sentence, not a bar, a spinner or a number.</summary>
    public static bool Sentence(string line) => line.Count(char.IsLetter) >= 8 && Progress(line) is null;
}
