using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Transpiler.Lowering;

/// <summary>An immutable compile-time value: what an expression evaluates to, a binding holds and a kept evaluation
/// serves. A value is shared wherever it is read or placed, so placing one costs what its charge says without copying
/// it; JSON null is the absent value (<see langword="null"/>).</summary>
/// <remarks><para>A value carries what placing it charges (<see cref="Charge"/>): one work unit a node, null elements
/// and members included, and a unit a character of every member name and string, with the deepest level it nests to.
/// The charge is computed once, as the value is built from the charges of what it holds, and saturates rather than
/// overflowing, so a value built by sharing another many times is refused for what it would expand to before
/// anything expands it.</para>
/// <para>A document receives a value as JSON only where it is written (<see cref="ToNode()"/>).</para></remarks>
public abstract class DocumentValue {
    private protected DocumentValue(long work, int depth) => (Work, Depth) = (work, depth);

    /// <summary>Gets the work units placing this value charges.</summary>
    public long Work { get; }
    /// <summary>Gets the deepest level beneath this value, zero for a scalar, at most
    /// <see cref="DocumentEvaluationBudget.DepthLimit"/>.</summary>
    public int Depth { get; }
    /// <summary>Gets what placing this value charges.</summary>
    public DocumentCharge Charge => new(Depth: Depth, Work: Work);
    /// <summary>Gets the JSON kind this value is written as.</summary>
    public abstract JsonValueKind Kind { get; }

    /// <summary>Reads this value as <typeparamref name="T"/>, as <see cref="JsonNode.GetValue{T}"/> reads the node it is
    /// written as: a primitive by its conversions, anything else refused.</summary>
    /// <typeparam name="T">The type.</typeparam>
    /// <returns>The value.</returns>
    /// <exception cref="InvalidOperationException">The value is no primitive, or does not read as <typeparamref name="T"/>.</exception>
    public T GetValue<T>() => ((this is DocumentPrimitive primitive)
        ? primitive.Json.GetValue<T>()
        : throw new InvalidOperationException(message: $"A {Kind} value is no {typeof(T).Name}."));
    /// <summary>Writes this value as a new JSON node, owned by nothing, as many times as asked.</summary>
    /// <returns>The node.</returns>
    public abstract JsonNode ToNode();
    /// <summary>Writes this value as JSON.</summary>
    /// <param name="writer">The writer.</param>
    public abstract void WriteTo(Utf8JsonWriter writer);
    /// <summary>Returns this value as compact JSON text, as <see cref="JsonNode.ToJsonString"/> spells the node
    /// <see cref="ToNode()"/> writes.</summary>
    /// <returns>The text.</returns>
    public string ToJsonString() {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) { WriteTo(writer: writer); }
        return System.Text.Encoding.UTF8.GetString(bytes: buffer.WrittenSpan);
    }
    /// <summary>Reads a JSON node as a value, sharing nothing with it.</summary>
    /// <param name="node">The node, or <see langword="null"/> for JSON null.</param>
    /// <returns>The value.</returns>
    public static DocumentValue? From(JsonNode? node) => node switch {
        null => null,
        JsonValue scalar => DocumentPrimitive.Of(value: scalar),
        JsonArray array => DocumentArray.Of(items: [.. array.Select(selector: From)]),
        JsonObject obj => DocumentObject.Of(members: [.. obj.Select(selector: static member => KeyValuePair.Create(key: member.Key, value: From(node: member.Value)))]),
        _ => throw new ArgumentException(message: $"No document value reads a {node.GetType().Name}.", paramName: nameof(node)),
    };
    /// <summary>Returns the JSON scalar a primitive value reads as, for the readers of document numbers and text that
    /// take one, or <see langword="null"/> for any other value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The scalar, which is read and never placed.</returns>
    public static JsonValue? ScalarJson(DocumentValue? value) => (value as DocumentPrimitive)?.Json;
    /// <summary>Returns the text a string value holds, or <see langword="null"/> for any other value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    public static string? TextOf(DocumentValue? value) => (((value is DocumentPrimitive scalar) && scalar.TryGetValue<string>(value: out var text)) ? text : null);
    /// <summary>Writes a value as a new JSON node, or <see langword="null"/> for JSON null.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The node.</returns>
    public static JsonNode? ToNode(DocumentValue? value) => value?.ToNode();

    /// <summary>Returns the value <see cref="DocumentPrimitive.Create(string)"/> makes, as <c>JsonNode</c>'s conversion from a
    /// string does: <see langword="null"/> for <see langword="null"/>.</summary>
    public static implicit operator DocumentValue?(string? value) => ((value is null) ? null : DocumentPrimitive.Create(value: value));
    /// <summary>Returns the value <see cref="DocumentPrimitive.Create(long)"/> makes.</summary>
    public static implicit operator DocumentValue(long value) => DocumentPrimitive.Create(value: value);
    /// <summary>Returns the value <see cref="DocumentPrimitive.Create(int)"/> makes.</summary>
    public static implicit operator DocumentValue(int value) => DocumentPrimitive.Create(value: value);
    /// <summary>Returns the value <see cref="DocumentPrimitive.Create(double)"/> makes.</summary>
    public static implicit operator DocumentValue(double value) => DocumentPrimitive.Create(value: value);
    /// <summary>Returns the value <see cref="DocumentPrimitive.Create(decimal)"/> makes.</summary>
    public static implicit operator DocumentValue(decimal value) => DocumentPrimitive.Create(value: value);
    /// <summary>Returns the value <see cref="DocumentPrimitive.Create(bool)"/> makes.</summary>
    public static implicit operator DocumentValue(bool value) => DocumentPrimitive.Create(value: value);

    internal static long Add(long left, long right) => ((((left + right) is var sum) && (sum >= left)) ? sum : long.MaxValue);
    internal static int Beneath(int depth) => Math.Min(val1: (depth + 1), val2: DocumentEvaluationBudget.DepthLimit);
}
/// <summary>A JSON scalar: a string, number or truth, read with exactly the conversions the JSON node it was made from
/// reads with.</summary>
public sealed class DocumentPrimitive : DocumentValue {
    private readonly JsonValue m_value;

