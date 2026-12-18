using Puck.Cli.Analysis;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// THE LAW: an answer depends on the sources and nothing else. An analysis that has followed the tree through any edit (a
/// body, a signature, a file added, renamed or deleted, a project, a generator, a branch switch) gives the same lines, the
/// same verdict and the same named state as one that has never seen the tree before, whether or not the projects' facts
/// were kept. Every answer names the state it describes, and one that lacks a project never reads as whole.
/// </summary>
public sealed class CodeAnalysisLawTests {
    [Fact]
    public async Task ARefusedSolutionRunsNoGeneratorsAndKeepsNoProjectsToCompileAhead() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        Directory.Delete(scratch.PathOf(name: "src/Side/obj"), recursive: true);
        using var analysis = new CodeAnalysis(target: scratch.Target);
        var token = TestContext.Current.CancellationToken;
        var refused = await analysis.AnswerAsync(query: scratch.References("Made"), mayBuild: true, cancellationToken: token);

        Assert.Equal(expected: 2, actual: refused.ExitCode);
        Assert.Contains(expectedSubstring: "dotnet restore", actualString: refused.Messages[0]);
        var projects = 0;

        await analysis.WarmAsync(jobs: 1, cancellationToken: token, mayContinue: () => { projects++; return false; });
        var outputs = Directory.EnumerateFiles(path: CodeWorkspace.StoreOf(root: scratch.Root), searchPattern: "names", searchOption: SearchOption.AllDirectories).Count();

        Assert.Equal(actual: (projects, outputs), expected: (0, 0));
        var partial = await analysis.AnswerAsync(query: scratch.References("Made", partial: true), mayBuild: true, cancellationToken: token);

