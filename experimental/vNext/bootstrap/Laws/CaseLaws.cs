using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// front/cases: each program under cases/ and each page says and does what it should, as <c>puckc check --each</c> tells (<see cref="Cases"/>).
/// </summary>
static class CaseLaws {
    public static void Hold() {
        var (files, told) = Cases.Each([.. new[] { "cases", "spec", "design", "README.md" }.Select(p => Path.Combine(Paths.Root, p))]);
        var wrong = files.Select((f, i) => (File: Path.GetRelativePath(Paths.Root, f), Told: told[i])).Where(p => p.Told.Count > 0).ToList();
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {files.Count} cases say or do otherwise:\n{string.Join('\n', wrong.Select(w => $"{w.File}:\n  {string.Join("\n  ", w.Told).ReplaceLineEndings("\n  ")}"))}");
        Console.WriteLine($"front/cases: {files.Count} programs and pages say and do what they should");
    }
}
