using System.IO.Hashing;
using System.Runtime.InteropServices;

namespace Puck.Transpiler.Lowering;

/// <summary>
/// The one holder of a compilation's compile-wide state: names, keys and values the lowering declares and later reads
/// (the rows and pools a document declares, the names it generated, the families its state declares), each catalog held
/// in a scope's annotations under its name. A kept evaluation's record holds what was read of a catalog and replays or
/// refuses what was written to it (<see cref="DocumentKeptEvaluations"/>), so state outside the document's bindings is
/// read and written only through a catalog.
/// <para>
/// A read notes a fact: the answer to one question (whether a name is held, the value a key binds, every entry in order),
/// which a kept evaluation's proof asks again of the catalog of the same name in the scope it stands in. A write while an
/// evaluation is recorded is noted too (<see cref="DocumentKeptEvaluations.NoteWrite"/>). State a catalog cannot answer
/// a question about is held through <see cref="Opaque{T}"/>, whose every access while an evaluation is recorded leaves
/// it unkept.
/// </para>
/// </summary>
public abstract class DocumentCatalog {
    private protected DocumentCatalog(string name) => Name = name;

    /// <summary>Gets the name the catalog is held under in a scope's annotations.</summary>
    public string Name { get; }

    // The answer to one question about the catalog, as a digest equal exactly when the answer is.
    private protected abstract UInt128 Answer(CatalogQuestion question, string? key);

    // What a fact asks of a catalog.
    private protected enum CatalogQuestion : byte {
        Holds,
        Value,
        Entries,
    }

    /// <summary>Returns compile-wide state no catalog can answer a question about (a list of syntax and scopes, an object
    /// keyed by identity), held in <paramref name="scope"/>'s annotations under <paramref name="name"/> and made by
    /// <paramref name="create"/> the first time. Every access while an evaluation is recorded leaves it unkept.</summary>
    /// <typeparam name="T">The state's type.</typeparam>
    /// <param name="scope">The scope whose annotations hold the state.</param>
    /// <param name="name">The name the state is held under.</param>
    /// <param name="create">Makes the state when the annotations hold none.</param>
    /// <returns>The state, which the caller reads and writes in place.</returns>
    /// <exception cref="InvalidOperationException">The annotations hold something else under <paramref name="name"/>.</exception>
    public static T Opaque<T>(DocumentScope scope, string name, Func<T> create) where T : class {
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: create);
        DocumentKeptEvaluations.NoteUnheld();
        if (!scope.Annotations.TryGetValue(key: name, value: out var held)) {
            var made = create();

            scope.Annotations[name] = made;
            return made;
        }
        return ((held as T) ?? throw new InvalidOperationException(message: $"The annotation '{name}' holds a {held?.GetType().Name ?? "null"}, not a {typeof(T).Name}."));
    }
    /// <summary>Returns the opaque state <paramref name="scope"/>'s annotations hold under <paramref name="name"/>, or
    /// <see langword="null"/> when they hold none (<see cref="Opaque{T}"/>).</summary>
    /// <typeparam name="T">The state's type.</typeparam>
    /// <param name="scope">The scope whose annotations hold the state.</param>
    /// <param name="name">The name the state is held under.</param>
    /// <returns>The state, or <see langword="null"/>.</returns>
    public static T? OpaqueOrNull<T>(DocumentScope scope, string name) where T : class {
        ArgumentNullException.ThrowIfNull(argument: scope);
        DocumentKeptEvaluations.NoteUnheld();
        return (scope.Annotations.GetValueOrDefault(key: name) as T);
    }

    // A fact about the catalog held under a name, asked of whatever catalog a scope holds under it.
    private protected sealed record CatalogFact(string Catalog, CatalogQuestion Question, string? Key) : IDocumentFact {
        public UInt128 Ask(DocumentScope scope) => ((scope.Annotations.GetValueOrDefault(key: Catalog) is DocumentCatalog catalog)
            ? catalog.Answer(key: Key, question: Question)
            : UInt128.MaxValue);
    }
}

/// <summary>A catalog of keys, each bound to a value, in the order they were first bound (<see cref="DocumentCatalog"/>).
/// A catalog that only holds names binds each to <see langword="true"/>.</summary>
/// <typeparam name="TValue">The value a key binds.</typeparam>
public sealed class DocumentCatalog<TValue> : DocumentCatalog {
    private readonly Dictionary<string, TValue> m_entries;
    // A value's digest, which a fact about a value or about every entry asks; null when no value can be asked about.
    private readonly Func<TValue, UInt128>? m_digest;

    private DocumentCatalog(string name, Dictionary<string, TValue> entries, Func<TValue, UInt128>? digest) : base(name: name) =>
        (m_entries, m_digest) = (entries, digest);