    // 1 once m_value stands in a document (ToNode), or for a view, whose value already has a parent.
    private int m_placed;

    private DocumentPrimitive(JsonValue value, int text, TypeCode held) : base(work: (1L + text), depth: 0) => (m_value, Held) = (value, held);

    // The CLR type the scalar holds its value as (TypeCode.Object for a parsed JSON element, TypeCode.Empty for one no
    // record can carry), known as it is made so a record or digest of it reads its type without boxing its value.
    internal TypeCode Held { get; }

    /// <summary>Gets the scalar as a JSON value for reading; it is never placed in a document, whose writing takes a
    /// copy (<see cref="ToNode()"/>).</summary>
    public JsonValue Json => m_value;
    /// <inheritdoc/>
    public override JsonValueKind Kind => m_value.GetValueKind();

    /// <summary>Returns the JSON kind this scalar is written as, as <see cref="JsonNode.GetValueKind"/> answers it.</summary>
    public JsonValueKind GetValueKind() => m_value.GetValueKind();
    /// <summary>Reads a JSON scalar as a value.</summary>
    /// <param name="value">The scalar; a copy is held, so it stays free to be placed.</param>
    /// <returns>The value.</returns>
    public static DocumentPrimitive Of(JsonValue value) {
        ArgumentNullException.ThrowIfNull(argument: value);

        var held = ((value.Parent is null) ? value : (JsonValue)value.DeepClone());

        return new DocumentPrimitive(held: HeldOf(value: held), text: TextLength(value: held), value: held);
    }

    // A scalar standing for `value` for one read and no longer: it holds the node as it is, parent and all, so it is
    // never kept, placed or handed on.
    internal static DocumentPrimitive View(JsonValue value) => new(held: HeldOf(value: value), text: TextLength(value: value), value: value) { m_placed = 1 };