        Assert.Equal(expected: 0, actual: partial.ExitCode);
        Assert.NotEmpty(collection: partial.Output);
    }

    private static IEnumerable<CodeQuery> Questions(CodeScratchSolution scratch) {
        foreach (var name in new[] { "Counter", "Next", "Area", "Common", "One", "Made", "Added", "Renamed", "Peek", "Extra" }) { yield return scratch.References(name: name); }
        yield return scratch.References(name: "IShape", relation: ReferencesRelation.Impl);
        yield return scratch.References(name: "Counter", relation: ReferencesRelation.Derived);
        yield return scratch.References(name: "Peek", relation: ReferencesRelation.Override);
        yield return scratch.References(name: "Counter", project: "src/Lib/Lib.csproj");
        yield return scratch.Anatomy(every: false, "Use", "Counter");
        yield return scratch.Anatomy(every: true);
        yield return scratch.Declarations();
    }
    private static string Spell(CodeAnswer answer) => string.Join(separator: '\n', values: [
        $"exit {answer.ExitCode}, {answer.Coverage?.State}, {answer.Coverage?.Loaded} of {answer.Coverage?.Projects}, whole {answer.Coverage?.Whole}",
        .. answer.Output, "--", .. (answer.Document ?? []), "--", .. answer.Messages, "--", .. (answer.Coverage?.Gaps ?? []),
    ]);
    private static async Task<string[]> AskAsync(CodeScratchSolution scratch, CodeAnalysis analysis) {
        var answers = new List<string>();

        foreach (var question in Questions(scratch: scratch)) { answers.Add(item: Spell(answer: await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: question))); }
        return [.. answers];
    }
    private static async Task<CodeAnswer> AnswerAsync(CodeScratchSolution scratch, CodeQuery query) {
        using var analysis = new CodeAnalysis(target: scratch.Target);

        return await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: query);
    }

    [Fact]
    public async Task AGeneratorSeesTheCurrentGeneratedConstantsOfItsDependency() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        scratch.Write(name: "src/Lib/Lib.csproj", text: """
            <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
              <ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
            </ItemGroup></Project>
            """);
        scratch.Write(name: "src/Gen/StampGenerator.cs", text: """
            using Microsoft.CodeAnalysis;

            [Generator]
            public sealed class StampGenerator : IIncrementalGenerator {
                public void Initialize(IncrementalGeneratorInitializationContext context) =>
                    context.RegisterSourceOutput(context.CompilationProvider, static (output, compilation) => {
                        if (compilation.AssemblyName == "Lib") {
                            var value = ((IFieldSymbol)compilation.GetTypeByMetadataName("Lib.Counter").GetMembers("Zero")[0]).ConstantValue;
                            output.AddSource("Key.g.cs", "public static class Key { public const int Value = " + value + "; }");
                        } else {
                            var key = (IFieldSymbol)compilation.GetTypeByMetadataName("Key").GetMembers("Value")[0];
                            output.AddSource("Read.g.cs", "public class Read" + key.ConstantValue + " { }");
                        }
                    });
            }
            """);
        await scratch.RestoreAsync();
        using var analysis = new CodeAnalysis(target: scratch.Target);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(actual: (await analysis.AnswerAsync(cancellationToken: token, mayBuild: true, query: scratch.References(name: "Read0"))).ExitCode, expected: 0);
        scratch.Replace(from: "Zero = 0", name: "src/Lib/Counter.cs", to: "Zero = 1");
        var query = scratch.References(name: "Read1");
        var warm = await analysis.AnswerAsync(cancellationToken: token, mayBuild: true, query: query);

        scratch.Forget();
        var cold = await AnswerAsync(query: query, scratch: scratch);

        Assert.Equal(actual: cold.ExitCode, expected: 0);
        Assert.Equal(actual: Spell(answer: warm), expected: Spell(answer: cold));
    }
    [Fact]
    public async Task UnicodeIdentifiersSurviveEveryCandidateFilter() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        File.WriteAllText(path: scratch.PathOf(name: "src/Lib/Escaped.cs"), contents: """public class \U00000045scaped { }""", encoding: System.Text.Encoding.Unicode);
        scratch.Write(name: "src/App/Caller.cs", text: "public class Caller { public void Call() { _ = new Es\u200Dcaped(); } }");
        using var analysis = new CodeAnalysis(target: scratch.Target);
        var token = TestContext.Current.CancellationToken;
        var declared = scratch.Declarations();
        var declaration = await analysis.AnswerAsync(cancellationToken: token, mayBuild: true, query: declared with { Declarations = declared.Declarations! with { Name = "Escaped" } });
        var anatomy = await analysis.AnswerAsync(cancellationToken: token, mayBuild: true, query: scratch.Anatomy(every: false, "Escaped"));
        var references = await analysis.AnswerAsync(cancellationToken: token, mayBuild: true, query: scratch.References(name: "Escaped"));

        _ = Assert.Single(collection: declaration.Output);
        Assert.Contains(collection: anatomy.Output, filter: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "used by 1 types"));
        Assert.Contains(collection: references.Output, filter: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "src/App/Caller.cs"));
    }
    [Fact]
    public async Task RapidSameLengthEditAndScopedThenWholeQueriesMatchCold() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var followed = new CodeAnalysis(target: scratch.Target);
        var token = TestContext.Current.CancellationToken;

        // First answer within a single project, then widen to the whole solution on the same tree state.
        var scoped = await followed.AnswerAsync(cancellationToken: token, mayBuild: true, query: scratch.References(name: "One", project: "src/Side/Side.csproj"));
        var whole = await followed.AnswerAsync(cancellationToken: token, mayBuild: true, query: scratch.References(name: "Made"));

        Assert.Equal(actual: Spell(answer: scoped), expected: Spell(answer: await AnswerAsync(query: scratch.References(name: "One", project: "src/Side/Side.csproj"), scratch: scratch)));
        Assert.Equal(actual: Spell(answer: whole), expected: Spell(answer: await AnswerAsync(query: scratch.References(name: "Made"), scratch: scratch)));

        // Rapid same-length edits inside the racy-clean window must still be seen on every question.
        var declQuery = scratch.Declarations();
        var declBefore = await followed.AnswerAsync(cancellationToken: token, mayBuild: true, query: declQuery);

        scratch.Replace(from: "public sealed class Use", name: "src/App/Use.cs", to: "public sealed class Uze");
        var declAfter = await followed.AnswerAsync(cancellationToken: token, mayBuild: true, query: declQuery);
        var refAfter = await followed.AnswerAsync(cancellationToken: token, mayBuild: true, query: scratch.References(name: "Uze"));

        Assert.NotEqual(actual: declBefore.Coverage!.State, expected: declAfter.Coverage!.State);
        Assert.Equal(actual: Spell(answer: declAfter), expected: Spell(answer: await AnswerAsync(query: declQuery, scratch: scratch)));
        Assert.Equal(actual: Spell(answer: refAfter), expected: Spell(answer: await AnswerAsync(query: scratch.References(name: "Uze"), scratch: scratch)));
    }
    [Fact]
    public async Task TargetTypedConstructionsAndBaseCallsThroughCarriersMatchCold() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        scratch.Replace(from: "<ImplicitUsings>disable", name: "Directory.Build.props", to: "<LangVersion>latest</LangVersion><ImplicitUsings>disable");
        scratch.Write(name: "src/Lib/Payload.cs", text: """
            using System.Collections.Generic;

            namespace Lib;

            public class Payload {
                public int Value;
                public Payload(int value) => Value = value;
            }
            public sealed class Carrier {
                public Payload? Held;
                public List<Payload> Items { get; } = new();
                public void Take(Payload item) { }
            }
            """);
        scratch.Write(name: "src/App/Derived.cs", text: """
            namespace App;

            public sealed partial class Derived : Lib.Payload { }
            """);
        scratch.Write(name: "src/App/Derived.Part2.cs", text: """
            namespace App;

            public sealed partial class Derived {
                public Derived(int v) : base(v) { }
            }
            """);
        scratch.Write(name: "src/App/TargetTypedUser.cs", text: """
            namespace App;

            public sealed class TargetTypedUser {
                public void Run(Lib.Carrier carrier) {
                    carrier.Held = new(1);
                    carrier.Take(new(2));
                    carrier.Items.Add(new(3));
                }
            }
            """);
        using var followed = new CodeAnalysis(target: scratch.Target);
        var query = scratch.References(name: "Payload");
        var warm = await followed.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: query);
        var cold = await AnswerAsync(query: query, scratch: scratch);

        Assert.Equal(actual: Spell(answer: warm), expected: Spell(answer: cold));
        Assert.Contains(collection: warm.Output, filter: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "src/App/Derived.Part2.cs"));
        Assert.Equal(actual: warm.Output.Count(predicate: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "src/App/TargetTypedUser.cs")), expected: 3);
    }
    [Fact]
    public async Task CommittingTheSameBytesUpdatesEvenACachedAnswersCommit() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var analysis = new CodeAnalysis(target: scratch.Target);
        var question = scratch.References(name: "Counter");
        var before = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: question);

        _ = scratch.Git("commit", "--allow-empty", "-m", "same sources");
        foreach (var query in new[] { question, scratch.References(name: "Next"), scratch.Declarations() }) {
            var after = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: query);

            Assert.NotEqual(actual: after.Coverage!.Commit, expected: before.Coverage!.Commit);
            Assert.Equal(actual: after.Coverage.Commit, expected: scratch.Git("rev-parse", "HEAD").Trim());
        }
    }
    [Fact]
    public async Task AnAnalysisThatFollowedEveryEditAnswersAsOneThatNeverSawTheTree() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var followed = new CodeAnalysis(target: scratch.Target);
        (string Name, Func<Task> Edit)[] edits = [
            ("the first state", static () => Task.CompletedTask),
            ("a body", () => { scratch.Replace(from: "++m_value", name: "src/Lib/Counter.cs", to: "(m_value += 1)"); return Task.CompletedTask; }),
            ("a signature", () => { scratch.Replace(from: "public int Next()", name: "src/Lib/Counter.cs", to: "public long Extra() => 0;\n    public int Next()"); return Task.CompletedTask; }),
            ("a private member", () => { scratch.Replace(from: "private int m_value;", name: "src/Lib/Counter.cs", to: "private int m_value;\n    private static int Hidden() => Zero;"); return Task.CompletedTask; }),
            ("a file added", () => { scratch.Write(name: "src/App/Added.cs", text: "public sealed class Added : Lib.Counter { public override int Peek() => Next(); }\n"); return Task.CompletedTask; }),
            ("a file added where another project's wildcard reaches", () => { scratch.Write(name: "src/Lib/Shared/Extra.cs", text: "namespace Lib.Shared;\npublic static class Extra { public static int Of() => Common.One(); }\n"); return Task.CompletedTask; }),
            ("a file renamed", () => { File.Move(destFileName: scratch.PathOf(name: "src/App/Renamed.cs"), sourceFileName: scratch.PathOf(name: "src/App/Added.cs")); return Task.CompletedTask; }),
            ("a type renamed", () => { scratch.Replace(from: "class Added", name: "src/App/Renamed.cs", to: "class Renamed"); return Task.CompletedTask; }),
            ("a generator", () => { scratch.Replace(from: "Lib.Counter.Zero", name: "src/Gen/StampGenerator.cs", to: "(Lib.Counter.Zero + new Lib.Counter().Next())"); return Task.CompletedTask; }),
            ("a project", () => { scratch.Write(name: "src/Lib/Lib.csproj", text: """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Remove="Shared/Extra.cs" /></ItemGroup></Project>"""); return Task.CompletedTask; }),
            ("a branch switched", () => { _ = scratch.Git("switch", "--quiet", "--create", "edited"); _ = scratch.Commit(message: "edited"); _ = scratch.Git("switch", "--quiet", "main"); return Task.CompletedTask; }),
            ("a branch switched back", () => { _ = scratch.Git("switch", "--quiet", "edited"); return Task.CompletedTask; }),
            ("a file deleted", () => { scratch.Delete(name: "src/App/Renamed.cs"); return Task.CompletedTask; }),
            ("shared properties", () => { scratch.Replace(from: "<ImplicitUsings>disable", name: "Directory.Build.props", to: "<DefineConstants>EXTRA</DefineConstants><ImplicitUsings>disable"); scratch.Write(name: "src/App/Extra.cs", text: "#if EXTRA\npublic sealed class Extra { public Lib.Counter Made = new(); }\n#endif\n"); return Task.CompletedTask; }),
        ];
        var states = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var (name, edit) in edits) {
            await edit();
            // What an analysis let go of, and what it compiled before it was asked, changes nothing it says.
            switch (states.Count % 4) {
                case 2: followed.Release(); break;
                case 3: await followed.WarmAsync(cancellationToken: TestContext.Current.CancellationToken, jobs: 2); break;
                default: break;
            }
            var warm = await AskAsync(analysis: followed, scratch: scratch);

            if ((states.Count % 4) == 1) {
                followed.Release();
                Assert.Equal(actual: await AskAsync(analysis: followed, scratch: scratch), expected: warm);
            }

            using (var kept = new CodeAnalysis(target: scratch.Target)) { Assert.True(condition: warm.SequenceEqual(second: await AskAsync(analysis: kept, scratch: scratch)), userMessage: $"after {name}, kept facts"); }
            scratch.Forget();
            using (var cold = new CodeAnalysis(target: scratch.Target)) {
                foreach (var (left, right) in warm.Zip(second: await AskAsync(analysis: cold, scratch: scratch))) { Assert.True(condition: (left == right), userMessage: $"after {name}, warm:\n{left}\n\ncold:\n{right}"); }
            }
            Assert.StartsWith(actualString: warm[0], expectedStartString: "exit 0, ");
            Assert.Contains(actualString: warm[0], expectedSubstring: "4 of 4, whole True");
            _ = states.Add(item: warm[0].Split(separator: ',')[1]);
        }
        // Each edit made another state, except the two switches, which went back to the first and to the last before them.
        Assert.Equal(actual: states.Count, expected: (edits.Length - 2));
    }
    [Fact]
    public async Task AGeneratorIsCompiledFromTheStatesOwnSourcesAndNeverFromABuildOutput() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        // Nothing was built, and what is called from generated code is found all the same.
        var answer = await AnswerAsync(query: scratch.References(name: "Zero"), scratch: scratch);

        Assert.Equal(actual: answer.ExitCode, expected: 0);
        Assert.Empty(collection: Directory.EnumerateFiles(path: scratch.PathOf(name: "src"), searchOption: SearchOption.AllDirectories, searchPattern: "*.dll"));
        Assert.Contains(collection: answer.Output, filter: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "src/App/obj/generated/StampGenerator/Stamp.g.cs:1:"));
        // So is a name that only generated code declares.
        Assert.Equal(actual: (await AnswerAsync(query: scratch.References(name: "Made"), scratch: scratch)).Output, expected: ["src/App/obj/generated/StampGenerator/Stamp.g.cs:1:47 decl method Stamp.Made()", "src/App/Use.cs:9:35 ref method Stamp.Made()"]);

        scratch.Replace(from: "context.RegisterPost", name: "src/Gen/StampGenerator.cs", to: "broken context.RegisterPost");
        var broken = await AnswerAsync(query: scratch.References(name: "Zero"), scratch: scratch);

        Assert.Equal(actual: broken.ExitCode, expected: 2);
        Assert.Contains(collection: broken.Coverage!.Gaps, filter: static gap => gap.StartsWith(comparisonType: StringComparison.Ordinal, value: "Gen does not compile, so what it generates is missing"));
    }
    [Fact]
    public async Task AStateGitIsRewritingIsNeverAnsweredFor() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var analysis = new CodeAnalysis(target: scratch.Target);

        // Two branches that differ in many files: a switch takes a while, and what stands between them is neither.
        for (var index = 0; (index < 300); index++) { scratch.Write(name: $"src/Lib/Many/Part{index}.cs", text: $"namespace Lib.Many;\npublic static class Part{index} {{ public static int Old() => Lib.Counter.Zero; }}\n"); }
        _ = scratch.Commit(message: "old");
        var states = new HashSet<string>(comparer: StringComparer.Ordinal) { (await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.References(name: "Zero"))).Coverage!.State };

        _ = scratch.Git("switch", "--quiet", "--create", "new");
        for (var index = 0; (index < 300); index++) { scratch.Replace(from: "Old()", name: $"src/Lib/Many/Part{index}.cs", to: "New()"); }
        _ = scratch.Commit(message: "new");
        _ = states.Add(item: (await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.References(name: "Zero"))).Coverage!.State);
        Assert.Equal(actual: states.Count, expected: 2);

        using var done = new CancellationTokenSource();
        var switching = Task.Run(cancellationToken: TestContext.Current.CancellationToken, action: () => {
            for (var turn = 0; !done.IsCancellationRequested; turn++) { _ = scratch.Git("switch", "--quiet", (((turn % 2) == 0) ? "main" : "new")); }
        });
        var seen = new List<string>();

        try {
            for (var question = 0; (question < 12); question++) {
                var answer = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.References(name: "Zero"));

                seen.Add(item: (answer.Coverage?.State ?? answer.Messages[0]));
            }
        } finally {
            await done.CancelAsync();
            await switching;
        }
        Assert.All(action: state => Assert.True(condition: (states.Contains(item: state) || state.Contains(comparisonType: StringComparison.Ordinal, value: "kept changing")), userMessage: $"{state} is neither branch ({string.Join(separator: ", ", values: states)})"), collection: seen);
    }
    [Fact]
    public async Task AProjectThatDoesNotLoadIsNamedAndAPartialAnswerSaysSo() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        Directory.Delete(path: scratch.PathOf(name: "src/Side/obj"), recursive: true);
        var refused = await AnswerAsync(query: scratch.References(name: "One"), scratch: scratch);

        Assert.Equal(actual: refused.ExitCode, expected: 2);
        Assert.Empty(collection: refused.Output);
        Assert.False(condition: refused.Coverage!.Whole);
        Assert.Contains(collection: refused.Coverage.Gaps, filter: static gap => gap.StartsWith(comparisonType: StringComparison.Ordinal, value: "src/Side/Side.csproj: "));
        Assert.Contains(actualString: refused.Messages[0], expectedSubstring: "dotnet restore");

        var partial = await AnswerAsync(query: scratch.References(name: "One", partial: true), scratch: scratch);

        Assert.Equal(actual: partial.ExitCode, expected: 0);
        Assert.NotEmpty(collection: partial.Output);
        Assert.Contains(actualString: partial.Coverage!.Describe(), expectedSubstring: "4 projects, incomplete, source state");

        // Restored, the project counts again, for an analysis that saw it missing as for a new one.
        using (var followed = new CodeAnalysis(target: scratch.Target)) {
            Assert.Equal(actual: (await followed.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.References(name: "One"))).ExitCode, expected: 2);
            Directory.Delete(path: scratch.PathOf(name: "src/Lib/obj"), recursive: true);
            Assert.Equal(actual: (await followed.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.References(name: "Next"))).ExitCode, expected: 2);
            await scratch.RestoreAsync();
            foreach (var name in new[] { "One", "Next", "Zero" }) {
                var healed = await followed.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.References(name: name));

                Assert.Equal(actual: healed.ExitCode, expected: 0);
                Assert.Equal(actual: Spell(answer: healed), expected: Spell(answer: await AnswerAsync(query: scratch.References(name: name), scratch: scratch)));
            }
        }
        Directory.Delete(path: scratch.PathOf(name: "src/Side/obj"), recursive: true);
        // A project file that cannot be read at all takes the project out of the answer, and the answer counts it.
        var whole = scratch.Read(name: "src/Side/Side.csproj");

        scratch.Write(name: "src/Side/Side.csproj", text: "<Project>");
        var without = await AnswerAsync(query: scratch.References(name: "One", partial: true), scratch: scratch);

        Assert.Equal(actual: without.ExitCode, expected: 0);
        Assert.Contains(actualString: without.Coverage!.Describe(), expectedSubstring: "only 3 of 4 projects, incomplete");
        Assert.Contains(collection: without.Coverage.Gaps, filter: static gap => gap.StartsWith(comparisonType: StringComparison.Ordinal, value: "src/Side/Side.csproj: MSB"));
        scratch.Write(name: "src/Side/Side.csproj", text: whole);
        // A question about projects that did load has nothing missing from its answer.
        Assert.Equal(actual: (await AnswerAsync(query: scratch.References(name: "One", project: "src/Lib/Lib.csproj"), scratch: scratch)).ExitCode, expected: 0);
    }
    [Fact]
    public async Task OnlyTheProjectsAChangeReachesAreReadAgain() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        var token = TestContext.Current.CancellationToken;

        async Task<CodeTree> TreeAsync(ProjectFactsSet? facts) => await CodeTree.ReadAsync(cancellationToken: token, named: (facts?.Named() ?? [scratch.Solution]), previous: static _ => null, root: scratch.Root, walk: true);

        var facts = await ProjectFactsSet.LoadAsync(cancellationToken: token, target: scratch.Target, tree: await TreeAsync(facts: null));

        async Task<string[]> StaleAsync() {
            var stale = facts.Stale(retry: false, tree: await TreeAsync(facts: facts));

            return (stale.Every ? ["all"] : [.. stale.Projects.Select(selector: static path => Path.GetFileNameWithoutExtension(path: path)!)]);
        }

        Assert.Empty(collection: await StaleAsync());
        scratch.Replace(from: "++m_value", name: "src/Lib/Counter.cs", to: "--m_value");
        Assert.Empty(collection: await StaleAsync());
        // A wildcard with a non-source suffix beside a property (such as native libraries under $(OutDir)) must not mark a
        // project stale when a C# file is added elsewhere.
        scratch.Replace(from: "</Project>", name: "src/Side/Side.csproj", to: "<ItemGroup><CustomItem Include=\"$(OutDir)native.so*;$(OutDir)extra*.dll\" /></ItemGroup></Project>");
        facts = await facts.UpdateAsync(cancellationToken: token, stale: facts.Stale(retry: false, tree: await TreeAsync(facts: facts)), tree: await TreeAsync(facts: facts));
        scratch.Write(name: "src/App/New.cs", text: "");
        Assert.Equal(actual: await StaleAsync(), expected: ["App"]);
        scratch.Delete(name: "src/App/New.cs");
        Assert.Empty(collection: await StaleAsync());
        scratch.Replace(from: "<ItemGroup><CustomItem Include=\"$(OutDir)native.so*;$(OutDir)extra*.dll\" /></ItemGroup></Project>", name: "src/Side/Side.csproj", to: "</Project>");
        facts = await facts.UpdateAsync(cancellationToken: token, stale: facts.Stale(retry: false, tree: await TreeAsync(facts: facts)), tree: await TreeAsync(facts: facts));
        scratch.Write(name: "src/Lib/Shared/New.cs", text: "");
        Assert.Equal(actual: await StaleAsync(), expected: ["Lib", "Side"]);
        scratch.Delete(name: "src/Lib/Shared/New.cs");
        scratch.Replace(from: "</Project>", name: "src/Side/Side.csproj", to: "<!-- --></Project>");
        Assert.Equal(actual: await StaleAsync(), expected: ["Side"]);
        scratch.Replace(from: "<!-- --></Project>", name: "src/Side/Side.csproj", to: "</Project>");
        File.AppendAllText(contents: " ", path: scratch.PathOf(name: "src/App/obj/project.assets.json"));
        Assert.Equal(actual: await StaleAsync(), expected: ["App"]);
        scratch.Replace(from: "<Project>", name: "Directory.Build.props", to: "<Project><!-- -->");
        Assert.Equal(actual: await StaleAsync(), expected: ["all"]);

        // Facts survive the trip to disk, and a damaged file reads as none.
        var kept = scratch.PathOf(name: "kept.facts");

        facts.Save(path: kept);
        var opened = ProjectFactsSet.Open(path: kept, target: scratch.Target);

        Assert.NotNull(@object: opened);
        Assert.True(condition: opened.Projects.Zip(second: facts.Projects).All(predicate: static pair => pair.First.SameAs(other: pair.Second)));
        Assert.Equal(actual: opened.Projects.Count, expected: 4);
        Assert.Null(@object: ProjectFactsSet.Open(path: kept, target: (scratch.Target with { Configuration = "Debug" })));
        var bytes = File.ReadAllBytes(path: kept);

        bytes[(bytes.Length / 2)] ^= 1;
        File.WriteAllBytes(bytes: bytes, path: kept);
        Assert.Null(@object: ProjectFactsSet.Open(path: kept, target: scratch.Target));
    }

    public static TheoryData<string, string, bool> Changes => new() {
        // What is changed from, what to, and whether a project that references it can tell.
        { "public int A() => 1;", "public int A() => 2;", false },
        { "public int A() { return 1; }", "public int A() { var b = 2; return b; }", false },
        { "public int A => 1;", "public int A => 2;", false },
        { "public int A => 1;", "public int A { get { return 3; } }", true },
        { "private int m_a;", "private long m_b; private void C() { }", false },
        { "int m_a;", "", false },
        { "internal void A() { }", "", false },
        { "private protected void A() { }", "", true },
        { "/// <summary>One.</summary>\npublic int A() => 1;", "public   int A()  =>  1;", false },
        { "public int A() => 1;", "public long A() => 1;", true },
        { "public int A(int b = 1) => 1;", "public int A(int b = 2) => 1;", true },
        { "public const int A = 1;", "public const int A = 2;", true },
        { "[System.Obsolete(\"a\")] public int A;", "[System.Obsolete(\"b\")] public int A;", true },
        { "public interface IA { void B(); }", "public interface IA { void C(); }", true },
        { "public struct A { private int m_b; }", "public struct A { private long m_b; }", true },
        { "partial class A { }", "partial class A { public int B; }", true },
        { "#nullable disable\npublic string A;", "#nullable enable\npublic string A;", true },
    };

    [MemberData(memberName: nameof(Changes))]
    [Theory]
    public void AReferencingProjectsGeneratorsSeeWhatItsReferenceAssemblyShows(string from, string to, bool seen) {
        static string? Shape(string member, bool hasFriends = false, string type = "public class T") => SourceGeneration.ShapeOf(
            hasFriends: hasFriends,
            root: Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text: $"using System;\nnamespace N;\n{type} {{\n{member}\n}}\n").GetRoot(cancellationToken: TestContext.Current.CancellationToken)
        );

        Assert.NotNull(@object: Shape(member: from));
        Assert.Equal(actual: (Shape(member: from) != Shape(member: to)), expected: seen);
        // Inside a type nobody else can name, nothing is seen; a friend sees what is internal.
        Assert.Null(@object: Shape(member: from, type: "internal class T"));
        Assert.Null(@object: Shape(member: to, type: "class T"));
        Assert.NotEqual(actual: Shape(hasFriends: true, member: "internal void A() { }"), expected: Shape(hasFriends: true, member: ""));
    }
}
