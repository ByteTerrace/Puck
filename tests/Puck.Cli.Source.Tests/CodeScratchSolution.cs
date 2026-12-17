using Puck.Cli.Analysis;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>A small restored solution in a git checkout of its own: a library, an application that uses it, a project that
/// takes a file of the library's by a wildcard, and a generator the application compiles with.</summary>
internal sealed class CodeScratchSolution : IDisposable {
    private const string Generator = """
        using Microsoft.CodeAnalysis;

        [Generator]
        public sealed class StampGenerator : IIncrementalGenerator {
            public void Initialize(IncrementalGeneratorInitializationContext context) =>
                context.RegisterPostInitializationOutput(static output => output.AddSource("Stamp.g.cs", "public static class Stamp { public static int Made() => Lib.Counter.Zero; }"));
        }
        """;

    private readonly GitScratchCheckout m_checkout = new();

    public string Root => m_checkout.Root;
    public string Solution => PathOf(name: "Scratch.slnx");
    public CodeTarget Target => new(Configuration: "Release", Path: Solution);

    private CodeScratchSolution() { }

    public static async Task<CodeScratchSolution> CreateAsync() {
        var scratch = new CodeScratchSolution();

        CliScratchDirectories.PinSdk(directory: scratch.Root);
        // A branch switched to and back leaves the bytes it found, whatever this machine's git does to line ends.
        _ = scratch.Git("config", "core.autocrlf", "false");
        foreach (var (name, text) in new[] {
            (".gitignore", "bin/\nobj/\n"),
            ("Directory.Build.props", """
                <Project>
                    <PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>disable</ImplicitUsings></PropertyGroup>
                </Project>
                """),
            ("Scratch.slnx", """<Solution><Project Path="src/App/App.csproj" /><Project Path="src/Gen/Gen.csproj" /><Project Path="src/Lib/Lib.csproj" /><Project Path="src/Side/Side.csproj" /></Solution>"""),
            ("src/App/App.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                    <ItemGroup>
                        <ProjectReference Include="../Lib/Lib.csproj" />
                        <ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                    </ItemGroup>
                </Project>
                """),
            ("src/App/Use.cs", """
                using Lib;

                public sealed class Use : IShape {
                    private readonly Counter m_counter = new();
                    private int m_seen;
                    private int m_total;
                    public int Area() => m_counter.Next();
                    public void See() { m_seen++; m_total += m_seen; }
                    public int Stamped() => Stamp.Made();
                }
                """),
            ("src/Gen/Gen.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                    <PropertyGroup><TargetFramework>netstandard2.0</TargetFramework><LangVersion>latest</LangVersion></PropertyGroup>
                    <ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.12.0" PrivateAssets="all" /></ItemGroup>
                </Project>
                """),
            ("src/Gen/StampGenerator.cs", Generator),
            ("src/Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk" />"""),
            ("src/Lib/Counter.cs", """
                namespace Lib;

                public interface IShape { int Area(); }
                public class Counter {
                    public const int Zero = 0;
                    private int m_value;
                    public int Next() => ++m_value;
                    public virtual int Peek() => m_value;
                }
                """),
            ("src/Lib/Shared/Common.cs", "namespace Lib.Shared;\n\npublic static class Common { public static int One() => 1; }\n"),
            ("src/Side/Side.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="../Lib/Shared/*.cs" Link="Shared/%(Filename)%(Extension)" /></ItemGroup></Project>"""),
            ("src/Side/Side.cs", "public static class Side { public static int Two() => (Lib.Shared.Common.One() + 1); }\n"),
        }) { scratch.Write(name: name, text: text); }
        _ = scratch.Commit(message: "start");
        await scratch.RestoreAsync();
        return scratch;
    }

    public string Commit(string message) => m_checkout.Commit(message: message);
    public void Delete(string name) => File.Delete(path: PathOf(name: name));
    public void Dispose() => m_checkout.Dispose();
    public string Git(params string[] arguments) => m_checkout.Git(arguments: arguments);
    public string PathOf(string name) => Path.GetFullPath(path: Path.Combine(path1: Root, path2: name));
    public string Read(string name) => File.ReadAllText(path: PathOf(name: name));
    public void Replace(string name, string from, string to) {
        var text = Read(name: name);

        Assert.Contains(actualString: text, expectedSubstring: from);
        Write(name: name, text: text.Replace(newValue: to, oldValue: from));
    }
    public async Task RestoreAsync() => _ = await CliProcess.RunCheckedAsync(
        arguments: ["restore", "--disable-build-servers", Solution],
        cancellationToken: TestContext.Current.CancellationToken,
        capture: true,
        fileName: "dotnet",
        workingDirectory: Root
    );
    public void Write(string name, string text) {
        _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: PathOf(name: name))!);
        File.WriteAllText(contents: text, path: PathOf(name: name));
    }

    /// <summary>Every file of the kept facts and generators, removed, so the next question starts from nothing.</summary>
    public void Forget() {
        var store = CodeWorkspace.StoreOf(root: Root);

        if (Directory.Exists(path: store)) { Directory.Delete(path: store, recursive: true); }
    }

    public CodeQuery References(string name, ReferencesRelation relation = ReferencesRelation.Ref, bool partial = false, string? project = null, IReadOnlySet<string>? kinds = null) => new(AllowPartial: partial, Base: Root, Configuration: "Release", Solution: Solution) {
        Project = ((project is null) ? null : PathOf(name: project)),
        References = new ReferencesQuery { Kinds = (kinds ?? AnalysisKinds.TypeKinds.Concat(second: AnalysisKinds.MemberKinds).ToHashSet(comparer: StringComparer.Ordinal)), Name = name, Relation = relation },
    };
    public CodeQuery Anatomy(bool every, params string[] names) => new(AllowPartial: false, Base: Root, Configuration: "Release", Solution: Solution) {
        Anatomy = new AnatomyQuery { Detail = 1, Every = every, Names = names },
    };
    public CodeQuery Declarations() => new(AllowPartial: false, Base: Root, Configuration: "Release", Solution: Solution) {
        Declarations = new DeclarationsQuery {
            Files = [.. Directory.EnumerateFiles(path: PathOf(name: "src"), searchOption: SearchOption.AllDirectories, searchPattern: "*.cs").Where(predicate: static file => !file.Contains(comparisonType: StringComparison.Ordinal, value: $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Order(comparer: StringComparer.Ordinal)],
            Kinds = AnalysisKinds.TypeKinds,
            Members = true,
        },
    };
}
