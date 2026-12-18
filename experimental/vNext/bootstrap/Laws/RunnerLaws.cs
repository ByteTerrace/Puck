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
