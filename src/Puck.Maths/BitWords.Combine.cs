using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Puck.Maths;

public static partial class BitWords {
    /// <summary>Writes the intersection of two sets, word by word, in 256-bit and then 128-bit vectors where the
    /// hardware has them and a word at a time for the rest. Bitwise, so every width gives the same bits.</summary>
    /// <param name="left">The first set, at least as long as <paramref name="destination"/>.</param>
    /// <param name="right">The second set, at least as long as <paramref name="destination"/>.</param>
    /// <param name="destination">The words written; it may be the same span as either operand, never a shifted
    /// overlap of one.</param>
    /// <exception cref="ArgumentException">An operand is shorter than <paramref name="destination"/>.</exception>
    public static void And(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination) => Combine<AndWords>(destination: destination, left: left, right: right);
    /// <summary>Writes the union of two sets, word by word (<see cref="And"/> describes the widths and spans).</summary>
    /// <param name="left">The first set, at least as long as <paramref name="destination"/>.</param>
    /// <param name="right">The second set, at least as long as <paramref name="destination"/>.</param>
    /// <param name="destination">The words written; it may be the same span as either operand, never a shifted
    /// overlap of one.</param>
    /// <exception cref="ArgumentException">An operand is shorter than <paramref name="destination"/>.</exception>
    public static void Or(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination) => Combine<OrWords>(destination: destination, left: left, right: right);
    /// <summary>Writes the members of one set that another lacks, word by word (<see cref="And"/> describes the widths
    /// and spans).</summary>
    /// <param name="left">The set kept, at least as long as <paramref name="destination"/>.</param>
    /// <param name="right">The set removed, at least as long as <paramref name="destination"/>.</param>
    /// <param name="destination">The words written; it may be the same span as either operand, never a shifted
    /// overlap of one.</param>
    /// <exception cref="ArgumentException">An operand is shorter than <paramref name="destination"/>.</exception>
    public static void AndNot(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination) => Combine<AndNotWords>(destination: destination, left: left, right: right);
    /// <summary>Writes the members exactly one of two sets holds, word by word (<see cref="And"/> describes the widths
    /// and spans).</summary>
    /// <param name="left">The first set, at least as long as <paramref name="destination"/>.</param>
    /// <param name="right">The second set, at least as long as <paramref name="destination"/>.</param>
    /// <param name="destination">The words written; it may be the same span as either operand, never a shifted
    /// overlap of one.</param>
    /// <exception cref="ArgumentException">An operand is shorter than <paramref name="destination"/>.</exception>
    public static void Xor(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination) => Combine<XorWords>(destination: destination, left: left, right: right);
    /// <summary>Returns the positions at which two runs of at most 64 words differ, as a mask: bit <c>i</c> is set where
    /// <c>left[i]</c> and <c>right[i]</c> differ in any bit, compared in 256-bit and then 128-bit vectors where the
    /// hardware has them and a word at a time for the rest, so every width gives the same mask.</summary>
    /// <param name="left">The first run, at most 64 words.</param>
    /// <param name="right">The second run, at least as long as <paramref name="left"/>; its words past
    /// <paramref name="left"/> are not read.</param>
    /// <returns>The mask of differing positions, zero above <paramref name="left"/>'s length.</returns>
    /// <exception cref="ArgumentException"><paramref name="left"/> holds more than 64 words, or <paramref name="right"/>
    /// is shorter than it.</exception>
    public static ulong DifferenceMask(ReadOnlySpan<uint> left, ReadOnlySpan<uint> right) {
        var length = left.Length;

        if ((length > 64) || (right.Length < length)) { throw new ArgumentException(message: $"A difference mask compares at most 64 words against as many; these are {length} and {right.Length}.", paramName: nameof(left)); }
        ref var l = ref MemoryMarshal.GetReference(span: left);
        ref var r = ref MemoryMarshal.GetReference(span: right);
        var mask = 0UL;
        var word = 0;

        if (Vector256.IsHardwareAccelerated) {
            for (; (word <= (length - Vector256<uint>.Count)); word += Vector256<uint>.Count) {
                var same = Vector256.Equals(left: Vector256.LoadUnsafe(source: ref l, elementOffset: (nuint)word), right: Vector256.LoadUnsafe(source: ref r, elementOffset: (nuint)word));

                mask |= (((ulong)(~same.ExtractMostSignificantBits() & 0xFFu)) << word);
            }
        }
        if (Vector128.IsHardwareAccelerated) {
            for (; (word <= (length - Vector128<uint>.Count)); word += Vector128<uint>.Count) {
                var same = Vector128.Equals(left: Vector128.LoadUnsafe(source: ref l, elementOffset: (nuint)word), right: Vector128.LoadUnsafe(source: ref r, elementOffset: (nuint)word));

                mask |= (((ulong)(~same.ExtractMostSignificantBits() & 0xFu)) << word);
            }
        }
        for (; (word < length); word++) {
            if (Unsafe.Add(source: ref l, elementOffset: word) != Unsafe.Add(source: ref r, elementOffset: word)) { mask |= (1UL << word); }
        }
        return mask;
    }
    /// <summary>Returns whether two sets share a member, reading their common words in the widest vectors the hardware
    /// has and stopping at the first word that shares one; a word past the shorter set reads as clear.</summary>
    /// <param name="left">The first set.</param>
    /// <param name="right">The second set.</param>
    /// <returns><see langword="true"/> when some position is a member of both.</returns>
    public static bool Intersects(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right) {
        var length = Math.Min(val1: left.Length, val2: right.Length);
        ref var l = ref MemoryMarshal.GetReference(span: left);
        ref var r = ref MemoryMarshal.GetReference(span: right);
        var word = 0;

        if (Vector256.IsHardwareAccelerated) {
            for (; (word <= (length - Vector256<ulong>.Count)); word += Vector256<ulong>.Count) {
                if ((Vector256.LoadUnsafe(source: ref l, elementOffset: (nuint)word) & Vector256.LoadUnsafe(source: ref r, elementOffset: (nuint)word)) != Vector256<ulong>.Zero) { return true; }
            }
        }
        if (Vector128.IsHardwareAccelerated) {
            for (; (word <= (length - Vector128<ulong>.Count)); word += Vector128<ulong>.Count) {
                if ((Vector128.LoadUnsafe(source: ref l, elementOffset: (nuint)word) & Vector128.LoadUnsafe(source: ref r, elementOffset: (nuint)word)) != Vector128<ulong>.Zero) { return true; }
            }
        }
        for (; (word < length); word++) {
            if ((Unsafe.Add(source: ref l, elementOffset: word) & Unsafe.Add(source: ref r, elementOffset: word)) != 0UL) { return true; }
        }
        return false;
    }

