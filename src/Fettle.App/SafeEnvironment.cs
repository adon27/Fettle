using Fettle.Core;
using Microsoft.Win32;

namespace Fettle.App;

/// <summary>
/// Any program can set variables for its user. An administrator's Fettle, and the tools it starts, must not follow them.
/// The ones that .NET itself reads are removed earlier, by the starter in src/Fettle.Host.
/// </summary>
internal static class SafeEnvironment
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static void Apply(bool elevated)
    {
        // Meant for Fettle only, not for the programs it starts.
        Environment.SetEnvironmentVariable("DOTNET_EnableDiagnostics", null);
        if (!elevated) return;
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(n => n.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)).ToList()) Environment.SetEnvironmentVariable(name, null);
        using var machine = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        Environment.SetEnvironmentVariable("SystemRoot", Windows); Environment.SetEnvironmentVariable("windir", Windows);
        Environment.SetEnvironmentVariable("ComSpec", Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        Environment.SetEnvironmentVariable("PATH", SearchPath.Protected(machine?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "", Windows, Environment.SystemDirectory));
        // Otherwise PowerShell looks in the user's own folder first.
        Environment.SetEnvironmentVariable("PSModulePath", Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules"));
    }
}
