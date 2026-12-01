using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Puck.Analyzers;

/// <summary>Writes a build's wire identity from the source that defines what crosses the wire, so no one maintains it by
/// hand. An assembly whose project sets <c>PuckWireSource</c> is a wire source: its identity is the hash of the token
/// text of every one of its source files and of the identities of the wire sources it references, and the generator
/// records it in the assembly as <c>[assembly: AssemblyMetadata("Puck.WireSource", …)]</c>, where every assembly that
/// references it reads it back. A <c>static partial</c> class marked <c>[WireIdentity("Member", "domain")]</c> gains
/// <c>public const ulong Member</c>: the same hash over its own assembly, mixed with the domain name.</summary>
/// <remarks>The identity is a function of the source alone: comments, whitespace and line endings are trivia and never
/// read, and the files' paths are never read, so a Windows build and a Linux build of one commit agree and two builds whose
/// wire sources differ do not. It folds in every referenced wire source by what that assembly recorded, so a change to a
/// serialized type in another assembly moves every identity above it. Generated files under <c>obj</c> (which carry
/// build versions) are never read.</remarks>
[Generator(LanguageNames.CSharp)]
public sealed class WireIdentityGenerator : IIncrementalGenerator {
    private const string AttributeName = "Puck.WireIdentityAttribute";
    private const string MetadataKey = "Puck.WireSource";

    private readonly record struct Contract(string Namespace, string Type, string Member, string Domain);

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var contracts = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: AttributeName,
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (attribute, _) => Read(attribute)
        ).Collect();
        var files = context.SyntaxProvider.CreateSyntaxProvider(
            predicate: static (node, _) => node is CompilationUnitSyntax,
            transform: static (syntax, _) => (Path: syntax.Node.SyntaxTree.FilePath.Replace('\\', '/'), Hash: TokenHash((CompilationUnitSyntax)syntax.Node))
        ).Where(static file => !IsGenerated(file.Path)).Select(static (file, _) => file.Hash).Collect();
        var referenced = context.CompilationProvider.Select(static (compilation, _) => ReferencedSources(compilation));
        var isSource = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("build_property.PuckWireSource", out var value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));

        context.RegisterSourceOutput(contracts.Combine(files).Combine(referenced).Combine(isSource), static (output, input) =>
            Emit(output, input.Left.Left.Left, input.Left.Left.Right, input.Left.Right, input.Right));
    }

    private static Contract Read(GeneratorAttributeSyntaxContext context) {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var arguments = context.Attributes[0];

        return new Contract(type.ContainingNamespace.ToDisplayString(), type.Name, (string)arguments.ConstructorArguments[0].Value!, (string)arguments.ConstructorArguments[1].Value!);
    }

    private static bool IsGenerated(string path) => path.Contains("/obj/") || path.EndsWith(".g.cs", StringComparison.Ordinal) || path.EndsWith(".AssemblyInfo.cs", StringComparison.Ordinal);

    // Every referenced wire source's recorded identity, named by its assembly and sorted, as one equatable string so the
    // pipeline reruns only when one of them moves.
    private static string ReferencedSources(Compilation compilation) {
        var sources = new List<string>();

        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols) {
            foreach (var attribute in assembly.GetAttributes()) {
                if (
                    (attribute.AttributeClass?.ToDisplayString() == "System.Reflection.AssemblyMetadataAttribute") &&
                    (attribute.ConstructorArguments.Length == 2) &&
                    (attribute.ConstructorArguments[0].Value is MetadataKey) &&
                    (attribute.ConstructorArguments[1].Value is string identity)
                ) {
                    sources.Add(assembly.Identity.Name + "=" + identity);
                }
            }
        }
        sources.Sort(StringComparer.Ordinal);
        return string.Join("\u0001", sources);
    }

    // The tokens' own text, each followed by a separator that no token contains: trivia (comments, whitespace, line
    // endings, XML documentation) is never read.
    private static string TokenHash(CompilationUnitSyntax root) {
        var text = new StringBuilder();

        foreach (var token in root.DescendantTokens()) { text.Append(token.Text).Append('\u0001'); }
        return Hex(Sha256(text.ToString()));
    }

    private static byte[] Sha256(string text) {
        using var sha = SHA256.Create();

        return sha.ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    private static string Hex(byte[] bytes) {
        var text = new StringBuilder(bytes.Length * 2);

        foreach (var value in bytes) { text.Append(value.ToString("x2", CultureInfo.InvariantCulture)); }
        return text.ToString();
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<Contract> contracts, ImmutableArray<string> files, string referenced, bool isSource) {
        if (!isSource && contracts.IsEmpty) { return; }

        // The files' hashes sorted by value, so the order the compiler lists them in (a path order) never matters.
        var own = Hex(Sha256(string.Join("\u0001", files.OrderBy(static hash => hash, StringComparer.Ordinal)) + "\u0002" + referenced));

        if (isSource) {
            output.AddSource("WireSource.g.cs", $$"""
                // The identity of this assembly's wire source, read by every assembly that references it (WireIdentityGenerator).
                [assembly: global::System.Reflection.AssemblyMetadata("{{MetadataKey}}", "{{own}}")]
                """);
        }
        foreach (var contract in contracts) {
            var key = BitConverter.ToUInt64(Sha256(contract.Domain + "\u0002" + own), 0).ToString("X16", CultureInfo.InvariantCulture);

            output.AddSource($"{contract.Type}.{contract.Member}.g.cs", $$"""
                namespace {{contract.Namespace}};

                static partial class {{contract.Type}} {
                    /// <summary>The identity of this build's {{contract.Domain}} wire contract, derived from the source of this assembly and of every wire source it references (<c>WireIdentityGenerator</c>): equal builds of one commit agree on every platform, and a change to anything the wire carries changes it.</summary>
                    public const ulong {{contract.Member}} = 0x{{key}}UL;
                }
                """);
        }
    }
}
