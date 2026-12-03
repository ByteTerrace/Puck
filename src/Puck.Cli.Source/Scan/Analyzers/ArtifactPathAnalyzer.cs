using System.Text.RegularExpressions;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using Puck.Cli.Source;

namespace Puck.Cli.Scan.Analyzers;

// Refuses a path into the repository's artifacts directory spelled as a literal in a CLI project, so every such path
// resolves through RepositoryPaths.Artifact (the one door; its own files are outside the scanned projects) and no verb
// writes below the working directory. A site is
//   literal     — a string whose text begins with `artifacts/` (or `@artifacts/`, the az file-argument spelling), the
//                 text part of an interpolated string included;
//   combine-arg — a bare "artifacts" argument of a Path.Combine or Path.Join call.
// A bare "artifacts" anywhere else (a verb's name, a JSON member, a directory a walk skips) and prose that mentions
// `artifacts/` mid-sentence name no path and are not sites. Detection is syntactic, so a path assembled from
// non-literal pieces is not seen.
internal sealed class ArtifactPathAnalyzer : IScanCheck {
    private static readonly Regex CliProject = new(pattern: "^(src/)?Puck\\.Cli\\.");
    private static readonly Regex PathText = new(pattern: "^@?artifacts/");

    public int Violations { get; private set; }

    private static bool IsCombineArgument(LiteralExpressionSyntax literal) =>
        ((literal.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Combine" or "Join" } } } }) &&
        (literal.Token.ValueText == "artifacts"));

    public (string Jsonl, string Grouped) Analyze(SourceCorpus corpus, ScanOptions options) {
        var sites = new ScanSites();

        foreach (var parsed in corpus.Files) {
            if (!CliProject.IsMatch(input: parsed.Relative)) {
                continue;
            }
            foreach (var node in parsed.Root.DescendantNodes()) {
                var kind = node switch {
                    LiteralExpressionSyntax literal when literal.IsKind(kind: SyntaxKind.StringLiteralExpression) => (PathText.IsMatch(input: literal.Token.ValueText)
                        ? "literal"
                        : (IsCombineArgument(literal: literal) ? "combine-arg" : null)),
                    InterpolatedStringExpressionSyntax { Contents: [InterpolatedStringTextSyntax first, ..] } when PathText.IsMatch(input: first.TextToken.ValueText) => "literal",
                    _ => null,
                };

                if (kind is null) {
                    continue;
                }
                var (line, endLine) = ScanJsonl.LineRange(location: node.GetLocation());

                sites.Add(endLine: endLine, file: parsed.Relative, kind: kind, line: line, text: node.ToString());
            }
        }
        Violations = sites.Count;

        return sites.Finish(
            digest: $"scan[artifact-paths]: {sites.Count} artifacts path literals outside RepositoryPaths.Artifact ({sites.Breakdown()}) across {sites.FileCount} files (of {corpus.FileCount} scanned).",
            maxPerChunk: options.MaxPerChunk
        );
    }
}
