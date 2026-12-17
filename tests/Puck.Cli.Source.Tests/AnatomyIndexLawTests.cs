using Puck.Cli.Analysis;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// THE LAW: anatomy counts what the compiler resolved and counts each file once. A name several members could answer for is
/// credited to none of them, and to their type only when they share it. A file a project reaches through a directory link,
/// or that several projects compile, is one file. And reading only the types asked about says of them exactly what reading
/// every type does.
/// </summary>
public sealed class AnatomyIndexLawTests {
    private static async Task<CodeAnswer> AskAsync(CodeScratchSolution scratch, params string[] names) {
        var answer = await CodeQueries.AskAsync(cancellationToken: TestContext.Current.CancellationToken, inProcess: true, query: scratch.Anatomy(every: false, names));

        Assert.Equal(actual: answer.ExitCode, expected: 0);
        return answer;
    }

    [Fact]
    public async Task ANameSeveralMembersAnswerForIsCreditedToNoneOfThem() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        scratch.Write(name: "src/App/Marks.cs", text: """
            using static Alpha;
            using static Beta;

            public static class Alpha { public static int Count; public static void Mark(int value) => Count = value; public static void Own(int value) { } public static void Own(string value) { } }
            public static class Beta { public static int Count; public static void Mark(string value) => Count = value.Length; }
            public sealed class Marker {
                public void Wrong() => Mark(2.5);
                public string Either() => nameof(Own);
            }
            """);
        var answer = await AskAsync(scratch: scratch, "Alpha", "Beta");
        var described = string.Join(separator: '\n', values: answer.Output);

