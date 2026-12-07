using System.IO.Hashing;
using System.Runtime.InteropServices;
using static Puck.Assets.BinaryCacheEntry;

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
    private protected DocumentCatalog(string name, bool shared) => (Name, Shared) = (name, shared);
    internal bool Shared { get; }

    /// <summary>Gets the name the catalog is held under in a scope's annotations.</summary>
    public string Name { get; }

    // The answer to one question about the catalog, as a digest equal exactly when the answer is.
    private protected abstract UInt128 Answer(CatalogQuestion question, string? key);
    private protected abstract string ValueType { get; }

    // A replay step holds immutable catalog data, never the catalog or its compilation.
    internal interface IWrite {
        long Weight { get; }
        UInt128 ValueDigest();
        bool TryApply(DocumentScope scope);
        bool WritePersisted(BinaryWriter writer);
    }

    // What a fact asks of a catalog.
    internal enum CatalogQuestion : byte {
        Holds,
        Value,
        Entries,
        Count,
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
        var catalogs = scope.Annotations.Catalogs;
        if (!catalogs.TryGetValue(key: name, value: out var held)) {
            var made = create();

            catalogs[name] = made;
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
        if (scope.Annotations.Catalogs.GetValueOrDefault(key: name) is T held) {
            DocumentKeptEvaluations.NoteUnheld();
            return held;
        }
        if (DocumentKeptEvaluations.Recording) {
            if (scope.Annotations.Catalogs.GetValueOrDefault(key: name) is null) {
                DocumentKeptEvaluations.NoteFact(fact: new AbsentAnnotation(Name: name), scope: scope);
            } else {
                DocumentKeptEvaluations.NoteUnheld();
            }
        }
        return null;
    }

    internal sealed record AbsentAnnotation(string Name) : IDocumentFact {
        public UInt128 Ask(DocumentScope scope) => (scope.Annotations.Catalogs.GetValueOrDefault(key: Name) is null ? UInt128.Zero : UInt128.One);
    }
    // A fact about the catalog held under a name, asked of whatever catalog a scope holds under it.
    internal sealed record CatalogFact(string Name, CatalogQuestion Question, string? Key, bool Shared, string Type) : IDocumentFact {
        public UInt128 Ask(DocumentScope scope) =>
            (Shared ? scope.Budget.Catalogs : scope.Annotations.Catalogs).GetValueOrDefault(key: Name) switch {
                DocumentCatalog catalog when catalog.ValueType == Type => catalog.Answer(key: Key, question: Question),
                null when Question is CatalogQuestion.Holds or CatalogQuestion.Count => UInt128.Zero,
                null when Question == CatalogQuestion.Entries => XxHash128.HashToUInt128(source: []),
                _ => UInt128.MaxValue,
            };

        public void Write(BinaryWriter writer) {
            writer.Write(value: Name);
            writer.Write(value: (byte)Question);
            WriteOptionalText(writer: writer, text: Key);
            writer.Write(value: Shared);
            writer.Write(value: Type);
        }
        public static CatalogFact Read(BinaryReader reader) =>
            new(reader.ReadString(), (CatalogQuestion)reader.ReadByte(), ReadOptionalText(reader: reader), reader.ReadBoolean(), reader.ReadString());
    }

    internal enum WriteKind : byte { Name, Text, Encoded }

    internal static IWrite ReadWrite(BinaryReader reader, IDocumentKeptVocabulary vocabulary) {
        var kind = (WriteKind)reader.ReadByte();
        var name = reader.ReadString();
        var key = reader.ReadString();
        var added = (reader.ReadBoolean() ? reader.ReadBoolean() : (bool?)null);
        var shared = reader.ReadBoolean();

        return kind switch {
            WriteKind.Name => new DocumentCatalog<bool>.Write(name, key, reader.ReadBoolean(), DocumentNames.Digest, added, shared),
            WriteKind.Text => new DocumentCatalog<string?>.Write(name, key, ReadOptionalText(reader: reader), DocumentCatalogDigests.Text, added, shared),
            WriteKind.Encoded => vocabulary.CatalogEncoding(name: name).ReadWrite(reader: reader, key: key, added: added, shared: shared),
            _ => throw new InvalidDataException(message: "Unknown kept catalog write."),
        };
    }
}

/// <summary>Owns the binary spelling of a vocabulary's catalog values.</summary>
public abstract class DocumentCatalogEncoding {
    private protected DocumentCatalogEncoding(string name) => Name = name;
    /// <summary>Gets the annotation name of this catalog.</summary>
    public string Name { get; }
    internal abstract DocumentCatalog.IWrite ReadWrite(BinaryReader reader, string key, bool? added, bool shared);
}

