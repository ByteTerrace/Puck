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
    /// A law that takes the runner past its memory bound fails by name, though it passed on its own terms; the laws after it
    /// are not blamed for it. The bound itself is real: this process is inside it now.
    /// </summary>
    [Law("runner/peak-bound")]
    static void PeakBound() {
        var peak = 10L << 20;
        Law[] laws = [new("a/small", () => { }), new("b/greedy", () => peak = Runner.PeakBound + (1L << 20)), new("c/after", () => { })];
        using var output = new StringWriter();
        Assert.Equal(1, Runner.Run([], laws, output, () => peak), "the run fails");
        var text = output.ToString();
        Assert.True(text.Contains("FAIL b/greedy", StringComparison.Ordinal) && text.Contains("from 10 to 385 MiB, and the bound is 384", StringComparison.Ordinal), text);
        Assert.True(text.Contains("pass a/small", StringComparison.Ordinal) && text.Contains("pass c/after", StringComparison.Ordinal) && text.Contains("2 of 3 laws hold, 1 failed", StringComparison.Ordinal), text);
        Assert.True(Runner.Peak() is > 0 and <= Runner.PeakBound, $"this runner's own peak, {Runner.Peak() >> 20} MiB, is inside its bound");
        Assert.True(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes <= 512L << 20, "the collector is told the heap's limit");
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
    }
}
