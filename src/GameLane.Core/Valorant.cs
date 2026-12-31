using Microsoft.Win32;

namespace GameLane;

/// <summary>Finds the programs Valorant needs from the locations that Riot's installer records.</summary>
internal static class Valorant
{
    static readonly string RiotData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games");
    static readonly string Settings = Path.Combine(RiotData, "Metadata", "valorant.live", "valorant.live.product_settings.yaml");

    public static bool IsInstalled => File.Exists(Settings);

    public static List<string> FindPrograms()
    {
        if (!IsInstalled) throw new InvalidOperationException("Valorant is not installed.");

        const string key = "product_install_full_path:";
        var line = File.ReadLines(Settings).FirstOrDefault(l => l.StartsWith(key))
            ?? throw new InvalidOperationException("Riot's settings do not list the Valorant folder.");
        var game = line[key.Length..].Trim().Trim('"');

        using var installs = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RiotData, "RiotClientInstalls.json")));
        var client = Path.GetDirectoryName(installs.RootElement.GetProperty("rc_default").GetString())!;

        using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\vgc")
            ?? throw new InvalidOperationException("Riot Vanguard is not installed.");
        var vanguard = Path.GetDirectoryName(((string)service.GetValue("ImagePath")!).Trim('"'))!;

        var programs = new[] { game, client, vanguard }
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories))
            .Select(Path.GetFullPath).ToList();

        foreach (var needed in new[] { "VALORANT-Win64-Shipping.exe", "RiotClientServices.exe", "vgc.exe" })
            if (!programs.Any(p => Path.GetFileName(p).Equals(needed, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Could not find {needed}.");
        return programs;
    }
}