    /// <summary>Returns a string value, as <see cref="JsonValue.Create(string?, JsonNodeOptions?)"/> makes it.</summary>
    public static DocumentPrimitive Create(string value) {
        ArgumentNullException.ThrowIfNull(argument: value);
        return new(held: TypeCode.String, text: value.Length, value: JsonValue.Create(value: value));
    }
    /// <summary>Returns a 64-bit integer value, as <see cref="JsonValue.Create(long, JsonNodeOptions?)"/> makes it.</summary>
    public static DocumentPrimitive Create(long value) => new(held: TypeCode.Int64, text: 0, value: JsonValue.Create(value: value));
    /// <summary>Returns a 32-bit integer value, as <see cref="JsonValue.Create(int, JsonNodeOptions?)"/> makes it.</summary>
    public static DocumentPrimitive Create(int value) => new(held: TypeCode.Int32, text: 0, value: JsonValue.Create(value: value));
    /// <summary>Returns a floating-point value, as <see cref="JsonValue.Create(double, JsonNodeOptions?)"/> makes it.</summary>
    public static DocumentPrimitive Create(double value) => new(held: (double.IsFinite(d: value) ? TypeCode.Double : TypeCode.Empty), text: 0, value: JsonValue.Create(value: value));
    /// <summary>Returns a decimal value, as <see cref="JsonValue.Create(decimal, JsonNodeOptions?)"/> makes it.</summary>
    public static DocumentPrimitive Create(decimal value) => new(held: TypeCode.Decimal, text: 0, value: JsonValue.Create(value: value));
    /// <summary>Returns a truth value, as <see cref="JsonValue.Create(bool, JsonNodeOptions?)"/> makes it.</summary>
    public static DocumentPrimitive Create(bool value) => new(held: TypeCode.Boolean, text: 0, value: JsonValue.Create(value: value));
    /// <summary>Reads the scalar as <typeparamref name="T"/>, converting exactly as <see cref="JsonValue.TryGetValue{T}"/>
    /// on the node it was made from converts.</summary>
    public bool TryGetValue<T>(out T value) => m_value.TryGetValue(value: out value!);
    /// <inheritdoc/>
    /// <remarks>The first document to place the scalar receives the JSON value the scalar is read through, which stands
    /// under no parent until then; every later one, a copy.</remarks>
    public override JsonNode ToNode() => ((Interlocked.Exchange(location1: ref m_placed, value: 1) == 0) ? m_value : m_value.DeepClone());
    /// <inheritdoc/>
    public override void WriteTo(Utf8JsonWriter writer) => m_value.WriteTo(writer: writer);
    /// <summary>Returns the scalar as <see cref="JsonNode.ToString"/> spells it: a string's own text, anything else its
    /// JSON.</summary>
    public override string ToString() => m_value.ToString();

    // The type a JSON scalar holds its value as, probed once in the order a record reads scalars (TypeCode.Empty for a
    // non-finite real or a kind no record carries).
    private static TypeCode HeldOf(JsonValue value) {
        if (value.TryGetValue<JsonElement>(value: out var element)) {
            return ((element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) ? TypeCode.Object : TypeCode.Empty);
        }
        if (value.TryGetValue<string>(value: out _)) { return TypeCode.String; }
        if (value.TryGetValue<long>(value: out _)) { return TypeCode.Int64; }
        if (value.TryGetValue<double>(value: out var real)) { return (double.IsFinite(d: real) ? TypeCode.Double : TypeCode.Empty); }
        if (value.TryGetValue<decimal>(value: out _)) { return TypeCode.Decimal; }
        if (value.TryGetValue<bool>(value: out _)) { return TypeCode.Boolean; }
        if (value.TryGetValue<int>(value: out _)) { return TypeCode.Int32; }
        if (value.TryGetValue<float>(value: out var single)) { return (float.IsFinite(f: single) ? TypeCode.Single : TypeCode.Empty); }
        if (value.TryGetValue<uint>(value: out _)) { return TypeCode.UInt32; }
        if (value.TryGetValue<ulong>(value: out _)) { return TypeCode.UInt64; }
        if (value.TryGetValue<short>(value: out _)) { return TypeCode.Int16; }
        if (value.TryGetValue<ushort>(value: out _)) { return TypeCode.UInt16; }
        if (value.TryGetValue<byte>(value: out _)) { return TypeCode.Byte; }
        if (value.TryGetValue<sbyte>(value: out _)) { return TypeCode.SByte; }
        return TypeCode.Empty;
    }
    private static int TextLength(JsonValue value) => (((value.GetValueKind() == JsonValueKind.String) && value.TryGetValue<string>(value: out var text)) ? text.Length : 0);
}
/// <summary>An immutable JSON array of values, each shared with whatever else holds it.</summary>
public sealed class DocumentArray : DocumentValue, IReadOnlyList<DocumentValue?> {
    private readonly DocumentValue?[] m_items;

