namespace GameLane;

/// <summary>A game in the picker. Valorant has no path because the app finds it by itself.</summary>
internal sealed record Game(string Name, string? Path)
{
    const int MostPrograms = 100;

    public override string ToString() => Name;

    /// <summary>The programs that always keep internet for this game.</summary>
    public List<string> FindPrograms()
    {
        if (Path is null) return Valorant.FindPrograms();
        if (!File.Exists(Path)) throw new InvalidOperationException($"{Name} is no longer at {Path}.");
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var programs = Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(Path)!, "*.exe", options).Take(MostPrograms + 1).ToList();
        // A folder with this many programs, such as Downloads, is not a game folder.
        return programs.Count > MostPrograms ? [Path] : programs;
    }
}
