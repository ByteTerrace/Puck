using Puck.Abstractions.Documents;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Transpiler.Diagnostics;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.Transpiler.Lowering;

public sealed partial class DocumentKeptEvaluations {
    [ThreadStatic]
    private static List<ScalarKind>? ScalarScratch;
    [ThreadStatic]
    private static List<string>? TextScratch;

    // Results and prefixes carry the same scalar kinds and source metadata across a copy or a process boundary.
    private readonly record struct KeptValue(EncodedValue Encoding, Mark[] Marks) {
        public long Weight {
            get {
                var weight = Encoding.Weight;
                foreach (var mark in Marks) { weight += 32L + (56L * (mark.Origins?.Length ?? 0)); }
                return weight;
            }
        }

        public JsonNode? Materialize(DocumentScope scope) {
            var value = Encoding.Decode();
            var marks = Marks;
            if (marks.Length == 0) { return value; }
            var nodeIndex = 0;
            var markIndex = 0;
            Apply(node: value);
            return value;

            void Apply(JsonNode? node) {
                if ((markIndex < marks.Length) && (marks[markIndex].Index == nodeIndex)) {
                    var mark = marks[markIndex++];
                    if ((mark.WrittenBeside is { } directory) && (node is JsonValue text)) { scope.Budget.NoteWrittenBeside(directory: directory, value: text); }
                    if ((mark.Origins is { } origins) && (node is JsonObject originObject)) {
                        var owners = DocumentLowering.MemberOrigins(scope: scope);
                        if (Proving) { NoteProofInsertion(table: owners, key: originObject); }
                        owners[originObject] = new(collection: origins, comparer: StringComparer.Ordinal);
                    }
                }
                nodeIndex++;
                switch (node) {
                    case JsonArray array:
                        foreach (var element in array) { Apply(node: element); }
                        break;
                    case JsonObject obj:
                        foreach (var (_, member) in obj) { Apply(node: member); }
                        break;
                }
            }
        }

        public void Write(BinaryWriter writer) {
            Encoding.Write(writer: writer);
            writer.Write(value: Marks.Length);
            foreach (var mark in Marks) {
                writer.Write(value: mark.Index);
                WriteOptionalText(writer: writer, text: mark.WrittenBeside);
                writer.Write(value: mark.Origins is not null);
                if (mark.Origins is not { } origins) { continue; }
                writer.Write(value: origins.Length);
                foreach (var (name, (path, span)) in origins) {
                    writer.Write(value: name);
                    WriteOptionalText(writer: writer, text: path);
                    span.Write(writer: writer);
                }
            }
        }

        public static KeptValue Read(BinaryReader reader) {
            var value = EncodedValue.Read(reader: reader);
            var marks = new Mark[ReadCount(reader: reader)];
            for (var index = 0; index < marks.Length; index++) {
                var node = reader.ReadInt32();
                var beside = ReadOptionalText(reader: reader);
                KeyValuePair<string, (string?, SourceSpan)>[]? origins = null;
                if (reader.ReadBoolean()) {
                    origins = new KeyValuePair<string, (string?, SourceSpan)>[ReadCount(reader: reader)];
                    for (var origin = 0; origin < origins.Length; origin++) {
                        origins[origin] = new(reader.ReadString(), (ReadOptionalText(reader: reader), SourceSpan.Read(reader: reader)));
                    }
                }
                marks[index] = new Mark(Index: node, WrittenBeside: beside, Origins: origins);
            }
            return new KeptValue(Encoding: value, Marks: marks);
        }
    }

