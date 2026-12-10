namespace Puck.Transpiler.Lowering;

/// <summary>The names a lowering scope binds (its constants, its template arguments' scopes, its locals), held as a
/// chain of frames so that a derived scope adds a frame over the one it derives from instead of copying every
/// binding.</summary>
/// <remarks>A lookup reads the newest frame first, so a name bound in a derived scope hides the same name further
/// up, as a name written into a copy replaced the copied one. A frame another scope has derived from is frozen: a later
/// write to the scope that owns it starts a new frame over it, so a derived scope keeps seeing exactly the bindings it
/// derived from. A chain that grows deeper than <c>FlattenDepth</c> frames is flattened into one, so a lookup's cost
/// stays bounded however many derivations a lowering makes.</remarks>
/// <typeparam name="TValue">The value a name binds.</typeparam>
public sealed class DocumentBindings<TValue> {
    // Past this depth a new frame copies the chain into itself instead of linking to it.
    private const int FlattenDepth = 16;

    private Frame? m_top;
    private readonly long m_created = DocumentBindingSerials.Next();
    private readonly DocumentBindings<TValue>? m_root;
    /// <summary>Initializes a new instance of the <see cref="DocumentBindings{TValue}"/> class, binding nothing.</summary>
    public DocumentBindings() { }
    private DocumentBindings(Frame? top, DocumentBindings<TValue> root) => (m_top, m_root) = (top, root);

    /// <summary>Gets bindings of nothing, for a scope with no locals. Writing to it is an error.</summary>
    public static DocumentBindings<TValue> Empty { get; } = new();

    /// <summary>Gets whether no name is bound.</summary>
    public bool IsEmpty => (m_top is null);
    internal long FrameSerial => (m_top?.Serial ?? long.MinValue);
    internal bool Reaches(DocumentBindings<TValue> declaration, long since) {
        if (ReferenceEquals(objA: this, objB: declaration)) { return true; }
        if (!ReferenceEquals(objA: (m_root ?? this), objB: (declaration.m_root ?? declaration))) { return false; }
        var frame = m_top;

        while ((frame is not null) && !ReferenceEquals(objA: frame, objB: declaration.m_top)) {
            if (!DocumentBindingSerials.MadeSince(serial: frame.Serial, since: since)) { return false; }
            frame = frame.Parent;
        }
        return ReferenceEquals(objA: frame, objB: declaration.m_top);
    }
    // Whether these are a document's own constants, which every document-level declaration resolves its names in;
    // bindings derived from them are not (DocumentKeptEvaluations keeps only what reads these).
    internal bool IsDocumentLevel { get; private set; }

    internal DocumentBindings<TValue> AsDocumentLevel() {
        IsDocumentLevel = true;
        return this;
    }

    /// <summary>Sets the value a name binds, replacing a binding of the same name for these bindings and every one
    /// derived from them afterwards; bindings derived before keep the value they saw.</summary>
    /// <param name="name">The name.</param>
    /// <exception cref="InvalidOperationException">The bindings are <see cref="Empty"/>.</exception>
    public TValue this[string name] {
        set => Set(name: name, value: value);
    }

