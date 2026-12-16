using System.CommandLine;
using Puck.Cli.Format;
using Puck.GamingBricks.Forge;
using Puck.GamingBricks.Transpiler;
using Puck.World.Transpiler.Decompiler;
using Puck.World.Transpiler.Embeddings;
using Puck.World;

namespace Puck.Cli.Transpiler;

/// <summary>
/// The <c>puck decompile</c> verb: prints a compiled world definition or cartridge document back as idiomatic
/// <c>.puck</c> source, through the decompiler the engine's in-play save uses (<see cref="WorldDecompiler"/>) or the
/// cartridge one (<see cref="CartridgeDecompiler"/>), whichever the document's own schema names.
/// </summary>
public static class DecompileCommand {
    internal static int Run(
        string path,
        string? output,
        bool overwrite,
        string? embeddings = null
    ) {
        var fullPath = Path.GetFullPath(path: path);

        if (!File.Exists(path: fullPath)) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: fullPath), why: "does not exist.");
        }

        var outputPath = ((output is not null)
            ? Path.GetFullPath(path: output)
            : ComputeDefaultOutputPath(sourcePath: fullPath)
        );

        if (
            File.Exists(path: outputPath) &&
            !overwrite
        ) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: outputPath), why: "already exists; pass --overwrite to replace it.");
        }

        EmbeddingLock? lockFile = null;

        if (!string.IsNullOrEmpty(value: embeddings)) {
            var lockPath = Path.GetFullPath(path: embeddings);

            if (!File.Exists(path: lockPath)) {
                return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: lockPath), why: "names no embedding lock file.");
            }

            try {
                lockFile = EmbeddingLock.Parse(json: File.ReadAllText(path: lockPath));
            } catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or InvalidDataException or ArgumentException) {
                return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: lockPath), why: $"is not an embedding lock file: {ex.Message}");
            }
        } else {
            lockFile = (EmbeddingLock.TryLoad(rootSourcePath: outputPath) ?? EmbeddingLock.TryLoad(rootSourcePath: fullPath));
        }

        string json;

        try {
            json = File.ReadAllText(path: fullPath);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: fullPath), why: ex.Message);
        }

        System.Text.Json.Nodes.JsonObject? document;

        try {
            document = (System.Text.Json.Nodes.JsonNode.Parse(json: json) as System.Text.Json.Nodes.JsonObject);
        } catch (System.Text.Json.JsonException ex) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: fullPath), why: $"is not JSON: {ex.Message}");
        }

        // The document's own schema picks the vocabulary, the same way compiling does, and a document that names neither
        // vocabulary is refused rather than printed as a world.
        var schema = ((document?["schema"] is System.Text.Json.Nodes.JsonValue tag) && tag.TryGetValue<string>(value: out var named) ? named : null);

        var cartridge = (schema == CartridgeDocument.SchemaId);

        if ((document is null) || !(cartridge || (schema == WorldDefinition.SchemaVersion))) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: fullPath), why: $"is not a world definition or a cartridge: its schema is '{(schema ?? "(absent)")}', not {WorldDefinition.SchemaVersion} or {CartridgeDocument.SchemaId}.");
        }

        string puckSource;

        try {
            if (cartridge) {
                var source = CartridgeDecompiler.Decompile(document: document);
                var printed = Puck.Transpiler.Formatting.PuckPrinter.Format(source: source, vocabulary: CliVocabularyResolver.Instance.Resolve(source: source));
                puckSource = (printed.Value ?? throw new InvalidOperationException(message: $"the decompiled source does not parse: {printed.Diagnostics.First(predicate: static diagnostic => (diagnostic.Severity == Puck.Transpiler.Diagnostics.DiagnosticSeverity.Error)).Message}"));
            } else {
                puckSource = WorldDecompiler.Decompile(embeddings: lockFile, root: document);
            }
        } catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Text.Json.JsonException or NotSupportedException) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: fullPath), why: $"could not be decompiled: {ex.Message}");
        }

        try {
            var outputDirectory = Path.GetDirectoryName(path: outputPath);

            if (
                !string.IsNullOrEmpty(value: outputDirectory) &&
                !Directory.Exists(path: outputDirectory)
            ) {
                Directory.CreateDirectory(path: outputDirectory);
            }

            File.WriteAllText(
                contents: puckSource,
                path: outputPath
            );
            var byteCount = System.Text.Encoding.UTF8.GetByteCount(s: puckSource);

            Console.WriteLine(value: $"decompile: {CliPaths.ToDisplay(fullPath: fullPath)} -> {CliPaths.ToDisplay(fullPath: outputPath)} ({byteCount:N0} bytes).");
            return CliExit.Success;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return CliExit.Refuse(verb: "decompile", what: CliPaths.ToDisplay(fullPath: outputPath), why: $"could not be written: {ex.Message}");
        }
    }

    // The suffixes compile names a document by, most specific first: a world's and a cartridge's, then any JSON file.
    private static readonly string[] DocumentSuffixes = [WorldDocumentName.DocumentSuffix, ".cartridge.json", ".json"];

    // The source compile reads a document from, beside the document: <name>.world.json and <name>.cartridge.json read
    // back as <name>.puck, and any other <stem>.json as <stem>.puck.
    private static string ComputeDefaultOutputPath(string sourcePath) {
        var directory = (Path.GetDirectoryName(path: sourcePath) ?? string.Empty);
        var fileName = Path.GetFileName(path: sourcePath);
        var suffix = DocumentSuffixes.FirstOrDefault(predicate: suffix => fileName.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: suffix));

        return Path.Combine(
            path1: directory,
            path2: (((suffix is null) ? Path.GetFileNameWithoutExtension(path: fileName) : fileName[..^suffix.Length]) + ".puck")
        );
    }

    public static Command Create() {
        var pathArgument = new Argument<string>(name: "path") {
            Description = "The compiled world definition (puck.world.definition.v1) or cartridge (puck.cartridge.v1) JSON document.",
        };
        var outputOption = new Option<string?>(name: "--output") { Description = "The .puck file to write; defaults to the source compile reads the document from, beside it: <name>.world.json and <name>.cartridge.json as <name>.puck, any other <stem>.json as <stem>.puck." };
        var overwriteOption = new Option<bool>(name: "--overwrite") { Description = "Overwrite destination file if it already exists." };
        var embeddingsOption = new Option<string?>(name: "--embeddings") { Description = "Optional companion embedding lock file (.embeddings.json) for resolving vector literals." };

        var command = new Command(
            description: "Write a compiled world or cartridge document back out as .puck source, for inspection.",
            name: "decompile"
        ) {
            pathArgument,
            outputOption,
            overwriteOption,
            embeddingsOption,
        };

        command.Detail(detail: """
            The document's own schema picks the decompiler: a world definition reads back through the one the engine's
            in-play save uses, a cartridge through the cartridge decompiler. A world's import paths resolve relative to
            the written source, so a round trip writes the .puck beside the JSON it came from. Without --embeddings, the
            embedding lock beside the output, or else beside the document, turns vector cells back into their authored
            text literals.

            Exit codes: 0 written; 2 a missing, unreadable or non-JSON document, a schema that is neither a world nor a
            cartridge, a document that cannot be decompiled, or an output that exists without --overwrite or cannot be
            written.
            """);

        command.SetAction(action: parseResult => Run(
            embeddings: parseResult.GetValue(option: embeddingsOption),
            output: parseResult.GetValue(option: outputOption),
            overwrite: parseResult.GetValue(option: overwriteOption),
            path: parseResult.GetRequiredValue(argument: pathArgument)
        ));

        return command;
    }
}
