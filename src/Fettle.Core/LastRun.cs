using System.Text.Json;

namespace Fettle.Core;

/// <summary>What the next start continues with: the last check-up, the latest readings and the open page. Closing Fettle or restarting it as administrator loses nothing.</summary>
public sealed record LastRun(SlowReading? Checkup, IReadOnlyList<LiveSample> Recent, string? Page)
{
    /// <summary>Older readings say nothing about the laptop now.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);
    private static readonly LastRun Empty = new(null, [], null);
    private static string File(string folder) => Path.Combine(folder, "last.json");

    public void Save(string folder) => Files.Replace(File(folder), JsonSerializer.Serialize(this, JsonSerializerOptions.Web));

    public static LastRun Load(string folder, DateTime now)
    {
        try
        {
            if (JsonSerializer.Deserialize<LastRun>(System.IO.File.ReadAllText(File(folder)), JsonSerializerOptions.Web) is not { Recent: not null } r) return Empty;
            return r with { Checkup = r.Checkup is { Programs: not null } ? r.Checkup : null, Recent = [.. r.Recent.Where(x => x is { Sensors: not null } && x.Time <= now && now - x.Time < Fresh)] };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return Empty; }
    }

    public static void Clear(string folder) { if (Directory.Exists(folder)) System.IO.File.Delete(File(folder)); }
}
