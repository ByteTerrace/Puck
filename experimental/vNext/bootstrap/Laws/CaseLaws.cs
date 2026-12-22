using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// front/cases: each program under cases/ says and does what it should, as <c>puckc check --each cases</c> tells
/// (<see cref="Cases"/>). Then cases that say what is not so, one for each thing that a case can say, must each be told.
/// </summary>
static class CaseLaws {
    /// <summary>Each says one thing that the check does not say of it: what the reader of cases has to notice.</summary>
    static readonly (string What, string Text, string Told)[] Untrue = [
        ("another code", "module A\nfn f() -> u32 {\n  return 1 - 2 // says R015\n}\n", "says R015, and the check says nothing"),
        ("a code where the check says none", "module A\n// says R001\nfn f(a: u32 in 0..10, b: u32 in 0..10) -> u32 { return a + b }\n", "says R001, and the check says nothing"),
        ("nothing of a refusal", "module A\nfn f(a: u32, b: u32) -> u32 {\n  return a - b // says R001\n}\nfn g() -> u32 { return 1 - 2 }\n", "the check says what the case does not say"),
        ("another line", "module A\nfn f(a: u32, b: u32) -> u32 {\n  // says R001\n\n  return a - b\n}\n", "says R001, and the check says nothing"),
        ("another trust", "module A\nfn f(a: u32, b: u32) -> u32 {\n  return a - b // says R001 fix\n}\n", "is trusted as `fix`"),
        ("a text that the message lacks", "module A\nfn f(a: u32, b: u32) -> u32 {\n  return a - b // says R001 \"never said\"\n}\n", "holds \"never said\""),
        ("edits that mend, where they do not", "// edits mend it\nmodule A\nfn fourth(x: fixed64) -> i256 {\n  // says R007 placeholder\n  let p: i256 = floor(x * x * x * x)\n  return p\n}\n", "its edits leave"),
        ("an example that holds, where it fails", "module A\nfn f(a: u32) -> u32 { return a }\nexample { f(a = 1) == 2 }\n", "X004"),
        ("a comment that cannot be read", "module A\nfn f(a: u32, b: u32) -> u32 {\n  return a - b // says R001, \"a text without a code\"\n}\n", "expects a code"),
    ];

    public static void Hold() {
        var (files, told) = Cases.Each([.. new[] { "cases", "spec", "design", "README.md" }.Select(p => Path.Combine(Paths.Root, p))]);
        var wrong = files.Select((f, i) => (File: Path.GetRelativePath(Paths.Root, f), Told: told[i])).Where(p => p.Told.Count > 0).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {files.Count} cases say or do otherwise:\n{string.Join('\n', wrong.Select(w => $"{w.File}:\n  {string.Join("\n  ", w.Told).ReplaceLineEndings("\n  ")}"))}");
        foreach (var (what, text, why) in Untrue) {
            var said = Cases.Check([new Source("untrue.puck", text)], new Session());
            Assert.True(said.Any(t => t.Contains(why, StringComparison.Ordinal)), $"a case that says {what} is not told so ({why}):\n{text}\n{string.Join('\n', said)}");
        }
        // A page whose part of a program is cut, as the rename cut one, and one whose whole program is refused.
        foreach (var (what, page) in new[] { ("a part that reads as nothing", "A line:\n\n```puck\nstate { Queues.Queue(s.Queue(Order) }\n```\n"), ("a whole program that is refused", "```puck\nmodule A\nfn f() -> u32 { return 1 - 2 }\n```\n") }) {
            Assert.True(Cases.Page("untrue.md", page).Count > 0, $"a page with {what} passes:\n{page}");
        }
        Console.WriteLine($"front/cases: {files.Count} programs and pages say and do what they should; {Untrue.Length} cases that say what is not so and 2 such pages are told");
    }
}
