using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Puck.Analyzers;

/// <summary>
/// Keeps each hash to its purpose. Puck hashes for four purposes and names the tool for each in the maths-usage skill:
/// trust and adversarial input stay on SHA-256 or HMAC; a persisted identity, cache or content key is an
/// <c>IdentityKeyBuilder</c> key (XXH3, 128 bits); a deterministic probe, replay hash or checksum is a
/// <c>ProbeHash</c>; and an order-free aggregate is a <c>MultisetDigest</c>. This analyzer refuses the two drifts the
/// rule retired: a SHA-256 computed outside the sites <see cref="HashPurposeAllowlist"/> names
/// (<see cref="Hash001UnlistedSha256"/>), and a private FNV accumulator (<see cref="Hash002RetiredFnv"/>).
/// <para>
/// <b>What counts as SHA-256.</b> A call to <c>SHA256.HashData</c>, <c>SHA256.TryHashData</c>,
/// <c>SHA256.HashDataAsync</c> or <c>SHA256.Create</c>, and <c>IncrementalHash.CreateHash</c> over
/// <c>HashAlgorithmName.SHA256</c>. An HMAC, and the <c>HashAlgorithmName</c> a signature names, are trust uses and are
/// not inspected. A test assembly (a name ending <c>.Tests</c>) computes SHA-256 as an oracle and is not inspected.
/// </para>
/// <para>
/// <b>What counts as FNV.</b> The 64-bit FNV offset basis and prime, or the 32-bit offset basis, written as a numeric
/// constant, and any identifier naming a type <c>Fnv1a…</c>.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HashPurposeAnalyzer : DiagnosticAnalyzer {
    private const string Category = "Puck.Hashing";
    private const ulong Fnv64Basis = 0xCBF29CE484222325UL;
    private const ulong Fnv64Prime = 0x100000001B3UL;
    private const uint Fnv32Basis = 0x811C9DC5U;

    /// <summary>HASH001: a SHA-256 computed outside the allowlisted trust and pin sites.</summary>
    public static readonly DiagnosticDescriptor Hash001UnlistedSha256 = new(
        id: "HASH001",
        title: "SHA-256 outside the trust sites",
        messageFormat: "{0} computes SHA-256 in {1}, which HashPurposeAllowlist does not admit; a persisted identity, cache or content key is an IdentityKeyBuilder key, a probe or replay hash is a ProbeHash, and SHA-256 is for trust, pins and release integrity: list the site with its reason only when it is one",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "SHA-256 costs several times what XXH3 does and its strength buys nothing for a key no adversary chooses. Trust boundaries, content-address pins and release integrity keep it, each listed with its reason."
    );
    /// <summary>HASH002: a private FNV accumulator, which <c>ProbeHash</c> replaced.</summary>
    public static readonly DiagnosticDescriptor Hash002RetiredFnv = new(
        id: "HASH002",
        title: "Retired FNV hash",
        messageFormat: "{0} spells FNV-1a, which ProbeHash (spans) and InvertibleBitMix (integers) replaced; use ProbeHash, or IdentityKeyBuilder for a persisted key",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A deterministic probe or replay hash is a ProbeHash. A private FNV constant or type is a second implementation of it."
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(item1: Hash001UnlistedSha256, item2: Hash002RetiredFnv);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context) {
        context.EnableConcurrentExecution();
        // A generated hash is computed exactly as a hand-written one is.
        context.ConfigureGeneratedCodeAnalysis(analysisMode: GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(action: static start => {
            var assembly = (start.Compilation.AssemblyName ?? string.Empty);

            if (assembly.EndsWith(value: ".Tests", comparisonType: StringComparison.Ordinal)) {
                return;
            }

            start.RegisterOperationAction(
                action: context => AnalyzeInvocation(assembly: assembly, context: context),
                operationKinds: OperationKind.Invocation
            );
            start.RegisterOperationAction(
                action: AnalyzeLiteral,
                operationKinds: OperationKind.Literal
            );
            start.RegisterSyntaxNodeAction(
                action: AnalyzeIdentifier,
                syntaxKinds: SyntaxKind.IdentifierName
            );
        });
    }

    private static void AnalyzeInvocation(string assembly, OperationAnalysisContext context) {
        var invocation = ((IInvocationOperation)context.Operation);
        var method = invocation.TargetMethod;
        var type = method.ContainingType;

        if (type is null) {
            return;
        }

        var qualified = (type.ContainingNamespace?.ToDisplayString() + "." + type.Name);
        var sha256 = (
            (qualified == "System.Security.Cryptography.SHA256") &&
            method.IsStatic &&
            ((method.Name == "HashData") || (method.Name == "TryHashData") || (method.Name == "HashDataAsync") || (method.Name == "Create"))
        ) || (
            (qualified == "System.Security.Cryptography.IncrementalHash") &&
            (method.Name == "CreateHash") &&
            (invocation.Arguments.Length > 0) &&
            (invocation.Arguments[0].Value is IPropertyReferenceOperation reference) &&
            (reference.Property.Name == "SHA256")
        );

        if (!sha256 || HashPurposeAllowlist.Admits(assembly: assembly, path: invocation.Syntax.SyntaxTree.FilePath)) {
            return;
        }

        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Hash001UnlistedSha256,
            location: invocation.Syntax.GetLocation(),
            messageArgs: [(type.Name + "." + method.Name), assembly]
        ));
    }
    private static void AnalyzeLiteral(OperationAnalysisContext context) {
        var literal = ((ILiteralOperation)context.Operation);
        var retired = false;

        switch (literal.ConstantValue.Value) {
            case ulong unsigned:
                retired = ((unsigned == Fnv64Basis) || (unsigned == Fnv64Prime));
                break;
            case uint narrow:
                retired = (narrow == Fnv32Basis);
                break;
            case long signed:
                retired = ((unchecked((ulong)signed) == Fnv64Basis) || (unchecked((ulong)signed) == Fnv64Prime));
                break;
        }

        if (!retired) {
            return;
        }

        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Hash002RetiredFnv,
            location: literal.Syntax.GetLocation(),
            messageArgs: [("The constant " + literal.Syntax)]
        ));
    }
    private static void AnalyzeIdentifier(SyntaxNodeAnalysisContext context) {
        var name = ((IdentifierNameSyntax)context.Node);

        if (!name.Identifier.ValueText.StartsWith(value: "Fnv1a", comparisonType: StringComparison.Ordinal)) {
            return;
        }

        context.ReportDiagnostic(diagnostic: Diagnostic.Create(
            descriptor: Hash002RetiredFnv,
            location: name.GetLocation(),
            messageArgs: [("'" + name.Identifier.ValueText + "'")]
        ));
    }
}
