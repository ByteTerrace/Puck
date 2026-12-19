using System.Diagnostics;

namespace Puck.Laws;

static class RunnerLaws {
    static void Check(string[] args, int exit, params string[] expected) {
        Law[] laws = [
            new("elf/host", () => throw new LawFailure("not run: Linux only")),
            new("gpu/draw", () => throw new LawFailure("not run: no Vulkan device")),
            new("spirv/emit", () => { }),
            new("costly/check", () => throw new LawFailure("expensive failure"), Slow: true, Alone: true),
            new("bad/check", () => throw new LawFailure("wrong result")),
            new("bad/error", () => throw new InvalidOperationException("not run: unexpected error"))
        ];
        using var output = new StringWriter();
        var code = Runner.Run(args, laws, output);
        var text = output.ToString();
        Assert.Equal(exit, code, text);
        foreach (var s in expected) Assert.True(text.Contains(s, StringComparison.Ordinal), $"expected '{s}' in {text}");
    }

    [Law("runner/filter-any")]
    static void Filters() {
        Check(["gpu/", "spirv/", "draw"], 0, "not run: no Vulkan device", "pass spirv/emit", "1 of 2 laws hold, 0 failed, 1 not run");
        Check(["--list", "gpu/", "spirv/"], 0, "gpu/draw" + Environment.NewLine + "spirv/emit");
        Check(["absent"], 1, "no law matches");
    }

    /// <summary>A law that runs another in a child asks for it by its whole name: a filter also takes every law whose name goes on from it.</summary>
    [Law("runner/names-one-law")]
    static void NamesOneLaw() {
        Law[] laws = [new("step/replay", () => { }), new("step/replay-silent", () => throw new LawFailure("not asked for")), new("step/other", () => { })];
        string Said(int exit, params string[] args) {
            using var output = new StringWriter();
            Assert.Equal(exit, Runner.Run(args, laws, output), output.ToString());
            return output.ToString();
        }
        Assert.True(Said(0, "--law", "step/replay").Contains("1 of 1 laws hold, 0 failed", StringComparison.Ordinal), "the law named, alone");
        Assert.True(Said(0, "--law", "step/replay", "other").Contains("2 of 2 laws hold, 0 failed", StringComparison.Ordinal), "and beside it what a filter selects");
        Assert.True(Said(1, "--law", "step/repla").Contains("none is 'step/repla'", StringComparison.Ordinal), "a part of a name is no name");
        Assert.True(Said(1, "--law").Contains("a law's whole name", StringComparison.Ordinal), "an option without its name");
    }

    /// <summary>
    /// One windowed law at a time has the desktop, whether it runs on Windows or in WSL, whose windows WSLg puts on the same desktop. Another
    /// program holds it here as a law of another checkout would, through Windows' own mutex; killed, it lets go.
    /// </summary>
    [Law("runner/desktop-turns", Alone = true)]
    static void DesktopTurns() {
        // A thread of this process is another holder like any other, wherever the laws run.
        using (Desktop.Turn()) {
            using (Desktop.Turn()) { }
            string? told = null;
            var other = new Thread(() => {
                try {
                    using var turn = Desktop.Turn(TimeSpan.FromMilliseconds(300));
                } catch (LawFailure e) {
                    told = e.Message;
                }
            });
            other.Start();
            other.Join();
            Assert.True(told?.StartsWith("not run: ", StringComparison.Ordinal) == true, $"a second taker waits its time and says why it did not run: {told ?? "it took the desktop too"}");
        }
        var shell = OperatingSystem.IsWindows() ? "powershell.exe" : "/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe";
        if (!OperatingSystem.IsWindows() && !File.Exists(shell)) {
            return;  // no Windows beside this one
        }
        Process Outsider(int wait, string says) {
            var p = Process.Start(new ProcessStartInfo(shell, ["-NoProfile", "-NonInteractive", "-Command",
                $"$m = [Threading.Mutex]::new($false, 'puck-vnext-laws-desktop'); $got = try {{ $m.WaitOne({wait}) }} catch {{ $true }}; [Console]::Out.WriteLine($(if ($got) {{ 'held' }} else {{ 'busy' }})); [void][Console]::In.ReadLine(); if ($got) {{ $m.ReleaseMutex() }}"]) {
                RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
            })!;
            string? said;
            using (Watch.Waiting(() => "the desktop, which another checkout's laws have")) {
                said = p.StandardOutput.ReadLine();
            }
            if (says == "held" && said == "busy") {
                throw new LawFailure($"not run: the laws of another checkout kept the desktop for {wait / 1000} seconds");
            }
            Assert.Equal(says, said, $"another program asks for the desktop for {wait} ms");
            return p;
        }
        static void Ends(Process p) {
            p.StandardInput.Close();
            Assert.True(p.WaitForExit(20_000), "the other program ends");
            p.Dispose();
        }
        var holder = Outsider(240_000, "held");
        var taken = true;
        try {
            Desktop.Turn(TimeSpan.FromSeconds(1)).Dispose();
        } catch (LawFailure e) when (e.NotRun) {
            taken = false;
        }
        Assert.True(!taken, $"a law does not take the desktop while another program has it{(holder.HasExited ? $"; that program ended with {holder.ExitCode}" : "")}");
        Ends(holder);
        using (Desktop.Turn()) {
            Ends(Outsider(500, "busy"));
        }
        holder = Outsider(240_000, "held");
        holder.Kill(true);
        holder.Dispose();
        using (Desktop.Turn()) { }
    }