    /// <summary>Returns the catalog <paramref name="scope"/>'s annotations hold under <paramref name="name"/>, made empty
    /// the first time, as <paramref name="scope"/> reads and writes it.</summary>
    /// <param name="scope">The scope whose annotations hold the catalog, which its reads are noted in.</param>
    /// <param name="name">The name the catalog is held under.</param>
    /// <param name="digest">A value's digest, equal exactly when the values are, for a catalog whose values a kept
    /// evaluation may ask about; <see langword="null"/> for one whose values it may not.</param>
    /// <returns>The catalog as <paramref name="scope"/> reads and writes it.</returns>
    /// <exception cref="InvalidOperationException">The annotations hold something else under <paramref name="name"/>.</exception>
    public static DocumentCatalogView<TValue> Of(DocumentScope scope, string name, Func<TValue, UInt128>? digest = null) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: name);
        if (!scope.Annotations.TryGetValue(key: name, value: out var held)) {
            held = new DocumentCatalog<TValue>(digest: digest, entries: new(comparer: StringComparer.Ordinal), name: name);
            scope.Annotations[name] = held;
        }
        return new DocumentCatalogView<TValue>(
            catalog: ((held as DocumentCatalog<TValue>) ?? throw new InvalidOperationException(message: $"The annotation '{name}' holds a {held?.GetType().Name ?? "null"}, not a catalog of {typeof(TValue).Name}.")),
            scope: scope
        );
    }

    /// <summary>Returns the catalog a nested lowering's <paramref name="annotations"/> hold under <paramref name="name"/>,
    /// before any scope reads them: only to write into (<see cref="TryAdd"/>), since a read is noted in a scope.</summary>
    /// <param name="annotations">The nested lowering's annotations.</param>
    /// <param name="name">The name the catalog is held under.</param>
    /// <returns>The catalog.</returns>
    /// <exception cref="InvalidOperationException">The annotations hold no catalog of this kind under
    /// <paramref name="name"/>.</exception>
    public static DocumentCatalog<TValue> In(Dictionary<string, object?> annotations, string name) {
        ArgumentNullException.ThrowIfNull(argument: annotations);
        return ((annotations.GetValueOrDefault(key: name) as DocumentCatalog<TValue>) ?? throw new InvalidOperationException(message: $"The annotations hold no catalog of {typeof(TValue).Name} named '{name}'."));
    }
    /// <summary>Holds a copy of this catalog in <paramref name="annotations"/> under its name: a nested lowering's own
    /// catalog, which starts as this one and changes apart from it.</summary>
    /// <param name="annotations">The nested lowering's annotations.</param>
    public void CopyInto(Dictionary<string, object?> annotations) {
        ArgumentNullException.ThrowIfNull(argument: annotations);
        DocumentKeptEvaluations.NoteUnheld();
        annotations[Name] = new DocumentCatalog<TValue>(digest: m_digest, entries: new(dictionary: m_entries, comparer: StringComparer.Ordinal), name: Name);
    }

    internal bool Holds(DocumentScope scope, string key) {
        DocumentKeptEvaluations.NoteFact(fact: new CatalogFact(Catalog: Name, Key: key, Question: CatalogQuestion.Holds), scope: scope);
        return m_entries.ContainsKey(key: key);
    }
    internal bool TryGetValue(DocumentScope scope, string key, out TValue value) {
        if (m_digest is null) {
            DocumentKeptEvaluations.NoteUnheld();
        } else {
            DocumentKeptEvaluations.NoteFact(fact: new CatalogFact(Catalog: Name, Key: key, Question: CatalogQuestion.Value), scope: scope);
        }
        return m_entries.TryGetValue(key: key, value: out value!);
    }
    internal IReadOnlyDictionary<string, TValue> Entries(DocumentScope scope) {
        if (m_digest is null) {
            DocumentKeptEvaluations.NoteUnheld();
        } else {
            DocumentKeptEvaluations.NoteFact(fact: new CatalogFact(Catalog: Name, Key: null, Question: CatalogQuestion.Entries), scope: scope);
        }
        return m_entries;
    }
    /// <summary>Binds <paramref name="key"/> to <paramref name="value"/>, replacing a value bound before.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public void Set(string key, TValue value) {
        DocumentKeptEvaluations.NoteWrite();
        m_entries[key] = value;
    }
    /// <summary>Binds <paramref name="key"/> to <paramref name="value"/> unless it is bound already.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the key was unbound and is now bound.</returns>
    public bool TryAdd(string key, TValue value) {
        DocumentKeptEvaluations.NoteWrite();
        return m_entries.TryAdd(key: key, value: value);
    }

    private protected override UInt128 Answer(CatalogQuestion question, string? key) {
        switch (question) {
            case CatalogQuestion.Holds:
                return (m_entries.ContainsKey(key: key!) ? UInt128.One : UInt128.Zero);
            case CatalogQuestion.Value:
                return (m_entries.TryGetValue(key: key!, value: out var value) ? m_digest!(arg: value) : UInt128.MaxValue);
            default: {
                    var hash = new XxHash128();

                    foreach (var (name, entry) in m_entries) {
                        Span<UInt128> pair = [DocumentCatalogDigests.Text(text: name), m_digest!(arg: entry)];

                        hash.Append(source: MemoryMarshal.AsBytes(span: pair));
                    }
                    return hash.GetCurrentHashAsUInt128();
                }
        }
    }
}

