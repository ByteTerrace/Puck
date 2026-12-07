namespace Puck.Transpiler.Lowering;

/// <summary>How a kept evaluation proves a read of an annotation it makes (<see cref="DocumentAnnotation{T}"/>,
/// <see cref="DocumentKeptEvaluations"/>).</summary>
public enum DocumentAnnotationKind : byte {
    /// <summary>An input the host sets before lowering begins (a module's lowering starts from its user's), constant
    /// while it runs. A read while an evaluation is recorded is a fact its proof asks again in the scope it is served in;
    /// a read of a value the key cannot digest leaves the evaluation unkept.</summary>
    Input,
    /// <summary>A position the lowering holds around a nested lowering and restores
    /// (<see cref="DocumentAnnotation{T}.Hold(DocumentScope, T)"/>). A value an evaluation held itself is its own; a
    /// read of a value held before the evaluation began is a fact its proof asks again, and leaves it unkept when the
    /// key cannot digest the value.</summary>
    Context,
    /// <summary>State whose readers prove what they read through a door of their own (the document view's row facts,
    /// the kept evaluations' own expansion and origin ledgers, the template door's pool bindings), or a cache whose
    /// entries say when they were derived (<see cref="DocumentKeptEvaluations.NoteDerived"/>). A read records
    /// nothing.</summary>
    Ledger,
}

/// <summary>A key of a lowering's annotations: the one way state outside the document's bindings is read or written
/// (<see cref="DocumentAnnotations"/>). The key's kind says how a kept evaluation proves a read of it, so a new reader
/// cannot read past the proof.</summary>
public abstract class DocumentAnnotation {
    // Every key made in this process, by name, so a persisted fact names its key.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DocumentAnnotation> Keys = new(comparer: StringComparer.Ordinal);

    private protected DocumentAnnotation(string name, DocumentAnnotationKind kind, bool position) {
        ArgumentException.ThrowIfNullOrEmpty(argument: name);
        (Name, Kind, IsPosition) = (name, kind, position);
        Fact = new AnnotationFact(key: this);
        if (!Keys.TryAdd(key: name, value: this)) { throw new InvalidOperationException(message: $"An annotation named '{name}' already exists; each key's name is its own."); }
    }

    // The key made in this process under `name`, whose read a persisted fact names.
    internal static DocumentAnnotation? Named(string name) => Keys.GetValueOrDefault(key: name);
    // The key a fact asks about, when the fact is a read of an annotation.
    internal static DocumentAnnotation? Asked(IDocumentFact fact) => ((fact as AnnotationFact)?.Key);

    /// <summary>Gets the key's name, unique among the keys a lowering reads; a persisted fact names its key by it.</summary>
    public string Name { get; }
    /// <summary>Gets how a kept evaluation proves a read of the key.</summary>
    public DocumentAnnotationKind Kind { get; }
    // Whether the key holds the position a kept evaluation's key is made at (DocumentLowering.MemberContext): a value
    // held before the evaluation began is the one its key holds.
    internal bool IsPosition { get; }
    // The question a read of the key asks: what the key holds in the scope the proof stands in.
    internal IDocumentFact Fact { get; }

    // The digest of a value the key holds, equal exactly when the values are: an absent value is zero, and a value the
    // key cannot digest is null.
    internal abstract UInt128? DigestOf(object? value);

    // Notes a read of `slot` through this key in `scope` as its kind says.
    internal void NoteRead(DocumentScope scope, DocumentAnnotations.Slot slot) {
        if (!DocumentKeptEvaluations.Proving && !DocumentKeptEvaluations.Recording) { return; }
        switch (Kind) {
            case DocumentAnnotationKind.Input:
                if (DigestOf(value: slot.Value) is null) {
                    DocumentKeptEvaluations.NoteUnheld();
                } else {
                    DocumentKeptEvaluations.NoteFact(fact: Fact, scope: scope);
                }
                break;
            case DocumentAnnotationKind.Context:
                DocumentKeptEvaluations.NoteContext(key: this, serial: slot.Serial, value: slot.Value);
                break;
        }
    }

    private sealed class AnnotationFact(DocumentAnnotation key) : IDocumentFact {
        public DocumentAnnotation Key => key;
        public UInt128 Ask(DocumentScope scope) => (key.DigestOf(value: scope.Annotations.SlotOf(key: key).Value) ?? UInt128.MaxValue);
        public void NoteProved(DocumentScope scope) => key.NoteRead(scope: scope, slot: scope.Annotations.SlotOf(key: key));
        public override string ToString() => key.Name;
    }
}

