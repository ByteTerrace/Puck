using Puck.Compiler;

namespace Puck.Laws;

/// <summary>front/given: cases/given.puck, whose constants take tables and blocks, holds; a missing answer that equals every value does not.</summary>
static class GivenLaws {
    public static void Hold() {
        var file = Path.Combine(Paths.Root, "cases", "given.puck");
        var standard = Path.Combine(Paths.Root, "src", "std");
        Compiled Made() => new Session().Compile([.. Files.Find([file, standard]).Select(f => Files.Read(f.StartsWith(standard, StringComparison.Ordinal) ? standard : Path.GetDirectoryName(file)!, f))], false);
        var made = Made();
        Assert.True(made.Said.Count == 0, string.Join('\n', made.Said));
        Assert.True(new Trials().Try(made) is [], string.Join('\n', new Trials().Try(made)));
        Plants.Now = Plants.NoneEqual;
        try {
            Assert.True(new Trials().Try(Made()) is [_, ..], "none equal: the examples of given.puck pass");
        } finally {
            Plants.Now = null;
        }
    }
}
