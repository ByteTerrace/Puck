using Puck.Confinement;
using Puck.World;
using Puck.World.Machines;
using Puck.World.Transpiler.Composition;
using Puck.World.Transpiler.Validation;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.World.Transpiler;

namespace Puck.Cli.Transpiler;

public static partial class CompileCommand {
    private const int MaximumReasonLength = 240;

    // One catalog per process: the compiled world's header records its fingerprint, and a tree run compiles many
    // documents under it.
    private static readonly Lazy<(WorldMachineCatalog Catalog, string Fingerprint)> CompiledWorldMachines = new(valueFactory: static () => {
        var catalog = CliWorldVocabulary.EnsureInstalled();

        return (catalog, CliWorldVocabulary.Fingerprint(catalog: catalog));
    });

    // `puck compile <name>.world.json`: a document has nothing to lower, so compiling it writes only its compiled
    // world. `besidePath` is where the document stands for the compiled world's name: the document itself, or its
    // mirrored place under a tree run's output.
    internal static int CompileDocument(string documentPath, string besidePath, IDictionary<string, string>? written) {
        byte[] document;

        try {
            document = File.ReadAllBytes(path: documentPath);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            Console.Error.WriteLine(value: $"error: Could not read document '{CliPaths.ToDisplay(fullPath: documentPath)}': {exception.Message}");
            return 2;
        }

        return WriteCompiledWorld(
            besidePath: besidePath,
            composeAt: documentPath,
            document: document,
            written: written
        );
    }

    // Writes the compiled world of `document`, composed as the file `composeAt` (where its basis and imports resolve),
    // beside `besidePath`. A module fragment, which declares no world, has no compiled world; that is reported and is
    // not a failure. A document that declares a world and does not draw is refused.
    /// <summary>The line a document that declares a world and has no compiled world is refused by. The refusal comes
    /// from the world loader and names the source it composed, which crosses the output boundary as its display path;
    /// it can quote the whole payload it could not parse, so only its head is kept.</summary>
    /// <param name="besidePath">The document the compiled world would sit beside.</param>
    /// <param name="composeAt">The source the loader composed, which its refusal may name.</param>
    /// <param name="reason">The loader's refusal.</param>
    /// <returns>The line.</returns>
    public static string NoCompiledWorld(string besidePath, string composeAt, string reason) {
        // The loader prefixes its refusal with the source exactly as supplied; later occurrences can be quoted data.
        var cause = (reason.StartsWith(comparisonType: StringComparison.Ordinal, value: (composeAt + " "))
            ? (CliPaths.ToDisplay(fullPath: composeAt) + reason[composeAt.Length..])
            : reason).ReplaceLineEndings(replacementText: " ");

        return $"No compiled world for '{CliPaths.ToDisplay(fullPath: besidePath)}': {((cause.Length > MaximumReasonLength) ? (cause[..MaximumReasonLength] + "...") : cause)}";
    }

    // A document declares a world when it names its schema, a basis or its documentId: a module fragment declares none,
    // so it alone is allowed to have no compiled world.
    private static bool DeclaresWorld(byte[] document) {
        try {
            return ((JsonNode.Parse(utf8Json: document) is JsonObject root) &&
                (WorldSemanticValidator.IsRootDocument(loweredJson: root) || (root["documentId"] is not null)));
        } catch (JsonException) {
            return false;
        }
    }
    // A composition the validation already made (`composition`, when it kept its bytes and parsed its definition) is
    // read rather than made again.
    private static int WriteCompiledWorld(string composeAt, byte[] document, string besidePath, IDictionary<string, string>? written, WorldCompiledSource? sourceCompilation = null, WorldComposedRoot? composition = null) {
        var (catalog, fingerprint) = CompiledWorldMachines.Value;
        var destination = CompiledWorld.Beside(documentPath: besidePath);
        byte[]? bytes;
        string reason;
        var compiled = ((composition is { Json: { } composedJson, Authored: { } authored })
            ? WorldCompileSession.TryCompileComposed(authored: authored, catalogFingerprint: fingerprint, compiledWorld: out bytes, composed: composedJson, path: composeAt, reason: out reason)
            : WorldCompileSession.Shared.TryCompileWorld(
                catalog: catalog,
                catalogFingerprint: fingerprint,
                compiledWorld: out bytes,
                document: document,
                path: composeAt,
                reason: out reason,
                sourceCompilation: sourceCompilation
            ));

        if (!compiled || (bytes is null)) {
            // A document that declares a world is refused, as `puck world` would refuse to boot it. Only a fragment,
            // which declares none, is allowed to have no compiled world, and the loader's refusal is no finding about it:
            // a fragment reads as missing every member its importer supplies, so its line names what it is, not that.
            if (DeclaresWorld(document: document)) {
                Console.Error.WriteLine(value: $"error: {NoCompiledWorld(besidePath: besidePath, composeAt: composeAt, reason: reason)}");
                return 1;
            }
            Console.WriteLine(value: $"Module fragment '{CliPaths.ToDisplay(fullPath: besidePath)}' declares no world, so it has no compiled world.");
            return 0;
        }

        try {
            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: destination)!);
            AtomicFile.WriteAllBytes(
                bytes: bytes,
                path: destination
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            Console.Error.WriteLine(value: $"error: Could not write compiled world '{CliPaths.ToDisplay(fullPath: destination)}': {exception.Message}");
            return 2;
        }

        if (written is not null) {
            written[destination] = composeAt;
        }

        Console.WriteLine(value: $"Compiled world '{CliPaths.ToDisplay(fullPath: destination)}' ({bytes.Length:N0} bytes).");

        return 0;
    }
}