    // One word operation at every width, so one loop serves the four combinations and the JIT specializes it per
    // operation through the struct.
    private interface IWordOperation {
        static abstract ulong Apply(ulong left, ulong right);
        static abstract Vector128<ulong> Apply(Vector128<ulong> left, Vector128<ulong> right);
        static abstract Vector256<ulong> Apply(Vector256<ulong> left, Vector256<ulong> right);
    }
    private readonly struct AndWords : IWordOperation {
        public static ulong Apply(ulong left, ulong right) => (left & right);
        public static Vector128<ulong> Apply(Vector128<ulong> left, Vector128<ulong> right) => (left & right);
        public static Vector256<ulong> Apply(Vector256<ulong> left, Vector256<ulong> right) => (left & right);
    }
    private readonly struct OrWords : IWordOperation {
        public static ulong Apply(ulong left, ulong right) => (left | right);
        public static Vector128<ulong> Apply(Vector128<ulong> left, Vector128<ulong> right) => (left | right);
        public static Vector256<ulong> Apply(Vector256<ulong> left, Vector256<ulong> right) => (left | right);
    }
    private readonly struct AndNotWords : IWordOperation {
        public static ulong Apply(ulong left, ulong right) => (left & ~right);
        public static Vector128<ulong> Apply(Vector128<ulong> left, Vector128<ulong> right) => Vector128.AndNot(left: left, right: right);
        public static Vector256<ulong> Apply(Vector256<ulong> left, Vector256<ulong> right) => Vector256.AndNot(left: left, right: right);
    }
    private readonly struct XorWords : IWordOperation {
        public static ulong Apply(ulong left, ulong right) => (left ^ right);
        public static Vector128<ulong> Apply(Vector128<ulong> left, Vector128<ulong> right) => (left ^ right);
        public static Vector256<ulong> Apply(Vector256<ulong> left, Vector256<ulong> right) => (left ^ right);
    }

    // Each block loads both operands before it stores, at the same offset, so a destination that is one of the
    // operands reads every word before overwriting it.
    private static void Combine<TOperation>(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination) where TOperation : struct, IWordOperation {
        var length = destination.Length;

        if ((left.Length < length) || (right.Length < length)) {
            throw new ArgumentException(message: $"operands of {left.Length} and {right.Length} words cannot fill {length} words", paramName: nameof(destination));
        }

        ref var l = ref MemoryMarshal.GetReference(span: left);
        ref var r = ref MemoryMarshal.GetReference(span: right);
        ref var d = ref MemoryMarshal.GetReference(span: destination);
        var word = 0;

        if (Vector256.IsHardwareAccelerated) {
            for (; (word <= (length - Vector256<ulong>.Count)); word += Vector256<ulong>.Count) {
                TOperation.Apply(left: Vector256.LoadUnsafe(source: ref l, elementOffset: (nuint)word), right: Vector256.LoadUnsafe(source: ref r, elementOffset: (nuint)word))
                    .StoreUnsafe(destination: ref d, elementOffset: (nuint)word);
            }
        }
        if (Vector128.IsHardwareAccelerated) {
            for (; (word <= (length - Vector128<ulong>.Count)); word += Vector128<ulong>.Count) {
                TOperation.Apply(left: Vector128.LoadUnsafe(source: ref l, elementOffset: (nuint)word), right: Vector128.LoadUnsafe(source: ref r, elementOffset: (nuint)word))
                    .StoreUnsafe(destination: ref d, elementOffset: (nuint)word);
            }
        }
        for (; (word < length); word++) {
            Unsafe.Add(source: ref d, elementOffset: word) = TOperation.Apply(left: Unsafe.Add(source: ref l, elementOffset: word), right: Unsafe.Add(source: ref r, elementOffset: word));
        }
    }
}
