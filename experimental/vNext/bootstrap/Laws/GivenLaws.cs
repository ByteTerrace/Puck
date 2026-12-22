using Puck.Compiler;

namespace Puck.Laws;

/// <summary>front/given: cases/given.puck, whose constants take tables and blocks and are blocks, holds; a missing answer that equals every value does not, nor a block given the first number of its formula each time.</summary>
static class GivenLaws {
    public static void Hold() {
        var file = Path.Combine(Paths.Root, "cases", "given.puck");
        var standard = Path.Combine(Paths.Root, "src", "std");
        Compiled Made() => new Session().Compile([.. Files.Find([file, standard]).Select(f => Files.Read(f.StartsWith(standard, StringComparison.Ordinal) ? standard : Path.GetDirectoryName(file)!, f))], false);
        var made = Made();
        Assert.True(made.Said.Count == 0, string.Join('\n', made.Said));
        Assert.True(new Trials().Try(made) is [], string.Join('\n', new Trials().Try(made)));
        foreach (var plant in new[] { Plants.NoneEqual, Plants.FirstTurn }) {
            Plants.Now = plant;
            try {
                Assert.True(new Trials().Try(Made()) is [_, ..], $"{plant}: the examples of given.puck pass");
            } finally {
                Plants.Now = null;
            }
        }
    }

    /// <summary>
    /// front/queries: cases/shore.puck, whose functions and ticks ask `count`, `sum`, `any`, `all`, `min` and `max` of loops, holds; a `where` that picks
    /// every step does not. cases/walks.puck, whose loops and queries go over the elements of arrays, views and a table, holds; a walk that leaves the
    /// first element out does not.
    /// </summary>
    public static void Queries() {
        var standard = Path.Combine(Paths.Root, "src", "std");
        foreach (var (name, plant) in new[] { ("shore.puck", Plants.WhereLost), ("walks.puck", Plants.WalkSkips), ("kinds.puck", Plants.ArmUnkept) }) {
            var file = Path.Combine(Paths.Root, "cases", name);
            Compiled Made() => new Session().Compile([.. Files.Find([file, standard]).Select(f => Files.Read(f.StartsWith(standard, StringComparison.Ordinal) ? standard : Path.GetDirectoryName(file)!, f))], false);
            var made = Made();
            Assert.True(made.Said.Count == 0, string.Join('\n', made.Said));
            Assert.True(new Trials().Try(made) is [], string.Join('\n', new Trials().Try(made)));
            Plants.Now = plant;
            try {
                Assert.True(new Trials().Try(Made()) is [_, ..], $"{plant}: the examples of {name} pass");
            } finally {
                Plants.Now = null;
            }
        }
    }
}
