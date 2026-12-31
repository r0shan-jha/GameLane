using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using GameLane;

const string Usage = """
    gamelane-test              Valorant test. Nothing is blocked until you press Enter.
    gamelane-test list         Show the Valorant programs that keep internet. Needs no admin rights.
    gamelane-test check        Show the PC check and the live readings. Needs no admin rights.
    gamelane-test units        Check the sensor formulas and the session record. Needs no admin rights.
    gamelane-test selftest     Check the filters on two test programs only.
    Add --allow <program.exe>  Keep internet for one more program. Repeat for more.
    """;

var command = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : "play";
try
{
    if (command is not ("play" or "list" or "check" or "units" or "selftest" or "_hold")) { Console.WriteLine(Usage); return 2; }
    if (command == "list") { foreach (var p in Allowed()) Console.WriteLine(p); return 0; }
    if (command == "check") return await ShowCheck();
    if (command == "units") return UnitTest.Run();
    if (!Environment.IsPrivilegedProcess) return RestartAsAdmin();
    return command switch
    {
        "selftest" => SelfTest.Run(args.Length > 1 ? args[1] : Path.Combine(Logs(), "selftest.log")),
        "_hold" => SelfTest.Hold(args[1], args[2]),
        _ => Play(),
    };
}
catch (Exception e)
{
    Console.Error.WriteLine("Error: " + e.Message);
    if (command == "play") Pause("Press Enter to close.");
    return 1;
}

int Play()
{
    var allowed = Allowed();
    Console.WriteLine("GameLane blocking test for Valorant\n");
    Console.WriteLine("These programs keep internet:");
    foreach (var p in allowed) Console.WriteLine("  " + p);
    Console.WriteLine("\nEverything else loses internet while game mode is on: browsers, downloads, Discord and coding agents.");
    Console.WriteLine("Closing this window also turns it off. Play an unranked match, not a ranked one.\n");
    Console.WriteLine("Game mode: OFF");
    Pause("Press Enter to turn game mode ON.");

    var logPath = Path.Combine(Logs(), $"play-{DateTime.Now:yyyy-MM-dd-HHmmss}.log");
    using var log = new StreamWriter(logPath) { AutoFlush = true };
    void Say(string s) { Console.WriteLine(s); log.WriteLine($"{DateTime.Now:HH:mm:ss} {s}"); }

    using (var mode = GameMode.TurnOn(allowed))
    {
        Say("Game mode: ON");
        Say(HasInternet() ? "Check: FAILED, this test program can still reach the internet." : "Check: other programs are blocked.");
        Say(HasDns() ? "Check: name lookup works." : "Check: FAILED, name lookup does not work, so the game may not connect.");
        Console.WriteLine("Press Enter to turn game mode OFF.\n\nBlocked so far:");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var off = Task.Run(Console.ReadLine);
        do
        {
            foreach (var p in mode.BlockedPrograms().Where(seen.Add)) Say("  " + p);
        } while (!off.Wait(3000));
    }
    Say("Game mode: OFF");
    Say(HasInternet() ? "Check: internet is back." : "Check: FAILED, no internet yet.");
    Console.WriteLine("Log: " + logPath);
    Pause("Press Enter to close.");
    return 0;
}

static async Task<int> ShowCheck()
{
    var watch = Stopwatch.StartNew();
    foreach (var c in await PcCheck.Run()) Console.WriteLine($"{c.Level,-8}{c.Title}: {c.Detail}");
    Console.WriteLine($"Checked in {watch.Elapsed.TotalSeconds:0.0} s.\n");
    using var live = new LiveReadings();
    Console.WriteLine("Graphics card: " + live.GraphicsSource);
    for (var i = 0; i < 3; i++)
    {
        Thread.Sleep(2000);
        var before = Environment.CpuUsage.TotalTime;
        watch.Restart();
        var r = live.Read(new HashSet<string>(), ProcessorTemperature.Supported && ProcessorTemperature.Installed);
        Console.WriteLine(r with { Busy = [] });
        Console.WriteLine($"Reading took {watch.ElapsedMilliseconds} ms and {(Environment.CpuUsage.TotalTime - before).TotalMilliseconds:0} ms of processor time.");
        foreach (var t in r.Busy) Console.WriteLine("  " + t);
    }
    return 0;
}

List<string> Allowed()
{
    var programs = Valorant.FindPrograms();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i] != "--allow") continue;
        if (++i >= args.Length || !File.Exists(args[i])) throw new ArgumentException("--allow needs the path of a program that exists.");
        programs.Add(Path.GetFullPath(args[i]));
    }
    return programs;
}

int RestartAsAdmin()
{
    try
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas" })!;
        p.WaitForExit();
        return p.ExitCode;
    }
    catch (Win32Exception e) when (e.NativeErrorCode == 1223) // the user said no
    {
        Console.Error.WriteLine("Admin rights are needed to change network filters. Nothing was changed.");
        return 1223;
    }
}

static string Logs() => Directory.CreateDirectory(
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLane", "logs")).FullName;

static void Pause(string text) { Console.WriteLine(text); Console.ReadLine(); }

static bool HasInternet()
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        return http.GetStringAsync("http://www.msftconnecttest.com/connecttest.txt").Result.Contains("Microsoft Connect Test");
    }
    catch (AggregateException) { return false; }
}

static bool HasDns()
{
    // A new random name cannot come from the cache. "Not found" is still an answer from the DNS server.
    try { Dns.GetHostEntry($"gamelane-{Guid.NewGuid():N}.example.com"); return true; }
    catch (System.Net.Sockets.SocketException e) { return e.SocketErrorCode is System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData; }
}
