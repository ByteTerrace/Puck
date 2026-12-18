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

    // A kept result, a value an evaluation made or the JSON an expansion wrote into its overlay (Node), with the source
    // metadata its scalars and objects carry, across a process boundary as well as within one.
    private readonly record struct KeptValue(EncodedValue Encoding, Mark[] Marks, bool Node) {
        public long Weight {
            get {
                var weight = Encoding.Weight;

                foreach (var mark in Marks) { weight += (32L + (56L * (mark.Origins?.Length ?? 0))); }
                return weight;
            }
        }

        // The result as it was kept: a value, or for an expansion a new overlay node.
        public object? Materialize(DocumentScope scope) => (Node ? MaterializeNode(scope: scope) : MaterializeValue(scope: scope));

        private DocumentValue? MaterializeValue(DocumentScope scope) {
            var marks = Marks;
            var markIndex = 0;

            // Only a string carries a mark, and strings are decoded in the order their marks were taken.
            return Encoding.DecodeValue(made: (index, text) => {
                if ((markIndex < marks.Length) && (marks[markIndex].Index == index)) {
                    if (marks[markIndex++].WrittenBeside is { } directory) { scope.Budget.NoteWrittenBeside(directory: directory, value: text); }
                }
            });
        }
        private JsonNode? MaterializeNode(DocumentScope scope) {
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

                    if ((mark.Origins is { } origins) && (node is JsonObject originObject)) {
                        var owners = DocumentLowering.MemberOrigins(scope: scope);

                        if (Proving) { NoteProofInsertion(key: originObject, table: owners); }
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
            writer.Write(value: Node);
            Encoding.Write(writer: writer);
            writer.Write(value: Marks.Length);
            foreach (var mark in Marks) {
                writer.Write(value: mark.Index);
                WriteOptionalText(writer: writer, text: mark.WrittenBeside);
                writer.Write(value: (mark.Origins is not null));
                if (mark.Origins is not { } origins) { continue; }
                writer.Write(value: origins.Length);
                foreach (var (name, (path, span)) in origins) {
                    writer.Write(value: name);
                    WriteOptionalText(text: path, writer: writer);
                    span.Write(writer: writer);
                }
            }
        }
        public static KeptValue Read(BinaryReader reader) {
            var node = reader.ReadBoolean();
            var value = EncodedValue.Read(reader: reader);
            var marks = new Mark[ReadCount(reader: reader)];

            for (var index = 0; (index < marks.Length); index++) {
                var at = reader.ReadInt32();
                var beside = ReadOptionalText(reader: reader);
                KeyValuePair<string, (string?, SourceSpan)>[]? origins = null;

                if (reader.ReadBoolean()) {
                    origins = new KeyValuePair<string, (string?, SourceSpan)>[ReadCount(reader: reader)];
                    for (var origin = 0; (origin < origins.Length); origin++) {
                        origins[origin] = new(key: reader.ReadString(), value: (ReadOptionalText(reader: reader), SourceSpan.Read(reader: reader)));
                    }
                }
                marks[index] = new Mark(Index: at, Origins: origins, WrittenBeside: beside);
            }
            return new KeptValue(Encoding: value, Marks: marks, Node: node);
        }
    }

    // Keeps a result: a value an evaluation made, with the directories its strings were written beside, or the JSON an
    // expansion wrote, with the sources its objects' members came from. Null when it holds what no record can carry
    // (a refusal's placeholder, an unsupported scalar, or an origin target the expansion has not finished).
    private static KeptValue? KeepValue(DocumentScope scope, object? value, bool captureOrigins, Recorder? frame = null) => ((value is JsonNode node)
        ? KeepNode(captureOrigins: captureOrigins, frame: frame, scope: scope, value: node)
        : KeepDocumentValue(scope: scope, value: ((DocumentValue?)value)));

    // The most work a kept value may expand to: a value its record would write out larger than a record holds is
    // evaluated again rather than kept, refused here by its charge before anything is written.
    private const long MaxKeptValueWork = (4L << 20);

    private static KeptValue? KeepDocumentValue(DocumentScope scope, DocumentValue? value) {
        if ((value?.Work ?? 0L) > MaxKeptValueWork) { return null; }
        List<Mark>? marks = null;
        var scalars = (ScalarScratch ??= []);
        var texts = (TextScratch ??= []);
        var nodes = 0;
        var refused = false;

        scalars.Clear();
        texts.Clear();
        try {
            Collect(value: value);
            if (refused) { return null; }
            return new KeptValue(Encoding: EncodedValue.Encode(scalars: scalars, texts: texts, value: value), Marks: ((marks is null) ? [] : [.. marks]), Node: false);
        } finally {
            texts.Clear();
        }

        void Collect(DocumentValue? value) {
            if (scope.Budget.TryGetWrittenBeside(directory: out var directory, value: value)) {
                (marks ??= []).Add(item: new Mark(Index: nodes, Origins: null, WrittenBeside: directory));
            }
            refused |= DocumentLowering.IsRefusedRead(value: value);
            nodes++;
            switch (value) {
                case DocumentArray array:
                    foreach (var element in array.Items) { Collect(value: element); }
                    break;
                case DocumentObject obj:
                    foreach (var (name, member) in obj) {
                        texts.Add(item: name);
                        Collect(value: member);
                    }
                    break;
                case DocumentPrimitive scalar:
                    var kind = ScalarOf(primitive: scalar);
                    refused |= (kind == ScalarKind.Unsupported);
                    if (kind == ScalarKind.Text) { texts.Add(item: scalar.GetValue<string>()); }
                    scalars.Add(item: kind);
                    break;
            }
        }
    }
    private static KeptValue? KeepNode(DocumentScope scope, JsonNode? value, bool captureOrigins, Recorder? frame) {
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
                Marks: ((marks is null) ? [] : [.. marks]), Node: true);
        } finally {
            texts.Clear();
        }

        void Collect(JsonNode? node) {
            var members = ((node is JsonObject originObject) ? origins?.GetValueOrDefault(key: originObject) : null);

            if (node is JsonObject owned) { frame?.OriginTargets.Remove(item: owned); }

            if (members is not null) {
                (marks ??= []).Add(item: new Mark(Index: nodes, Origins: [.. members], WrittenBeside: null));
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

    // A primitive's scalar kind, read from the type it was made with rather than by probing (and boxing) its value.
    private static ScalarKind ScalarOf(DocumentPrimitive primitive) => primitive.Held switch {
        TypeCode.Object => ScalarKind.Element,
        TypeCode.String => ScalarKind.Text,
        TypeCode.Int64 => ScalarKind.Int64,
        TypeCode.Double => ScalarKind.Double,
        TypeCode.Decimal => ScalarKind.Decimal,
        TypeCode.Boolean => ScalarKind.Boolean,
        TypeCode.Int32 => ScalarKind.Int32,
        TypeCode.Single => ScalarKind.Single,
        TypeCode.UInt32 => ScalarKind.UInt32,
        TypeCode.UInt64 => ScalarKind.UInt64,
        TypeCode.Int16 => ScalarKind.Int16,
        TypeCode.UInt16 => ScalarKind.UInt16,
        TypeCode.Byte => ScalarKind.Byte,
        TypeCode.SByte => ScalarKind.SByte,
        _ => ScalarKind.Unsupported,
    };
    private static ScalarKind ScalarOf(JsonValue scalar) {
        if (scalar.TryGetValue<JsonElement>(value: out var element)) {
            return ((element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                ? ScalarKind.Element : ScalarKind.Unsupported);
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
                var weight = (((json?.Length ?? 0) + (scalars?.Length ?? 0)) + (8L * (texts?.Length ?? 0)));

                foreach (var text in (texts ?? [])) { weight += (2L * text.Length); }
                return weight;
            }
        }

        public void Write(BinaryWriter writer) {
            writer.Write(value: (json is not null));
            if (json is null) { return; }
            writer.Write(value: json.Length);
            writer.Write(buffer: json);
            writer.Write(value: (scalars?.Length ?? 0));
            writer.Write(buffer: MemoryMarshal.AsBytes(span: scalars.AsSpan()));
            writer.Write(value: (texts?.Length ?? 0));
            foreach (var text in (texts ?? [])) { writer.Write(value: text); }
        }
        public static EncodedValue Read(BinaryReader reader) {
            if (!reader.ReadBoolean()) { return default; }
            var json = reader.ReadBytes(count: ReadCount(reader: reader));
            var scalars = new ScalarKind[ReadCount(reader: reader)];

            reader.BaseStream.ReadExactly(buffer: MemoryMarshal.AsBytes(span: scalars.AsSpan()));
            return new EncodedValue(json: json, scalars: ((scalars.Length == 0) ? null : scalars), texts: ReadTexts(reader: reader));
        }
        public void AppendTo(XxHash128 hash) {
            AppendCount(count: (json?.Length ?? -1), hash: hash);
            hash.Append(source: json.AsSpan());
            AppendCount(count: (scalars?.Length ?? -1), hash: hash);
            hash.Append(source: MemoryMarshal.AsBytes(span: scalars.AsSpan()));
            AppendCount(count: (texts?.Length ?? 0), hash: hash);
            foreach (var text in (texts ?? [])) { DocumentCatalogDigests.AppendText(hash: hash, text: text); }
        }
        public static EncodedValue Encode(JsonNode? node, List<ScalarKind> scalars, List<string> texts) {
            if (node is null) { return default; }
            var bytes = CanonicalJsonDocument.Write(options: default, newline: false, state: node, write: static (writer, node) => node.WriteTo(writer: writer));

            return new EncodedValue(json: bytes, scalars: ((scalars.Count == 0) ? null : scalars.ToArray()), texts: ((texts.Count == 0) ? null : texts.ToArray()));
        }
        public static EncodedValue Encode(DocumentValue? value, List<ScalarKind> scalars, List<string> texts) {
            if (value is null) { return default; }
            var bytes = CanonicalJsonDocument.Write(options: default, newline: false, state: value, write: static (writer, value) => value.WriteTo(writer: writer));

            return new EncodedValue(json: bytes, scalars: ((scalars.Count == 0) ? null : scalars.ToArray()), texts: ((texts.Count == 0) ? null : texts.ToArray()));
        }
        // Decodes a value, telling `made` of each string it makes with the string's position in the value's pre-order.
        public DocumentValue? DecodeValue(Action<int, DocumentPrimitive> made) {
            if (json is null) { return null; }
            var reader = new Utf8JsonReader(jsonData: json);
            var scalar = 0;
            var text = 0;
            var node = 0;

            _ = reader.Read();
            return DecodeValue(made: made, node: ref node, reader: ref reader, scalar: ref scalar, text: ref text);
        }

        private DocumentValue? DecodeValue(ref Utf8JsonReader reader, ref int scalar, ref int text, ref int node, Action<int, DocumentPrimitive> made) {
            var at = node++;

            switch (reader.TokenType) {
                case JsonTokenType.Null:
                    return null;
                case JsonTokenType.StartObject:
                    var obj = new DocumentObjectBuilder();

                    while (reader.Read() && (reader.TokenType != JsonTokenType.EndObject)) {
                        var name = texts![text++];

                        _ = reader.Read();
                        obj.Add(name: name, value: DecodeValue(made: made, node: ref node, reader: ref reader, scalar: ref scalar, text: ref text));
                    }
                    return obj.ToValue();
                case JsonTokenType.StartArray:
                    var array = new DocumentArrayBuilder();

                    while (reader.Read() && (reader.TokenType != JsonTokenType.EndArray)) {
                        array.Add(item: DecodeValue(made: made, node: ref node, reader: ref reader, scalar: ref scalar, text: ref text));
                    }
                    return array.ToValue();
                default:
                    if (scalars![scalar] == ScalarKind.Text) {
                        scalar++;

                        var decoded = DocumentPrimitive.Create(value: texts![text++]);

                        made(arg1: at, arg2: decoded);
                        return decoded;
                    }
                    return DocumentPrimitive.Of(value: ((JsonValue)DecodeScalar(reader: ref reader, scalar: ref scalar, text: ref text)!));
            }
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
                    return DecodeScalar(reader: ref reader, scalar: ref scalar, text: ref text);
            }
        }
        private JsonNode? DecodeScalar(ref Utf8JsonReader reader, ref int scalar, ref int text) => scalars![scalar++] switch {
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
            ScalarKind.Element => JsonNode.Parse(utf8Json: json.AsSpan(start: ((int)reader.TokenStartIndex), length: ((int)(reader.BytesConsumed - reader.TokenStartIndex)))),
            _ => throw new InvalidOperationException(message: "The kept value contains an unsupported scalar kind."),
        };
    }
}
