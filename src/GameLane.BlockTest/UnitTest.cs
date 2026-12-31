namespace GameLane;

/// <summary>Checks calculations with made-up values, such as those of processors that the developer does not have.</summary>
internal static class UnitTest
{
    public static int Run()
    {
        var failed = 0;
        void Expect(string name, bool ok) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) failed++; }

        Expect("Intel: 100 °C limit and 45 left is 55 °C", ProcessorTemperature.DecodeIntel(0x882D0000, 0x00640000) == 55);
        Expect("Intel: other bits do not change the result", ProcessorTemperature.DecodeIntel(0xFFFFFFFF_88AD_FFFF & ~0x00800000UL, 0x1F69FFFF) == 60);
        Expect("Intel: no stated limit gives no value", ProcessorTemperature.DecodeIntel(0x882D0000, 0) is null);
        Expect("AMD: plain scale", ProcessorTemperature.Decode(400u << 21) == 50);
        Expect("AMD: scale that starts at -49 °C", ProcessorTemperature.Decode((800u << 21) | 0x80000) == 51);

        var games = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"D:\Games\game.exe" };
        Expect("close: Windows, the game and graphics driver tools are never closed", new[] { Environment.SystemDirectory + @"\notepad.exe", @"d:\games\GAME.exe", @"C:\x\RadeonSoftware.exe", @"C:\Program Files\AMD\CNext\CNext\amdow.exe", Environment.ProcessPath! }.All(p => !AppCloser.CanClose(p, games, false)));
        Expect("close: launchers stay when the game may need them", AppCloser.CanClose(@"C:\x\steam.exe", games, false) && !AppCloser.CanClose(@"C:\x\steam.exe", games, true));
        Expect("close: sync and music are usual extras, browsers and unknown apps are not", AppCloser.IsExtra(@"C:\x\OneDrive.exe") && AppCloser.IsExtra(@"C:\x\Spotify.exe") && !AppCloser.IsExtra(@"C:\x\chrome.exe") && !AppCloser.IsExtra(@"C:\x\mywork.exe"));

        var session = new Session();
        session.Add(Sample(60, null));
        session.Add(Sample(80, 100));
        session.Add(Sample(null, 200));
        session.End();
        session.Add(Sample(99, 999));
        Expect("session: highest and average leave out missing values", session.GraphicsCelsius is { Highest: 80, Average: 70 } && session.GraphicsWatts is { Highest: 200, Average: 150 });
        Expect("session: a value that never arrived stays empty", session.ProcessorCelsius is { Highest: null, Average: null });
        Expect("session: nothing is added after the end", session.Count == 3);
        Console.WriteLine(failed == 0 ? "RESULT  all passed" : $"RESULT  {failed} failed");
        return failed;

        static Reading Sample(double? celsius, double? watts) => new(null, null, null, watts, celsius, 10, 20, null, 50, 32, null, []);
    }
}