/// <summary>Supplies a catalog's value identity and the codec that replays its writes.</summary>
/// <typeparam name="TValue">The value the catalog binds.</typeparam>
/// <param name="name">The annotation name.</param>
/// <param name="digest">The value identity used by reads.</param>
/// <param name="write">Writes a value to a kept record.</param>
/// <param name="read">Reads a value back.</param>
public sealed class DocumentCatalogEncoding<TValue>(string name, Func<TValue, UInt128> digest, Action<BinaryWriter, TValue> write, Func<BinaryReader, TValue> read)
    : DocumentCatalogEncoding(name: name) {
    internal Func<TValue, UInt128> Digest { get; } = digest;
    internal void Write(BinaryWriter writer, TValue value) => write(writer, value);
    internal override DocumentCatalog.IWrite ReadWrite(BinaryReader reader, string key, bool? added, bool shared) =>
        new DocumentCatalog<TValue>.Write(Name, key, read(reader), Digest, added, shared, this);
}

/// <summary>A catalog of keys, each bound to a value, in the order they were first bound (<see cref="DocumentCatalog"/>).
/// A catalog that only holds names binds each to <see langword="true"/>.</summary>
/// <typeparam name="TValue">The value a key binds.</typeparam>
public sealed class DocumentCatalog<TValue> : DocumentCatalog {
    private static readonly string CatalogType = (typeof(TValue).AssemblyQualifiedName ?? typeof(TValue).ToString());
    private protected override string ValueType => CatalogType;
    private readonly Dictionary<string, TValue> m_entries;
    // A value's digest, which a fact about a value or about every entry asks; null when no value can be asked about.
    private readonly Func<TValue, UInt128>? m_digest;

    private readonly DocumentCatalogEncoding<TValue>? m_encoding;

    private DocumentCatalog(string name, Dictionary<string, TValue> entries, Func<TValue, UInt128>? digest, bool shared = false,
        DocumentCatalogEncoding<TValue>? encoding = null) : base(name: name, shared: shared) =>
        (m_entries, m_digest, m_encoding) = (entries, digest, encoding);

    private static Dictionary<string, object?> Store(DocumentScope scope, bool shared) => (shared ? scope.Budget.Catalogs : scope.Annotations.Catalogs);

    internal sealed record Write(string Name, string Key, TValue Value, Func<TValue, UInt128> Digest, bool? Added, bool Shared,
        DocumentCatalogEncoding<TValue>? Encoding = null) : IWrite {
        public long Weight => (64L + (2L * (Key.Length + (Value is string text ? text.Length : 0))));
        public UInt128 ValueDigest() => Digest(Value);

        public bool WritePersisted(BinaryWriter writer) {
            WriteKind kind;
            if (Encoding is not null) {
                kind = WriteKind.Encoded;
            } else if (Digest is Func<bool, UInt128> names && (names == DocumentNames.Digest)) {
                kind = WriteKind.Name;
            } else if (Digest is Func<string, UInt128> texts && (texts == DocumentCatalogDigests.Text)) {
                kind = WriteKind.Text;
            } else {
                return false;
            }
            writer.Write(value: (byte)kind);
            writer.Write(value: Name);
            writer.Write(value: Key);
            writer.Write(value: Added.HasValue);
            if (Added is { } added) { writer.Write(value: added); }
            writer.Write(value: Shared);
            if (Encoding is not null) { Encoding.Write(writer: writer, value: Value); }
            else if (Value is bool flag) { writer.Write(value: flag); }
            else { WriteOptionalText(writer: writer, text: (string?)(object?)Value); }
            return true;
        }

        public bool TryApply(DocumentScope scope) {
            var store = Store(scope: scope, shared: Shared);
            var held = store.GetValueOrDefault(key: Name);
            var catalog = (held as DocumentCatalog<TValue>);
            if ((held is not null) && ((catalog is null) || (catalog.m_digest != Digest))) { return false; }
            var existed = (catalog is not null) && catalog.m_entries.ContainsKey(key: Key);

            if (Added is { } added && (added == existed)) { return false; }
            catalog ??= Obtain(scope: scope, name: Name, digest: Digest, shared: Shared, encoding: Encoding).Catalog;
            DocumentKeptEvaluations.NoteWrite(catalog: catalog, write: this);
            if (Added is false) { return true; }
            DocumentKeptEvaluations.NoteProofAssignment(table: catalog.m_entries, key: Key);
            catalog.m_entries[Key] = Value;
            return true;
        }
    }

