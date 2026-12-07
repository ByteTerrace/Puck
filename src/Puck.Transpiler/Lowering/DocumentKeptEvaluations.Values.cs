using System.Buffers;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.Transpiler.Lowering;

public sealed partial class DocumentKeptEvaluations {
    [ThreadStatic]
    private static List<ScalarKind>? ScalarScratch;
    [ThreadStatic]
    private static List<string>? TextScratch;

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
        [ThreadStatic]
        private static ArrayBufferWriter<byte>? Output;

        public long Weight => ((json?.Length ?? 0) + (scalars?.Length ?? 0) + (8L * (texts?.Length ?? 0)));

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
            var output = (Output ??= new());

            output.ResetWrittenCount();
            using var writer = new Utf8JsonWriter(bufferWriter: output);

            node.WriteTo(writer: writer);
            writer.Flush();
            if (output.Capacity > (64 << 10)) { Output = null; }
            return new EncodedValue(json: output.WrittenSpan.ToArray(), scalars: (scalars.Count == 0 ? null : scalars.ToArray()), texts: (texts.Count == 0 ? null : texts.ToArray()));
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
