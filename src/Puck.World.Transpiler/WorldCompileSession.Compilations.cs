using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.World.Transpiler.Lowering;

namespace Puck.World.Transpiler;

public sealed partial class WorldCompileSession {
    /// <summary>Compiles a source file's text as <see cref="Compile"/> does, and serves the whole compilation (its
    /// documents, source maps, diagnostics, acknowledgements and test worlds) from a persisted compile of the same text
    /// whose every other input still holds, so a caller that reports a compile (<c>puck compile</c>) skips the
    /// lowering when nothing it read moved. A successful compile is persisted for the next process.</summary>
    /// <remarks>A served compilation holds no parsed tree (<see cref="WorldCompilation.Document"/> is
    /// <see langword="null"/>) and no asset context, so a caller that reads either, or refreshes an asset lock, compiles
    /// with <see cref="Compile"/>. Its <see cref="WorldCompilation.EvaluationWork"/> is the work the held compile
    /// charged, all of it counted and none done (<see cref="WorldCompilation.KeptWork"/>). Every node it returns is its
    /// caller's own.</remarks>
    /// <param name="source">The file's text, as the caller read it.</param>
    /// <param name="sourcePath">The file the text came from.</param>
    /// <param name="imports">What the import graph is worth to this compile.</param>
    /// <param name="allowMultiple">Whether the caller accepts every emitted world through <see cref="WorldCompilation.Worlds"/>.</param>
    /// <param name="includeTests">Whether to lower test blocks into generated worlds.</param>
    /// <returns>The compilation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sourcePath"/> is empty.</exception>
    public WorldCompilation CompileHeld(string source, string sourcePath, ImportHandling imports = ImportHandling.Validate, bool allowMultiple = false, bool includeTests = true) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: sourcePath);

        // A held compilation is a product of the compiler and of everything it read: the text is compared whole (its
        // pin, written first) and every other fact is asked of the file system, the text's own fact first among them.
        var key = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"compilation\0{Puck.Abstractions.PuckPaths.Key(path: Path.GetFullPath(path: sourcePath))}\0{(int)imports}\0{(allowMultiple ? 1 : 0)}\0{(includeTests ? 1 : 0)}");
        var text = ContentPin.OfText(text: source).Hex;

        using var pass = CompileInputs.Pass();

        WaitForWrites();
        if (ReadPersisted(key: key, read: ReadCompilation, stands: reader => string.Equals(a: reader.ReadString(), b: text, comparisonType: StringComparison.Ordinal) &&
                CompileInputs.Stand(inputs: ReadInputs(reader: reader), provenFrom: 1)) is { } held) {
            WorldBootWork.Count(kind: WorldBootWork.PuckCacheHits);
            return held;
        }

        var compilation = Compile(allowMultiple: allowMultiple, imports: imports, includeTests: includeTests, source: source, sourcePath: sourcePath);

        if (compilation.Success) {
            ScheduleWrite(key: key, write: writer => WriteCompilation(compilation: compilation, text: text, writer: writer));
        }
        return compilation;
    }

    // A compilation in the order ReadCompilation reads it back: the text's pin and the input facts first (what `stands`
    // reads), then everything a reporter of the compile reads.
    private static void WriteCompilation(BinaryWriter writer, string text, WorldCompilation compilation) {
        writer.Write(value: text);
        writer.Write(value: compilation.Inputs.Count);
        foreach (var input in compilation.Inputs) {
            writer.Write(value: input.ContentHash);
            writer.Write(value: ((byte)input.Kind));
            writer.Write(value: input.Path);
        }
        WriteText(text: compilation.Schema, writer: writer);
        writer.Write(value: (compilation.Declaration is not null));
        if (compilation.Declaration is { } declaration) {
            writer.Write(value: declaration.EmitsDocument);
            writer.Write(value: declaration.Worlds.Count);
            foreach (var world in declaration.Worlds) { writer.Write(value: world); }
        }
        writer.Write(value: compilation.EvaluationWork);
        compilation.Acknowledgements.Write(writer: writer);
        writer.Write(value: compilation.Diagnostics.Count);
        foreach (var diagnostic in compilation.Diagnostics) { WriteDiagnostic(diagnostic: diagnostic, writer: writer); }
        writer.Write(value: compilation.DiscoveredEmbeddings.Count);
        foreach (var (space, texts) in compilation.DiscoveredEmbeddings) {
            writer.Write(value: space);
            writer.Write(value: texts.Count);
            foreach (var embedded in texts) { writer.Write(value: embedded); }
        }
        writer.Write(value: compilation.Worlds.Count);
        foreach (var world in compilation.Worlds) {
            writer.Write(value: world.Name);
            writer.Write(value: world.Entry);
            WriteJson(node: world.Json, writer: writer);
            WriteSourceMap(map: world.SourceMap, writer: writer);
            WriteTestWorlds(tests: world.TestWorlds, writer: writer);
        }
        WriteTestWorlds(tests: compilation.TestWorlds, writer: writer);
        // A source that emits one world hands that world's document and map as its own.
        var sharesWorld = ((compilation.Worlds.Count == 1) && ReferenceEquals(objA: compilation.Json, objB: compilation.Worlds[0].Json));

        writer.Write(value: sharesWorld);
        if (!sharesWorld) {
            WriteJson(node: compilation.Json, writer: writer);
            WriteSourceMap(map: compilation.SourceMap, writer: writer);
        }
    }
    private static WorldCompilation ReadCompilation(BinaryReader reader) {
        _ = reader.ReadString();
        var inputs = ReadInputs(reader: reader);
        var schema = ReadText(reader: reader);
        var declaration = (reader.ReadBoolean()
            ? new WorldSourceDeclaration(EmitsDocument: reader.ReadBoolean(), Worlds: ReadStrings(reader: reader))
            : null);
        var work = reader.ReadInt64();
        var acknowledgements = SourceAcknowledgements.Read(reader: reader);
        var diagnostics = new DiagnosticBag();

        for (var count = reader.ReadInt32(); (count > 0); count--) { diagnostics.Report(diagnostic: ReadDiagnostic(reader: reader)); }

        var embeddings = new Dictionary<string, HashSet<string>>(comparer: StringComparer.Ordinal);

        for (var count = reader.ReadInt32(); (count > 0); count--) {
            embeddings[reader.ReadString()] = new HashSet<string>(collection: ReadStrings(reader: reader), comparer: StringComparer.Ordinal);
        }

        var worlds = new WorldOutput[reader.ReadInt32()];

        for (var index = 0; (index < worlds.Length); index++) {
            var name = reader.ReadString();
            var entry = reader.ReadBoolean();

            worlds[index] = new WorldOutput(Entry: entry, Json: (ReadJson(reader: reader) as JsonObject)!, Name: name, SourceMap: ReadSourceMap(reader: reader), TestWorlds: ReadTestWorlds(reader: reader));
        }

        var tests = ReadTestWorlds(reader: reader);
        var sharesWorld = reader.ReadBoolean();
        var json = (sharesWorld ? worlds[0].Json : (ReadJson(reader: reader) as JsonObject));
        var map = (sharesWorld ? worlds[0].SourceMap : ReadSourceMap(reader: reader));

        return new WorldCompilation(Diagnostics: diagnostics, DiscoveredEmbeddings: embeddings, Document: null, Json: json, SourceMap: map, TestWorlds: tests) {
            Acknowledgements = acknowledgements,
            Declaration = declaration,
            EvaluationWork = work,
            Inputs = inputs,
            KeptWork = work,
            Schema = schema,
            Worlds = worlds,
        };
    }

    private static void WriteText(BinaryWriter writer, string? text) {
        writer.Write(value: (text is not null));
        if (text is not null) { writer.Write(value: text); }
    }
    private static string? ReadText(BinaryReader reader) => (reader.ReadBoolean() ? reader.ReadString() : null);
    private static string[] ReadStrings(BinaryReader reader) {
        var strings = new string[reader.ReadInt32()];

        for (var index = 0; (index < strings.Length); index++) { strings[index] = reader.ReadString(); }
        return strings;
    }
    // A document as its compact JSON text, which parses back to a tree writing the same text.
    private static void WriteJson(BinaryWriter writer, JsonNode? node) => WriteText(text: node?.ToJsonString(), writer: writer);
    private static JsonNode? ReadJson(BinaryReader reader) => ((ReadText(reader: reader) is { } text) ? JsonNode.Parse(json: text) : null);
    private static void WriteSpan(BinaryWriter writer, SourceSpan span) {
        writer.Write(value: span.Offset);
        writer.Write(value: span.Length);
        writer.Write(value: span.Line);
        writer.Write(value: span.Column);
    }
    private static SourceSpan ReadSpan(BinaryReader reader) => new(Offset: reader.ReadInt32(), Length: reader.ReadInt32(), Line: reader.ReadInt32(), Column: reader.ReadInt32());
    private static void WriteSourceMap(BinaryWriter writer, SourceMap map) {
        var entries = map.Snapshot();

        writer.Write(value: entries.Count);
        foreach (var (pointer, origin) in entries) {
            writer.Write(value: pointer);
            WriteSpan(span: origin.Span, writer: writer);
            WriteText(text: origin.SourcePath, writer: writer);
            WriteText(text: origin.ModuleInstancePath, writer: writer);
            writer.Write(value: origin.DefinesNode);
            writer.Write(value: (origin.ValueSpan is not null));
            if (origin.ValueSpan is { } value) { WriteSpan(span: value, writer: writer); }
            writer.Write(value: ((byte)origin.ValueForm));
        }
    }
    private static SourceMap ReadSourceMap(BinaryReader reader) {
        var count = reader.ReadInt32();
        var entries = new Dictionary<string, SourceOrigin>(capacity: count, comparer: StringComparer.Ordinal);

        for (var index = 0; (index < count); index++) {
            var pointer = reader.ReadString();
            var span = ReadSpan(reader: reader);
            var sourcePath = ReadText(reader: reader);
            var moduleInstancePath = ReadText(reader: reader);
            var definesNode = reader.ReadBoolean();
            SourceSpan? value = (reader.ReadBoolean() ? ReadSpan(reader: reader) : null);

            entries[pointer] = new SourceOrigin(ModuleInstancePath: moduleInstancePath, SourcePath: sourcePath, Span: span) {
                DefinesNode = definesNode,
                ValueForm = ((DocumentValueForm)reader.ReadByte()),
                ValueSpan = value,
            };
        }

        var map = new SourceMap();

        map.Restore(snapshot: entries);
        return map;
    }
    private static void WriteDiagnostic(BinaryWriter writer, Diagnostic diagnostic) {
        writer.Write(value: diagnostic.Code);
        writer.Write(value: diagnostic.Message);
        writer.Write(value: ((byte)diagnostic.Severity));
        WriteSpan(span: diagnostic.Span, writer: writer);
        WriteText(text: diagnostic.SourcePath, writer: writer);

        var links = (diagnostic.Related?.Chain().ToArray() ?? []);

        writer.Write(value: links.Length);
        foreach (var link in links) {
            WriteText(text: link.SourcePath, writer: writer);
            WriteSpan(span: link.Span, writer: writer);
            writer.Write(value: link.Message);
        }
    }
    private static Diagnostic ReadDiagnostic(BinaryReader reader) {
        var code = reader.ReadString();
        var message = reader.ReadString();
        var severity = ((DiagnosticSeverity)reader.ReadByte());
        var span = ReadSpan(reader: reader);
        var sourcePath = ReadText(reader: reader);
        var links = new (string? SourcePath, SourceSpan Span, string Message)[reader.ReadInt32()];

        for (var index = 0; (index < links.Length); index++) {
            links[index] = (ReadText(reader: reader), ReadSpan(reader: reader), reader.ReadString());
        }

        DiagnosticRelated? related = null;

        // The chain is written innermost first; each link is built over the one that encloses it.
        for (var index = (links.Length - 1); (index >= 0); index--) {
            related = new DiagnosticRelated(Message: links[index].Message, Next: related, SourcePath: links[index].SourcePath, Span: links[index].Span);
        }
        return new Diagnostic(Code: code, Message: message, Severity: severity, Span: span) { Related = related, SourcePath = sourcePath };
    }
    private static void WriteTestWorlds(BinaryWriter writer, IReadOnlyList<WorldTestWorld> tests) {
        writer.Write(value: tests.Count);
        foreach (var test in tests) {
            writer.Write(value: test.Name);
            writer.Write(value: test.Test);
            WriteText(text: test.Subject, writer: writer);
            WriteJson(node: test.Json, writer: writer);
            writer.Write(value: test.Siblings.Count);
            foreach (var sibling in test.Siblings) {
                writer.Write(value: sibling.Name);
                WriteJson(node: sibling.Json, writer: writer);
            }
            writer.Write(value: WorldTestForeign.ToJson(expectations: test.Foreign));
        }
    }
    private static WorldTestWorld[] ReadTestWorlds(BinaryReader reader) {
        var tests = new WorldTestWorld[reader.ReadInt32()];

        for (var index = 0; (index < tests.Length); index++) {
            var name = reader.ReadString();
            var test = reader.ReadString();
            var subject = ReadText(reader: reader);
            var json = (ReadJson(reader: reader) as JsonObject)!;
            var siblings = new WorldTestSibling[reader.ReadInt32()];

            for (var at = 0; (at < siblings.Length); at++) {
                var siblingName = reader.ReadString();

                siblings[at] = new WorldTestSibling(Json: (ReadJson(reader: reader) as JsonObject)!, Name: siblingName);
            }
            tests[index] = new WorldTestWorld(Json: json, Name: name, Subject: subject, Test: test) { Foreign = WorldTestForeign.FromJson(json: reader.ReadString()), Siblings = siblings };
        }
        return tests;
    }
}