    private DocumentArray(DocumentValue?[] items, long work, int depth) : base(work: work, depth: depth) => m_items = items;

    /// <summary>Gets an array of no elements.</summary>
    public static DocumentArray Empty { get; } = new(depth: 0, items: [], work: 1L);
    /// <inheritdoc/>
    public override JsonValueKind Kind => JsonValueKind.Array;
    /// <inheritdoc/>
    public int Count => m_items.Length;

    /// <inheritdoc/>
    public DocumentValue? this[int index] => m_items[index];

    /// <summary>Gets the elements.</summary>
    public ReadOnlySpan<DocumentValue?> Items => m_items;

    /// <summary>Returns an array of <paramref name="items"/>, which it takes and never changes.</summary>
    public static DocumentArray Of(DocumentValue?[] items) {
        ArgumentNullException.ThrowIfNull(argument: items);
        if (items.Length == 0) { return Empty; }

        var work = 1L;
        var depth = 0;

        foreach (var item in items) {
            work = Add(left: work, right: (item?.Work ?? 1L));
            depth = Math.Max(val1: depth, val2: Beneath(depth: (item?.Depth ?? 0)));
        }
        return new DocumentArray(depth: depth, items: items, work: work);
    }
    /// <inheritdoc/>
    public override JsonNode ToNode() {
        var nodes = new JsonNode?[m_items.Length];

        for (var index = 0; (index < nodes.Length); index++) { nodes[index] = m_items[index]?.ToNode(); }
        return new JsonArray(items: nodes);
    }
    /// <inheritdoc/>
    public override void WriteTo(Utf8JsonWriter writer) {
        writer.WriteStartArray();
        foreach (var item in m_items) {
            if (item is null) { writer.WriteNullValue(); } else { item.WriteTo(writer: writer); }
        }
        writer.WriteEndArray();
    }
    /// <inheritdoc/>
    public IEnumerator<DocumentValue?> GetEnumerator() => ((IEnumerable<DocumentValue?>)m_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
/// <summary>An immutable JSON object: members in the order they were written, each value shared with whatever else
/// holds it.</summary>
public sealed class DocumentObject : DocumentValue, IReadOnlyList<KeyValuePair<string, DocumentValue?>> {
    // Past this many members a lookup reads an index instead of the members in order.
    private const int IndexedCount = 8;

    private readonly KeyValuePair<string, DocumentValue?>[] m_members;

    private Dictionary<string, int>? m_index;

    private DocumentObject(KeyValuePair<string, DocumentValue?>[] members, long work, int depth) : base(work: work, depth: depth) => m_members = members;

    /// <summary>Gets an object of no members.</summary>
    public static DocumentObject Empty { get; } = new(depth: 0, members: [], work: 1L);
    /// <inheritdoc/>
    public override JsonValueKind Kind => JsonValueKind.Object;
    /// <inheritdoc/>
    public int Count => m_members.Length;
    /// <summary>Gets the members, in the order they were written.</summary>
    public ReadOnlySpan<KeyValuePair<string, DocumentValue?>> Members => m_members;

    /// <inheritdoc/>
    public KeyValuePair<string, DocumentValue?> this[int index] => m_members[index];
    /// <summary>Gets the value of the member named <paramref name="name"/>, or <see langword="null"/> when there is
    /// none or it is null.</summary>
    public DocumentValue? this[string name] => (TryGetValue(name: name, value: out var value) ? value : null);

    /// <summary>Returns an object of <paramref name="members"/>, which it takes and never changes.</summary>
    /// <exception cref="ArgumentException">Two members share a name.</exception>
    public static DocumentObject Of(KeyValuePair<string, DocumentValue?>[] members) {
        ArgumentNullException.ThrowIfNull(argument: members);

        var made = OfDistinct(members: members);

        made.CheckNames();
        return made;
    }

    // An object of members already known to carry distinct names (a builder's), which it takes and never changes.
    internal static DocumentObject OfDistinct(KeyValuePair<string, DocumentValue?>[] members) {
        if (members.Length == 0) { return Empty; }

        var work = 1L;
        var depth = 0;

        foreach (var (name, value) in members) {
            work = Add(left: Add(left: work, right: name.Length), right: (value?.Work ?? 1L));
            depth = Math.Max(val1: depth, val2: Beneath(depth: (value?.Depth ?? 0)));
        }
        return new DocumentObject(depth: depth, members: members, work: work);
    }

    /// <summary>Reads the member named <paramref name="name"/>.</summary>
    public bool TryGetValue(string name, out DocumentValue? value) {
        var at = IndexOf(name: name);

        value = ((at >= 0) ? m_members[at].Value : null);
        return (at >= 0);
    }
    /// <summary>Returns whether a member is named <paramref name="name"/>.</summary>
    public bool ContainsKey(string name) => (IndexOf(name: name) >= 0);
    /// <summary>Returns this object with the member named <paramref name="name"/> set to <paramref name="value"/>: in
    /// its place when one is named so, after the others otherwise. This object stands as it was.</summary>
    public DocumentObject With(string name, DocumentValue? value) {
        var at = IndexOf(name: name);
        var members = new KeyValuePair<string, DocumentValue?>[((at >= 0) ? m_members.Length : (m_members.Length + 1))];

        m_members.CopyTo(array: members, index: 0);
        members[((at >= 0) ? at : m_members.Length)] = KeyValuePair.Create(key: name, value: value);
        return Of(members: members);
    }
    /// <inheritdoc/>
    public override JsonNode ToNode() {
        var members = new KeyValuePair<string, JsonNode?>[m_members.Length];

        for (var at = 0; (at < members.Length); at++) { members[at] = KeyValuePair.Create(key: m_members[at].Key, value: m_members[at].Value?.ToNode()); }
        return new JsonObject(properties: members);
    }
    /// <inheritdoc/>
    public override void WriteTo(Utf8JsonWriter writer) {
        writer.WriteStartObject();
        foreach (var (name, value) in m_members) {
            writer.WritePropertyName(propertyName: name);
            if (value is null) { writer.WriteNullValue(); } else { value.WriteTo(writer: writer); }
        }
        writer.WriteEndObject();
    }
    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, DocumentValue?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, DocumentValue?>>)m_members).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private int IndexOf(string name) {
        if (m_members.Length > IndexedCount) {
            return ((m_index ?? BuildIndex()).TryGetValue(key: name, value: out var at) ? at : -1);
        }
        for (var at = 0; (at < m_members.Length); at++) {
            if (string.Equals(a: m_members[at].Key, b: name, comparisonType: StringComparison.Ordinal)) { return at; }
        }
        return -1;
    }
    private Dictionary<string, int> BuildIndex() {
        var index = new Dictionary<string, int>(capacity: m_members.Length, comparer: StringComparer.Ordinal);

        for (var at = 0; (at < m_members.Length); at++) {
            if (!index.TryAdd(key: m_members[at].Key, value: at)) {
                throw new ArgumentException(message: $"Two members are named '{m_members[at].Key}'.", paramName: "members");
            }
        }
        return (m_index = index);
    }
    private void CheckNames() {
        if (m_members.Length > IndexedCount) { _ = BuildIndex(); return; }
        for (var at = 1; (at < m_members.Length); at++) {
            for (var before = 0; (before < at); before++) {
                if (string.Equals(a: m_members[before].Key, b: m_members[at].Key, comparisonType: StringComparison.Ordinal)) {
                    throw new ArgumentException(message: $"Two members are named '{m_members[at].Key}'.", paramName: "members");
                }
            }
        }
    }
}
/// <summary>Builds a <see cref="DocumentArray"/> element by element.</summary>
public sealed class DocumentArrayBuilder {
    private readonly List<DocumentValue?> m_items;

