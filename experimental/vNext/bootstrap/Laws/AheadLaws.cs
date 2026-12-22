using System.Diagnostics;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>Checks how <c>puckc run</c> begins, with and without what <c>puckc ahead</c> made, and that nothing goes on by itself where a run or a check ends or waits.</summary>
public static class AheadLaws {
    /// <summary>Runs one world twice in new checkouts by a copy of the compiler: with the directory that <c>puckc ahead</c> filled, and with that directory moved away.</summary>
    public static void FirstRun() {
        var home = Scratch.Fresh("ahead");
        var compiler = Path.Combine(home, "compiler");
        // Without its subdirectories, among which an earlier `puckc ahead` may have left one.
        Copy(Path.GetDirectoryName(typeof(Session).Assembly.Location)!, compiler, "*", SearchOption.TopDirectoryOnly);

        var made = Checkout(home, "made");
        Puckc(made, "ahead");
        var ahead = Path.Combine(compiler, "ahead");
        var kept = new Shelf(Directory.GetDirectories(ahead).Single());
        foreach (var (kind, sources) in Needed(false).Concat(Needed(true))) {
            Assert.True(kept.Take(kind, Shelf.Of(sources)) is not null, $"`puckc ahead` did not keep the {kind}");
        }

        First("with", false);
        Directory.Move(ahead, Path.Combine(home, "away"));
        First("without", true);
        Console.WriteLine("run/ahead: a first run takes the node and the launcher that `puckc ahead` made, and makes each itself without them");

        void First(string name, bool makes) {
            var at = Checkout(home, name);
            Puckc(at, "run", "worlds/small", "--fresh", "--seed", "1", "--ticks", "1");
            // What a command makes, it keeps in its checkout.
            var own = new Shelf(Path.Combine(at, "out", "kept"));
            foreach (var (kind, sources) in Needed(true)) {
                Assert.Equal(makes, own.Take(kind, Shelf.Of(sources)) is not null, $"whether a first run {name} the directory of `puckc ahead` makes the {kind}");
            }
        }

        void Puckc(string at, params string[] args) {
            var start = new ProcessStartInfo(MachineTrials.Host, [Path.Combine(compiler, "puckc.dll"), .. args]) { WorkingDirectory = at, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["XDG_DATA_HOME"] = Path.Combine(at, "data");
            using var process = Process.Start(start)!;
            var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode, $"exit code of `puckc {string.Join(' ', args)}`:\n{output.Result}{error.Result}");
        }
    }

    /// <summary>
    /// The launcher of a `puckc run` that is killed ends too. The processes that puckc starts for itself do not take over the port at which a tool has a command of .NET wait
    /// to be let go on: `dotnet-trace collect -- dotnet puckc.dll ...` lets go only its own command, and the others waited for ever.
    /// </summary>
    public static void Stopped() {
        const string Port = "DOTNET_DiagnosticPorts";
        var at = Checkout(Scratch.Fresh("stopped"), "own");
        var (port, alone) = (Environment.GetEnvironmentVariable(Port), Environment.GetEnvironmentVariable(Standby.Alone));
        try {
            // Nobody is at this port.
            Environment.SetEnvironmentVariable(Port, OperatingSystem.IsWindows() ? $"puck-nobody-{Environment.ProcessId}" : Path.Combine(at, "nobody"));
            Environment.SetEnvironmentVariable(Standby.Alone, null);
            MachineTrials.Rest(0);
            var file = Path.Combine(at, "worlds/tried.puck");
            File.WriteAllText(file, $"module Tried\nfn half(a: u32) -> u32 {{ return a / 2 }}\nproperty (a: u32) {{ half(a = a) <= a and {Random.Shared.Next()} >= 0 }}\n");
            var check = Task.Run(() => Compiler.Program.Run(["check", file]));
            Assert.True(check.Wait(TimeSpan.FromSeconds(30)), "the process that tries examples does not begin within 30 s where a tool has its parent wait at a port");
            Assert.Equal(0, check.Result, "the exit code of `puckc check`");
            Standby.Leave(["check", "worlds/small"], at);
            for (var start = Stopwatch.GetTimestamp(); !Standby.Stands(Standby.Name(Programs.Home(at)!)); Thread.Sleep(50)) {
                Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(30), "the process that a command leaves behind does not begin within 30 s where a tool has that command wait at a port");
            }
        } finally {
            Environment.SetEnvironmentVariable(Port, port);
            Environment.SetEnvironmentVariable(Standby.Alone, alone);
        }

