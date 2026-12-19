namespace Puck.Laws;

static class RunnerLaws {
    static void Check(string[] args, int exit, params string[] expected) {
        Law[] laws = [
            new("elf/host", () => throw new LawFailure("not run: Linux only")),
            new("gpu/draw", () => throw new LawFailure("not run: no Vulkan device")),
            new("spirv/emit", () => { }),
            new("costly/check", () => throw new LawFailure("expensive failure"), Slow: true),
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

    /// <summary>
    /// Each law's memory is its own: one that takes too much for a moment, one that leaks, and the one that takes what all keep past its
    /// bound fail by name, though each passed on its own terms, and the laws after it are not blamed. One that names a larger bound has it.
    /// </summary>
    [Law("runner/peak-bound", Most = 144)]
    static void PeakBound() {
        const long MiB = 1L << 20;
        var (held, peak) = (10 * MiB, 10 * MiB);
        void Takes(long more) {
            held += more * MiB;
            Thread.Sleep(100);  // longer than any system's sleep of a millisecond, so a sample falls inside
            held -= more * MiB;
        }
        Law[] laws = [
            new("a/small", () => Takes(60)), new("b/greedy", () => Takes(90)), new("c/after", () => { }), new("d/named", () => Takes(200), Most: 208), new("e/after", () => Takes(60)),
            new("f/leaks", () => held += 30 * MiB), new("g/after", () => { }), new("h/driver", () => held += 30 * MiB, Keeps: 64),
            // Over before a sample falls inside, and the highest the process has been.
            new("i/spike", () => peak = held + (100 * MiB)),
            .. Enumerable.Range(1, 5).Select(n => new Law($"j/drip-{n}", () => held += 20 * MiB)), new("k/wrong", () => { held += 30 * MiB; throw new LawFailure("its own reason"); }),
        ];
        using var output = new StringWriter();
        Assert.Equal(1, Runner.Run([], laws, output, new Meter(() => held, () => peak, () => { })), "the run fails");
        var text = output.ToString();
        string Line(string name) => text.Split(Environment.NewLine).Single(l => l.Contains($" {name} (", StringComparison.Ordinal));
        foreach (var name in new[] { "a/small", "c/after", "d/named", "e/after", "g/after", "h/driver", "j/drip-1", "j/drip-2", "j/drip-3" }) {
            Assert.True(Line(name).StartsWith("pass ", StringComparison.Ordinal), text);
        }
        foreach (var (name, why) in new[] {
            ("b/greedy", "it took 90 MiB above the 10 it began with, and its bound is 80"), ("f/leaks", "it leaks: 30 MiB stay held after it, and its bound is 24"),
            ("i/spike", "it took 100 MiB above the 70 it began with"), ("j/drip-4", "the laws so far keep 140 MiB between them, 20 of it since this one, and the bound is 128"), ("k/wrong", "its own reason"),
        }) {
            Assert.True(Line(name).StartsWith($"FAIL {name}", StringComparison.Ordinal) && Line(name).Contains(why, StringComparison.Ordinal), $"{name}: {why} in\n{text}");
        }
        Assert.True(text.Contains("the largest law took 200 of 208 (d/named)", StringComparison.Ordinal), text);

        // The same of this process: memory that is really taken, and a static that really keeps it.
        using var real = new StringWriter();
        Law[] own = [
            new("real/takes", () => { var b = new byte[90 << 20]; b.AsSpan().Fill(1); Thread.Sleep(100); GC.KeepAlive(b); }), new("real/after", () => { }),
            new("real/leaks", () => (leaked = new byte[30 << 20]).AsSpan().Fill(1)), new("real/last", () => { }),
        ];
        var code = Runner.Run([], own, real);
        leaked = null;
        text = real.ToString();
        Assert.True(code == 1 && Line("real/takes").StartsWith("FAIL", StringComparison.Ordinal) && Line("real/leaks").Contains("it leaks: 3", StringComparison.Ordinal), text);
        Assert.True(Line("real/after").StartsWith("pass", StringComparison.Ordinal) && Line("real/last").StartsWith("pass", StringComparison.Ordinal), text);
        Assert.True(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes <= 512L << 20, "the collector is told the heap's limit");
    }

    static byte[]? leaked;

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
    }
}