    private static KeptValue? KeepValue(DocumentScope scope, JsonNode? value, bool captureOrigins, Recorder? frame = null) {
        List<Mark>? marks = null;
        var scalars = (ScalarScratch ??= []);
        var texts = (TextScratch ??= []);
        var nodes = 0;
        var refused = false;
        var origins = (captureOrigins ? DocumentLowering.MemberOrigins(scope: scope) : null);

        scalars.Clear();
        texts.Clear();
        try {
            Collect(node: value);
            // A refusal's placeholder would serve as a plain value after a copy.
            if (refused || (frame?.OriginTargets.Count > 0)) { return null; }
            return new KeptValue(Encoding: EncodedValue.Encode(node: value, scalars: scalars, texts: texts),
                Marks: (marks is null ? [] : [.. marks]));
        } finally {
            texts.Clear();
        }

        void Collect(JsonNode? node) {
            var written = (((node is JsonValue text) && scope.Budget.TryGetWrittenBeside(directory: out var directory, value: text)) ? directory : null);
            var members = ((node is JsonObject originObject) ? origins?.GetValueOrDefault(key: originObject) : null);
            if (node is JsonObject owned) { frame?.OriginTargets.Remove(item: owned); }

            if ((written is not null) || (members is not null)) {
                (marks ??= []).Add(item: new Mark(Index: nodes, WrittenBeside: written, Origins: (members is null ? null : [.. members])));
            }
            refused |= DocumentLowering.IsRefusedRead(value: node);
            nodes++;
            switch (node) {
                case JsonArray array:
                    foreach (var element in array) { Collect(node: element); }
                    break;
                case JsonObject obj:
                    foreach (var (name, member) in obj) {
                        texts.Add(item: name);
                        Collect(node: member);
                    }
                    break;
                case JsonValue scalar:
                    var kind = ScalarOf(scalar: scalar);
                    refused |= (kind == ScalarKind.Unsupported);
                    if (kind == ScalarKind.Text) { texts.Add(item: scalar.GetValue<string>()); }
                    scalars.Add(item: kind);
                    break;
            }
        }
    }

    // JSON text preserves output order and spelling. The scalar tape preserves the number kind consumers can
    // inspect and the distinction between native and JsonElement-backed values.
    private enum ScalarKind : byte { Text, Boolean, Int64, Int32, Double, Decimal, Single, UInt32, UInt64, Int16, UInt16, Byte, SByte, Element, Unsupported }

