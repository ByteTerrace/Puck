using Puck.Compiler;

namespace Puck.Laws;

/// <summary>front/cases: programs that use several parts of the language together, as an author would, check and hold what their examples say.</summary>
static class CaseLaws {
    public static void Hold() {
        var folder = Path.Combine(Paths.Root, "cases");
        var standard = Path.Combine(Paths.Root, "src", "std");
        foreach (var file in Directory.EnumerateFiles(folder, "*.puck").Order(StringComparer.Ordinal)) {
            var made = new Session().Compile([.. Files.Find([file]).Select(f => Files.Read(f.StartsWith(standard, StringComparison.Ordinal) ? standard : folder, f))], false);
            Assert.True(made.Said.Count == 0, string.Join('\n', made.Said));
            Assert.True(new Trials().Try(made) is not [var first, ..], $"{file}: {string.Join('\n', new Trials().Try(made))}");
        }
    }
}