/// <summary>A key of a lowering's annotations holding a <typeparamref name="T"/> (<see cref="DocumentAnnotation"/>).</summary>
/// <typeparam name="T">The value the key holds.</typeparam>
public sealed class DocumentAnnotation<T> : DocumentAnnotation {
    private readonly Func<T, UInt128>? m_digest;

    private DocumentAnnotation(string name, DocumentAnnotationKind kind, Func<T, UInt128>? digest, bool position = false) : base(kind: kind, name: name, position: position) =>
        m_digest = digest;

    /// <summary>Creates a key for an input the host sets before lowering begins (<see cref="DocumentAnnotationKind.Input"/>).</summary>
    /// <param name="name">The key's name.</param>
    /// <param name="digest">The digest of a value, equal exactly when the values are; <see langword="null"/> when no
    /// value can be digested, so a read of one leaves the evaluation that made it unkept.</param>
    /// <returns>The key.</returns>
    public static DocumentAnnotation<T> Input(string name, Func<T, UInt128>? digest = null) => new(digest: digest, kind: DocumentAnnotationKind.Input, name: name);
    /// <summary>Creates a key for a position the lowering holds around a nested lowering
    /// (<see cref="DocumentAnnotationKind.Context"/>).</summary>
    /// <param name="name">The key's name.</param>
    /// <param name="digest">The digest of a value, equal exactly when the values are; <see langword="null"/> when no
    /// value can be digested, so a read of one held before an evaluation began leaves the evaluation unkept.</param>
    /// <returns>The key.</returns>
    public static DocumentAnnotation<T> Context(string name, Func<T, UInt128>? digest = null) => new(digest: digest, kind: DocumentAnnotationKind.Context, name: name);
    /// <summary>Creates a key for state whose readers prove what they read themselves
    /// (<see cref="DocumentAnnotationKind.Ledger"/>).</summary>
    /// <param name="name">The key's name.</param>
    /// <returns>The key.</returns>
    public static DocumentAnnotation<T> Ledger(string name) => new(digest: null, kind: DocumentAnnotationKind.Ledger, name: name);
    // The key of the position a kept evaluation's key is made at (DocumentLowering.MemberContext).
    internal static DocumentAnnotation<T> Position(string name) => new(digest: null, kind: DocumentAnnotationKind.Context, name: name, position: true);

    internal override UInt128? DigestOf(object? value) => value switch {
        null => UInt128.Zero,
        T held when (m_digest is not null) => m_digest(arg: held),
        _ => null,
    };

    /// <summary>Reads what the key holds in <paramref name="scope"/>'s annotations, noting the read as the key's kind
    /// says (<see cref="DocumentAnnotationKind"/>).</summary>
    /// <param name="scope">The scope the read is made in.</param>
    /// <returns>The value, or the default when the key holds none.</returns>
    public T? Read(DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        var slot = scope.Annotations.SlotOf(key: this);

        if (Kind != DocumentAnnotationKind.Ledger) { NoteRead(scope: scope, slot: slot); }
        return ((slot.Value is T value) ? value : default);
    }
    /// <summary>Sets what the key holds in <paramref name="annotations"/>: an input or a ledger's value, or a position
    /// held until the position that encloses it is restored.</summary>
    /// <param name="annotations">The annotations.</param>
    /// <param name="value">The value, or the default to hold none.</param>
    public void Set(DocumentAnnotations annotations, T? value) {
        ArgumentNullException.ThrowIfNull(argument: annotations);
        annotations.Put(key: this, slot: new DocumentAnnotations.Slot(Serial: ((Kind == DocumentAnnotationKind.Context) ? DocumentBindingSerials.Next() : 0), Value: value), undo: true);
    }
    /// <summary>Sets what the key holds in <paramref name="scope"/>'s annotations
    /// (<see cref="Set(DocumentAnnotations, T)"/>).</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="value">The value, or the default to hold none.</param>
    public void Set(DocumentScope scope, T? value) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        Set(annotations: scope.Annotations, value: value);
    }
    /// <summary>Holds <paramref name="value"/> as the position <paramref name="scope"/>'s annotations stand at until
    /// the returned scope restores the one held before.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="value">The value, or the default to hold none.</param>
    /// <returns>The scope that restores the previous value.</returns>
    /// <exception cref="InvalidOperationException">The key is not a <see cref="DocumentAnnotationKind.Context"/> key.</exception>
    public Holding Hold(DocumentScope scope, T? value) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        if (Kind != DocumentAnnotationKind.Context) { throw new InvalidOperationException(message: $"The annotation '{Name}' is not a position, so it is not held."); }
        var annotations = scope.Annotations;
        var previous = annotations.SlotOf(key: this);

        annotations.Put(key: this, slot: new DocumentAnnotations.Slot(Serial: DocumentBindingSerials.Next(), Value: value), undo: false);
        return new Holding(annotations: annotations, key: this, previous: previous);
    }
    /// <summary>A position held by <see cref="Hold"/>, restored when disposed.</summary>
    public readonly struct Holding : IDisposable {
        private readonly DocumentAnnotations? m_annotations;
        private readonly DocumentAnnotation m_key;
        private readonly DocumentAnnotations.Slot m_previous;

        internal Holding(DocumentAnnotations annotations, DocumentAnnotation key, DocumentAnnotations.Slot previous) =>
            (m_annotations, m_key, m_previous) = (annotations, key, previous);

        /// <summary>Restores the position held before.</summary>
        public void Dispose() => m_annotations?.Put(key: m_key, slot: m_previous, undo: false);
    }
}