    private static ScalarKind ScalarOf(JsonValue scalar) {
        if (scalar.TryGetValue<JsonElement>(value: out var element)) {
            return (element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                ? ScalarKind.Element : ScalarKind.Unsupported;
        }
        if (scalar.TryGetValue<string>(value: out _)) { return ScalarKind.Text; }
        if (scalar.TryGetValue<long>(value: out _)) { return ScalarKind.Int64; }
        if (scalar.TryGetValue<double>(value: out var real)) { return (double.IsFinite(d: real) ? ScalarKind.Double : ScalarKind.Unsupported); }
        if (scalar.TryGetValue<decimal>(value: out _)) { return ScalarKind.Decimal; }
        if (scalar.TryGetValue<bool>(value: out _)) { return ScalarKind.Boolean; }
        if (scalar.TryGetValue<int>(value: out _)) { return ScalarKind.Int32; }
        if (scalar.TryGetValue<float>(value: out var single)) { return (float.IsFinite(f: single) ? ScalarKind.Single : ScalarKind.Unsupported); }
        if (scalar.TryGetValue<uint>(value: out _)) { return ScalarKind.UInt32; }
        if (scalar.TryGetValue<ulong>(value: out _)) { return ScalarKind.UInt64; }
        if (scalar.TryGetValue<short>(value: out _)) { return ScalarKind.Int16; }
        if (scalar.TryGetValue<ushort>(value: out _)) { return ScalarKind.UInt16; }
        if (scalar.TryGetValue<byte>(value: out _)) { return ScalarKind.Byte; }
        if (scalar.TryGetValue<sbyte>(value: out _)) { return ScalarKind.SByte; }
        return ScalarKind.Unsupported;
    }

    private readonly struct EncodedValue(byte[]? json, ScalarKind[]? scalars, string[]? texts) {
        public long Weight {
            get {
                var weight = (json?.Length ?? 0) + (scalars?.Length ?? 0) + (8L * (texts?.Length ?? 0));
                foreach (var text in texts ?? []) { weight += 2L * text.Length; }
                return weight;
            }
        }

        public void Write(BinaryWriter writer) {
            writer.Write(value: json is not null);
            if (json is null) { return; }
            writer.Write(value: json.Length);
            writer.Write(buffer: json);
            writer.Write(value: scalars?.Length ?? 0);
            writer.Write(buffer: MemoryMarshal.AsBytes(span: scalars.AsSpan()));
            writer.Write(value: texts?.Length ?? 0);
            foreach (var text in texts ?? []) { writer.Write(value: text); }
        }

        public static EncodedValue Read(BinaryReader reader) {
            if (!reader.ReadBoolean()) { return default; }
            var json = reader.ReadBytes(count: ReadCount(reader: reader));
            var scalars = new ScalarKind[ReadCount(reader: reader)];

            reader.BaseStream.ReadExactly(buffer: MemoryMarshal.AsBytes(span: scalars.AsSpan()));
            return new EncodedValue(json: json, scalars: (scalars.Length == 0 ? null : scalars), texts: ReadTexts(reader: reader));
        }

        public void AppendTo(XxHash128 hash) {
            AppendCount(count: (json?.Length ?? -1), hash: hash);
            hash.Append(source: json.AsSpan());
            AppendCount(count: (scalars?.Length ?? -1), hash: hash);
            hash.Append(source: MemoryMarshal.AsBytes(span: scalars.AsSpan()));
            AppendCount(count: (texts?.Length ?? 0), hash: hash);
            foreach (var text in texts ?? []) { DocumentCatalogDigests.AppendText(text: text, hash: hash); }
        }

        public static EncodedValue Encode(JsonNode? node, List<ScalarKind> scalars, List<string> texts) {
            if (node is null) { return default; }
            var bytes = CanonicalJsonDocument.Write(options: default, newline: false, state: node, write: static (writer, node) => node.WriteTo(writer: writer));
            return new EncodedValue(json: bytes, scalars: (scalars.Count == 0 ? null : scalars.ToArray()), texts: (texts.Count == 0 ? null : texts.ToArray()));
        }

        public JsonNode? Decode() {
            if (json is null) { return null; }
            var reader = new Utf8JsonReader(jsonData: json);
            var scalar = 0;
            var text = 0;

            _ = reader.Read();
            return Decode(reader: ref reader, scalar: ref scalar, text: ref text);
        }

        private JsonNode? Decode(ref Utf8JsonReader reader, ref int scalar, ref int text) {
            switch (reader.TokenType) {
                case JsonTokenType.Null:
                    return null;
                case JsonTokenType.StartObject:
                    var obj = new JsonObject();

                    while (reader.Read() && (reader.TokenType != JsonTokenType.EndObject)) {
                        var name = texts![text++];

                        _ = reader.Read();
                        obj.Add(propertyName: name, value: Decode(reader: ref reader, scalar: ref scalar, text: ref text));
                    }
                    return obj;
                case JsonTokenType.StartArray:
                    var array = new JsonArray();

                    while (reader.Read() && (reader.TokenType != JsonTokenType.EndArray)) {
                        array.Add(item: Decode(reader: ref reader, scalar: ref scalar, text: ref text));
                    }
                    return array;
                default:
                    return scalars![scalar++] switch {
                        ScalarKind.Text => JsonValue.Create(value: texts![text++]),
                        ScalarKind.Boolean => JsonValue.Create(value: reader.GetBoolean()),
                        ScalarKind.Int64 => JsonValue.Create(value: reader.GetInt64()),
                        ScalarKind.Int32 => JsonValue.Create(value: reader.GetInt32()),
                        ScalarKind.Double => JsonValue.Create(value: reader.GetDouble()),
                        ScalarKind.Decimal => JsonValue.Create(value: reader.GetDecimal()),
                        ScalarKind.Single => JsonValue.Create(value: reader.GetSingle()),
                        ScalarKind.UInt32 => JsonValue.Create(value: reader.GetUInt32()),
                        ScalarKind.UInt64 => JsonValue.Create(value: reader.GetUInt64()),
                        ScalarKind.Int16 => JsonValue.Create(value: reader.GetInt16()),
                        ScalarKind.UInt16 => JsonValue.Create(value: reader.GetUInt16()),
                        ScalarKind.Byte => JsonValue.Create(value: reader.GetByte()),
                        ScalarKind.SByte => JsonValue.Create(value: reader.GetSByte()),
                        ScalarKind.Element => JsonNode.Parse(utf8Json: json.AsSpan(start: (int)reader.TokenStartIndex, length: (int)(reader.BytesConsumed - reader.TokenStartIndex))),
                        _ => throw new InvalidOperationException(message: "The kept value contains an unsupported scalar kind."),
                    };
            }
        }
    }
}