    /// <summary>Reads the value a name binds, the newest binding first. While an evaluation is kept
    /// (<see cref="DocumentKeptEvaluations"/>), a read that resolves outside the bindings the evaluation made itself is
    /// recorded as one of its inputs.</summary>
    /// <param name="key">The name.</param>
    /// <param name="value">The value, or the default when the name is unbound.</param>
    /// <returns><see langword="true"/> when the name is bound.</returns>
    public bool TryGetValue(string key, out TValue value) => TryGetValue(key: key, serial: out _, value: out value);
    // The read every lookup makes: `serial` is the serial of the frame that answered, or of the oldest frame asked when
    // none did (long.MaxValue when there is no frame), so a kept evaluation can tell a binding it made from one it read.
    internal bool TryGetValue(string key, out TValue value, out long serial) {
        var oldest = long.MaxValue;

        for (var frame = m_top; (frame is not null); frame = frame.Parent) {
            ref var found = ref frame.Find(name: key);

            if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(source: ref found)) {
                value = found;
                serial = frame.Serial;
                if (DocumentKeptEvaluations.Recording && (Role != DocumentBindingRole.None)) {
                    DocumentKeptEvaluations.NoteBinding(bindings: this, found: true, name: key, role: Role, serial: serial, value: value);
                }
                return true;
            }
            oldest = frame.Serial;
        }
        serial = oldest;
        // An empty constants table still answers absence. A later compile can add the missing declaration.
        if (((m_top is not null) || (Role == DocumentBindingRole.Declaration)) && DocumentKeptEvaluations.Recording && (Role != DocumentBindingRole.None)) {
            DocumentKeptEvaluations.NoteBinding(bindings: this, found: false, name: key, role: Role, serial: serial, value: null);
        }
        value = default!;
        return false;
    }
    // What a lookup in these bindings reads, for a kept evaluation's record: a constant's declaration, a local's value,
    // or nothing an evaluation depends on (the scope a template argument is evaluated in).
    private static readonly DocumentBindingRole Role = ((typeof(TValue) == typeof(Puck.Transpiler.Ast.ExpressionNode))
        ? DocumentBindingRole.Declaration
        : ((typeof(TValue) == typeof(System.Text.Json.Nodes.JsonNode))
            ? DocumentBindingRole.Local
            : DocumentBindingRole.None));
    /// <summary>Returns whether a name is bound.</summary>
    /// <param name="key">The name.</param>
    /// <returns><see langword="true"/> when the name is bound.</returns>
    public bool ContainsKey(string key) => TryGetValue(key: key, value: out _);
    /// <summary>Reads the value a name binds, or the default.</summary>
    /// <param name="key">The name.</param>
    /// <returns>The value, or the default when the name is unbound.</returns>
    public TValue? GetValueOrDefault(string key) => (TryGetValue(key: key, value: out var value) ? value : default);
    /// <summary>Binds a name unless it is already bound.</summary>
    /// <param name="key">The name.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the name was unbound and is now bound.</returns>
    /// <exception cref="InvalidOperationException">The bindings are <see cref="Empty"/>.</exception>
    public bool TryAdd(string key, TValue value) {
        if (ContainsKey(key: key)) {
            return false;
        }
        Set(name: key, value: value);
        return true;
    }
    /// <summary>Returns bindings that start as these and change apart from them: a write to either is never seen by
    /// the other.</summary>
    /// <returns>The derived bindings, sharing every frame these hold.</returns>
    public DocumentBindings<TValue> Derive() {
        if (m_top is null) {
            return new(top: null, root: (m_root ?? this));
        }
        m_top.Frozen = true;
        return new(top: m_top, root: (m_root ?? this));
    }
    /// <summary>Returns bindings that add one name over these, which stay as they are.</summary>
    /// <param name="name">The name.</param>
    /// <param name="value">The value.</param>
    /// <returns>The derived bindings.</returns>
    public DocumentBindings<TValue> With(string name, TValue value) {
        var derived = Derive();

        derived.Set(name: name, value: value);
        return derived;
    }
    /// <summary>Returns bindings that add two names over these, which stay as they are; the second wins when the
    /// names are the same.</summary>
    /// <param name="first">The first name.</param>
    /// <param name="firstValue">The first value.</param>
    /// <param name="second">The second name.</param>
    /// <param name="secondValue">The second value.</param>
    /// <returns>The derived bindings.</returns>
    public DocumentBindings<TValue> With(string first, TValue firstValue, string second, TValue secondValue) {
        var derived = Derive();

        derived.Set(name: first, value: firstValue);
        derived.Set(name: second, value: secondValue);
        return derived;
    }
    /// <summary>Returns bindings that add names over these, which stay as they are; a later pair wins over an earlier
    /// one of the same name.</summary>
    /// <param name="bindings">The names and values, in order.</param>
    /// <returns>The derived bindings, or these when <paramref name="bindings"/> is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bindings"/> is <see langword="null"/>.</exception>
    public DocumentBindings<TValue> With(IEnumerable<KeyValuePair<string, TValue>> bindings) {
        ArgumentNullException.ThrowIfNull(argument: bindings);
        DocumentBindings<TValue>? derived = null;

        foreach (var (name, value) in bindings) {
            (derived ??= Derive()).Set(name: name, value: value);
        }
        return (derived ?? this);
    }

    private void Set(string name, TValue value) {
        if (ReferenceEquals(objA: this, objB: Empty)) {
            throw new InvalidOperationException(message: "The empty bindings are shared and bind nothing.");
        }
        if (DocumentKeptEvaluations.Proving || DocumentKeptEvaluations.Recording) {
            DocumentKeptEvaluations.NoteMadeAt(serial: m_created);
        }
        if ((m_top is null) || m_top.Frozen) {
            m_top = new Frame(parent: (((m_top is not null) && (m_top.Depth >= FlattenDepth)) ? m_top.Flattened() : m_top));
        }
        m_top.Set(name: name, value: value);
    }

    // One frame: the first two bindings in fields, since most frames (a lambda's parameters, a loop's item and index)
    // hold one or two; the next few (a function's parameters) in a pair of arrays read in order, which costs a function
    // call no table; and a frame holding more than that (a flattened chain, a document's constants) in a dictionary.
    private sealed class Frame(Frame? parent) {
        // The most bindings past the first two held in arrays before the frame indexes them.
        private const int ListedBindings = 8;

        private string? m_firstName;
        private TValue m_firstValue = default!;
        private string? m_secondName;
        private TValue m_secondValue = default!;
        private string[]? m_moreNames;
        private TValue[]? m_moreValues;
        private int m_moreCount;
        private Dictionary<string, TValue>? m_more;
        private Frame? m_flattened;

        public Frame? Parent { get; } = parent;
        public int Depth { get; } = ((parent?.Depth ?? 0) + 1);
        public bool Frozen { get; set; }
        // When the frame was made, on this thread's clock (DocumentBindingSerials). A flattened frame holds bindings
        // older frames made, so it takes the oldest serial among them: a binding it holds is never mistaken for one a
        // kept evaluation made itself.
        public long Serial { get; private set; } = DocumentBindingSerials.Next();

        // The chain ending at this frozen frame as a short frozen chain, built once and shared by every scope that writes
        // over it: one frame holding the bindings of the frames down to the first frame below this one that indexes its
        // bindings in a table (a document's constants, which every template invocation and function derives from), over
        // that frame, itself shortened the same way when its own chain is deep. A large table is never copied for a few
        // bindings written over it, and a name resolves as it did: the copied frames' bindings hide the table's.
        public Frame Flattened() {
            if (m_flattened is null) {
                var frames = new Stack<Frame>();
                Frame? floor = null;

                for (var frame = this; (frame is not null); frame = frame.Parent) {
                    if ((frame.m_more is not null) && !ReferenceEquals(objA: frame, objB: this)) {
                        floor = frame;
                        break;
                    }
                    frames.Push(item: frame);
                }
                if ((floor is not null) && (floor.Depth >= (FlattenDepth / 2))) {
                    floor = floor.Flattened();
                }
                var flat = new Frame(parent: floor);

                while (frames.TryPop(result: out var frame)) {
                    frame.CopyTo(into: flat);
                    flat.Serial = Math.Min(val1: flat.Serial, val2: frame.Serial);
                }
                flat.Frozen = true;
                m_flattened = flat;
            }
            return m_flattened;
        }
        // The slot binding `name` in this frame, or a null reference when the frame does not bind it: a lookup walks
        // every frame of a chain, so a miss writes nothing (a value holding references written through a by-ref costs a
        // write-barriered copy) and only the frame that answers is read.
        public ref TValue Find(string name) {
            if (string.Equals(a: m_firstName, b: name, comparisonType: StringComparison.Ordinal)) {
                return ref m_firstValue;
            }
            if (string.Equals(a: m_secondName, b: name, comparisonType: StringComparison.Ordinal)) {
                return ref m_secondValue;
            }
            if (m_more is not null) {
                return ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrNullRef(dictionary: m_more, key: name);
            }
            if (Listed(name: name) is var at and >= 0) {
                return ref m_moreValues![at];
            }
            return ref System.Runtime.CompilerServices.Unsafe.NullRef<TValue>();
        }
        public void Set(string name, TValue value) {
            if ((m_firstName is null) || string.Equals(a: m_firstName, b: name, comparisonType: StringComparison.Ordinal)) {
                (m_firstName, m_firstValue) = (name, value);
            } else if ((m_secondName is null) || string.Equals(a: m_secondName, b: name, comparisonType: StringComparison.Ordinal)) {
                (m_secondName, m_secondValue) = (name, value);
            } else if (m_more is not null) {
                m_more[name] = value;
            } else if (Listed(name: name) is var at and >= 0) {
                m_moreValues![at] = value;
            } else if (m_moreCount < ListedBindings) {
                if ((m_moreNames is null) || (m_moreCount == m_moreNames.Length)) {
                    Array.Resize(array: ref m_moreNames, newSize: Math.Min(val1: ListedBindings, val2: Math.Max(val1: 4, val2: (m_moreCount * 2))));
                    Array.Resize(array: ref m_moreValues, newSize: m_moreNames.Length);
                }
                m_moreNames[m_moreCount] = name;
                m_moreValues![m_moreCount] = value;
                m_moreCount++;
            } else {
                m_more = new(capacity: (m_moreCount + 1), comparer: StringComparer.Ordinal);
                for (var index = 0; (index < m_moreCount); index++) { m_more[m_moreNames![index]] = m_moreValues![index]; }
                m_more[name] = value;
                (m_moreNames, m_moreValues, m_moreCount) = (null, null, 0);
            }
        }
        // The index of a binding held in the arrays, or -1.
        private int Listed(string name) {
            for (var index = 0; (index < m_moreCount); index++) {
                if (string.Equals(a: m_moreNames![index], b: name, comparisonType: StringComparison.Ordinal)) { return index; }
            }
            return -1;
        }
        private void CopyTo(Frame into) {
            if (m_firstName is not null) {
                into.Set(name: m_firstName, value: m_firstValue);
            }
            if (m_secondName is not null) {
                into.Set(name: m_secondName, value: m_secondValue);
            }
            for (var index = 0; (index < m_moreCount); index++) {
                into.Set(name: m_moreNames![index], value: m_moreValues![index]);
            }
            if (m_more is not null) {
                foreach (var (name, value) in m_more) {
                    into.Set(name: name, value: value);
                }
            }
        }
    }
}
