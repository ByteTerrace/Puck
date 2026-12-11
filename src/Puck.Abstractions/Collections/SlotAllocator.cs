using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Maths;

namespace Puck.Abstractions.Collections;

/// <summary>
/// Hands out single slots of a fixed span <c>[0, size)</c>, lowest free slot first: a cache's entries, a heap's
/// descriptors, any table whose rows are taken and given back one at a time. The slot a request gets is the lowest free
/// one, a function of which slots are live and never of the order they were freed in.
/// <para>Laws: <see cref="TryAllocate"/> answers the least slot not live and makes it live, or refuses when every slot is
/// live; <see cref="Free"/> makes a live slot free again and refuses, changing nothing, a slot outside the span or one not
/// live (freed already, or never allocated), so no holder frees a slot twice; <see cref="FreeCount"/> plus
/// <see cref="LiveCount"/> is always <see cref="Size"/>.</para>
/// <para>The free slots are a bitmap with a summary above it: bit <c>i</c> of a word one level up is set while word
/// <c>i</c> of the level below has a free slot, up to a top level of one word. Allocating walks down from the top by
/// trailing-zero counts and freeing walks up, each touching one word a level, at most six for any span an
/// <see cref="int"/> sizes, so both cost the same at a span of a thousand slots or a million; <see cref="FreeCount"/> is a
/// field. The span never grows, and nothing allocates after construction. Not thread-safe: its owner locks.</para>
/// </summary>
public sealed class SlotAllocator {
    // Every level's words, the slots' own first, then each summary up to the one-word top; m_levelStarts[l] is where
    // level l begins. A set bit is free: a slot at the first level, a word of the level below with a free slot above it.
    private readonly ulong[] m_words;
    private readonly int[] m_levelStarts;

    private int m_freeCount;

    /// <summary>Initializes a new instance of the <see cref="SlotAllocator"/> class, every slot free.</summary>
    /// <param name="size">The span's size; at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="size"/> is less than one.</exception>
    public SlotAllocator(int size) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: size
        );

        var levels = 0;
        var words = 0;

        // A level of n members takes ceil(n / 64) words, which are the next level's members, until one word holds them.
        for (var members = size; ; members = BitWords.WordsFor(members: members)) {
            words += BitWords.WordsFor(members: members);
            levels++;
            if (members <= 64) { break; }
        }

        m_words = new ulong[words];
        m_levelStarts = new int[levels];

        var start = 0;
        var level = 0;

        // At first every member of every level is free: the first `members` bits of each level are set.
        for (var members = size; ; members = BitWords.WordsFor(members: members)) {
            var length = BitWords.WordsFor(members: members);

            m_levelStarts[level++] = start;
            BitWords.AddRun(
                count: members,
                start: 0,
                words: m_words.AsSpan(
                    length: length,
                    start: start
                )
            );
            start += length;
            if (members <= 64) { break; }
        }

        m_freeCount = size;
        Size = size;
    }

    /// <summary>Gets the slots free now.</summary>
    public int FreeCount => m_freeCount;
    /// <summary>Gets the slots live now.</summary>
    public int LiveCount => (Size - m_freeCount);
    /// <summary>Gets the span's size.</summary>
    public int Size { get; }

    /// <summary>Allocates the lowest free slot.</summary>
    /// <returns>The slot.</returns>
    /// <exception cref="InvalidOperationException">Every slot is live.</exception>
    public int Allocate() {
        if (TryAllocate(slot: out var slot)) { return slot; }

        throw new InvalidOperationException(message: $"A slot is refused: all {Size} slots of the span are live, and the span never grows.");
    }
    /// <summary>Allocates the lowest free slot, unless every slot is live.</summary>
    /// <param name="slot">The slot, or -1 when refused.</param>
    /// <returns>Whether a slot was allocated.</returns>
    public bool TryAllocate(out int slot) {
        if (m_freeCount == 0) {
            slot = -1;
            return false;
        }

        var words = m_words;
        var starts = m_levelStarts;
        var index = 0;

        // From the top word down, each level's lowest set bit names the word below that holds a free slot; at the first
        // level it names the slot. A set summary bit always has a set word under it, so the walk never finds zero.
        for (var level = (starts.Length - 1); (level >= 0); level--) {
            index = ((index << 6) | BitOperations.TrailingZeroCount(value: words[(starts[level] + index)]));
        }

        // The slot leaves its word; a word left empty leaves its summary bit, and so on up while words empty.
        var at = index;

        for (var level = 0; (level < starts.Length); level++) {
            ref var word = ref words[(starts[level] + (at >> 6))];

            word &= ~(1UL << (at & 63));
            if (word != 0UL) { break; }
            at >>= 6;
        }

        m_freeCount--;
        slot = index;

        return true;
    }
    /// <summary>Frees a live slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> lies outside the span.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="slot"/> is not live: it was freed already, or never
    /// allocated. Nothing changed.</exception>
    public void Free(int slot) {
        if (((uint)slot) >= ((uint)Size)) { RefuseOutside(slot: slot); }

        var words = m_words;
        var starts = m_levelStarts;

        if (((words[(slot >> 6)] >> (slot & 63)) & 1UL) != 0UL) { RefuseNotLive(slot: slot); }

        // The slot joins its word; a word that was empty joins its summary, and so on up while words were empty.
        var at = slot;

        for (var level = 0; (level < starts.Length); level++) {
            ref var word = ref words[(starts[level] + (at >> 6))];
            var was = word;

            word = (was | (1UL << (at & 63)));
            if (was != 0UL) { break; }
            at >>= 6;
        }

        m_freeCount++;
    }
    /// <summary>Returns whether a slot is live.</summary>
    /// <param name="slot">The slot; one outside the span is never live.</param>
    /// <returns>Whether the slot is allocated and not freed since.</returns>
    public bool IsLive(int slot) => ((((uint)slot) < ((uint)Size)) && (((m_words[(slot >> 6)] >> (slot & 63)) & 1UL) == 0UL));

    // The refusals, out of line so the free's own frame stays small.
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void RefuseOutside(int slot) =>
        throw new ArgumentOutOfRangeException(actualValue: slot, message: $"Slot {slot} lies outside the span of {Size}.", paramName: nameof(slot));
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RefuseNotLive(int slot) =>
        throw new InvalidOperationException(message: $"Slot {slot} is not live: it was freed already, or never allocated.");
}