    /// <summary>
    /// Every door by which a law calls Puck code by name refuses a call of too few arguments, and of too many: a missing one would be
    /// whatever its register or stack slot held, so the law would check some other call than it says, and differently each time.
    /// </summary>
    [Law("runner/argument-count")]
    static void ArgumentCount() {
        void Refuses(string door, Action call) {
            try {
                call();
            } catch (LawFailure e) when (e.Message.Contains("arguments", StringComparison.Ordinal)) {
                return;
            }
            throw new LawFailure($"{door} took a call of the wrong count");
        }
        using (var two = Native.Load("module t\n\nfn @two(%a: u64, %b: u64) -> (u64) effect node {\n  %r = add.wrap %a, %b\n  return %r\n}\n", ["two"])) {
            Assert.Equal(7L, two.Call("two", 3, 4), "two arguments for two");
            Refuses("Native.Call", () => two.Call("two", 3));
            Refuses("Native.Call", () => two.Call("two", 3, 4, 5));
            Refuses("Enter.Puck", () => Enter.Puck(two.Body("two"), 1, 2, 3, 4, 5, 6, 7));
        }
        var c = new Compiler.Session().Compile([new Compiler.Source("t.puck", "module Sums\nexport fn sum(a: u64, b: u64) -> u64 { return wrap(a + b) }\n")], false);
        using (var mapped = new MappedModules(c, "Sums")) {
            Assert.Equal(7UL, mapped.Call("Sums", "sum", 3, 4), "two arguments for two");
            Refuses("MappedModules.Call", () => mapped.Call("Sums", "sum", 3));
        }
        using var store = new StoreDirectory();
        using var stub = new StubCode(store.Path, 1 << 20);
        Assert.True(stub.Host("now_ns") != 0, "none for none");
        Refuses("StubCode.Host", () => stub.Host("now_ns", 1));
        Refuses("StubCode.Call", () => stub.Call("Map.export_address", 0));
    }

    /// <summary>A wait for another checkout stops only its own clock. Each lane still knows its own law.</summary>
    [Law("runner/time-bound")]
    static void TimeBound() {
        using var output = new StringWriter();
        using var together = new Barrier(2);
        void Meet(string name) {
            Assert.True(together.SignalAndWait(3000), "two laws can run together");
            Assert.Equal(name, Runner.Current, "this lane's law");
        }
        var code = Runner.Run([], [
            new("a/waits", () => {
                using var wait = Watch.Waiting(() => "another run");
                Meet("a/waits");
                Thread.Sleep(500);
            }, Within: 0.3),
            new("b/works", () => { Meet("b/works"); Thread.Sleep(300); }),
        ], output, notice: TimeSpan.FromMilliseconds(100));
        var text = output.ToString();
        Assert.Equal(0, code, text);
        Assert.True(text.Contains("running: b/works", StringComparison.Ordinal) && !text.Contains("running: a/waits", StringComparison.Ordinal), text);
        Assert.Equal("runner/time-bound", Runner.Current, "back in the outer law");
    }

