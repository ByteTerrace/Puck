using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>What <c>puckc serve</c> and <c>puckc run</c> do with the saves of an author, without a node.</summary>
public static class ServeLaws {
    const string Small = """
        module Small
        state { n: u32 = 0 }
        tick { n = wrap(n + 1) }
        example {
          let own = stack(State)
          tick(own = &own)
          own.n < 3
        }
        world small {
          rate 60
          Small()
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    /// <summary>
    /// Each save is published as a build from nothing makes it. A file that is empty for 20 ms of its save draws no message, a failing example
    /// is told after the build it stands in and no more after the next, and a file is replaced although a reader has it open.
    /// The server has more patience here than an author needs: on a busy machine the writer can be held up between emptying the file and filling it.
    /// </summary>
    public static void Saves() {
        var directory = Directory.CreateTempSubdirectory("puck-serve-").FullName;
        try {
            var file = Path.Combine(directory, "small.puck");
            File.WriteAllText(file, Small);
            var (said, published) = (new BlockingCollection<string>(), new BlockingCollection<Compiled>());
            using var stop = new CancellationTokenSource();
            var serving = Task.Run(() => new Serve([directory], directory, said.Add, publish: c => { published.Add(c); return true; }, patience: 10_000).Run(stop.Token));
            List<string> Until(string line) {
                var before = new List<string>();
                while (said.TryTake(out var one, TimeSpan.FromSeconds(30))) {
                    before.Add(one);
                    if (one.Contains(line, StringComparison.Ordinal)) return before;
                }
                throw new LawFailure($"`serve` did not say `{line}` in 30 seconds, but:\n{string.Join('\n', before)}");
            }
            Until("Watching");
            published.Take();
            foreach (var (step, emptied, fails) in new (string, int, bool?)[] { ("1 + 1", 0, false), ("3", 0, true), ("2", 20, false), ("4", 20, true), ("1", 0, null) }) {
                var text = Small.Replace("n + 1", $"n + {step}", StringComparison.Ordinal);
                using (var save = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) {
                    Thread.Sleep(emptied);
                    save.Write(System.Text.Encoding.UTF8.GetBytes(text));
                }
                var lines = Until("module changes: Small");
                Assert.True(!lines.Any(l => l.Contains("error", StringComparison.Ordinal)), $"`n + {step}`, empty for {emptied} ms: a save that is right draws a message:\n{string.Join('\n', lines)}");
                // The last save takes all the edits back, and what its example gives is known.
                if (fails is { } does) Assert.Equal(does, Until("ran 1 test").Any(l => l.Contains("X004", StringComparison.Ordinal)), $"`n + {step}`: whether its example is told to fail");
                var made = published.Take().Modules["Small"].Image;
                Assert.Equal(new Session().Compile([new Source("small.puck", text)], false).Modules["Small"].Image, made, $"`n + {step}`: the image that is published");
            }
            stop.Cancel();
            serving.Wait();
            var held = Path.Combine(directory, "held");
            File.WriteAllText(held, "before");
            var reader = new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var closing = Task.Run(() => { Thread.Sleep(20); reader.Dispose(); });
            Files.Whole(held, "after"u8.ToArray());
            closing.Wait();
            Assert.Equal("after", File.ReadAllText(held), "a file that a reader held for 20 ms");
            Console.WriteLine("serve/saves: 5 saves published as made from nothing, 2 of them through an empty file; 2 failing examples told and withdrawn; a held file replaced");
        } finally {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// The process that a command leaves behind says to each command what a process of its own says, on the same streams and with the same exit
    /// code, for sources that are right, that fail and that do not parse, from another directory of the checkout, and for another program with
    /// modules of the same names. What it builds is the same, byte for byte. The command that leaves it
    /// ends without it, it ends after its checkout is deleted, and it keeps nobody from deleting that.
    /// </summary>
    public static void Standing() {
        var directory = Directory.CreateTempSubdirectory("puck-standby-").FullName;
        // Two checkouts of the same sources, so that neither finds what the other kept.
        string Checkout(string name) {
            var home = Path.Combine(directory, name);
            foreach (var part in (string[])["bootstrap/Compiler", "src/std", "worlds/small", "worlds/twin"]) Directory.CreateDirectory(Path.Combine(home, part));
            File.WriteAllText(Path.Combine(home, "bootstrap/Compiler/Compiler.csproj"), "<Project/>");
            foreach (var file in Directory.EnumerateFiles(Programs.Standard!, "*.puck")) File.Copy(file, Path.Combine(home, "src/std", Path.GetFileName(file)));
            return Programs.Home(home)!;
        }
        var (own, other) = (Checkout("own"), Checkout("other"));
        (int, string, string) Alone(string home, string at, string[] args, bool leaves) {
            var start = new ProcessStartInfo(MachineTrials.Host) { WorkingDirectory = Path.Combine(home, at), RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args.Prepend(typeof(Session).Assembly.Location)) start.ArgumentList.Add(a);
            start.Environment[Standby.Alone] = leaves ? "" : "1";
            using var process = Process.Start(start)!;
            var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            Assert.True(Task.WaitAll([output, error], TimeSpan.FromSeconds(30)), $"`puckc {string.Join(' ', args)}` holds its output open for 30 seconds");
            process.WaitForExit();
            return (process.ExitCode, output.Result, error.Result);
        }
        try {
            string[] check = ["check", "worlds/small"];
            foreach (var home in (string[])[own, other]) {
                File.WriteAllText(Path.Combine(home, "worlds/small/small.puck"), Small);
                // The same names and the same body, but `n` has another type.
                File.WriteAllText(Path.Combine(home, "worlds/twin/twin.puck"), Small.Replace("n: u32", "n: u64", StringComparison.Ordinal));
            }
            var first = Alone(other, ".", check, true);
            Assert.True(first == Alone(own, ".", check, false), $"the first command says\n{first}");
            Assert.True(Standby.Stands(Standby.Name(other)), "a command leaves no process behind");
            Assert.True(!Standby.Stands(Standby.Name(own)), $"a command leaves a process behind although `{Standby.Alone}` is set");
            var answers = 0;
            foreach (var (was, now, at, args) in new (string, string, string, string[])[] {
                ("n + 1", "n + 2", ".", check),
                ("n + 1", "n + 3", ".", check),
                ("n + 1", "n + 3", ".", [.. check, "--json"]),
                ("n + 1", "m + 1", "worlds", ["check", "small"]),
                ("tick {", "tick", ".", check),
                ("", "", ".", ["build", "worlds/small", "--out", "made"]),
                ("", "", "worlds/small", ["build", "small.puck", "--out", "made"]),
                ("", "", ".", ["build", "worlds/twin", "--out", "made"]),
                ("", "", ".", ["check", "worlds/none"]),
                ("", "", ".", check),
            }) {
                foreach (var home in (string[])[own, other]) File.WriteAllText(Path.Combine(home, "worlds/small/small.puck"), was == "" ? Small : Small.Replace(was, now, StringComparison.Ordinal));
                var said = (Exit: (int?)null, Output: "", Error: "");
                for (var start = Stopwatch.GetTimestamp(); said.Exit is null && Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(30); Thread.Sleep(answers == 0 ? 50 : 0)) {
                    var (output, error) = (new StringWriter(CultureInfo.InvariantCulture), new StringWriter(CultureInfo.InvariantCulture));
                    said = (Standby.Answer(args, Path.GetFullPath(Path.Combine(other, at)), output, error), output.ToString(), error.ToString());
                }
                var what = $"`{was}` made `{now}`, `puckc {string.Join(' ', args)}` in `{at}`";
                Assert.True(said.Exit is not null, $"{what}: no process answers in 30 seconds");
                var alone = Alone(own, at, args, false);
                Assert.Equal(alone.Item1, said.Exit!.Value, $"{what}: the exit code");
                // The last line of a build gives its times.
                static string Steady(string text) => string.Join('\n', text.Split('\n').Where(l => !l.TrimEnd().EndsWith(" ms", StringComparison.Ordinal)));
                Assert.Equal(Steady(alone.Item2), Steady(said.Output), $"{what}: the output");
                Assert.Equal(alone.Item3, said.Error, $"{what}: the errors");
                answers++;
            }
            foreach (var made in (string[])["made/o", "worlds/small/made/o"]) {
                string[] Objects(string home) => [.. Directory.EnumerateFiles(Path.Combine(home, made)).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];
                Assert.Equal(string.Join('\n', Objects(own)), string.Join('\n', Objects(other)), $"the products in `{made}`, each named by its bytes");
            }
            Directory.Delete(directory, true);
            for (var start = Stopwatch.GetTimestamp(); Standby.Stands(Standby.Name(other)); Thread.Sleep(50)) {
                Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(20), "the process stays for 20 seconds after its checkout is gone");
            }
            Console.WriteLine($"serve/standby: {answers} commands answered as by a process of their own; none of its files held; ended after its checkout");
        } finally {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
