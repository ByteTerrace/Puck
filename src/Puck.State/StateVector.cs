using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Maths;

namespace Puck.State;

/// <summary>An immutable, normalized signed 8-bit embedding vector.</summary>
[JsonConverter(typeof(StateVectorJsonConverter))]
public sealed class StateVector : IEquatable<StateVector> {
    private readonly sbyte[] m_components;

    /// <summary>Gets the vector components as a read-only span of signed 8-bit integers.</summary>
    public ReadOnlySpan<sbyte> Components => m_components;
    /// <summary>Gets the vector components as a read-only memory of signed 8-bit integers.</summary>
    public ReadOnlyMemory<sbyte> Memory => m_components;
    /// <summary>Gets the component dimension count.</summary>
    public int Dimensions => m_components.Length;

    private StateVector(sbyte[] components) {
        m_components = components;
    }

    /// <summary>Creates a vector without validating dimensions, range, or admissibility. For trusted paths that
    /// already hold an admitted vector's bytes, such as a value just read back from the arena.</summary>
    public static StateVector CreateUnchecked(ReadOnlySpan<sbyte> components) =>
        new(components: components.ToArray());
    /// <summary>Tries to create a validated, admitted unit vector from the given components.</summary>
    /// <param name="components">The candidate components.</param>
    /// <param name="vector">The created vector on success; otherwise <see langword="null"/>.</param>
    /// <param name="error">The refusal reason on failure; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if creation succeeded; otherwise <see langword="false"/>.</returns>
    public static bool TryCreate(ReadOnlySpan<sbyte> components, [NotNullWhen(true)] out StateVector? vector, [NotNullWhen(false)] out string? error) {
        if ((components.Length < StateCapacity.MinVectorDimensions) || (components.Length > StateCapacity.MaxVectorDimensions)) {
            vector = null;
            error = $"Vector dimensions {components.Length} outside admitted bounds [{StateCapacity.MinVectorDimensions}, {StateCapacity.MaxVectorDimensions}].";

            return false;
        }

        for (var i = 0; (i < components.Length); i++) {
            if (components[i] == -128) {
                vector = null;
                error = "Vector component -128 is not permitted.";

                return false;
            }
        }

        if (!SignedByteVectorFunctions.IsUnitAdmissible(components: components)) {
            vector = null;
            error = "Vector components must be non-zero and near unit length.";

            return false;
        }

        vector = new StateVector(components: components.ToArray());
        error = null;

        return true;
    }
    /// <summary>Tries to create a validated vector admitted by a space of <paramref name="metric"/>: a unit vector for
    /// <see cref="VectorMetric.Cosine"/> (<see cref="TryCreate(ReadOnlySpan{sbyte}, out StateVector?, out string?)"/>),
    /// or any in-range position, the origin included, for <see cref="VectorMetric.Euclidean"/>.</summary>
    /// <param name="components">The candidate components.</param>
    /// <param name="metric">The metric of the space the vector belongs to.</param>
    /// <param name="vector">The created vector on success; otherwise <see langword="null"/>.</param>
    /// <param name="error">The refusal reason on failure; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if creation succeeded; otherwise <see langword="false"/>.</returns>
    public static bool TryCreate(ReadOnlySpan<sbyte> components, VectorMetric metric, [NotNullWhen(true)] out StateVector? vector, [NotNullWhen(false)] out string? error) {
        if (metric == VectorMetric.Cosine) {
            return TryCreate(components: components, error: out error, vector: out vector);
        }
        if ((components.Length < StateCapacity.MinVectorDimensions) || (components.Length > StateCapacity.MaxVectorDimensions)) {
            vector = null;
            error = $"Vector dimensions {components.Length} outside admitted bounds [{StateCapacity.MinVectorDimensions}, {StateCapacity.MaxVectorDimensions}].";
            return false;
        }
        if (components.Contains(value: (sbyte)-128)) {
            vector = null;
            error = "Vector component -128 is not permitted.";
            return false;
        }

        vector = new StateVector(components: components.ToArray());
        error = null;
        return true;
    }
    /// <summary>Encodes the vector components as an unpadded base64url string.</summary>
    public string ToBase64Url() {
        var byteSpan = MemoryMarshal.Cast<sbyte, byte>(span: m_components);

        return Base64Url.EncodeToString(source: byteSpan);
    }
    /// <summary>Tries to parse a base64url string into a vector of the expected dimension count, admitted by a space of
    /// <paramref name="metric"/>.</summary>
    /// <param name="text">The base64url text.</param>
    /// <param name="dimensions">The expected dimension count.</param>
    /// <param name="metric">The metric of the space the vector belongs to.</param>
    /// <param name="vector">The parsed vector on success; otherwise <see langword="null"/>.</param>
    /// <param name="error">The error reason on failure; otherwise <see langword="null"/>.</param>
    public static bool TryParseBase64Url(string text, int dimensions, VectorMetric metric, [NotNullWhen(true)] out StateVector? vector, [NotNullWhen(false)] out string? error) {
        if (string.IsNullOrEmpty(value: text)) {
            vector = null;
            error = "Base64url vector string cannot be empty.";

            return false;
        }

        var byteBuffer = new byte[dimensions];

        if (Base64Url.DecodeFromChars(source: text.AsSpan(), destination: byteBuffer, charsConsumed: out var consumed, bytesWritten: out var written, isFinalBlock: true) != System.Buffers.OperationStatus.Done) {
            vector = null;
            error = "Failed to decode base64url vector string.";

            return false;
        }

        if ((written != dimensions) || (consumed != text.Length)) {
            vector = null;
            error = $"Decoded vector length {written} does not match expected dimensions {dimensions}.";

            return false;
        }

        var sbyteBuffer = MemoryMarshal.Cast<byte, sbyte>(span: byteBuffer);

        return TryCreate(components: sbyteBuffer, error: out error, metric: metric, vector: out vector);
    }
    /// <summary>Tries to parse an unpadded base64url string into a vector admitted by a space of
    /// <paramref name="metric"/>.</summary>
    /// <param name="text">The base64url text.</param>
    /// <param name="metric">The metric of the space the vector belongs to. A reader that does not know the space yet
    /// passes <see cref="VectorMetric.Euclidean"/>, whose admission is the structural check every vector meets, and
    /// leaves the space's own admission to whoever resolves the space.</param>
    /// <param name="vector">The parsed vector on success; otherwise <see langword="null"/>.</param>
    /// <param name="error">The error reason on failure; otherwise <see langword="null"/>.</param>
    public static bool TryParseBase64Url(string text, VectorMetric metric, [NotNullWhen(true)] out StateVector? vector, [NotNullWhen(false)] out string? error) {
        if (string.IsNullOrEmpty(value: text)) {
            vector = null;
            error = "Base64url vector string cannot be empty.";

            return false;
        }

        // Maximum dimension is 1024 bytes
        Span<byte> byteBuffer = stackalloc byte[StateCapacity.MaxVectorDimensions];

        if (Base64Url.DecodeFromChars(source: text.AsSpan(), destination: byteBuffer, charsConsumed: out var consumed, bytesWritten: out var written, isFinalBlock: true) != System.Buffers.OperationStatus.Done) {
            vector = null;
            error = "Failed to decode base64url vector string.";

            return false;
        }

        if (consumed != text.Length) {
            vector = null;
            error = "Base64url vector string had unconsumed trailing characters.";

            return false;
        }

        var sbyteSpan = MemoryMarshal.Cast<byte, sbyte>(span: byteBuffer[..written]);

        return TryCreate(components: sbyteSpan, error: out error, metric: metric, vector: out vector);
    }
    /// <summary>Calculates a 32-bit digest over the vector components for compact human display.</summary>
    public uint ComputeDigest() => ComputeDigest(components: m_components);
    /// <summary>Calculates a 32-bit digest over loose vector components for compact human display.</summary>
    /// <param name="components">The components to digest.</param>
    /// <returns>The digest.</returns>
    public static uint ComputeDigest(ReadOnlySpan<sbyte> components) {
        var hash = ProbeHash.Compute(values: MemoryMarshal.Cast<sbyte, byte>(span: components));

        return PackedIntPair.FoldXor(value: hash);
    }
    /// <inheritdoc/>
    public bool Equals(StateVector? other) {
        if (other is null) {
            return false;
        }

        if (ReferenceEquals(objA: this, objB: other)) {
            return true;
        }

        return m_components.AsSpan().SequenceEqual(other: other.m_components.AsSpan());
    }
    /// <inheritdoc/>
    public override bool Equals(object? obj) =>
        ((obj is StateVector other) && Equals(other: other));
    /// <inheritdoc/>
    public override int GetHashCode() {
        var bytes = MemoryMarshal.Cast<sbyte, byte>(span: m_components);

        return unchecked((int)ProbeHash.Compute(values: bytes));
    }
    /// <inheritdoc/>
    public override string ToString() => ToBase64Url();

    public static bool operator ==(StateVector? left, StateVector? right) =>
        (left?.Equals(other: right) ?? (right is null));
    public static bool operator !=(StateVector? left, StateVector? right) =>
        !(left == right);
}
/// <summary>JSON converter for <see cref="StateVector"/>, serializing as unpadded base64url.</summary>
public sealed class StateVectorJsonConverter : JsonConverter<StateVector> {
    /// <inheritdoc/>
    public override StateVector? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.Null) {
            return null;
        }

        if (reader.TokenType != JsonTokenType.String) {
            throw new JsonException(message: "Expected string token for base64url StateVector.");
        }

        var text = reader.GetString();

        if (text is null) {
            return null;
        }

        // A bare StateVector carries no space, so it meets only the structural check every metric shares.
        if (!StateVector.TryParseBase64Url(error: out var error, metric: VectorMetric.Euclidean, text: text, vector: out var vector)) {
            throw new JsonException(message: $"Invalid StateVector base64url: {error}");
        }

        return vector;
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, StateVector value, JsonSerializerOptions options) {
        writer.WriteStringValue(value: value.ToBase64Url());
    }
}