    /// <summary>What a law says beside its name is what the runner holds it to.</summary>
    [Law("runner/attributes-hold")]
    static void AttributesHold() {
        var laws = Runner.Discover().ToLookup(l => l.Name, StringComparer.Ordinal);
        var said = 0;
        foreach (var law in typeof(Runner).Assembly.GetTypes().SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            .SelectMany(m => m.GetCustomAttributes(typeof(LawAttribute), false).Cast<LawAttribute>())) {
            var held = laws[law.Name].Single();
            Assert.Equal((law.Slow, law.Alone, law.Within), (held.Slow, held.Alone, held.Within), $"{law.Name}: Slow, Alone and Within");
            said += law.Within != Runner.Within ? 1 : 0;
        }
        Assert.True(said > 3, $"some laws name their own time ({said})");
    }

    /// <summary>
    /// The same of a whole run: a child runner whose law hangs in native code, with a program of its own running, ends by itself with a
    /// failure, and that program ends with it.
    /// </summary>
    [Law("runner/hang-ends", Alone = true)]
    static void HangEnds() {
        var child = ChildRun.Of(ChildRun.Only("planted/hangs", "planted/later", "planted/screen"), start => start.Environment[Plant] = "1");
        Assert.True(child.Exit == 1 && child.Failures.Any(l => l.StartsWith("FAIL planted/hangs", StringComparison.Ordinal)), $"the run ends with its law's failure: exit {child.Exit}, {string.Join(" | ", child.Lines)}");
        Assert.True(child.Lines.Contains("NOT REACHED: planted/screen") && child.Summary.StartsWith("1 of 3 laws hold, 1 failed", StringComparison.Ordinal)
            && Array.FindIndex(child.Lines, l => l.StartsWith("pass planted/later ", StringComparison.Ordinal))
                > Array.FindIndex(child.Lines, l => l.StartsWith("FAIL planted/hangs", StringComparison.Ordinal)), child.Summary);
        var started = int.Parse(child.Lines.Single(l => l.StartsWith("started ", StringComparison.Ordinal))[8..], System.Globalization.CultureInfo.InvariantCulture);
        for (var i = 0; Running(started); i++) {
            Assert.True(i < 100, $"the program the law started, {started}, ended with the run");
            Thread.Sleep(50);
        }
        static bool Running(int id) {
            try {
                using var p = Process.GetProcessById(id);
                return !p.HasExited && p.ProcessName.Contains("dotnet", StringComparison.OrdinalIgnoreCase);
            } catch (ArgumentException) {
                return false;
            }
        }
    }

    /// <summary>
    /// A law that opens a graphics device has the card to itself, as one that opens a window has the desktop: it is one turn, of the whole
    /// machine, taken where the device is opened. One that waits for it says so, and which run has it; and one whose time is measured, or
    /// that fails, says what else the machine did.
    /// </summary>
    [Law("runner/card-turns", Alone = true, Slow = true)]
    static void CardTurns() {
        string? told = null;
        using (Desktop.Turn()) {
            var other = new Thread(() => {
                try {
                    Gpu.Open(TimeSpan.FromMilliseconds(300)).Dispose();
                } catch (LawFailure e) {
                    told = e.Message;
                }
            });
            other.Start();
            other.Join();
        }
        if (told?.StartsWith("not run: no Vulkan device", StringComparison.Ordinal) == true) {
            throw new LawFailure(told);
        }
        Assert.True(told?.Contains("another run did not give up the desktop and the graphics card", StringComparison.Ordinal) == true, $"a device is not opened while another has the turn: {told ?? "it was opened"}");

        // Another run, as another checkout's would be: the runner as a program of its own.
        var runner = Path.ChangeExtension(typeof(RunnerLaws).Assembly.Location, OperatingSystem.IsWindows() ? ".exe" : null);
        var start = new ProcessStartInfo(runner, ChildRun.Only("planted/holds")) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.Environment[Plant] = "1";
        using var run = Process.Start(start)!;
        try {
            Assert.Equal("holding", run.StandardOutput.ReadLine(), "the other run has the turn");
            using var output = new StringWriter();
            Runner.Run([], [
                new("a/timed", () => { }, Slow: true), new("b/quick", () => { }), new("c/waits", () => Desktop.Turn(TimeSpan.FromSeconds(3)).Dispose(), Alone: true), new("d/fails", () => throw new LawFailure("its own reason")),
            ], output);
            var text = output.ToString();
            string Line(string start) => text.Split(Environment.NewLine).SingleOrDefault(l => l.StartsWith(start, StringComparison.Ordinal)) ?? throw new LawFailure($"a line '{start}' in\n{text}");
            var who = $"has the machine's turn in planted/holds, process {run.Id} of {Paths.Root}";
            Assert.True(Line("waiting: c/waits, 2 s for the desktop and the graphics card").Contains(who, StringComparison.Ordinal), text);
            Assert.True(Line("c/waits (").Contains("not run: in 3 seconds another run did not give up the desktop and the graphics card", StringComparison.Ordinal) && Line("c/waits (").Contains(who, StringComparison.Ordinal), text);
            foreach (var line in new[] { Line("pass a/timed"), Line("FAIL d/fails") }) {
                // A third checkout's run may be named before this one.
                Assert.True(line.Contains("; the machine: others used ", StringComparison.Ordinal) && line.Contains("and other laws ran: ", StringComparison.Ordinal) && line.Contains(who, StringComparison.Ordinal), text);
            }
            Assert.True(!Line("pass b/quick").Contains("the machine", StringComparison.Ordinal), text);
        } finally {
            run.StandardInput.Close();
            Assert.True(run.WaitForExit(20_000), "the other run ends");
        }
        Assert.Equal(2.5, Circumstances.Others(new(100, 10), new(112, 12), 4), "twelve seconds of processors in four, two of them ours");
    }

