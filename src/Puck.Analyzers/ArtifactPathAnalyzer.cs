using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Puck.Analyzers;

/// <summary>
/// Holds the CLI's one door into the repository's output directory (<see cref="Art001ArtifactPathLiteral"/>): in the
/// <c>puck</c> CLI's assemblies (<c>Puck.Cli</c> and every <c>Puck.Cli.*</c>), a path into <c>artifacts/</c> resolves
/// through <c>RepositoryPaths.Artifact</c>, which anchors it at the checkout root, so no verb writes below whatever
/// directory it was run from.
/// <para>
/// <b>What counts as a site.</b> A string literal whose text begins <c>artifacts/</c> or <c>@artifacts/</c> (the az CLI's
/// file-argument spelling), the first text part of an interpolated string included; and a bare <c>"artifacts"</c>
/// argument of a <c>Combine</c> or <c>Join</c> call (<c>Path.Combine</c>, <c>Path.Join</c>). A bare <c>"artifacts"</c>
/// anywhere else (a verb's name, a JSON member, a directory a walk skips) and prose that mentions <c>artifacts/</c>
/// mid-sentence name no path and are not sites. The door itself (<c>Puck.RepositoryPaths</c>, linked into each of these
/// assemblies) spells its directory once and is exempt, and so is a test assembly (one that references xUnit v3).
/// Detection is syntactic, so a path assembled from non-literal pieces is not seen.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ArtifactPathAnalyzer : DiagnosticAnalyzer {
    private const string Category = "Puck.Paths";
    private const string CliAssembly = "Puck.Cli";
    private const string Directory = "artifacts";
    private const string DoorType = "RepositoryPaths";
    private const string DoorNamespace = "Puck";

    /// <summary>ART001: a path into the repository's artifacts directory spelled as a literal in a CLI assembly.</summary>
    public static readonly DiagnosticDescriptor Art001ArtifactPathLiteral = new(
        id: "ART001",
        title: "A path into artifacts/ spelled outside its door",
        messageFormat: "{0} spells a path into the repository's artifacts directory; resolve it through RepositoryPaths.Artifact, which anchors it at the checkout root, so no verb writes below the working directory",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Every path a CLI verb writes under artifacts/ goes through RepositoryPaths.Artifact. A literal 'artifacts/...' or a bare \"artifacts\" Path.Combine argument resolves against the working directory instead, so a verb run from a subdirectory writes its output there."
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(item: Art001ArtifactPathLiteral);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context) {
        context.EnableConcurrentExecution();
        // A generated path resolves against the working directory exactly as a hand-written one does.
        context.ConfigureGeneratedCodeAnalysis(analysisMode: GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(action: static start => {
            if (!IsCliAssembly(assembly: start.Compilation.AssemblyName) || (start.Compilation.GetTypeByMetadataName(fullyQualifiedMetadataName: "Xunit.v3.IFactAttribute") is not null)) {
                return;
            }

            start.RegisterSyntaxNodeAction(
                action: AnalyzeString,
                syntaxKinds: ImmutableArray.Create(item1: SyntaxKind.StringLiteralExpression, item2: SyntaxKind.InterpolatedStringExpression)
            );
        });
    }
    /// <summary>Returns whether an assembly is one of the CLI's: <c>Puck.Cli</c> or a <c>Puck.Cli.*</c> assembly.</summary>
    /// <param name="assembly">The compilation's assembly name.</param>
    /// <returns><see langword="true"/> for a CLI assembly.</returns>
    public static bool IsCliAssembly(string? assembly) =>
        ((assembly is not null) && (
            string.Equals(a: assembly, b: CliAssembly, comparisonType: StringComparison.Ordinal) ||
            assembly.StartsWith(value: (CliAssembly + "."), comparisonType: StringComparison.Ordinal)
        ));
    /// <summary>Returns whether a string's text spells a path into the artifacts directory: it begins
    /// <c>artifacts/</c>, or <c>@artifacts/</c> as an az file argument.</summary>
    /// <param name="text">The literal's text.</param>
    /// <returns><see langword="true"/> when the text names a path below <c>artifacts/</c>.</returns>
    public static bool SpellsArtifactPath(string text) =>
        (text.StartsWith(value: (Directory + "/"), comparisonType: StringComparison.Ordinal) ||
        text.StartsWith(value: ("@" + Directory + "/"), comparisonType: StringComparison.Ordinal));

    private static void AnalyzeString(SyntaxNodeAnalysisContext context) {
        var site = (context.Node switch {
            LiteralExpressionSyntax literal when SpellsArtifactPath(text: literal.Token.ValueText) => $"The literal \"{literal.Token.ValueText}\"",
            LiteralExpressionSyntax literal when IsCombineArgument(literal: literal) => $"The \"{Directory}\" segment of a Combine or Join call",
            InterpolatedStringExpressionSyntax interpolated when (interpolated.Contents.FirstOrDefault() is InterpolatedStringTextSyntax first) && SpellsArtifactPath(text: first.TextToken.ValueText) => $"The interpolated string beginning \"{first.TextToken.ValueText}\"",
            _ => null,
        });

        if ((site is null) || InDoor(symbol: context.ContainingSymbol)) {
            return;
        }

        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Art001ArtifactPathLiteral,
            location: context.Node.GetLocation(),
            messageArgs: site
        ));
    }
    // A bare "artifacts" handed to Path.Combine or Path.Join as one of its segments.
    private static bool IsCombineArgument(LiteralExpressionSyntax literal) =>
        string.Equals(a: literal.Token.ValueText, b: Directory, comparisonType: StringComparison.Ordinal) &&
        (literal.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Combine" or "Join" } } } });
    // Whether a site sits inside the door, Puck.RepositoryPaths, which is where the directory is spelled once.
    private static bool InDoor(ISymbol? symbol) {
        for (var type = ((symbol as INamedTypeSymbol) ?? symbol?.ContainingType); (type is not null); type = type.ContainingType) {
            if (string.Equals(a: type.Name, b: DoorType, comparisonType: StringComparison.Ordinal) && string.Equals(a: type.ContainingNamespace?.ToDisplayString(), b: DoorNamespace, comparisonType: StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }
}