    /// <summary>Initializes a builder holding no elements.</summary>
    public DocumentArrayBuilder() => m_items = [];
    /// <summary>Initializes a builder with room for <paramref name="capacity"/> elements.</summary>
    public DocumentArrayBuilder(int capacity) => m_items = new(capacity: capacity);

    /// <summary>Gets how many elements the builder holds.</summary>
    public int Count => m_items.Count;

    /// <summary>Gets the element at <paramref name="index"/>.</summary>
    public DocumentValue? this[int index] => m_items[index];

    /// <summary>Appends an element.</summary>
    public void Add(DocumentValue? item) => m_items.Add(item: item);
    /// <summary>Returns the array of the elements appended so far.</summary>
    public DocumentArray ToValue() => DocumentArray.Of(items: [.. m_items]);
}
/// <summary>Builds a <see cref="DocumentObject"/> member by member, a member set again keeping its place.</summary>
public sealed class DocumentObjectBuilder : IEnumerable<KeyValuePair<string, DocumentValue?>> {
    // Past this many members a lookup reads an index instead of the members in order.
    private const int IndexedCount = 8;

    private readonly List<KeyValuePair<string, DocumentValue?>> m_members = [];

    private Dictionary<string, int>? m_index;

    /// <summary>Gets how many members the builder holds.</summary>
    public int Count => m_members.Count;