        // `Mark(2.5)` fits neither overload, and the two belong to different types; `nameof(Own)` names a type's own two.
        Assert.Contains(actualString: described, expectedSubstring: "used by 1 types");
        Assert.Contains(actualString: described[described.IndexOf(comparisonType: StringComparison.Ordinal, value: "Beta  class")..], expectedSubstring: "used by 0 types");
        Assert.StartsWith(actualString: answer.Messages[0], expectedStartString: "2 uses name several members the compiler cannot choose between");
        scratch.Replace(from: "Mark(2.5)", name: "src/App/Marks.cs", to: "Mark(\"2\")");
        Assert.Contains(actualString: string.Join(separator: '\n', values: (await AskAsync(scratch: scratch, "Beta")).Output), expectedSubstring: "used by 1 types");
    }
    [Fact]
    public async Task AFileReachedByTwoPathsOrCompiledTwiceIsCountedOnce() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        scratch.Write(name: "src/Both/Tally.cs", text: "public sealed class Tally { private int m_a; private int m_b; private int m_c; public void Add() { m_a++; m_b++; m_c++; } }\n");
        if (OperatingSystem.IsWindows()) {
            _ = await CliProcess.RunCheckedAsync(arguments: ["/c", "mklink", "/J", scratch.PathOf(name: "src/App/Linked"), scratch.PathOf(name: "src/Both")], cancellationToken: TestContext.Current.CancellationToken, capture: true, fileName: "cmd");
        } else {
            _ = Directory.CreateSymbolicLink(path: scratch.PathOf(name: "src/App/Linked"), pathToTarget: scratch.PathOf(name: "src/Both"));
        }
        // App reaches the file through the link, by a name the project spells; Lib compiles it where it lies.
        scratch.Replace(from: "<ItemGroup>", name: "src/App/App.csproj", to: "<PropertyGroup><DefaultItemExcludes>$(DefaultItemExcludes);Linked/**</DefaultItemExcludes></PropertyGroup><ItemGroup><Compile Include=\"Linked/Tally.cs\" />");
        scratch.Write(name: "src/Lib/Lib.csproj", text: """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="../Lib/../Both/Tally.cs" /></ItemGroup></Project>""");
        try {
            var described = string.Join(separator: '\n', values: (await AskAsync(scratch: scratch, "Tally")).Output);

            Assert.Contains(actualString: described, expectedSubstring: "1 files, 1 lines of code, 1 members");
            Assert.Contains(actualString: described, expectedSubstring: "3 pieces of state");
            Assert.Contains(actualString: described, expectedSubstring: "3/3  Tally.Add  src/Both/Tally.cs:1");
        } finally {
            Directory.Delete(path: scratch.PathOf(name: "src/App/Linked"));
        }
    }
    [Fact]
    public async Task ReadingOnlyTheTypesAskedAboutSaysWhatReadingAllOfThemDoes() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        scratch.Write(name: "src/Lib/Ledger.cs", text: """
            namespace Lib;

            public sealed partial class Ledger(int limit) {
                private int m_first;
                private int m_second;
                internal int m_third;
                public int Limit { get; set; } = limit;
                public void Post(Entry entry) { m_first += entry.Amount; m_second++; Touch(); }
                private void Touch() => m_third = (m_first + m_second);
                public sealed record Entry(int Amount, string Why) { public Entry? Next; }
                public interface IReader { int Read(Ledger ledger); }
            }
            """);
        scratch.Write(name: "src/Lib/Ledger.Audit.cs", text: "namespace Lib;\npublic sealed partial class Ledger : IShape { int IShape.Area() => Limit; public void Clear() { m_first = 0; m_second = 0; m_third = 0; } }\n");
        scratch.Write(name: "src/App/Books.cs", text: """
            using Lib;

            public sealed class Books : Ledger.IReader {
                public Ledger Held = new(3);
                public int Read(Ledger ledger) { ledger.Post(new(1, "a")); return ledger.Limit; }
                public void Take(Books other) { var held = other.Held; held.Limit++; }
            }
            public sealed class Bystander { public int Post() => 1; public int Limit() => Post(); }
            """);
        using var analysis = new CodeAnalysis(target: scratch.Target);

        foreach (var name in new[] { "Ledger", "Entry", "Ledger.IReader", "Books", "Counter", "Use", "Bystander" }) {
            var alone = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.Anatomy(every: false, name));
            var among = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.Anatomy(every: true, name));

            Assert.Equal(actual: alone.ExitCode, expected: 0);
            Assert.NotEmpty(collection: alone.Output);
            Assert.Equal(actual: alone.Output, expected: among.Output);
        }
    }
    [Fact]
    public async Task SelectiveAnatomyFindsIndirectCarriersAliasesAndStaticUses() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        scratch.Replace(from: "<ImplicitUsings>disable", name: "Directory.Build.props", to: "<LangVersion>latest</LangVersion><ImplicitUsings>disable");
        scratch.Write(name: "src/Lib/Ledger.cs", text: """
            using System;
            using System.Collections.Generic;

            namespace Lib;

            public sealed class Ledger {
                private int m_first;
                public int Limit { get; set; }
                public void Post(int amount) => m_first += amount;
            }
            public static class StaticHelper {
                private static int s_count;
                public static int Bump() => ++s_count;
            }
            public delegate void LedgerEvent(Ledger ledger);
            public sealed class LedgerList : List<Ledger> { }
            """);
        scratch.Write(name: "src/Lib/Carriers.cs", text: """
            using System;
            using LocalAlias = Lib.Ledger;

            namespace Lib;

            public sealed partial class PartialCarrier {
                private Ledger m_secret = new();
                public event LedgerEvent? OnLedger;
                public LedgerList Items { get; } = new();
                public Ledger this[int index] => m_secret;
                public LocalAlias Aliased => m_secret;
                public void Fire() => OnLedger?.Invoke(m_secret);
            }
            """);
        scratch.Write(name: "src/App/Globals.cs", text: """
            global using GlobalLedger = Lib.Ledger;
            global using static Lib.StaticHelper;
            """);
        scratch.Write(name: "src/Lib/PartialCarrier.Part2.cs", text: """
            namespace Lib;

            public sealed partial class PartialCarrier {
                public int PeekSecret() => m_secret.Limit;
            }
            """);
        scratch.Write(name: "src/App/IndirectConsumers.cs", text: """
            namespace App;

            public sealed class IndirectConsumers {
                public void Run(Lib.PartialCarrier carrier, GlobalLedger direct) {
                    carrier.OnLedger += item => item.Limit++;
                    foreach (var item in carrier.Items) { item.Post(1); }
                    _ = carrier[0].Limit;
                    _ = carrier.Aliased.Limit;
                    _ = direct.Limit;
                    _ = Bump();
                }
            }
            """);
        using var analysis = new CodeAnalysis(target: scratch.Target);

        foreach (var name in new[] { "Ledger", "StaticHelper" }) {
            var alone = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.Anatomy(every: false, name));
            var among = await analysis.AnswerAsync(cancellationToken: TestContext.Current.CancellationToken, mayBuild: true, query: scratch.Anatomy(every: true, name));

            Assert.Equal(actual: alone.ExitCode, expected: 0);
            Assert.NotEmpty(collection: alone.Output);
            Assert.Equal(actual: alone.Output, expected: among.Output);
        }
    }
}
