using Puck.Maths;

namespace Puck.Abstractions;

/// <summary>
/// A small table of products of code, each held against the bytes it was derived from: a reader that decodes the same
/// bytes again (a continuation that carries one unchanged record on every tick) takes the value it derived the first
/// time instead of deriving it again. A value is found by its content, never by the identity of the buffer that held
/// it, so it must be immutable and its derivation a function of the bytes alone. Every entry is forgotten once
/// <see cref="CodeRevision.Current"/> moves, as <see cref="CodeDerivedTable{TKey, TValue}"/>'s are.
/// <para>
/// The table holds a fixed number of entries, each in the slot the hash of its bytes chooses; a later value whose bytes
/// hash to an occupied slot replaces the one held there, so a table never grows, and a reader whose bytes keep changing
/// costs one hash and one comparison more than deriving alone. Safe for concurrent use: an entry is published whole.
/// </para>
/// </summary>
/// <typeparam name="TValue">The type of the derived values.</typeparam>
public sealed class ContentDerivedTable<TValue> where TValue : class {
    private sealed class Entry(int revision, ulong hash, byte[] content, TValue value) {
        public int Revision { get; } = revision;
        public ulong Hash { get; } = hash;
        public byte[] Content { get; } = content;
        public TValue Value { get; } = value;
    }

    private readonly Entry?[] m_slots;
    private readonly int m_mask;

    /// <summary>Initializes a new instance of the <see cref="ContentDerivedTable{TValue}"/> class.</summary>
    /// <param name="capacity">The number of entries the table holds, a power of two from 1 to 4096.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is not a power of two in range.</exception>
    public ContentDerivedTable(int capacity) {
        if ((capacity < 1) || (capacity > 4096) || !int.IsPow2(value: capacity)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(capacity), message: "a content table holds a power of two from 1 to 4096 entries");
        }
        m_slots = new Entry?[capacity];
        m_mask = (capacity - 1);
    }

    /// <summary>Gets the value derived from <paramref name="content"/>, or <see langword="null"/> when the table holds
    /// none for those bytes under the running code.</summary>
    /// <param name="content">The bytes the value was derived from.</param>
    /// <returns>The held value, or <see langword="null"/>.</returns>
    public TValue? Find(ReadOnlySpan<byte> content) {
        var hash = ProbeHash.Compute(values: content);
        var entry = Volatile.Read(location: ref m_slots[(int)(hash & (ulong)m_mask)]);

        return ((entry is not null) && (entry.Revision == CodeRevision.Current) && (entry.Hash == hash) && content.SequenceEqual(other: entry.Content))
            ? entry.Value
            : null;
    }
    /// <summary>Holds <paramref name="value"/> as the value derived from <paramref name="content"/>, replacing whatever
    /// the slot those bytes choose held.</summary>
    /// <param name="content">The bytes the value was derived from; the table keeps a copy.</param>
    /// <param name="value">The derived value, immutable.</param>
    /// <returns><paramref name="value"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public TValue Hold(ReadOnlySpan<byte> content, TValue value) {
        ArgumentNullException.ThrowIfNull(argument: value);
        var hash = ProbeHash.Compute(values: content);

        Volatile.Write(location: ref m_slots[(int)(hash & (ulong)m_mask)], value: new Entry(content: content.ToArray(), hash: hash, revision: CodeRevision.Current, value: value));
        return value;
    }
}
