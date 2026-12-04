using System.Buffers;

namespace Puck.Assets;

/// <summary>An <see cref="IBufferWriter{T}"/> that keeps nothing and counts what is written into it: the exact size of
/// a serializer's output without allocating that output. The scratch it hands out grows to the largest request and is
/// reused, so a counter held across measurements allocates once.</summary>
public sealed class CountingBufferWriter : IBufferWriter<byte> {
    private byte[] m_scratch = new byte[256];

    /// <summary>Gets the bytes advanced since the last <see cref="Reset"/>.</summary>
    public long Count { get; private set; }

    /// <summary>Rewinds the count to zero.</summary>
    public void Reset() => Count = 0;
    /// <summary>Counts <paramref name="count"/> bytes as written.</summary>
    /// <param name="count">The bytes the writer filled.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or passes the scratch.</exception>
    public void Advance(int count) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: count, other: m_scratch.Length);
        Count += count;
    }
    /// <summary>Returns scratch memory of at least <paramref name="sizeHint"/> bytes, whose contents are discarded.</summary>
    /// <param name="sizeHint">The fewest bytes wanted.</param>
    /// <returns>The scratch memory.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    public Memory<byte> GetMemory(int sizeHint = 0) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: sizeHint);
        if (sizeHint > m_scratch.Length) { m_scratch = new byte[Math.Max(val1: sizeHint, val2: (2 * m_scratch.Length))]; }
        return m_scratch;
    }
    /// <summary>Returns scratch bytes as <see cref="GetMemory"/> does.</summary>
    /// <param name="sizeHint">The fewest bytes wanted.</param>
    /// <returns>The scratch span.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint: sizeHint).Span;
}
