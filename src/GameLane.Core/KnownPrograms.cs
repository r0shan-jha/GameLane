namespace GameLane;

/// <summary>Says in plain words what a common program does.</summary>
internal static class KnownPrograms
{
    static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase);

    static KnownPrograms()
    {
        Add("Windows Update", "TiWorker", "TrustedInstaller", "MoUsoCoreWorker", "UsoClient", "wuauclt", "wuaucltcore", "MoNotificationUx", "WaaSMedicAgent", "SIHClient", "dism", "DismHost");
        Add("Windows services, such as Windows Update and Store downloads", "svchost");
        Add("Microsoft Store and app updates", "WinStore.App", "AppInstaller", "winget", "backgroundTransferHost", "StoreDesktopExtension");
        Add("Windows antivirus", "MsMpEng", "MpDefenderCoreService", "NisSrv", "MpCmdRun", "smartscreen", "SecurityHealthService");
        Add("Windows search index", "SearchIndexer", "SearchProtocolHost", "SearchFilterHost");
        Add("Windows search and widgets", "SearchHost", "Widgets", "WidgetService");
        Add("Windows data collection", "CompatTelRunner", "DeviceCensus");
        Add("Windows desktop", "explorer", "StartMenuExperienceHost", "ShellExperienceHost");
        Add("Windows itself, including drivers", "System");
        Add("Windows system information", "WmiPrvSE");
        Add(".NET preparing programs after an update", "mscorsvw", "ngen", "ngentask");
        Add("Web browser", "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "zen");
        Add("Web page inside another app", "msedgewebview2");
        Add("Browser or app updater", "GoogleUpdate", "updater", "MicrosoftEdgeUpdate", "Update", "AdobeARM");
        Add("File sync", "OneDrive", "OneDrive.Sync.Service", "Dropbox", "GoogleDriveFS", "iCloudDrive", "iCloudServices");
        Add("Game launcher", "steam", "steamwebhelper", "steamservice", "EpicGamesLauncher", "EpicWebHelper", "EADesktop", "EABackgroundService", "Battle.net", "upc", "UbisoftConnect", "GalaxyClient", "XboxPcApp", "GamingServices", "RiotClientServices", "Riot Client");
        Add("Voice and chat", "Discord", "TeamSpeak", "ts3client_win64", "ms-teams", "Slack", "WhatsApp", "WhatsApp.Root", "Telegram", "Zoom", "Skype");
        Add("Recording or streaming", "obs64", "Streamlabs OBS", "Medal", "MedalEncoder", "Overwolf", "GameBar", "GameBarFTServer", "bcastdvr");
        Add("Music and video", "Spotify", "vlc", "AppleMusic", "iTunes");
        Add("Downloads", "qbittorrent", "utorrent", "BitTorrent", "IDMan");
        Add("Graphics driver tools", "RadeonSoftware", "AMDRSServ", "AMDRSSrcExt", "cncmd", "nvcontainer", "NVIDIA App", "NVIDIA Overlay", "nvsphelper64");
        Add("Lighting and device tools", "iCUE", "lghub", "lghub_agent", "lghub_updater", "Razer Synapse", "RazerAppEngine", "ArmouryCrate", "ArmourySwAgent", "LightingService", "asus_framework", "SignalRgb", "NZXT CAM");
        Add("Live wallpaper", "wallpaper32", "wallpaper64");

        static void Add(string kind, params string[] names) { foreach (var name in names) Kinds[name] = kind; }
    }

    /// <param name="fileName">A file name or path, with or without .exe.</param>
    public static string? Kind(string fileName)
    {
        var name = fileName[(fileName.LastIndexOf('\\') + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return Kinds.GetValueOrDefault(name);
    }
}
