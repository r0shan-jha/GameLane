using System.Text.Json;

namespace GameLane;

/// <summary>The choices the user made. Game mode itself is never saved, so the app always starts with it off.</summary>
internal sealed class Settings
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public List<Game> AddedGames { get; set; } = [];
    public string? SelectedGame { get; set; }

    /// <summary>Ticked programs: the key from <see cref="Programs.Key"/> and the last known path.</summary>
    public Dictionary<string, string> Ticked { get; set; } = [];

    /// <summary>Programs added by hand, so that they stay in the list when they are not running.</summary>
    public Dictionary<string, string> Added { get; set; } = [];

    /// <summary>Apps to close when game mode turns on, saved like <see cref="Ticked"/>. Empty until the user ticks some.</summary>
    public Dictionary<string, string> Close { get; set; } = [];

    /// <summary>Whether the apps that GameLane closed open again when game mode turns off.</summary>
    public bool ReopenClosed { get; set; } = true;

    /// <summary>Off until the user ticks it, because it uses a driver that another program installed.</summary>
    public bool ReadProcessorTemperature { get; set; }

    /// <summary>Whether a small window shows the readings while game mode is on.</summary>
    public bool ShowSmallWindow { get; set; }

    /// <summary>Where the user dragged the small window.</summary>
    public double? SmallWindowLeft { get; set; }
    public double? SmallWindowTop { get; set; }

    static string FilePath(string folder) => Path.Combine(folder, "settings.json");

    public static Settings Load(string folder)
    {
        var file = FilePath(folder);
        if (!File.Exists(file)) return new Settings();
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? new Settings();
        }
        catch (JsonException)
        {
            File.Move(file, file + ".damaged", true);
            return new Settings();
        }
    }

    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        var temporary = FilePath(folder) + ".new";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, FilePath(folder), true);
    }
}
