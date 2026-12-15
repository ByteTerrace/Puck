using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Composition;

// Byte coordinates in a completed compile. No syntax, source text or second document survives the pass.
// A literal is eligible only at a direct, opaque text member of the generated document model. Let values,
// names, references, paths, hashes, interpolations and repeated uses must go through ordinary lowering.
internal readonly record struct WorldCompiledLiteral(int Input, int Source, int Output, int Length) {
    private sealed class Route {
        public readonly Dictionary<string, Route> Children = new(StringComparer.Ordinal);
        public (int Input, int Source, int Length)? Literal;
    }

    public static WorldCompiledLiteral[] Index(WorldCompilation compilation, WorldCompiledSource compiled) {
        try {
            return LocateLiterals(compilation, compiled);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) {
            // Indexing is optional. Losing a source after compilation, or exceeding the reader's
            // nesting limit, must leave the successful compile usable.
            return [];
        }
    }

    private static WorldCompiledLiteral[] LocateLiterals(WorldCompilation compilation, WorldCompiledSource compiled) {
        if (compiled.Document is not { } document || !compiled.EmitsDocument || compiled.Worlds.Count != 0 ||
            compiled.Tests.Count != 0 || compilation.Diagnostics.Any()) { return []; }

        var inputs = new Dictionary<string, int>(Puck.Abstractions.PuckPaths.Comparer);
        for (var index = 0; index < compiled.Inputs.Count; index++) {
            var input = compiled.Inputs[index];
            if (input.Kind == CompileInputKind.Content && input.Path.EndsWith(".puck", StringComparison.OrdinalIgnoreCase)) {
                inputs[Puck.Abstractions.PuckPaths.Normalize(input.Path)] = index;
            }
        }
        var files = new Dictionary<int, (string Text, byte[] Bytes, int Start)>();
        var root = new Route();
        foreach (var (pointer, origin) in compilation.SourceMap.Values(DocumentValueForm.Text)) {
            if (origin.ValueSpan is not { } span || origin.SourcePath is not { } path ||
                !inputs.TryGetValue(Puck.Abstractions.PuckPaths.Normalize(path), out var input)) { continue; }
            var steps = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (!IsLiteralMember(steps)) { continue; }
            if (!files.TryGetValue(input, out var file)) {
                var bytes = CompileInputs.ReadAllBytes(compiled.Inputs[input].Path);
                if (ContentPin.Compute(bytes).Hex != compiled.Inputs[input].ContentHash) { return []; }
                var start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
                var text = Encoding.UTF8.GetString(bytes.AsSpan(start));
                if (Encoding.UTF8.GetByteCount(text) != bytes.Length - start) { continue; }
                files[input] = file = (text, bytes, start);
            }
            // A value passed through a binding can carry its use's source span. Require a plain
            // assignment at the exact property and the literal bytes emitted at its exact pointer.
            if (span.Offset < 0 || span.Offset > file.Text.Length - span.Length || span.Length < 2) { continue; }
            var prefix = file.Text.AsSpan(0, span.Offset).TrimEnd();
            if (!prefix.EndsWith(":") || !prefix[..^1].TrimEnd().EndsWith(steps[^1], StringComparison.Ordinal)) { continue; }
            var source = file.Start + Encoding.UTF8.GetByteCount(file.Text.AsSpan(0, span.Offset));
            var length = Encoding.UTF8.GetByteCount(file.Text.AsSpan(span.Offset, span.Length));
            if (!Plain(file.Bytes.AsSpan(source, length))) { continue; }
            var route = root;
            foreach (var step in steps) {
                if (!route.Children.TryGetValue(step, out var child)) { route.Children[step] = child = new Route(); }
                route = child;
            }
            route.Literal = (input, source, length);
        }

        if (root.Children.Count == 0) { return []; }
        var reader = new Utf8JsonReader(document);
        if (!reader.Read()) { return []; }
        var sites = new List<WorldCompiledLiteral>();
        Locate(ref reader, root, files, document, sites);
        return [.. sites.GroupBy(static site => (site.Input, site.Source)).Where(static group => group.Count() == 1)
            .Select(static group => group.First()).OrderBy(static site => site.Output)];
    }

    private static bool IsLiteralMember(string[] steps) {
        var type = typeof(WorldDefinition);
        WorldModelMember? member = null;
        foreach (var step in steps) {
            if (WorldModelShape.Of(type) is not { } shape) { return false; }
            if (shape.ElementType is { } element && int.TryParse(step, NumberStyles.None, CultureInfo.InvariantCulture, out _)) {
                type = element;
                member = null;
                continue;
            }
            member = shape.Members.FirstOrDefault(field => field.Name == step);
            if (member is null) { return false; }
            type = member.Type;
        }
        return type == typeof(string) && member is { TextPurpose: "literal text", NameField: null };
    }

    private static void Locate(ref Utf8JsonReader reader, Route route, Dictionary<int, (string Text, byte[] Bytes, int Start)> files,
        byte[] document, List<WorldCompiledLiteral> sites) {
        if (reader.TokenType == JsonTokenType.StartObject) {
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
                var key = reader.GetString()!;
                _ = reader.Read();
                if (route.Children.TryGetValue(key, out var child)) { Locate(ref reader, child, files, document, sites); }
                else { reader.Skip(); }
            }
        } else if (reader.TokenType == JsonTokenType.StartArray) {
            var index = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) {
                if (route.Children.TryGetValue(index.ToString(CultureInfo.InvariantCulture), out var child)) {
                    Locate(ref reader, child, files, document, sites);
                } else { reader.Skip(); }
                index++;
            }
        } else if (reader.TokenType == JsonTokenType.String && route.Literal is { } literal &&
            reader.BytesConsumed - reader.TokenStartIndex == literal.Length &&
            files[literal.Input].Bytes.AsSpan(literal.Source, literal.Length).SequenceEqual(document.AsSpan((int)reader.TokenStartIndex, literal.Length))) {
            sites.Add(new(literal.Input, literal.Source, (int)reader.TokenStartIndex, literal.Length));
        }
    }

    // Strings that have the same simple quoted spelling in source and compact output. Escaped,
    // interpolated or reserved spellings always go back to the lexer and the ordinary diagnostics.
    private static bool Plain(ReadOnlySpan<byte> token) {
        if (token.Length < 3 || token[0] != '"' || token[^1] != '"') { return false; }
        foreach (var value in token[1..^1]) {
            if (value < 32 || value >= 127 || value is (byte)'"' or (byte)'\\' or (byte)'`' or (byte)'$' or (byte)'{' or (byte)'}') { return false; }
        }
        return token.SequenceEqual(WorldDefinitionFileSource.Compact(JsonValue.Create(Encoding.UTF8.GetString(token[1..^1]))));
    }

    public static bool TryEdit(WorldCompiledSource prior, out WorldCompiledSource? compiled) {
        compiled = null;
        if (prior.Document is not { } document) { return false; }
        using var source = new MemoryStream(document, writable: false);
        return TryEdit(prior, source, document.Length, out compiled);
    }

    // Read only the old values needed for the source proof. The rest of a persisted document
    // goes directly into its final destination, even when the replacement lengths differ.
    public static bool TryEdit(WorldCompiledSource prior, Stream source, int length, out WorldCompiledSource? compiled) {
        var start = source.Position;
        if (TryLiterals(prior, source, length, out compiled)) { return true; }
        source.Position = start;
        if (prior.Declarations is not { } declarations) { return false; }
        try {
            return declarations.TryEdit(prior, source, length, out compiled);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    private static bool TryLiterals(WorldCompiledSource prior, Stream source, int length, out WorldCompiledSource? compiled) {
        compiled = null;
        if (prior.Literals.Length == 0 || prior.Worlds.Count != 0 || prior.Tests.Count != 0) { return false; }
        var start = source.Position;
        var inputs = prior.Inputs.ToArray();
        var next = prior.Literals.ToArray();
        var files = new Dictionary<int, byte[]>();
        var edited = 0;
        try {
            for (var index = 0; index < inputs.Length; index++) {
                var old = inputs[index];
                var current = old.ReadCurrent();
                if (old == current) { continue; }
                if (old.Kind != CompileInputKind.Content || current.Kind != CompileInputKind.Content ||
                    !prior.Literals.Any(item => item.Input == index)) { return false; }
                var bytes = CompileInputs.ReadAllBytes(current.Path);
                if (ContentPin.Compute(bytes).Hex != current.ContentHash ||
                    !Prove(prior, source, start, length, index, bytes, next, ref edited)) { return false; }
                inputs[index] = current;
                files.Add(index, bytes);
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return false;
        }
        if (edited == 0 || !CompileInputs.Stand(inputs)) { return false; }

        // The old output positions are in document order. Each new value shifts the following
        // positions by exactly its own change in length, independently of source-file order.
        var size = (long)length;
        for (var i = 0; i < next.Length; i++) { size += next[i].Length - prior.Literals[i].Length; }
        if (size <= 0 || size > Array.MaxLength) { return false; }
        var result = new byte[(int)size];
        source.Position = start;
        var from = 0;
        var at = 0;
        for (var i = 0; i < next.Length; i++) {
            var old = prior.Literals[i];
            if (old.Output < from || old.Length < 0 || old.Output > length - old.Length) { return false; }
            next[i] = next[i] with { Output = at + old.Output - from };
            if (!files.TryGetValue(old.Input, out var file)) { continue; }
            source.ReadExactly(result.AsSpan(at, old.Output - from));
            at += old.Output - from;
            file.AsSpan(next[i].Source, next[i].Length).CopyTo(result.AsSpan(at));
            at += next[i].Length;
            from = old.Output + old.Length;
            source.Position = start + from;
        }
        source.ReadExactly(result.AsSpan(at));
        compiled = prior with { Inputs = inputs, Document = result, Literals = next, Declarations = prior.Declarations?.Move(prior.Literals, next, inputs) };
        WorldBootWork.Count(WorldBootWork.CompiledLiterals, edited);
        return true;
    }

    // Restore only the indexed tokens to their previous spellings. The reconstructed input must
    // hash to the exact bytes of the old compile, including every comment, delimiter and import.
    // Changes outside these spans, a new expression or a damaged position therefore miss safely.
    private static bool Prove(WorldCompiledSource prior, Stream source, long start, int length, int input, byte[] file, WorldCompiledLiteral[] next, ref int edited) {
        var restored = new ArrayBufferWriter<byte>(Math.Max(1, file.Length));
        var at = 0;
        foreach (var i in Enumerable.Range(0, next.Length).Where(i => next[i].Input == input).OrderBy(i => next[i].Source)) {
            var old = prior.Literals[i];
            if (old.Source < restored.WrittenCount || old.Output < 0 || old.Length <= 0 ||
                old.Output > length - old.Length) { return false; }
            var gap = old.Source - restored.WrittenCount;
            if (gap >= file.Length - at) { return false; }
            restored.Write(file.AsSpan(at, gap));
            at += gap;
            if (file[at] != '"') { return false; }
            var stop = file.AsSpan(at + 1).IndexOf((byte)'"');
            if (stop < 0) { return false; }
            var token = file.AsSpan(at, stop + 2);
            var original = restored.GetSpan(old.Length)[..old.Length];
            source.Position = start + old.Output;
            source.ReadExactly(original);
            if (!Plain(token) || !Plain(original)) { return false; }
            if (!token.SequenceEqual(original)) { edited++; }
            restored.Advance(old.Length);
            next[i] = old with { Source = at, Length = token.Length };
            at += token.Length;
        }
        restored.Write(file.AsSpan(at));
        return ContentPin.Compute(restored.WrittenSpan).Hex == prior.Inputs[input].ContentHash;
    }
}
