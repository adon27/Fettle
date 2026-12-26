using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Fettle.Core;

/// <summary>The registry, or a stand-in for it. Paths start with HKCU\ or HKLM\.</summary>
public interface IRegistry
{
    /// <returns>An int, a byte array, another value, or null when it does not exist.</returns>
    object? Get(string path, string name);
    void Set(string path, string name, object value);
    void Delete(string path, string name);
    IReadOnlyList<string> Names(string path);
    /// <summary>The names of the keys right below this one.</summary>
    IReadOnlyList<string> Keys(string path);
}

/// <param name="root">For trying things out: keeps everything below this key of the current user, and leaves the real settings alone.</param>
public sealed class WindowsRegistry(string? root = null) : IRegistry
{
    private (RegistryKey Hive, string Path) At(string path) => root is not null ? (Registry.CurrentUser, $@"{root}\{path}") : (path.StartsWith(@"HKLM\", StringComparison.Ordinal) ? Registry.LocalMachine : Registry.CurrentUser, path[5..]);
    public object? Get(string path, string name) { var (h, p) = At(path); using var k = h.OpenSubKey(p); return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); }
    public void Set(string path, string name, object value) { var (h, p) = At(path); using var k = h.CreateSubKey(p); k.SetValue(name, value, value is byte[] ? RegistryValueKind.Binary : RegistryValueKind.DWord); }
    public void Delete(string path, string name) { var (h, p) = At(path); using var k = h.OpenSubKey(p, true); k?.DeleteValue(name, false); }
    public IReadOnlyList<string> Names(string path) { var (h, p) = At(path); using var k = h.OpenSubKey(p); return k?.GetValueNames() ?? []; }
    public IReadOnlyList<string> Keys(string path) { var (h, p) = At(path); using var k = h.OpenSubKey(p); return k?.GetSubKeyNames() ?? []; }
}

/// <param name="Or">Another value that is just as good, for example a stricter one that was set before.</param>
public sealed record Value(string Path, string Name, int Want, int? Or = null) { public bool Is(object? now) => now is int i && (i == Want || i == Or); }

/// <param name="Tick">Chosen in advance. Anything that takes away something useful starts unticked.</param>
public sealed record Tweak(string Id, string Group, string Title, string Effect, bool Tick, params Value[] Values)
{
    // Windows lets only administrators write policies, also the ones of the current user.
    public bool NeedsAdmin => Values.Any(v => v.Path.StartsWith(@"HKLM\", StringComparison.Ordinal) || v.Path.StartsWith(@"HKCU\Software\Policies", StringComparison.OrdinalIgnoreCase));
}

public sealed record StartupItem(string Id, string Name, string Program, bool NeedsAdmin, bool Enabled, bool Tick, string Note);
public sealed record KnownApp(string Package, string Name, bool Tick, string Note = "");
public sealed record InstalledApp(string Id, string Name, string FullName, bool Tick, string Note, bool Other = false);
/// <param name="Kept">Names of apps that Fettle leaves alone, so nobody wonders where they are.</param>
public sealed record AppList(IReadOnlyList<InstalledApp> Apps, IReadOnlyList<string> Kept);
/// <summary>One line of the progress list. State is working, done or failed.</summary>
public sealed record CleanupStep(string Id, string State, string? Why = null);

/// <summary>What to change in Windows. The registry values follow Win11Debloat (MIT, Copyright (c) 2020 Raphire).</summary>
public static class CleanupCatalog
{
    private const string Cu = @"HKCU\Software\Microsoft\Windows\CurrentVersion\", Cdm = Cu + "ContentDeliveryManager", Adv = Cu + @"Explorer\Advanced", Pol = @"HKLM\SOFTWARE\Policies\Microsoft\", Input = @"HKCU\Software\Microsoft\InputPersonalization";

    public static readonly IReadOnlyList<Tweak> Tweaks =
    [
        new("diagnostics", "privacy", "Send only required diagnostic data", "Stops the optional part and the feedback questions. The small required part stays on, because Microsoft recommends it for Windows Update.", true,
            new(Pol + @"Windows\DataCollection", "AllowTelemetry", 1, 0), new(Pol + @"Windows\DataCollection", "DoNotShowFeedbackNotifications", 1), new(@"HKCU\Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0)),
        new("diagtrack", "privacy", "Turn off the telemetry service", "Stops \"Connected User Experiences and Telemetry\" from starting. Works after a restart.", true, new Value(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", "Start", 4)),
        new("ad-id", "privacy", "Turn off the advertising ID", "Apps can no longer recognise you across apps to choose ads, and websites do not get your language list.", true, new(Cu + "AdvertisingInfo", "Enabled", 0), new(@"HKCU\Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1)),
        new("tailored", "privacy", "Turn off tailored experiences", "Microsoft no longer uses diagnostic data to choose tips and offers for you.", true, new Value(Cu + "Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0)),
        new("activity", "privacy", "Turn off activity history", "Windows stops storing and uploading which apps and files you used.", true, new(Pol + @"Windows\System", "PublishUserActivities", 0), new(Pol + @"Windows\System", "UploadUserActivities", 0)),
        new("typing", "privacy", "Stop collecting typing and handwriting", "Suggestions while typing no longer learn your own words.", true,
            new(@"HKCU\Software\Microsoft\Input\TIPC", "Enabled", 0), new(Input, "RestrictImplicitInkCollection", 1), new(Input, "RestrictImplicitTextCollection", 1), new(Input + @"\TrainedDataStore", "HarvestContacts", 0)),
        new("launches", "privacy", "Stop tracking which apps you open", "The Start menu no longer shows your most used apps.", false, new Value(Adv, "Start_TrackProgs", 0)),
        new("speech", "privacy", "Turn off online speech recognition", "Voice typing (Windows key + H) stops working.", false, new Value(@"HKCU\Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0)),

        new("start-ads", "ads", "No app suggestions in Start", "Also stops Windows from installing suggested apps by itself.", true,
            new(Cdm, "SubscribedContent-338388Enabled", 0), new(Cdm, "SystemPaneSuggestionsEnabled", 0), new(Cdm, "SilentInstalledAppsEnabled", 0), new(Cdm, "PreInstalledAppsEnabled", 0), new(Cdm, "OemPreInstalledAppsEnabled", 0), new(Adv, "Start_IrisRecommendations", 0), new(Adv, "Start_AccountNotifications", 0)),
        new("settings-ads", "ads", "No suggestions in Settings", "Removes suggested content and account reminders from the Settings app.", true,
            new(Cdm, "SubscribedContent-338393Enabled", 0), new(Cdm, "SubscribedContent-353694Enabled", 0), new(Cdm, "SubscribedContent-353696Enabled", 0), new(Cu + @"SystemSettings\AccountNotifications", "EnableAccountNotifications", 0)),
        new("tips", "ads", "No tips and \"finish setting up\" screens", "Stops tip notifications and the full-screen offers after updates.", true,
            new(Cdm, "SubscribedContent-310093Enabled", 0), new(Cdm, "SubscribedContent-338389Enabled", 0), new(Cdm, "SoftLandingEnabled", 0), new(Cu + "UserProfileEngagement", "ScoobeSystemSettingEnabled", 0), new(Cu + @"Notifications\Settings\Windows.SystemToast.Suggested", "Enabled", 0)),
        new("explorer-ads", "ads", "No ads in File Explorer", "Stops OneDrive and other offers shown above your files.", true, new Value(Adv, "ShowSyncProviderNotifications", 0)),
        new("lock-ads", "ads", "No tips on the lock screen", "The picture stays, without facts and offers on top.", true, new(Cdm, "SubscribedContent-338387Enabled", 0), new(Cdm, "RotatingLockScreenOverlayEnabled", 0)),
        new("office-ads", "ads", "No Microsoft 365 ads in Settings", "Removes the subscription offers for this computer.", true, new Value(Pol + @"Windows\CloudContent", "DisableConsumerAccountStateContent", 1)),
        new("web-search", "ads", "No web results in Windows search", "Search shows only your apps, files and settings.", true, new Value(@"HKCU\Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1)),
        new("edge-ads", "ads", "No ads and shopping offers in Edge", "Edge will then say it is managed by your organization. That is only how it shows these settings.", false,
            new(Pol + "Edge", "EdgeShoppingAssistantEnabled", 0), new(Pol + "Edge", "ShowRecommendationsEnabled", 0), new(Pol + "Edge", "ShowMicrosoftRewards", 0), new(Pol + "Edge", "SpotlightExperiencesAndRecommendationsEnabled", 0), new(Pol + "Edge", "PersonalizationReportingEnabled", 0)),

        new("recording", "speed", "Turn off background game recording", "Games get a little more room. You can no longer save the last moments of a game with the Xbox Game Bar.", false, new(@"HKCU\System\GameConfigStore", "GameDVR_Enabled", 0), new(Cu + "GameDVR", "AppCaptureEnabled", 0)),
    ];

    /// <summary>Apps that may be removed. Anything Windows needs, drivers, the Store and codecs are not on the list, so they can never be chosen.</summary>
    public static readonly IReadOnlyList<KnownApp> Apps =
    [
        new("Clipchamp.Clipchamp", "Clipchamp", true), new("Microsoft.3DBuilder", "3D Builder", true), new("Microsoft.549981C3F5F10", "Cortana", true),
        new("Microsoft.BingFinance", "Finance", true), new("Microsoft.BingFoodAndDrink", "Food and Drink", true), new("Microsoft.BingHealthAndFitness", "Health and Fitness", true), new("Microsoft.BingNews", "News", true), new("Microsoft.BingSports", "Sports", true), new("Microsoft.BingTranslator", "Translator", true), new("Microsoft.BingTravel", "Travel", true), new("Microsoft.BingWeather", "Weather", true),
        new("Microsoft.Getstarted", "Tips", true), new("Microsoft.Messaging", "Messaging", true), new("Microsoft.Microsoft3DViewer", "3D Viewer", true), new("Microsoft.MicrosoftSolitaireCollection", "Solitaire Collection", true), new("Microsoft.MixedReality.Portal", "Mixed Reality Portal", true), new("Microsoft.NetworkSpeedTest", "Network Speed Test", true), new("Microsoft.Office.Sway", "Sway", true), new("Microsoft.OneConnect", "Mobile Plans", true), new("Microsoft.Print3D", "Print 3D", true), new("Microsoft.SkypeApp", "Skype", true), new("Microsoft.Windows.DevHome", "Dev Home", true), new("Microsoft.WindowsFeedbackHub", "Feedback Hub", true), new("Microsoft.WindowsMaps", "Maps", true), new("Microsoft.XboxApp", "Xbox Console Companion", true), new("Microsoft.ZuneVideo", "Films & TV", true), new("MicrosoftTeams", "Teams (old, personal)", true),
        new("king.com.BubbleWitch3Saga", "Bubble Witch 3", true), new("king.com.CandyCrushSaga", "Candy Crush Saga", true), new("king.com.CandyCrushSodaSaga", "Candy Crush Soda Saga", true), new("BytedancePte.Ltd.TikTok", "TikTok", true), new("FACEBOOK.FACEBOOK", "Facebook", true), new("Facebook.Instagram", "Instagram", true), new("Amazon.com.Amazon", "Amazon", true), new("LinkedInforWindows", "LinkedIn", true), new("Disney.37853FC22B2CE", "Disney+", true),
        new("Microsoft.Copilot", "Copilot", false), new("Microsoft.MicrosoftOfficeHub", "Microsoft 365", false, "Your Office programs stay."), new("Microsoft.Todos", "To Do", false), new("Microsoft.MicrosoftStickyNotes", "Sticky Notes", false, "Notes that are not synced are lost."), new("Microsoft.MicrosoftJournal", "Journal", false, "Its pages may be lost."), new("Microsoft.PowerAutomateDesktop", "Power Automate", false), new("Microsoft.WindowsAlarms", "Clock", false), new("Microsoft.WindowsSoundRecorder", "Sound Recorder", false, "Copy your recordings first."), new("MicrosoftCorporationII.MicrosoftFamily", "Family", false), new("MicrosoftCorporationII.QuickAssist", "Quick Assist", false), new("MSTeams", "Teams", false),
        new("Microsoft.OutlookForWindows", "Outlook (new)", false), new("Microsoft.People", "People", false), new("Microsoft.windowscommunicationsapps", "Mail and Calendar", false), new("Microsoft.YourPhone", "Phone Link", false), new("Microsoft.ZuneMusic", "Media Player", false), new("Microsoft.WindowsCamera", "Camera", false), new("Microsoft.Windows.Photos", "Photos", false, "Windows then has no picture viewer. Your pictures stay."), new("Microsoft.Paint", "Paint", false), new("Microsoft.GamingApp", "Xbox", false), new("SpotifyAB.SpotifyMusic", "Spotify", false), new("4DF9E0F8.Netflix", "Netflix", false), new("AmazonVideo.PrimeVideo", "Prime Video", false), new("5319275A.WhatsAppDesktop", "WhatsApp", false),
    ];

    /// <summary>Apps that Windows, the Store, sign-in or the hardware depend on.</summary>
    private static readonly string[] Needed = ["Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.SecHealthUI", "Microsoft.WindowsTerminal", "Microsoft.Winget", "Microsoft.Services.Store", "Microsoft.Xbox.TCUI", "Microsoft.XboxIdentityProvider", "Microsoft.XboxGamingOverlay", "Microsoft.XboxSpeech", "Microsoft.LanguageExperiencePack", "Microsoft.VCLibs", "Microsoft.UI.Xaml", "Microsoft.NET", "Microsoft.WindowsAppRuntime", "Microsoft.ApplicationCompatibility", "Microsoft.MicrosoftEdge", "MicrosoftCorporationII.WinAppRuntime", "MicrosoftWindows.", "Microsoft.Windows.", "Windows.",
        "AppUp.Intel", "NVIDIACorp", "AdvancedMicroDevices", "RealtekSemiconductor", "DolbyLaboratories", "DTSInc", "WavesAudio", "ELANMicroelectronics", "SynapticsIncorporated", "SynapticsUtilities", "22094Synaptics", "TobiiAB", "QUALCOMM"];
    public static bool Kept(string package) => !Apps.Any(a => a.Package.Equals(package, StringComparison.OrdinalIgnoreCase)) && (Needed.Any(n => package.StartsWith(n, StringComparison.OrdinalIgnoreCase)) || package.EndsWith("Extension", StringComparison.OrdinalIgnoreCase) || package.EndsWith("Extensions", StringComparison.OrdinalIgnoreCase));
    private static readonly string[] Makers = ["E046963F.Lenovo", "E0469640.", "LenovoCorporation", "AD2F1837.", "DellInc", "AcerIncorporated", "B9ECED6F.", "9426MICRO", "SAMSUNGELECTRONICS", "SurfaceHub", "Microsoft.SurfaceHub"];
    public static bool MakerTool(string package) => Makers.Any(m => package.StartsWith(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>Desktop programs that often come preinstalled as trials. They have their own uninstallers, so Fettle only points them out.</summary>
    private static readonly string[] Trials = ["McAfee", "Norton ", "WildTangent", "Booking.com", "WebAdvisor", "Dropbox Promotion", "Amazon Assistant", "ExpressVPN Trial", "Lenovo Now", "HP JumpStart", "HP Documentation", "Dell Digital Delivery", "Acer Jumpstart", "CyberLink Power", "Farming Simulator Trial", "Bonjour", "Opera Browser Assistant"];
    public static bool Trial(string program) => Trials.Any(t => program.StartsWith(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>Programs that only save a second when you open them yourself. Everything else in the startup list is left for you to decide.</summary>
    private static readonly string[] Needless = ["chromeautolaunch", "msedgeautolaunch", "mozilla-firefox", "opera", "brave", "spotify", "steam", "discord", "epicgames", "skype", "msteams", "teamsmachine", "canva", "adobe acrobat synchronizer", "adobegcinvoker", "creative cloud", "ccleaner", "itunes", "free download manager", "utorrent", "bittorrent", "zoom", "cortana", "eadm", "gog galaxy", "ubisoft"];
    private static readonly string[] Keep = ["securityhealth", "defender", "antivirus", "avast", "avg", "bitdefender", "kaspersky", "malwarebytes", "eset", "norton", "mcafee", "rtkaud", "realtek", "synaptics", "syntp", "elan", "igfx", "nvidia", "amd", "lenovo", "vpn", "onedrive", "dropbox", "backup"];
    public static (bool Tick, string Note) AboutStartup(string name)
    {
        var n = name.ToLowerInvariant();
        return Keep.Any(n.Contains) ? (false, "Probably useful. Keep it unless you know you do not need it.") : Needless.Any(n.Contains) ? (true, "Opens as usual when you start it yourself.") : (false, "");
    }
}

/// <summary>Everything Fettle changed, with the old values, so it can be put back.</summary>
public sealed class CleanupJournal
{
    /// <param name="Was">Old number, or null when there was none.</param>
    public sealed record Setting(string Tweak, int Index, int? Was);
    /// <param name="Was">Old bytes as hex, or null when there were none.</param>
    public sealed record Startup(string Id, string? Was);
    public sealed record Removed(string Name, bool Everyone, DateTime Time);

    public List<Setting> Settings { get; set; } = [];
    public List<Startup> Startups { get; set; } = [];
    public List<Removed> Apps { get; set; } = [];
    public DateTime? Last { get; set; }
}

public sealed record CleanupResult(int Changed, IReadOnlyList<string> Failed);

public sealed partial class Cleanup(IRegistry registry, string folder, bool admin)
{
    private readonly string _path = Path.Combine(folder, "cleanup.json");
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    // The same places and the same switch as Task Manager.
    private static readonly (string Key, string Programs, string Switch)[] Places =
    [
        ("user", $@"HKCU\{Run}", $@"HKCU\{Approved}Run"), ("all", $@"HKLM\{Run}", $@"HKLM\{Approved}Run"), ("all32", @"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", $@"HKLM\{Approved}Run32")
    ];

    public CleanupJournal Journal()
    {
        try { return File.Exists(_path) && JsonSerializer.Deserialize<CleanupJournal>(File.ReadAllText(_path)) is { Settings: not null, Startups: not null, Apps: not null } j ? j : new(); }
        catch (JsonException) { File.Copy(_path, _path + ".damaged", true); return new(); }
    }
    private void Save(CleanupJournal j) => Files.Replace(_path, JsonSerializer.Serialize(j));

    public bool Done(Tweak t) => t.Values.All(v => v.Is(registry.Get(v.Path, v.Name)));

    public IReadOnlyList<StartupItem> Startups() => [.. Places.SelectMany(p => registry.Names(p.Programs).Where(n => n.Length > 0 && n != "Fettle").Select(n =>
    {
        var (tick, note) = CleanupCatalog.AboutStartup(n);
        // The first byte is even while the program may start.
        var on = registry.Get(p.Switch, n) is not byte[] { Length: > 0 } b || b[0] % 2 == 0;
        return new StartupItem($"{p.Key}|{n}", n, Program(registry.Get(p.Programs, n) as string ?? ""), p.Key != "user", on, tick, note);
    }))];

    internal static string Program(string command)
    {
        var path = command.StartsWith('"') ? command[1..].Split('"')[0] : ExePath().Match(command) is { Success: true } m ? m.Value : command.Split(' ')[0];
        return path[(path.LastIndexOf('\\') + 1)..];
    }
    [GeneratedRegex(@"^.*?\.exe", RegexOptions.IgnoreCase)] private static partial Regex ExePath();

    /// <summary>Changes settings and startup programs. The old values are on disk before anything changes.</summary>
    public CleanupResult Apply(IReadOnlyCollection<string> tweaks, IReadOnlyCollection<string> startups, DateTime now, Action<CleanupStep>? step = null)
    {
        var changed = 0; var failed = new List<string>(); var j = Journal();
        foreach (var t in CleanupCatalog.Tweaks.Where(t => tweaks.Contains(t.Id) && !Done(t)))
        {
            if (t.NeedsAdmin && !admin) { Fail("tweak:" + t.Id, t.Title, "needs administrator rights."); continue; }
            var old = t.Values.Select(v => registry.Get(v.Path, v.Name)).ToList();
            if (old.Any(o => o is not (null or int))) { Fail("tweak:" + t.Id, t.Title, "the setting has an unexpected form, so it was left alone."); continue; }
            Do("tweak:" + t.Id, t.Title, () =>
            {
                for (var i = 0; i < old.Count; i++) if (!t.Values[i].Is(old[i]) && !j.Settings.Any(s => s.Tweak == t.Id && s.Index == i)) j.Settings.Add(new(t.Id, i, old[i] as int?));
                Save(j);
                for (var i = 0; i < old.Count; i++) if (!t.Values[i].Is(old[i])) registry.Set(t.Values[i].Path, t.Values[i].Name, t.Values[i].Want);
            });
        }
        foreach (var s in Startups().Where(s => s.Enabled && startups.Contains(s.Id)))
        {
            if (s.NeedsAdmin && !admin) { Fail("startup:" + s.Id, s.Name, "needs administrator rights."); continue; }
            var place = Places.First(p => s.Id.StartsWith(p.Key + "|", StringComparison.Ordinal));
            Do("startup:" + s.Id, s.Name, () =>
            {
                if (!j.Startups.Any(x => x.Id == s.Id)) j.Startups.Add(new(s.Id, registry.Get(place.Switch, s.Name) is byte[] b ? Convert.ToHexString(b) : null));
                Save(j);
                registry.Set(place.Switch, s.Name, (byte[])[3, 0, 0, 0, .. BitConverter.GetBytes(now.ToFileTimeUtc())]);
            });
        }
        if (changed > 0) { j.Last = now; Save(j); }
        return new(changed, failed);

        void Fail(string id, string what, string why) { failed.Add($"{what}: {why}"); step?.Invoke(new(id, "failed", why)); }
        void Do(string id, string what, Action act)
        {
            step?.Invoke(new(id, "working"));
            try { act(); changed++; step?.Invoke(new(id, "done")); } catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { Fail(id, what, e.Message); }
        }
    }

    /// <summary>
    /// Puts the old values back, except where somebody changed them again since. The file with the old values can be edited by any program of this user,
    /// so it only says which known setting to restore. It can never name a registry key.
    /// </summary>
    public CleanupResult Undo()
    {
        var j = Journal(); var back = new HashSet<string>(); var failed = new List<string>(); // counted like the clean-up: one setting can be several values
        foreach (var s in j.Settings.ToList())
        {
            var t = CleanupCatalog.Tweaks.FirstOrDefault(t => t.Id == s.Tweak);
            if (t is null || s.Index < 0 || s.Index >= t.Values.Length) { j.Settings.Remove(s); continue; }
            if (t.NeedsAdmin && !admin) { Fail($"{t.Title}: needs administrator rights."); continue; }
            var v = t.Values[s.Index];
            Do(t.Title, () => { if (registry.Get(v.Path, v.Name) is int i && i == v.Want) Put(v.Path, v.Name, s.Was); j.Settings.Remove(s); });
        }
        foreach (var s in j.Startups.ToList())
        {
            var parts = (s.Id ?? "").Split('|', 2); var place = Places.FirstOrDefault(p => p.Key == parts[0]);
            byte[]? was = null; try { was = s.Was is null ? null : Convert.FromHexString(s.Was); } catch (FormatException) { }
            if (place.Key is null || parts.Length < 2 || was?.Length > 12) { j.Startups.Remove(s); continue; }
            if (place.Key != "user" && !admin) { Fail($"{parts[1]}: needs administrator rights."); continue; }
            Do(parts[1], () => { if (registry.Get(place.Switch, parts[1]) is byte[] { Length: > 0 } b && b[0] % 2 == 1) Put(place.Switch, parts[1], was); j.Startups.Remove(s); });
        }
        Save(j);
        return new(back.Count, failed);

        void Put(string path, string name, object? was) { if (was is null) registry.Delete(path, name); else registry.Set(path, name, was); }
        void Fail(string text) { if (!failed.Contains(text)) failed.Add(text); }
        void Do(string what, Action act) { try { act(); back.Add(what); } catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { Fail($"{what}: {e.Message}"); } }
    }

    // ---- apps -----------------------------------------------------------------------------------------------
    /// <summary>Matches what is installed with the list of known apps, and adds every other app that has a place in the Start menu.</summary>
    /// <param name="lines">What the list script printed: "A|kind|full name" for a package, "S|package family|name" for a Start menu entry.</param>
    public static AppList Match(IEnumerable<string> lines)
    {
        var rows = lines.Select(l => l.Trim().Split('|', 3)).Where(p => p.Length == 3).ToList();
        var names = rows.Where(r => r[0] == "S").GroupBy(r => r[1], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[2], StringComparer.OrdinalIgnoreCase);
        var apps = new List<InstalledApp>(); var kept = new List<string>();
        foreach (var g in rows.Where(r => r[0] == "A" && FullName().IsMatch(r[2])).GroupBy(r => r[2].Split('_')[0], StringComparer.OrdinalIgnoreCase))
        {
            var (kind, full) = (g.First()[1], g.First()[2]);
            var shown = names.GetValueOrDefault($"{g.Key}_{full.Split('_')[^1]}");
            if (CleanupCatalog.Apps.FirstOrDefault(a => a.Package.Equals(g.Key, StringComparison.OrdinalIgnoreCase)) is { } known) apps.Add(new(known.Package, known.Name, full, known.Tick, known.Note));
            else if (shown is null) continue; // codecs, languages and other parts without a window
            else if (kind != "Store" || CleanupCatalog.Kept(g.Key)) kept.Add(shown);
            else apps.Add(new(g.Key, shown, full, false, CleanupCatalog.MakerTool(g.Key) ? "From the maker of this computer. It may bring driver updates and settings." : "", true));
        }
        return new([.. apps.OrderByDescending(a => a.Tick).ThenBy(a => a.Other).ThenBy(a => a.Name)], [.. kept.Distinct().Order()]);
    }
    [GeneratedRegex(@"^[A-Za-z0-9.\-]+_[0-9.]+_[A-Za-z0-9]*_[A-Za-z0-9.\-~]*_[a-z0-9]+$")] private static partial Regex FullName();
    [GeneratedRegex(@"^[A-Za-z0-9.\-]+$")] private static partial Regex PackageName();

    public static string ListScript(bool everyone) => "[Console]::OutputEncoding = [Text.Encoding]::UTF8; " +
        $"Get-AppxPackage {(everyone ? "-AllUsers " : "")}| Where-Object {{ -not $_.NonRemovable -and -not $_.IsFramework -and $_.SignatureKind -ne 'System' }} | ForEach-Object {{ 'A|' + $_.SignatureKind + '|' + $_.PackageFullName }}; " +
        "Get-StartApps | Where-Object AppID -like '*!*' | ForEach-Object { 'S|' + $_.AppID.Split('!')[0] + '|' + $_.Name }" +
        (everyone ? "; Get-AppxProvisionedPackage -Online | ForEach-Object { 'A|Store|' + $_.PackageName }" : "");

    /// <param name="package">A plain package name. Parts that Windows or the hardware needs are refused, whoever asks.</param>
    public static string RemoveScript(string package, bool everyone)
    {
        if (!PackageName().IsMatch(package) || CleanupCatalog.Kept(package)) throw new ArgumentException("This app is not on the list.");
        return "$ErrorActionPreference='Stop'; " + (everyone
            ? $"Get-AppxPackage -AllUsers -Name '{package}' | ForEach-Object {{ Remove-AppxPackage -AllUsers -Package $_.PackageFullName }}; Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq '{package}' | ForEach-Object {{ Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName | Out-Null }}"
            : $"Get-AppxPackage -Name '{package}' | ForEach-Object {{ Remove-AppxPackage -Package $_.PackageFullName }}");
    }

    public void Removed(string name, bool everyone, DateTime now) { var j = Journal(); j.Apps.Add(new(name, everyone, now)); j.Last = now; Save(j); }
}