        using var run = Process.Start(MachineTrials.Along(new ProcessStartInfo(MachineTrials.Host, [typeof(Session).Assembly.Location, "run", "worlds/small", "--fresh", "--headless"]) {
            WorkingDirectory = at, RedirectStandardOutput = true, RedirectStandardError = true, Environment = { [Standby.Alone] = "1" },
        }))!;
        var said = new System.Text.StringBuilder();
        void Hear(string? line) {
            lock (said) said.AppendLine(line);
        }
        run.OutputDataReceived += (_, e) => Hear(e.Data);
        run.ErrorDataReceived += (_, e) => Hear(e.Data);
        run.BeginOutputReadLine();
        run.BeginErrorReadLine();
        Process? launcher = null;
        try {
            for (var start = Stopwatch.GetTimestamp(); (launcher = Launcher(at)) is null; Thread.Sleep(50)) {
                lock (said) Assert.True(!run.HasExited && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(120), $"`puckc run` has no launcher after 120 s, or ended:\n{said}");
            }
            run.Kill();
            Assert.True(launcher.WaitForExit(TimeSpan.FromSeconds(10)), "the launcher plays on for 10 s after its `puckc run` was killed");
            Console.WriteLine("run/stopped: the launcher ended with the `puckc run` that was killed; examples were tried and a process was left beside a port at which nobody is");
        } finally {
            if (!run.HasExited) run.Kill();
            if (launcher is { HasExited: false }) launcher.Kill();
            launcher?.Dispose();
        }
    }

    /// <summary>The launcher that runs from the checkout <paramref name="at"/>, or null if there is none.</summary>
    static Process? Launcher(string at) {
        foreach (var p in Process.GetProcessesByName("puck")) {
            try {
                if (p.MainModule?.FileName.StartsWith(Path.GetFullPath(at), StringComparison.OrdinalIgnoreCase) == true) return p;
            } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) {
                // It has ended, or it is another user's.
            }
            p.Dispose();
        }
        return null;
    }

    /// <summary>A checkout of these sources with one small world.</summary>
    static string Checkout(string home, string name) {
        var at = Path.Combine(home, name);
        Copy(Path.Combine(Paths.Root, "src"), Path.Combine(at, "src"), "*.puck", SearchOption.AllDirectories);
        foreach (var folder in (string[])["bootstrap/Compiler", "worlds/small", "data"]) Directory.CreateDirectory(Path.Combine(at, folder));
        File.WriteAllText(Path.Combine(at, "bootstrap/Compiler/Compiler.csproj"), "<Project/>");
        File.WriteAllText(Path.Combine(at, "worlds/small/small.puck"), "module Small\nstate { n: u32 = 0 }\ntick { n = sat(n + 1) }\n\nworld small {\n  rate 60\n  Small()\n  budget { cpu 64 KiB, gpu 1 MiB }\n}\n");
        return at;
    }

    /// <summary>What a run needs beside its world, with the sources that the kept products are found by: those of this tree, of which each checkout is a copy.</summary>
    static (string Kind, Source[] Sources)[] Needed(bool headless) => [
        (OperatingSystem.IsWindows() ? "node for Windows" : "node for Linux", Players.NodeSources(Paths.Root, headless)),
        ("launcher", [.. Players.StubSources(Paths.Root).Select(f => Files.Read(Paths.Root, f))]),
    ];

    static void Copy(string from, string to, string which, SearchOption how) {
        foreach (var file in Directory.EnumerateFiles(from, which, how)) {
            var copy = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }
}
