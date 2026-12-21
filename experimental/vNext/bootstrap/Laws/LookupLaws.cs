using Puck.Compiler;

namespace Puck.Laws;

/// <summary>front/lookups: a loop over a table that leaves at the row of a text starts there, found in a table of slots, and says what the loop said.</summary>
static class LookupLaws {
    public static void Hold() {
        var file = Path.Combine(Paths.Root, "cases", "words.puck");
        Compiled Made() => new Session().Compile([Files.Read(Path.Combine(Paths.Root, "cases"), file)], false);
        var made = Made();
        Assert.True(made.Said.Count == 0, string.Join('\n', made.Said));
        Assert.True(made.Modules["Lookups"].Pir!.Tables.Any(t => t.Name.Contains("slots", StringComparison.Ordinal)), "the loop of `find` has no table of slots");
        Assert.True(new Trials().Try(made) is [], string.Join('\n', new Trials().Try(made)));
        foreach (var plant in new[] { Plants.RowPast, Plants.LaterRow }) {
            Plants.Now = plant;
            try {
                Assert.True(new Trials().Try(Made()) is [_, ..], $"{plant}: the examples of words.puck pass");
            } finally {
                Plants.Now = null;
            }
        }
    }
}
