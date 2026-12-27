namespace Fettle.Core;

public static class SearchPath
{
    /// <summary>The computer's own search path, without folders that depend on a variable of the user.</summary>
    public static string Protected(string machine, string windows, string system)
    {
        var parts = machine.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Replace("%SystemRoot%", windows, StringComparison.OrdinalIgnoreCase).Replace("%windir%", windows, StringComparison.OrdinalIgnoreCase));
        return string.Join(';', new[] { system, windows }.Concat(parts.Where(p => !p.Contains('%') && Path.IsPathFullyQualified(p))).Distinct(StringComparer.OrdinalIgnoreCase));
    }
}
