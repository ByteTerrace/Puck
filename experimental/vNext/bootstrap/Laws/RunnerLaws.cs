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
        Check(["draw", "spirv/"], 0, "not run: no Vulkan device", "pass spirv/emit", "1 of 2 laws hold, 0 failed, 1 not run");
        Check(["--list", "gpu/", "spirv/"], 0, "gpu/draw" + Environment.NewLine + "spirv/emit");
        Check(["--law", "gpu/dra"], 1, "none is");
        Check(["--law", "spirv/emit"], 0, "1 of 1 laws hold");
        Check(["absent"], 1, "no law matches");
    }

    [Law("runner/card-turns", Alone = true)]
    static void CardTurns() {
        using var turn = Desktop.Turn();
        using var nested = Desktop.Turn();
        var other = Task.Factory.StartNew(() => {
            try { Gpu.Open(TimeSpan.FromMilliseconds(150)).Dispose(); }
            catch (LawFailure e) when (e.Message.Contains("another run did not give up", StringComparison.Ordinal)) { return; }
            throw new LawFailure("a device opened on another thread during a desktop turn");
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        other.GetAwaiter().GetResult();
    }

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
            Refuses("MappedModules.Call", () => mapped.Call("Sums", "sum", 3, 4, 5));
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
                using var wait = Watch.Waiting();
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

    [Law("runner/hang-ends", Alone = true)]
    static void HangEnds() {
        var child = ChildRun.Of(ChildRun.Only("planted/hangs", "planted/later", "planted/screen"), start => start.Environment[Plant] = "1");
        Assert.True(child.Exit == 1 && child.Failures.Any(l => l.StartsWith("FAIL planted/hangs", StringComparison.Ordinal)), $"the run ends with its law's failure: exit {child.Exit}, {string.Join(" | ", child.Lines)}");
        Assert.True(child.Lines.Contains("NOT REACHED: planted/screen") && child.Summary.StartsWith("1 of 3 laws hold, 1 failed", StringComparison.Ordinal)
            && Array.FindIndex(child.Lines, l => l.StartsWith("pass planted/later ", StringComparison.Ordinal))
                > Array.FindIndex(child.Lines, l => l.StartsWith("FAIL planted/hangs", StringComparison.Ordinal)), child.Summary);
        var started = int.Parse(child.Lines.Single(l => l.StartsWith("started ", StringComparison.Ordinal))[8..], System.Globalization.CultureInfo.InvariantCulture);
        try {
            using var p = Process.GetProcessById(started);
            Assert.True(p.WaitForExit(5000), "the program the law started ended with the run");
        } catch (ArgumentException) { } // already gone
    }

    const string Plant = "PUCK_LAWS_PLANT";

    /// <summary>Laws only a child of runner/hang-ends has.</summary>
    [LawSource]
    static IEnumerable<Law> Planted() {
        if (Environment.GetEnvironmentVariable(Plant) != "1") yield break;
        yield return new("planted/waits", () => Thread.Sleep(Timeout.Infinite));
        yield return new("planted/later", () => { }, Alone: true, Within: 1);
        yield return new("planted/screen", () => Desktop.Turn(TimeSpan.FromSeconds(1)).Dispose(), Alone: true, Within: 1);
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
        Check(["--requre", "gpu/"], 1, "--requre");
        Check(["bad/"], 1, "FAIL bad/check", "FAIL bad/error", "2 failed, 0 not run");
        Check(["--first-failure", "bad/check", "costly/"], 1, "0 of 2 laws hold, 1 failed", "1 not reached", "NOT REACHED: costly/check");
    }
}
