using Puck.Compiler;

namespace Puck.Laws;

/// <summary>front/until: cases/until.puck, whose scripts a condition or a time ends while they wait, holds; an <c>until</c> that is not asked while its script waits inside does not.</summary>
static class UntilLaws {
    public static void Hold() {
        var file = Path.Combine(Paths.Root, "cases", "until.puck");
        var standard = Path.Combine(Paths.Root, "src", "std");
        Compiled Made() => new Session().Compile([.. Files.Find([file, standard]).Select(f => Files.Read(f.StartsWith(standard, StringComparison.Ordinal) ? standard : Path.GetDirectoryName(file)!, f))], false);
        var made = Made();
        Assert.True(made.Said.Count == 0, string.Join('\n', made.Said));
        Assert.True(new Trials().Try(made) is [], string.Join('\n', new Trials().Try(made)));
        Plants.Now = Plants.UntilUnasked;
        try {
            Assert.True(new Trials().Try(Made()) is [_, ..], $"{Plants.UntilUnasked}: the examples of until.puck pass");
        } finally {
            Plants.Now = null;
        }
    }
}
