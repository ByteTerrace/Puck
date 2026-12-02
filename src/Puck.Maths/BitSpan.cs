namespace Puck.Maths;

/// <summary>A set of positions held as bits in a span of 64-bit words the caller owns (a stack buffer, a scratch borrow,
/// a row of a table): bit <c>i</c> of word <c>w</c> is position <c>64 x w + i</c>, the layout every
/// <see cref="BitWords"/> member reads. It allocates nothing and holds no state beyond its span, so a bitset costs its
/// words alone, combines a word (or a vector) at a time, and visits its members a set bit at a time.</summary>
/// <param name="words">The words, which the set reads and writes in place.</param>
public readonly ref struct BitSpan(Span<ulong> words) {
    /// <summary>Gets the words the set is held in.</summary>
    public Span<ulong> Words { get; } = words;
    /// <summary>Gets the positions the set can hold: 64 a word.</summary>
    public int Capacity => (Words.Length << 6);

    /// <summary>Returns whether a position is a member; a position outside the set is not.</summary>
    /// <param name="index">The position.</param>
    /// <returns><see langword="true"/> when the position's bit is set.</returns>
    public bool Contains(int index) => BitWords.Contains(index: index, words: Words);
    /// <summary>Makes a position a member.</summary>
    /// <param name="index">The position, below <see cref="Capacity"/>.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> lies outside the set.</exception>
    public void Add(int index) => BitWords.Add(index: index, words: Words);
    /// <summary>Removes a position from the set.</summary>
    /// <param name="index">The position, below <see cref="Capacity"/>.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> lies outside the set.</exception>
    public void Remove(int index) => BitWords.Remove(index: index, words: Words);
    /// <summary>Removes every member.</summary>
    public void Clear() => Words.Clear();
    /// <summary>Returns the number of members.</summary>
    /// <returns>The member count.</returns>
    public int Count() => BitWords.Count(words: Words);
    /// <summary>Returns the least member at or after a position.</summary>
    /// <param name="from">The first position looked at; a negative one reads as zero.</param>
    /// <returns>The member, or -1 when none lies at or after <paramref name="from"/>.</returns>
    public int NextMember(int from = 0) => BitWords.NextMember(from: from, words: Words);
    /// <summary>Keeps only the members another set also holds.</summary>
    /// <param name="other">The other set's words, at least as many as this set's.</param>
    /// <exception cref="ArgumentException"><paramref name="other"/> is shorter than this set.</exception>
    public void IntersectWith(ReadOnlySpan<ulong> other) => BitWords.And(destination: Words, left: Words, right: other);
    /// <summary>Adds every member another set holds.</summary>
    /// <param name="other">The other set's words, at least as many as this set's.</param>
    /// <exception cref="ArgumentException"><paramref name="other"/> is shorter than this set.</exception>
    public void UnionWith(ReadOnlySpan<ulong> other) => BitWords.Or(destination: Words, left: Words, right: other);
    /// <summary>Removes every member another set holds.</summary>
    /// <param name="other">The other set's words, at least as many as this set's.</param>
    /// <exception cref="ArgumentException"><paramref name="other"/> is shorter than this set.</exception>
    public void ExceptWith(ReadOnlySpan<ulong> other) => BitWords.AndNot(destination: Words, left: Words, right: other);
    /// <summary>Flips every position another set holds.</summary>
    /// <param name="other">The other set's words, at least as many as this set's.</param>
    /// <exception cref="ArgumentException"><paramref name="other"/> is shorter than this set.</exception>
    public void SymmetricExceptWith(ReadOnlySpan<ulong> other) => BitWords.Xor(destination: Words, left: Words, right: other);
    /// <summary>Returns whether this set shares a member with another.</summary>
    /// <param name="other">The other set's words; a word past either set reads as clear.</param>
    /// <returns><see langword="true"/> when some position is a member of both.</returns>
    public bool Overlaps(ReadOnlySpan<ulong> other) => BitWords.Intersects(left: Words, right: other);
    /// <summary>Returns an enumerator over the members, in ascending order, one step a member.</summary>
    /// <returns>The enumerator, usable in a <see langword="foreach"/>.</returns>
    public BitWords.WordMembers GetEnumerator() => BitWords.Members(words: Words);
}
