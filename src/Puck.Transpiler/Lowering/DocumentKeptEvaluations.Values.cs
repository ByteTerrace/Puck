using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Transpiler.Lowering;

public sealed partial class DocumentKeptEvaluations {
    [ThreadStatic]
    private static List<ScalarKind>? ScalarScratch;

    // JSON text preserves output order and spelling. The scalar tape preserves the number kind consumers can
    // inspect and the distinction between native and JsonElement-backed values.
    private enum ScalarKind : byte { Text, Boolean, Int64, Int32, Double, Decimal, Single, UInt32, UInt64, Int16, UInt16, Byte, SByte, Element, Unsupported }

    private static ScalarKind ScalarOf(JsonValue scalar) {
        if (scalar.TryGetValue<JsonElement>(value: out _)) { return ScalarKind.Element; }
        if (scalar.TryGetValue<string>(value: out _)) { return ScalarKind.Text; }
        if (scalar.TryGetValue<long>(value: out _)) { return ScalarKind.Int64; }
        if (scalar.TryGetValue<double>(value: out _)) { return ScalarKind.Double; }
        if (scalar.TryGetValue<decimal>(value: out _)) { return ScalarKind.Decimal; }
        if (scalar.TryGetValue<bool>(value: out _)) { return ScalarKind.Boolean; }
        if (scalar.TryGetValue<int>(value: out _)) { return ScalarKind.Int32; }
        if (scalar.TryGetValue<float>(value: out _)) { return ScalarKind.Single; }
        if (scalar.TryGetValue<uint>(value: out _)) { return ScalarKind.UInt32; }
        if (scalar.TryGetValue<ulong>(value: out _)) { return ScalarKind.UInt64; }
        if (scalar.TryGetValue<short>(value: out _)) { return ScalarKind.Int16; }
        if (scalar.TryGetValue<ushort>(value: out _)) { return ScalarKind.UInt16; }
        if (scalar.TryGetValue<byte>(value: out _)) { return ScalarKind.Byte; }
        if (scalar.TryGetValue<sbyte>(value: out _)) { return ScalarKind.SByte; }
        return ScalarKind.Unsupported;
    }

    private readonly struct EncodedValue(byte[]? json, ScalarKind[]? scalars) {
        [ThreadStatic]
        private static ArrayBufferWriter<byte>? Output;

        public int Bytes => ((json?.Length ?? 0) + (scalars?.Length ?? 0));

        public static EncodedValue Encode(JsonNode? node, List<ScalarKind> scalars) {
            if (node is null) { return default; }
            var output = (Output ??= new());

            output.ResetWrittenCount();
            using var writer = new Utf8JsonWriter(bufferWriter: output);

            node.WriteTo(writer: writer);
            writer.Flush();
            if (output.Capacity > (64 << 10)) { Output = null; }
            return new EncodedValue(json: output.WrittenSpan.ToArray(), scalars: (scalars.Count == 0 ? null : scalars.ToArray()));
        }

        public JsonNode? Decode() {
            if (json is null) { return null; }
            var reader = new Utf8JsonReader(jsonData: json);
            var scalar = 0;

            _ = reader.Read();
            return Decode(reader: ref reader, scalar: ref scalar);
        }

        private JsonNode? Decode(ref Utf8JsonReader reader, ref int scalar) {
            switch (reader.TokenType) {
                case JsonTokenType.Null:
                    return null;
                case JsonTokenType.StartObject:
                    var obj = new JsonObject();

                    while (reader.Read() && (reader.TokenType != JsonTokenType.EndObject)) {
                        var name = reader.GetString()!;

                        _ = reader.Read();
                        obj.Add(propertyName: name, value: Decode(reader: ref reader, scalar: ref scalar));
                    }
                    return obj;
                case JsonTokenType.StartArray:
                    var array = new JsonArray();

                    while (reader.Read() && (reader.TokenType != JsonTokenType.EndArray)) {
                        array.Add(item: Decode(reader: ref reader, scalar: ref scalar));
                    }
                    return array;
                default:
                    return scalars![scalar++] switch {
                        ScalarKind.Text => JsonValue.Create(value: reader.GetString()),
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