    /// <summary>Returns the catalog <paramref name="scope"/>'s annotations hold under <paramref name="name"/>, made empty
    /// the first time, as <paramref name="scope"/> reads and writes it.</summary>
    /// <param name="scope">The scope whose annotations hold the catalog, which its reads are noted in.</param>
    /// <param name="name">The name the catalog is held under.</param>
    /// <param name="digest">A value's digest, equal exactly when the values are, for a catalog whose values a kept
    /// evaluation may ask about; <see langword="null"/> for one whose values it may not.</param>
    /// <returns>The catalog as <paramref name="scope"/> reads and writes it.</returns>
    /// <exception cref="InvalidOperationException">The annotations hold something else under <paramref name="name"/>.</exception>
    /// <param name="shared">Whether all lexical and module scopes in the compilation share this catalog.</param>
    public static DocumentCatalogView<TValue> Of(DocumentScope scope, string name, Func<TValue, UInt128>? digest = null, bool shared = false) =>
        Obtain(scope: scope, name: name, digest: digest, shared: shared, encoding: null);

    /// <summary>Returns a catalog whose values can be written to a kept record and replayed from it.</summary>
    /// <param name="scope">The scope accessing the catalog.</param>
    /// <param name="encoding">The catalog's name, digest and value codec.</param>
    /// <param name="shared">Whether the whole compilation shares the catalog.</param>
    /// <returns>The catalog as this scope reads and writes it.</returns>
    public static DocumentCatalogView<TValue> Of(DocumentScope scope, DocumentCatalogEncoding<TValue> encoding, bool shared = false) =>
        Obtain(scope: scope, name: encoding.Name, digest: encoding.Digest, shared: shared, encoding: encoding);

