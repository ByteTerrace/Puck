using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Puck.Analyzers;

/// <summary>Writes a wire contract's identity key from the source that defines the contract, so no one maintains it by
/// hand. A <c>static partial</c> class marked <c>[WireIdentity("Member", "domain")]</c> gains
/// <c>public const ulong Member</c>: the hash of the token text of every source file that declares the class (or, with
/// <c>WholeAssembly</c>, of every source file in the assembly), mixed with the domain name.</summary>
/// <remarks>The identity is a function of the source alone: comments, whitespace and line endings are trivia and never
/// read, and the files' paths are never read, so a Windows build and a Linux build of one commit agree and two commits
/// that differ in the contract's code do not. It reads the declaring assembly's own source only; a contract that depends
/// on another assembly's layout folds that assembly's key in with <c>Also</c>. Generated files under <c>obj</c> (which carry
/// build versions) are never read.</remarks>
[Generator(LanguageNames.CSharp)]
public sealed class WireIdentityGenerator : IIncrementalGenerator {
    private const string AttributeName = "Puck.WireIdentityAttribute";

    private readonly record struct Contract(string Namespace, string Type, string Member, string Domain, bool WholeAssembly, string? Also, ImmutableArray<string> Files);
    private readonly record struct FileHash(string Path, string Hash);

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var contracts = context.SyntaxProvider.ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: AttributeName,
            predicate: static (node, _) => node is ClassDeclarationSyntax,
            transform: static (attribute, cancellationToken) => Read(attribute, cancellationToken)
        ).Collect();
        var files = context.SyntaxProvider.CreateSyntaxProvider(
            predicate: static (node, _) => node is CompilationUnitSyntax,
            transform: static (syntax, _) => new FileHash(Normalize(syntax.Node.SyntaxTree.FilePath), TokenHash((CompilationUnitSyntax)syntax.Node))
        ).Where(static file => !IsGenerated(file.Path)).Collect();

        context.RegisterSourceOutput(contracts.Combine(files), static (output, input) => Emit(output, input.Left, input.Right));
    }

    private static Contract Read(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken) {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var arguments = context.Attributes[0];
        var whole = false;
        string? also = null;

        foreach (var named in arguments.NamedArguments) {
            if (named.Key == "WholeAssembly") { whole = (bool)named.Value.Value!; }
            else if (named.Key == "Also") { also = (string?)named.Value.Value; }
        }

        var declaring = ImmutableArray.CreateBuilder<string>();

        foreach (var reference in type.DeclaringSyntaxReferences) { declaring.Add(Normalize(reference.SyntaxTree.FilePath)); }
        return new Contract(type.ContainingNamespace.ToDisplayString(), type.Name, (string)arguments.ConstructorArguments[0].Value!, (string)arguments.ConstructorArguments[1].Value!, whole, also, declaring.ToImmutable());
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
    private static bool IsGenerated(string path) => path.Contains("/obj/") || path.EndsWith(".g.cs", StringComparison.Ordinal) || path.EndsWith(".AssemblyInfo.cs", StringComparison.Ordinal);

    // The tokens' own text, each followed by a separator that no token contains: trivia (comments, whitespace, line
    // endings, XML documentation) is never read.
    private static string TokenHash(CompilationUnitSyntax root) {
        using var sha = SHA256.Create();
        var text = new StringBuilder();

        foreach (var token in root.DescendantTokens()) { text.Append(token.Text).Append('\u0001'); }
        return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<Contract> contracts, ImmutableArray<FileHash> files) {
        foreach (var contract in contracts) {
            // The files' hashes sorted by value, so the order the compiler lists them in (a path order) never matters.
            var hashes = files.Where(file => contract.WholeAssembly || contract.Files.Contains(file.Path)).Select(static file => file.Hash).Distinct(StringComparer.Ordinal).OrderBy(static hash => hash, StringComparer.Ordinal);
            var text = contract.Domain + "\u0002" + string.Join("\u0001", hashes);
            ulong key;

            using (var sha = SHA256.Create()) {
                var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(text));

                key = BitConverter.ToUInt64(digest, 0);
            }
            var constant = key.ToString("X16", CultureInfo.InvariantCulture);
            var also = (contract.Also is null) ? string.Empty : $" ^ {contract.Also}";
            var source = $$"""
                namespace {{contract.Namespace}};

                static partial class {{contract.Type}} {
                    /// <summary>The identity of this build's {{contract.Domain}} wire contract, derived from the source that defines it (<c>WireIdentityGenerator</c>): equal builds of one commit agree on every platform, and a change to the contract's code changes it.</summary>
                    public const ulong {{contract.Member}} = 0x{{constant}}UL{{also}};
                }
                """;

            output.AddSource($"{contract.Type}.{contract.Member}.g.cs", source);
        }
    }
}
