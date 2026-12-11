using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.Assets.Documents;

/// <summary>A literal document identifier or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c> reference to one.</summary>
/// <remarks>
/// JSON strings beginning with <c>state.</c> are references; every other string is a literal identifier. A containing
/// world resolves references from Text state cells after the complete document is available, by building a resolved
/// or bound copy (<see cref="IDocumentStateValue"/>). The reference remains attached after resolution so canonical
/// serialization preserves the authored single source of truth.
/// </remarks>
[JsonConverter(typeof(DocumentIdentifierJsonConverter))]
public sealed class DocumentIdentifier : IDocumentStateValue, IEquatable<DocumentIdentifier> {
    /// <summary>The JSON string prefix that marks a value as a state reference rather than a literal identifier.</summary>
    public const string ReferencePrefix = "state.";

    private readonly bool m_isResolved;
    private readonly string? m_value;
    private readonly Func<string?>? m_read;

    /// <summary>Creates a literal identifier.</summary>
    public DocumentIdentifier(string value) {
        m_value = (value ?? throw new ArgumentNullException(paramName: nameof(value)));
        m_isResolved = true;
    }

    private DocumentIdentifier(string? reference, bool resolved, string? value, object? binder, Func<string?>? read) {
        Reference = reference;
        m_isResolved = resolved;
        m_value = value;
        Binder = binder;
        m_read = read;
    }

    /// <inheritdoc/>
    public string? Reference { get; }
    /// <inheritdoc/>
    public string ExpectedValue => "a non-empty identifier";
    /// <inheritdoc/>
    public object? Binder { get; }
    /// <summary>Gets the resolved identifier, or the live one a bound copy reads.</summary>
    /// <exception cref="InvalidOperationException">The identifier is a reference its containing document has not
    /// resolved, or a bound copy whose cell holds no value.</exception>
    public string Value => m_read is { } read ? (read() ?? throw new InvalidOperationException(message: $"document identifier reference '{Reference}' has no live value.")) : (m_isResolved
        ? m_value!
        : throw new InvalidOperationException(message: $"document identifier reference '{Reference}' has not been resolved by its containing document.")
    );
    /// <summary>Reads the identifier <see cref="Value"/> holds without throwing: the resolved one, or the live one a
    /// bound copy reads.</summary>
    /// <param name="value">The identifier, or <see langword="null"/> when the reference is unresolved or its cell holds
    /// no value.</param>
    /// <returns><see langword="true"/> when the identifier has a value.</returns>
    public bool TryGetValue([NotNullWhen(returnValue: true)] out string? value) {
        value = ((m_read is { } read) ? read() : (m_isResolved ? m_value : null));

        return (value is not null);
    }
    /// <inheritdoc/>
    public IDocumentStateValue Bound(object binder, Func<string?> read) {
        ArgumentNullException.ThrowIfNull(argument: binder);
        ArgumentNullException.ThrowIfNull(argument: read);

        return new DocumentIdentifier(binder: binder, read: read, reference: Reference, resolved: false, value: null);
    }
    /// <inheritdoc/>
    public bool TryResolved(string text, bool detach, out IDocumentStateValue resolved, out string reason) {
        if (string.IsNullOrEmpty(value: text)) {
            resolved = this;
            reason = "the identifier must be non-empty.";
            return false;
        }

        resolved = new DocumentIdentifier(binder: null, read: null, reference: (detach ? null : Reference), resolved: true, value: text);
        reason = string.Empty;
        return true;
    }

    /// <summary>Returns whether a string is read as a state reference: it begins with <see cref="ReferencePrefix"/>, a
    /// bare prefix included, which resolution then refuses for naming no row.</summary>
    /// <param name="value">The candidate string.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> begins with <see cref="ReferencePrefix"/>.</returns>
    public static bool IsReference([NotNullWhen(true)] string? value) =>
        ((value is not null) && value.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: ReferencePrefix
        ));
    /// <summary>Returns whether a string names a state cell: <see cref="ReferencePrefix"/> followed by at least one
    /// character.</summary>
    /// <param name="value">The candidate string.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is a reference that names something after the prefix.</returns>
    public static bool IsCellReference(string? value) =>
        (IsReference(value: value) && (value.Length > ReferencePrefix.Length));

    /// <summary>Wraps a literal identifier.</summary>
    public static implicit operator DocumentIdentifier(string value) => new(value: value);
    /// <summary>Reads the resolved identifier.</summary>
    public static implicit operator string(DocumentIdentifier value) => value.Value;

    /// <inheritdoc/>
    public bool Equals(DocumentIdentifier? other) => ((other is not null) && ((Reference is { } reference)
        ? string.Equals(
            a: reference,
            b: other.Reference,
            comparisonType: StringComparison.Ordinal
        )
        : ((other.Reference is null) && string.Equals(
            a: m_value,
            b: other.m_value,
            comparisonType: StringComparison.Ordinal
        ))));
    /// <inheritdoc/>
    public override bool Equals(object? obj) => ((obj is DocumentIdentifier other) && Equals(other: other));
    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(obj: (Reference ?? (m_value ?? string.Empty)));
    /// <inheritdoc/>
    public override string ToString() => Value;

    internal static DocumentIdentifier FromReference(string reference) => new(
        binder: null,
        read: null,
        reference: reference,
        resolved: false,
        value: null
    );
}
/// <summary>Reads literal identifiers and state references while preserving both as JSON strings.</summary>
public sealed class DocumentIdentifierJsonConverter : JsonConverter<DocumentIdentifier>, IJsonSchemaStringConverter {
    /// <inheritdoc/>
    public IReadOnlyList<string>? SchemaTokens => null;

    /// <inheritdoc/>
    public override DocumentIdentifier Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType != JsonTokenType.String) {
            throw new JsonException(message: "a document identifier must be a string.");
        }

        var value = reader.GetString();

        if (value is null) {
            throw new JsonException(message: "a document identifier must be a non-null string.");
        }

        return (DocumentIdentifier.IsReference(value: value)
            ? DocumentIdentifier.FromReference(reference: value)
            : new DocumentIdentifier(value: value)
        );
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, DocumentIdentifier value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value: (value.Reference ?? value.Value));
}