    private static DocumentCatalogView<TValue> Obtain(DocumentScope scope, string name, Func<TValue, UInt128>? digest, bool shared,
        DocumentCatalogEncoding<TValue>? encoding) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: name);
        var store = Store(scope: scope, shared: shared);
        if (!store.TryGetValue(key: name, value: out var held)) {
            held = new DocumentCatalog<TValue>(digest: digest, entries: new(comparer: StringComparer.Ordinal), name: name, shared: shared, encoding: encoding);
            if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofInsertion(table: store, key: name); }
            store[name] = held;
        }
        return new DocumentCatalogView<TValue>(
            catalog: ((held as DocumentCatalog<TValue>) ?? throw new InvalidOperationException(message: $"The annotation '{name}' holds a {held?.GetType().Name ?? "null"}, not a catalog of {typeof(TValue).Name}.")),
            scope: scope
        );
    }

    /// <summary>Returns the entries of a compilation-wide catalog after lowering.</summary>
    public static IReadOnlyDictionary<string, TValue> SharedEntries(DocumentEvaluationBudget budget, string name) =>
        ((budget.Catalogs.GetValueOrDefault(key: name) as DocumentCatalog<TValue>)?.m_entries ?? (IReadOnlyDictionary<string, TValue>)System.Collections.Immutable.ImmutableDictionary<string, TValue>.Empty);

    /// <summary>Returns the catalog a nested lowering's <paramref name="annotations"/> hold under <paramref name="name"/>,
    /// before any scope reads them: only to write into (<see cref="TryAdd"/>), since a read is noted in a scope.</summary>
    /// <param name="annotations">The nested lowering's annotations.</param>
    /// <param name="name">The name the catalog is held under.</param>
    /// <returns>The catalog.</returns>
    /// <exception cref="InvalidOperationException">The annotations hold no catalog of this kind under
    /// <paramref name="name"/>.</exception>
    public static DocumentCatalog<TValue> In(DocumentAnnotations annotations, string name) {
        ArgumentNullException.ThrowIfNull(argument: annotations);
        return ((annotations.Catalogs.GetValueOrDefault(key: name) as DocumentCatalog<TValue>) ?? throw new InvalidOperationException(message: $"The annotations hold no catalog of {typeof(TValue).Name} named '{name}'."));
    }
    /// <summary>Holds a copy of this catalog in <paramref name="annotations"/> under its name: a nested lowering's own
    /// catalog, which starts as this one and changes apart from it.</summary>
    /// <param name="annotations">The nested lowering's annotations.</param>
    public void CopyInto(DocumentAnnotations annotations) {
        ArgumentNullException.ThrowIfNull(argument: annotations);
        DocumentKeptEvaluations.NoteUnheld();
        annotations.Catalogs[Name] = new DocumentCatalog<TValue>(digest: m_digest, entries: new(dictionary: m_entries, comparer: StringComparer.Ordinal), name: Name, encoding: m_encoding);
    }

    internal bool Holds(DocumentScope scope, string key) {
        NoteFact(scope: scope, question: CatalogQuestion.Holds, key: key);
        return m_entries.ContainsKey(key: key);
    }
    internal bool TryGetValue(DocumentScope scope, string key, out TValue value) {
        var found = m_entries.TryGetValue(key: key, value: out value!);
        if (found && (m_digest is null)) {
            DocumentKeptEvaluations.NoteUnheld();
        } else {
            NoteFact(scope: scope, question: CatalogQuestion.Value, key: key);
        }
        return found;
    }
    internal IReadOnlyDictionary<string, TValue> Entries(DocumentScope scope) {
        if ((m_digest is null) && (m_entries.Count != 0)) {
            DocumentKeptEvaluations.NoteUnheld();
        } else {
            NoteFact(scope: scope, question: (m_digest is null ? CatalogQuestion.Count : CatalogQuestion.Entries), key: null);
        }
        return m_entries;
    }
    internal int Count(DocumentScope scope) {
        NoteFact(scope: scope, question: CatalogQuestion.Count, key: null);
        return m_entries.Count;
    }
    /// <summary>Binds <paramref name="key"/> to <paramref name="value"/>, replacing a value bound before.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public void Set(string key, TValue value) {
        Note(key: key, value: value, added: null);
        if (DocumentKeptEvaluations.Proving) {
            DocumentKeptEvaluations.NoteProofAssignment(table: m_entries, key: key);
        }
        m_entries[key] = value;
    }
    /// <summary>Binds <paramref name="key"/> to <paramref name="value"/> unless it is bound already.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the key was unbound and is now bound.</returns>
    public bool TryAdd(string key, TValue value) {
        if (DocumentKeptEvaluations.Proving && (m_digest is null)) { DocumentKeptEvaluations.NoteUnheld(); }
        var added = m_entries.TryAdd(key: key, value: value);
        if (added && DocumentKeptEvaluations.Proving) {
            DocumentKeptEvaluations.NoteProofInsertion(table: m_entries, key: key);
        }
        Note(key: key, value: value, added: added);
        return added;
    }
    private void Note(string key, TValue value, bool? added) {
        if (!DocumentKeptEvaluations.Recording) { return; }
        if (m_digest is null) {
            DocumentKeptEvaluations.NoteUnheld();
        } else {
            DocumentKeptEvaluations.NoteWrite(catalog: this, write: new Write(Name: Name, Key: key, Value: value, Digest: m_digest, Added: added, Shared: Shared, Encoding: m_encoding));
        }
    }

    private void NoteFact(DocumentScope scope, CatalogQuestion question, string? key) {
        if (DocumentKeptEvaluations.Recording) {
            DocumentKeptEvaluations.NoteFact(fact: new CatalogFact(Name: Name, Key: key, Question: question, Shared: Shared, Type: CatalogType), scope: scope);
        }
    }

    private protected override UInt128 Answer(CatalogQuestion question, string? key) {
        switch (question) {
            case CatalogQuestion.Count:
                return (UInt128)(uint)m_entries.Count;
            case CatalogQuestion.Holds:
                return (m_entries.ContainsKey(key: key!) ? UInt128.One : UInt128.Zero);
            case CatalogQuestion.Value:
                return (m_entries.TryGetValue(key: key!, value: out var value) ? (m_digest?.Invoke(arg: value) ?? UInt128.Zero) : UInt128.MaxValue);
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
    public int Count => Catalog.Count(scope: m_scope);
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

/// <summary>The value digests catalogs of common values ask facts with (<see cref="DocumentCatalog{TValue}"/>).</summary>
public static class DocumentCatalogDigests {
    [ThreadStatic]
    private static XxHash128? Hasher;

    /// <summary>Digests a text, apart from every other text and from <see langword="null"/>.</summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns>The digest.</returns>
    public static UInt128 Text(string? text) {
        var hash = (Hasher ??= new XxHash128());

        hash.Reset();
        AppendText(hash: hash, text: text);
        return hash.GetCurrentHashAsUInt128();
    }
    /// <summary>Digests texts in order, apart from every other sequence.</summary>
    /// <param name="texts">The texts.</param>
    /// <returns>The digest.</returns>
    public static UInt128 Texts(IEnumerable<string?> texts) {
        ArgumentNullException.ThrowIfNull(argument: texts);
        var hash = (Hasher ?? new XxHash128());

        // The caller's enumeration can itself ask for a digest.
        Hasher = null;
        hash.Reset();
        try {
            foreach (var text in texts) {
                AppendText(hash: hash, text: text);
            }
            return hash.GetCurrentHashAsUInt128();
        } finally {
            Hasher = hash;
        }
    }

    internal static void AppendText(XxHash128 hash, string? text) {
        var length = (text?.Length ?? -1);

        hash.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in length)));
        if (text is not null) { hash.Append(source: MemoryMarshal.AsBytes(span: text.AsSpan())); }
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
