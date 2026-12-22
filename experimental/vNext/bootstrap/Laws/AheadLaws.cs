using System.Diagnostics;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>Checks that the first run of a world takes what <c>puckc ahead</c> made, and makes it itself where that is missing.</summary>
public static class AheadLaws {
    /// <summary>Runs one world twice in new checkouts by a copy of the compiler: with the directory that <c>puckc ahead</c> filled, and with that directory moved away.</summary>
    public static void FirstRun() {
        var home = Scratch.Fresh("ahead");
        var compiler = Path.Combine(home, "compiler");
        // Without its subdirectories, among which an earlier `puckc ahead` may have left one.
        Copy(Path.GetDirectoryName(typeof(Session).Assembly.Location)!, compiler, "*", SearchOption.TopDirectoryOnly);

        var made = Checkout("made");
        Puckc(made, "ahead");
        var ahead = Path.Combine(compiler, "ahead");
        var kept = new Shelf(Directory.GetDirectories(ahead).Single());
        foreach (var (kind, sources) in Needed(false).Concat(Needed(true))) {
            Assert.True(kept.Take(kind, Shelf.Of(sources)) is not null, $"`puckc ahead` did not keep the {kind}");
        }

        First("with", false);
        Directory.Move(ahead, Path.Combine(home, "away"));
        First("without", true);
        Console.WriteLine("run/ahead: a first run takes the front end, the node and the launcher that `puckc ahead` made, and makes each itself without them");

        void First(string name, bool makes) {
            var at = Checkout(name);
            Puckc(at, "run", "worlds/small", "--fresh", "--dice", "1", "--ticks", "1");
            // What a command makes, it keeps in its checkout, and the front end's code in the user's data.
            var own = new Shelf(Path.Combine(at, "out", "kept"));
            foreach (var (kind, sources) in Needed(true)) {
                Assert.Equal(makes, own.Take(kind, Shelf.Of(sources)) is not null, $"whether a first run {name} the directory of `puckc ahead` makes the {kind}");
            }
            // Windows gives a process the user's own directory whatever its environment says.
            if (!OperatingSystem.IsWindows()) {
                Assert.Equal(makes, Directory.EnumerateFiles(Path.Combine(at, "data"), "front.code", SearchOption.AllDirectories).Any(), $"whether a first run {name} the directory of `puckc ahead` makes the front end's code");
            }
        }

        string Checkout(string name) {
            var at = Path.Combine(home, name);
            Copy(Path.Combine(Paths.Root, "src"), Path.Combine(at, "src"), "*.puck", SearchOption.AllDirectories);
            foreach (var folder in (string[])["bootstrap/Compiler", "worlds/small", "data"]) Directory.CreateDirectory(Path.Combine(at, folder));
            File.WriteAllText(Path.Combine(at, "bootstrap/Compiler/Compiler.csproj"), "<Project/>");
            File.WriteAllText(Path.Combine(at, "worlds/small/small.puck"), "module Small\nstate { n: u32 = 0 }\ntick { n = sat(n + 1) }\n\nworld small {\n  rate 60\n  Small()\n  budget { cpu 64 KiB, gpu 1 MiB }\n}\n");
            return at;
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
