using System.Diagnostics;

namespace GameLane;

/// <summary>
/// Checks the filters on two copies of curl.exe. Only those two copies can be blocked,
/// so the rest of the PC keeps its internet while this runs.
/// </summary>
internal static class SelfTest
{
    const string SmallPage = "http://www.msftconnecttest.com/connecttest.txt";
    const string LargeFile = "https://speed.cloudflare.com/__down?bytes=50000000";

    public static int Run(string logPath)
    {
        using var log = new StreamWriter(logPath) { AutoFlush = true };
        var failed = 0;
        void Say(string s) { Console.WriteLine(s); log.WriteLine(s); }
        void Expect(string name, bool ok) { Say($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) failed++; }

        if (ProcessorTemperature.Supported && ProcessorTemperature.Installed)
        {
            using var sensor = new ProcessorTemperature();
            var celsius = sensor.Read();
            Expect($"the processor temperature is plausible ({celsius:0.0} °C{sensor.Problem})", celsius is > 15 and < 110);
        }

        var folder = Directory.CreateTempSubdirectory("gamelane-").FullName;
        var system = Path.Combine(Environment.SystemDirectory, "curl.exe");
        var blocked = Path.Combine(folder, "blocked-curl.exe");
        var allowed = Path.Combine(folder, "allowed-curl.exe");
        File.Copy(system, blocked);
        File.Copy(system, allowed);
        Process? download = null, holder = null;
        try
        {
            Expect("before: both test programs reach the internet", Fetch(blocked) && Fetch(allowed));

            var file = Path.Combine(folder, "download.bin");
            download = Start(blocked, "-s", "--limit-rate", "300k", "-o", file, LargeFile);
            Expect("before: the download is running", Grows(file, 8));

            holder = Start(Environment.ProcessPath!, "_hold", blocked, allowed);
            Expect("game mode turns on", holder.StandardOutput.ReadLine() == "ON");
            Thread.Sleep(1500);
            Expect("on: the running download stops", !Grows(file, 3));
            Expect("on: a program outside the list is blocked", !Fetch(blocked));
            Expect("on: a program on the list still works", Fetch(allowed));

            holder.Kill();
            holder.WaitForExit();
            Expect("after a crash: internet returns", FetchSoon(blocked));

            using (var mode = GameMode.TurnOn([allowed], [blocked, allowed]))
            {
                Expect("on again: blocked", !Fetch(blocked));
                var list = Wait(5, () => mode.BlockedPrograms().Any(p => p.EndsWith("blocked-curl.exe", StringComparison.OrdinalIgnoreCase)));
                Expect("on again: the blocked list names the program", list);
                Expect("on again: the blocked list leaves out the allowed program",
                    !mode.BlockedPrograms().Any(p => p.EndsWith("allowed-curl.exe", StringComparison.OrdinalIgnoreCase)));
                var detail = mode.Blocked().FirstOrDefault(b => b.DevicePath.EndsWith("blocked-curl.exe", StringComparison.OrdinalIgnoreCase));
                Console.WriteLine(detail);
                Expect("on again: the blocked list has a web address, a count and a current time", detail is { Attempts: > 0 }
                    && detail.Address.EndsWith(":80") && Math.Abs((DateTime.Now - detail.Last).TotalMinutes) < 1);
                mode.Allow(blocked);
                Expect("ticked while on: internet returns", FetchSoon(blocked));
                var second = Path.Combine(folder, "second.bin");
                using var live = Start(blocked, "-s", "--limit-rate", "300k", "-o", second, LargeFile);
                Expect("ticked while on: a download runs", Grows(second, 8));
                mode.Block(blocked);
                Thread.Sleep(1500);
                Expect("unticked while on: the running download stops", !Grows(second, 3));
                Expect("unticked while on: blocked", !Fetch(blocked));
                if (!live.HasExited) { live.Kill(); live.WaitForExit(); }
            }
            Expect("after turning off: internet returns", FetchSoon(blocked));
        }
        catch (Exception e)
        {
            Say("FAIL  " + e);
            failed++;
        }
        finally
        {
            foreach (var p in new[] { download, holder })
                if (p is { HasExited: false }) { p.Kill(); p.WaitForExit(); }
            try { Directory.Delete(folder, true); } catch (IOException e) { Say("Could not delete the test folder: " + e.Message); }
        }
        Say(failed == 0 ? "RESULT  all passed" : $"RESULT  {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Holds game mode on until the process is killed.</summary>
    public static int Hold(string blocked, string allowed)
    {
        using var mode = GameMode.TurnOn([allowed], [blocked, allowed]);
        Console.WriteLine("ON");
        Thread.Sleep(TimeSpan.FromSeconds(60)); // upper limit, in case the parent dies first
        return 0;
    }

    static Process Start(string exe, params string[] args) =>
        Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, CreateNoWindow = true })!;

    static bool Fetch(string curl)
    {
        using var p = Start(curl, "-s", "-f", "--max-time", "4", SmallPage);
        var text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 && text.Contains("Microsoft Connect Test");
    }

    static bool FetchSoon(string curl) => Wait(5, () => Fetch(curl));

    static bool Grows(string file, int seconds)
    {
        long Size() => File.Exists(file) ? new FileInfo(file).Length : 0;
        var start = Size();
        return Wait(seconds, () => Size() > start);
    }

    static bool Wait(int seconds, Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            if (done()) return true;
            Thread.Sleep(250);
        }
        return false;
    }
}
