using Puck.Testing;
using Puck.Transpiler.Lowering;
using Xunit;

namespace Puck.World.Transpiler.Tests;

// A document costs what it means: a let is evaluated once per compile however many declarations, template expansions
// and importing documents read it, whether a reader takes its value or folds its expression in a place of a kind (a
// table of Int cells, here, which closes each element a let is written as). Each probe below is called once per element
// of the let that calls it, and nowhere else. The profile is process-wide, so these compiles run apart from every other.
[Collection(name: nameof(LetEvaluationCountCollection))]
public sealed class LetEvaluationCountLawTests {
    private const string Lets = """
        function wetProbe(c) = sum(range(0, 8), i => i * c)
        function landProbe(c) = sum(range(0, 8), i => i + c)
        let cells = 12
        let wet = map(range(0, cells), c => (wetProbe(c) > 100) ? 1 : 0)
        let land = map(range(0, cells), c => landProbe(c) * 0.5)
        let heights = map(range(0, cells), c => (wet[c] == 1) ? 7 : round(land[c] * 2))
        let blocks = map(range(0, cells), c => ((wet[c] == 1) or (land[c] > 40)) ? 1 : 0)
        template rows(prefix) {
          state {
            world {
              table $"{prefix}Height" capacity(cells) = heights
              table $"{prefix}Block" capacity(cells) = blocks
              table $"{prefix}Wet" capacity(cells) = wet
            }
          }
        }
        """;

    [Fact]
    public void ALetReadByManyLetsAndTemplateExpansionsIsEvaluatedOnce() {
        var calls = ProbeCalls(compile: static session => session.Compile(source: Lets + "\nrows(\"a\")\nrows(\"b\")\nrows(\"c\")\n", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(expected: 12, actual: calls["wetProbe"]);
        Assert.Equal(expected: 12, actual: calls["landProbe"]);
    }

    [Fact]
    public void AnImportedModulesLetReadFromItsImporterIsEvaluatedOnce() {
        using var directory = new TemporaryDirectory(prefix: "puck-let-count-");
        _ = directory.WriteText(name: "lets.puck", text: Lets);
        var root = directory.WriteText(name: "root.puck", text: "import \"lets\"\nrows(\"a\")\nrows(\"b\")\nstate { world { table extra capacity(cells) = heights } }\n");
        var calls = ProbeCalls(compile: session => session.CompileFile(path: root, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(expected: 12, actual: calls["wetProbe"]);
        Assert.Equal(expected: 12, actual: calls["landProbe"]);
    }

    private static Dictionary<string, long> ProbeCalls(Func<WorldCompileSession, WorldCompilation> compile) {
        var profile = new DocumentEvaluationProfile();

        DocumentEvaluationProfile.Active = profile;
        try {
            var compilation = compile(arg: new WorldCompileSession());

            Assert.False(condition: compilation.Diagnostics.HasErrors, userMessage: compilation.Diagnostics.FormatReport(""));
        } finally {
            DocumentEvaluationProfile.Active = null;
        }
        return profile.Entries.GroupBy(keySelector: static entry => entry.Name).ToDictionary(elementSelector: static group => group.Sum(selector: static entry => entry.Calls), keySelector: static group => group.Key);
    }
}

[CollectionDefinition(name: nameof(LetEvaluationCountCollection), DisableParallelization = true)]
public sealed class LetEvaluationCountCollection;
