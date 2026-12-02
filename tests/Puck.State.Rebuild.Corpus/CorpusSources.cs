using System.Text.RegularExpressions;
using Xunit;

namespace Puck.State.Rebuild.Corpus;

/// <summary>The one enumeration of the author-expression corpus: every <c>.puck</c> world this repository ships under
/// the world packages under <c>worlds/</c>, and every <c>.puck</c> fixture the transpiler owns.</summary>
/// <remarks>A corpus member is addressed by its repository-relative forward-slashed path, which is also the theory
/// name a failure reports. Sources are read where they live, so one added to any tree joins the gate with no edit
/// here.</remarks>
public static partial class CorpusSources {
    private const string FixtureDirectory = "src/Puck.World.Transpiler/Samples";
    private const string WorldDirectory = "worlds";

    /// <summary>The sources the round trip does not close on, each with the reason it cannot. The ledger only shrinks: a
    /// source that newly fails the round trip is a defect to fix, not a row to add.</summary>
    public static readonly IReadOnlyDictionary<string, CorpusExemption> RoundTripExemptions = new Dictionary<string, CorpusExemption>(comparer: StringComparer.Ordinal);

    private static IEnumerable<string> Enumerate(string directory, SearchOption option) {
        var root = RepositoryPaths.RequireRoot();

        return Directory.GetFiles(
            path: Path.Combine(
                path1: root,
                path2: directory
            ),
            searchOption: option,
            searchPattern: "*.puck"
        )
            // A source is a world source by its schema: line, never its folder: a cartridge source in a package is not,
            // and the quarantined debug world or basis: "debug" worlds are excluded.
            .Where(predicate: static path => (
                Puck.World.Transpiler.Composition.WorldSourceIndex.IsWorldSourceFile(path: path) &&
                !IsQuarantined(path: path)
            ))
            .Select(selector: path => Path.GetRelativePath(
                path: path,
                relativeTo: root
            ).Replace(
                newChar: '/',
                oldChar: '\\'
            ))
            .Order(comparer: StringComparer.Ordinal);
    }
    private static bool IsQuarantined(string path) {
        var normalized = path.Replace(
            newChar: '/',
            oldChar: '\\'
        );

        if (
            normalized.Equals(
                comparisonType: StringComparison.OrdinalIgnoreCase,
                value: "debug/debug.puck"
            ) ||
            normalized.EndsWith(
                comparisonType: StringComparison.OrdinalIgnoreCase,
                value: "/debug/debug.puck"
            )
        ) {
            return true;
        }

        return (File.Exists(path: path) && DebugBasisPattern().IsMatch(input: File.ReadAllText(path: path)));
    }
    [GeneratedRegex(
        options: RegexOptions.Multiline,
        pattern: "^basis:\\s*\"(?:(?:\\.\\./)*(?:worlds/)?)?(?:debug/)?debug\""
    )]
    private static partial Regex DebugBasisPattern();

    /// <summary>Returns every source the round trip closes on, as xUnit theory data: the corpus, less the exemptions.</summary>
    /// <returns>One row per source, each a repository-relative forward-slashed path.</returns>
    public static TheoryData<string> All() =>
        new(values: Paths().Where(predicate: path => !RoundTripExemptions.ContainsKey(key: path)));
    /// <summary>Returns every source in the corpus the inventory counts: the shipped worlds recursively, then the
    /// transpiler fixtures. Fixture subdirectories hold module fragments, which carry no <c>schema</c> and are not root
    /// documents.</summary>
    /// <returns>Repository-relative forward-slashed paths, each tree in ordinal order.</returns>
    public static IEnumerable<string> Paths() =>
        Enumerate(
            directory: WorldDirectory,
            option: SearchOption.AllDirectories
        ).Concat(second: Enumerate(
            directory: FixtureDirectory,
            option: SearchOption.TopDirectoryOnly
        ));
}
/// <summary>Why a source is exempt from the round trip. Each reason names the one observable fact that keeps the trip
/// from closing, which the exemption's own test checks is still true.</summary>
public enum CorpusExemption {
    /// <summary>The source compiles to a document whose decompiled form is longer than the parser accepts.</summary>
    DecompiledPastTheSourceLimit,
}