/// <summary>A lowering's annotations: the state outside the document's bindings its scopes share, each value under a
/// <see cref="DocumentAnnotation"/> whose kind says how a kept evaluation proves a read of it, and the catalogs held by
/// name (<see cref="DocumentCatalog"/>). Nothing is read or written here except through a key or a catalog.</summary>
/// <remarks>A module's lowering holds annotations of its own, which start as some of its user's
/// (<see cref="Share(DocumentAnnotations, DocumentAnnotation)"/>, <see cref="ShareCatalog"/>).</remarks>
public sealed class DocumentAnnotations {
    // What a key holds, and for a position the serial on the thread's clock (DocumentBindingSerials) it was held at, so a
    // kept evaluation tells a position it held from one held before it began.
    internal readonly record struct Slot(object? Value, long Serial);

    private readonly Dictionary<DocumentAnnotation, Slot> m_slots = new(comparer: ReferenceEqualityComparer.Instance);

    // The catalogs held by name (DocumentCatalog), read and written only through a catalog.
    internal Dictionary<string, object?> Catalogs { get; } = new(comparer: StringComparer.Ordinal);

    internal Slot SlotOf(DocumentAnnotation key) => m_slots.GetValueOrDefault(key: key);
    internal void Put(DocumentAnnotation key, Slot slot, bool undo) {
        if (undo && DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofAssignment(key: key, table: m_slots); }
        m_slots[key] = slot;
    }

    /// <summary>Holds what <paramref name="key"/> holds in <paramref name="source"/> here too, a position with the serial
    /// it was held at, so a module's lowering starts where its user stands.</summary>
    /// <param name="source">The annotations shared from.</param>
    /// <param name="key">The key.</param>
    public void Share(DocumentAnnotations source, DocumentAnnotation key) {
        ArgumentNullException.ThrowIfNull(argument: source);
        ArgumentNullException.ThrowIfNull(argument: key);
        if (source.m_slots.TryGetValue(key: key, value: out var slot)) { m_slots[key] = slot; }
    }
    /// <summary>Holds the catalog <paramref name="source"/> holds under <paramref name="name"/> here too, the same
    /// catalog read and written from both.</summary>
    /// <param name="source">The annotations shared from.</param>
    /// <param name="name">The catalog's name.</param>
    public void ShareCatalog(DocumentAnnotations source, string name) {
        ArgumentNullException.ThrowIfNull(argument: source);
        if (source.Catalogs.TryGetValue(key: name, value: out var catalog)) { Catalogs[name] = catalog; }
    }
    /// <summary>Drops the catalog held under <paramref name="name"/>, so the next reader starts an empty one.</summary>
    /// <param name="name">The catalog's name.</param>
    /// <returns><see langword="true"/> when a catalog was held.</returns>
    public bool ForgetCatalog(string name) => Catalogs.Remove(key: name);
}
