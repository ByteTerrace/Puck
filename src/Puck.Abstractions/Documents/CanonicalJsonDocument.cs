using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Puck.Abstractions.Memory;

namespace Puck.Abstractions.Documents;

/// <summary>The canonical write shape every document family in this repository shares: UTF-8 with no BOM, LF
/// newlines, two-space indentation, and exactly one trailing newline at EOF, so a load then save reproduces a file
/// byte-for-byte and every document stays diffable and git-friendly. <see cref="SerializeCompact{T}"/> writes the
/// same document with no whitespace at all, for a product a machine stores rather than a person reads.</summary>
public static class CanonicalJsonDocument {
    // Relaxed escaping: these documents are read by this engine and by people, never embedded in HTML, so an
    // authored "a + b < c" or an em-dash is written as itself rather than as a \u escape.
    private static readonly JsonWriterOptions WriterOptions = new() {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = true,
        NewLine = "\n",
    };
    private static readonly JsonWriterOptions CompactWriterOptions = new() {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Parses the root object of a UTF-8 document with unique member names.</summary>
    /// <exception cref="JsonException">The bytes do not contain a JSON object with unique member names.</exception>
    public static JsonObject ParseObject(ReadOnlySpan<byte> bytes) =>
        JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject ??
        throw new JsonException("Expected a JSON object.");

    /// <summary>Serializes a document to its compact canonical UTF-8 bytes: the members, order, and escaping of
    /// <see cref="Serialize{T}(T, JsonTypeInfo{T})"/>, with no indentation, newlines, or trailing newline.</summary>
    /// <param name="value">The document to serialize.</param>
    /// <param name="jsonTypeInfo">The document type's source-generated metadata.</param>
    /// <returns>The compact canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public static byte[] SerializeCompact<T>(T value, JsonTypeInfo<T> jsonTypeInfo) where T : class {
        ArgumentNullException.ThrowIfNull(argument: value);

        return SerializeCompact(value, (JsonTypeInfo)jsonTypeInfo);
    }

    /// <summary>Serializes a canonical member using its declared type, including a null member when present.</summary>
    /// <param name="value">The member's value.</param>
    /// <param name="jsonTypeInfo">The member type's source-generated metadata.</param>
    /// <returns>The compact canonical UTF-8 bytes.</returns>
    public static byte[] SerializeCompact(object? value, JsonTypeInfo jsonTypeInfo) {
        using var output = new OwnedBufferWriter<byte>();
        SerializeCompact(output, value, jsonTypeInfo);
        return output.ToArray();
    }

    /// <summary>Creates a compact canonical writer. For a sequence of independent values, flush and
    /// reset the same writer between values to keep its working storage bounded.</summary>
    public static Utf8JsonWriter CreateCompactWriter(IBufferWriter<byte> output) => new(output, CompactWriterOptions);

    /// <summary>Streams a compact value to a caller's destination, including sinks that consume each block
    /// immediately. Only callers that require a contiguous wire payload need to retain the bytes.</summary>
    public static void SerializeCompact(IBufferWriter<byte> output, object? value, JsonTypeInfo jsonTypeInfo) {
        using var writer = CreateCompactWriter(output);
        JsonSerializer.Serialize(writer, value, jsonTypeInfo);
    }

    /// <summary>Serializes a document to its canonical UTF-8 bytes.</summary>
    /// <param name="value">The document to serialize.</param>
    /// <param name="jsonTypeInfo">The document type's source-generated metadata.</param>
    /// <returns>The canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public static byte[] Serialize<T>(T value, JsonTypeInfo<T> jsonTypeInfo) where T : class {
        ArgumentNullException.ThrowIfNull(argument: value);

        using var output = new OwnedBufferWriter<byte>();
        WriteDocument(output, value, jsonTypeInfo);
        return output.ToArray();
    }

    /// <summary>Streams the canonical indented document, including its trailing LF, to a byte sink.</summary>
    public static void WriteDocument<T>(IBufferWriter<byte> output, T value, JsonTypeInfo<T> jsonTypeInfo) where T : class {
        ArgumentNullException.ThrowIfNull(value);
        using (var writer = new Utf8JsonWriter(output, WriterOptions)) { JsonSerializer.Serialize(writer, value, jsonTypeInfo); }
        output.Write("\n"u8);
    }
    /// <summary>Serializes a JSON node to its compact canonical UTF-8 bytes: the members, order, and escaping of
    /// <see cref="Serialize(JsonNode)"/>, with no indentation, newlines, or trailing newline.</summary>
    /// <param name="node">The node to serialize.</param>
    /// <returns>The compact canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public static byte[] SerializeCompact(JsonNode node) {
        ArgumentNullException.ThrowIfNull(argument: node);

        using var output = new OwnedBufferWriter<byte>();
        SerializeCompact(output, node);
        return output.ToArray();
    }

    /// <summary>Streams a JSON tree in compact canonical form.</summary>
    public static void SerializeCompact(IBufferWriter<byte> output, JsonNode node) {
        ArgumentNullException.ThrowIfNull(node);
        using var writer = CreateCompactWriter(output);
        node.WriteTo(writer);
    }
    /// <summary>Serializes a JSON node (e.g. a hand-assembled basis delta) to its canonical UTF-8 bytes.</summary>
    /// <param name="node">The node to serialize.</param>
    /// <returns>The canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    public static byte[] Serialize(JsonNode node) {
        ArgumentNullException.ThrowIfNull(argument: node);

        return Write(options: WriterOptions, newline: true, state: node, write: static (writer, node) => node.WriteTo(writer: writer));
    }

    /// <summary>Writes JSON into native storage (<see cref="OwnedBufferWriter{T}"/>), so no step of a large document's
    /// write grows a managed array, then copies the bytes out once: the one door every serializer here writes
    /// through.</summary>
    /// <typeparam name="TState">The state <paramref name="write"/> reads.</typeparam>
    /// <param name="options">The writer's options: its escaping and indentation.</param>
    /// <param name="newline">Whether the bytes end with the canonical trailing newline.</param>
    /// <param name="state">The state handed to <paramref name="write"/>.</param>
    /// <param name="write">The writing, given the writer and <paramref name="state"/>.</param>
    /// <returns>The written UTF-8 bytes.</returns>
    public static byte[] Write<TState>(JsonWriterOptions options, bool newline, TState state, Action<Utf8JsonWriter, TState> write) {
        ArgumentNullException.ThrowIfNull(argument: write);

        using var output = new OwnedBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(bufferWriter: output, options: options)) { write(arg1: writer, arg2: state); }
        if (newline) { output.Write(value: "\n"u8); }

        return output.ToArray();
    }
}
