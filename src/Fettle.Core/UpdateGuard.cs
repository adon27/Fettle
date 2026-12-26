namespace Fettle.Core;

/// <summary>Looks, without changing anything, for what stops Windows Update. Used before and after a clean-up.</summary>
public static class UpdateGuard
{
    private static readonly (string Service, string Name)[] Services =
    [
        ("wuauserv", "Windows Update"), ("UsoSvc", "Update Orchestrator"), ("BITS", "Background Intelligent Transfer"), ("CryptSvc", "Cryptographic Services"), ("TrustedInstaller", "Windows Modules Installer"),
        ("DoSvc", "Delivery Optimization"), ("WaaSMedicSvc", "Windows Update Medic"), ("wlidsvc", "Microsoft Account Sign-in Assistant"), ("AppXSvc", "AppX Deployment"), ("InstallService", "Microsoft Store Install")
    ];
    private const string Policy = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";

    /// <returns>One sentence for each thing in the way. Empty when nothing is.</returns>
    public static IReadOnlyList<string> Problems(IRegistry r)
    {
        var found = Services.Where(s => r.Get($@"HKLM\SYSTEM\CurrentControlSet\Services\{s.Service}", "Start") is 4).Select(s => $"The service \"{s.Name}\" is turned off.").ToList();
        if (r.Get(Policy + @"\AU", "NoAutoUpdate") is 1) found.Add("A policy turns off automatic updates.");
        if (r.Get(Policy, "SetDisableUXWUAccess") is 1) found.Add("A policy blocks checking for updates.");
        if (r.Get(Policy, "DoNotConnectToWindowsUpdateInternetLocations") is 1) found.Add("A policy blocks the update servers.");
        return found;
    }

    /// <summary>Whether a registry value belongs to Windows Update. The clean-up list may contain none.</summary>
    public static bool Concerns(string path) => path.Contains("WindowsUpdate", StringComparison.OrdinalIgnoreCase) || path.Contains("DeliveryOptimization", StringComparison.OrdinalIgnoreCase) || Services.Any(s => path.EndsWith(@"\Services\" + s.Service, StringComparison.OrdinalIgnoreCase));
}