/// <summary>A catalog as one scope reads and writes it: each read is noted as a fact in that scope
/// (<see cref="DocumentCatalog"/>).</summary>
/// <typeparam name="TValue">The value a key binds.</typeparam>
public readonly struct DocumentCatalogView<TValue> {
    private readonly DocumentScope m_scope;

    internal DocumentCatalogView(DocumentScope scope, DocumentCatalog<TValue> catalog) => (m_scope, Catalog) = (scope, catalog);

    /// <summary>Gets the catalog read.</summary>
    public DocumentCatalog<TValue> Catalog { get; }

    /// <summary>Returns whether the catalog binds <paramref name="key"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool ContainsKey(string key) => Catalog.Holds(key: key, scope: m_scope);
    /// <summary>Binds <paramref name="key"/> to a value, replacing a value bound before (<see cref="Set"/>).</summary>
    /// <param name="key">The key.</param>
    public TValue this[string key] {
        set => Set(key: key, value: value);
    }
    /// <summary>Gets every value, in the order its key was first bound.</summary>
    public IEnumerable<TValue> Values => Entries().Values;
    /// <summary>Gets how many keys the catalog binds.</summary>
    public int Count => Entries().Count;
    /// <summary>Returns an enumerator over every entry, in the order its key was first bound.</summary>
    /// <returns>The enumerator.</returns>
    public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() => Entries().GetEnumerator();
    /// <summary>Reads the value the catalog binds <paramref name="key"/> to.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value, or the default when the key is unbound.</param>
    /// <returns><see langword="true"/> when the key is bound.</returns>
    public bool TryGetValue(string key, out TValue value) => Catalog.TryGetValue(key: key, scope: m_scope, value: out value);
    /// <summary>Gets every entry, in the order its key was first bound.</summary>
    /// <returns>The entries, borrowed: they change as the catalog does.</returns>
    public IReadOnlyDictionary<string, TValue> Entries() => Catalog.Entries(scope: m_scope);
    /// <summary>Binds <paramref name="key"/> to <paramref name="value"/>, replacing a value bound before.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public void Set(string key, TValue value) => Catalog.Set(key: key, value: value);
    /// <summary>Binds <paramref name="key"/> to <paramref name="value"/> unless it is bound already.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the key was unbound and is now bound.</returns>
    public bool TryAdd(string key, TValue value) => Catalog.TryAdd(key: key, value: value);
}

/// <summary>The value digests catalogs of common values ask facts with (<see cref="DocumentCatalog{TValue}.Of"/>).</summary>
public static class DocumentCatalogDigests {
    /// <summary>Digests a text, apart from every other text and from <see langword="null"/>.</summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns>The digest.</returns>
    public static UInt128 Text(string? text) {
        var hash = new XxHash128();
        var length = (text?.Length ?? -1);

        hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in length)));
        if (text is not null) { hash.Append(source: MemoryMarshal.AsBytes(span: text.AsSpan())); }
        return hash.GetCurrentHashAsUInt128();
    }
    /// <summary>Digests texts in order, apart from every other sequence.</summary>
    /// <param name="texts">The texts.</param>
    /// <returns>The digest.</returns>
    public static UInt128 Texts(IEnumerable<string?> texts) {
        ArgumentNullException.ThrowIfNull(argument: texts);
        var hash = new XxHash128();

        foreach (var text in texts) {
            var length = (text?.Length ?? -1);

            hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in length)));
            if (text is not null) { hash.Append(source: MemoryMarshal.AsBytes(span: text.AsSpan())); }
        }
        return hash.GetCurrentHashAsUInt128();
    }
}

/// <summary>The writes and reads of a catalog that holds only names (<see cref="DocumentCatalog{TValue}"/> binding each
/// name to <see langword="true"/>).</summary>
public static class DocumentNames {
    /// <summary>Adds <paramref name="item"/> to a name catalog.</summary>
    /// <param name="names">The catalog.</param>
    /// <param name="item">The name.</param>
    /// <returns><see langword="true"/> when the name was not held and is now.</returns>
    public static bool Add(this DocumentCatalogView<bool> names, string item) => names.TryAdd(key: item, value: true);
    /// <summary>Digests a name catalog's value, which is always <see langword="true"/>.</summary>
    /// <param name="held">The value.</param>
    /// <returns>The digest.</returns>
    public static UInt128 Digest(bool held) => (held ? UInt128.One : UInt128.Zero);
}