    /// <summary>Gets or sets the value of the member named <paramref name="name"/>: a get answers null when no member
    /// is named so; a set replaces the member in its place or appends it.</summary>
    public DocumentValue? this[string name] {
        get => (((IndexOf(name: name) is var at) && (at >= 0)) ? m_members[at].Value : null);
        set {
            var at = IndexOf(name: name);

            if (at >= 0) {
                m_members[at] = KeyValuePair.Create(key: name, value: value);
            } else {
                Append(name: name, value: value);
            }
        }
    }

    /// <summary>Appends a member.</summary>
    /// <exception cref="ArgumentException">A member is already named <paramref name="name"/>.</exception>
    public void Add(string name, DocumentValue? value) {
        if (IndexOf(name: name) >= 0) { throw new ArgumentException(message: $"A member is already named '{name}'.", paramName: nameof(name)); }
        Append(name: name, value: value);
    }
    /// <summary>Returns whether a member is named <paramref name="name"/>.</summary>
    public bool ContainsKey(string name) => (IndexOf(name: name) >= 0);
    /// <summary>Reads the member named <paramref name="name"/>.</summary>
    public bool TryGetValue(string name, out DocumentValue? value) {
        var at = IndexOf(name: name);

        value = ((at >= 0) ? m_members[at].Value : null);
        return (at >= 0);
    }
    /// <summary>Removes the member named <paramref name="name"/>, the others keeping their order.</summary>
    /// <returns>Whether a member was named so.</returns>
    public bool Remove(string name) {
        var at = IndexOf(name: name);

        if (at < 0) { return false; }
        m_members.RemoveAt(index: at);
        m_index = null;
        return true;
    }
    /// <summary>Returns the object of the members set so far.</summary>
    public DocumentObject ToValue() => DocumentObject.OfDistinct(members: [.. m_members]);
    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, DocumentValue?>> GetEnumerator() => m_members.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Append(string name, DocumentValue? value) {
        m_index?.Add(key: name, value: m_members.Count);
        m_members.Add(item: KeyValuePair.Create(key: name, value: value));
    }
    private int IndexOf(string name) {
        if ((m_index is null) && (m_members.Count > IndexedCount)) {
            m_index = new(capacity: m_members.Count, comparer: StringComparer.Ordinal);
            for (var at = 0; (at < m_members.Count); at++) { m_index.Add(key: m_members[at].Key, value: at); }
        }
        if (m_index is not null) { return (m_index.TryGetValue(key: name, value: out var indexed) ? indexed : -1); }
        for (var at = 0; (at < m_members.Count); at++) {
            if (string.Equals(a: m_members[at].Key, b: name, comparisonType: StringComparison.Ordinal)) { return at; }
        }
        return -1;
    }
}
/// <summary>Reads values as the typed models their JSON spells.</summary>
public static class DocumentValueSerialization {
    /// <summary>Reads <paramref name="value"/> as a <typeparamref name="T"/>, as
    /// <see cref="System.Text.Json.JsonSerializer"/> reads the JSON the value is written as; JSON null for
    /// <see langword="null"/>.</summary>
    /// <typeparam name="T">The model.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="jsonTypeInfo">The model's metadata.</param>
    /// <returns>The model, or the default for JSON null.</returns>
    public static T? Deserialize<T>(this DocumentValue? value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> jsonTypeInfo) {
        ArgumentNullException.ThrowIfNull(argument: jsonTypeInfo);

        var buffer = new System.Buffers.ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
            if (value is null) { writer.WriteNullValue(); } else { value.WriteTo(writer: writer); }
        }
        return JsonSerializer.Deserialize(utf8Json: buffer.WrittenSpan, jsonTypeInfo: jsonTypeInfo);
    }
}