    const string Plant = "PUCK_LAWS_PLANT";

    /// <summary>Laws only a child of runner/hang-ends has.</summary>
    [LawSource]
    static IEnumerable<Law> Planted() {
        if (Environment.GetEnvironmentVariable(Plant) != "1") {
            yield break;
        }
        yield return new("planted/waits", () => Thread.Sleep(Timeout.Infinite));
        yield return new("planted/later", () => { }, Alone: true, Within: 1);
        yield return new("planted/screen", () => Desktop.Turn(TimeSpan.FromSeconds(1)).Dispose(), Alone: true, Within: 1);
        yield return new("planted/holds", () => {
            using var turn = Desktop.Turn();
            Console.WriteLine("holding");
            Console.In.ReadToEnd();
        }, Alone: true);
        yield return new("planted/hangs", () => {
            using var turn = Desktop.Turn();
            using var p = Process.Start(new ProcessStartInfo("dotnet", [typeof(RunnerLaws).Assembly.Location, .. ChildRun.Only("planted/waits")]) { UseShellExecute = false })!;
            Console.WriteLine($"started {p.Id}");
            p.WaitForExit();
        }, Alone: true, Within: 1);
    }

    [Law("runner/fast")]
    static void Fast() {
        Check(["--fast", "costly/", "spirv/", "elf/"], 0, "skip costly/check (slow)", "pass spirv/emit",
            "1 of 3 laws hold, 0 failed, 1 not run, 1 skipped");
        Check(["costly/", "spirv/"], 1, "FAIL costly/check", "expensive failure", "1 of 2 laws hold, 1 failed");
        Check(["--fast", "costly/"], 1, "skip costly/check (slow)", "1 skipped", "no law left");
        Check(["--fast", "--require", "costly/", "costly/", "spirv/"], 1, "FAIL costly/check");
    }

    [Law("runner/required-prefix")]
    static void Require() {
        Check(["elf/"], 0, "not run: Linux only", "0 of 1 laws hold, 0 failed, 1 not run");
        Check(["elf/", "gpu/", "--require", "gpu/"], 1, "FAIL gpu/draw", "0 of 2 laws hold, 1 failed, 1 not run");
        Check(["--require", "elf/", "--require", "gpu/", "elf/", "gpu/"], 1, "2 failed, 0 not run");
        Check(["--require", "gpu/", "spirv/"], 1, "gpu/");
        Check(["--require"], 1, "prefix");
        Check(["--require", "--list"], 1, "prefix");
        Check(["--requre", "gpu/"], 1, "--requre");
        Check(["bad/"], 1, "FAIL bad/check", "FAIL bad/error", "2 failed, 0 not run");
        Check(["--first-failure", "bad/check", "costly/"], 1, "0 of 2 laws hold, 1 failed", "1 not reached", "NOT REACHED: costly/check");
    }
}
