using System.Buffers.Binary;
using System.Numerics;

using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Computes the XXH3 128-bit fingerprint with seed 0 and the default secret (xxHash v0.8.3, <c>doc/xxhash_spec.md</c>).
/// </summary>
/// <remarks>Reference implementation for <c>src/std/hashing/xxh3.puck</c>. Uses wrapping 64-bit arithmetic and little-endian words.</remarks>
public static class Xxh3 {
    const ulong Prime32A = 0x9E3779B1, Prime32B = 0x85EBCA77, Prime32C = 0xC2B2AE3D;
    const ulong PrimeA = 0x9E3779B185EBCA87, PrimeB = 0xC2B2AE3D27D4EB4F, PrimeC = 0x165667B19E3779F9, PrimeD = 0x85EBCA77C2B2AE63, PrimeE = 0x27D4EB2F165667C5;
    const ulong MixA = 0x165667919E3779F9, MixB = 0x9FB21C651E98DF25;
    const int Stripe = 64, StripesInBlock = 16;

    static ReadOnlySpan<byte> Secret => [
        0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c, 0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
        0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21, 0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
        0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3, 0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
        0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d, 0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
        0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb, 0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
        0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce, 0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e,
    ];

    static ulong Word(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
    static uint Half(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    /// <summary>Reads a 64-bit little-endian word from the default secret at byte offset <paramref name="at"/>.</summary>
    static ulong Key(int at) => Word(Secret, at);

    static ulong Avalanche(ulong x) {
        x = unchecked((x ^ (x >> 37)) * MixA);
        return x ^ (x >> 32);
    }

    /// <summary>Applies the XXH64 final avalanche step used for short inputs (0–3 bytes).</summary>
    static ulong Avalanche64(ulong x) {
        x = unchecked((x ^ (x >> 33)) * PrimeB);
        x = unchecked((x ^ (x >> 29)) * PrimeC);
        return x ^ (x >> 32);
    }

    /// <summary>Multiplies two 64-bit values to 128 bits and XORs the low and high halves.</summary>
    static ulong Fold(ulong a, ulong b) {
        var high = Math.BigMul(a, b, out var low);
        return low ^ high;
    }

    public static Fingerprint Of(ReadOnlySpan<byte> input) => input.Length switch {
        0 => new(Avalanche64(Key(80) ^ Key(88)), Avalanche64(Key(64) ^ Key(72))),
        <= 3 => To3(input),
        <= 8 => To8(input),
        <= 16 => To16(input),
        <= 240 => To240(input),
        _ => Long(input),
    };

    static Fingerprint To3(ReadOnlySpan<byte> b) {
        var all = b[^1] | (uint)b.Length << 8 | (uint)b[0] << 16 | (uint)b[b.Length >> 1] << 24;
        var low = (Half(Secret, 0) ^ Half(Secret, 4)) ^ (ulong)all;
        var high = (Half(Secret, 8) ^ Half(Secret, 12)) ^ (ulong)BitOperations.RotateLeft(BinaryPrimitives.ReverseEndianness(all), 13);
        return new(Avalanche64(high), Avalanche64(low));
    }

    static Fingerprint To8(ReadOnlySpan<byte> b) {
        var value = Key(16) ^ Key(24) ^ (Half(b, 0) | (ulong)Half(b, b.Length - 4) << 32);
        unchecked {
            var high = Math.BigMul(value, PrimeA + ((ulong)b.Length << 2), out var low);
            high += low << 1;
            low ^= high >> 3;
            low = (low ^ (low >> 35)) * MixB;
            return new(Avalanche(high), low ^ (low >> 28));
        }
    }

    static Fingerprint To16(ReadOnlySpan<byte> b) {
        var (first, last) = (Word(b, 0), Word(b, b.Length - 8));
        unchecked {
            var two = Key(48) ^ Key(56) ^ last;
            var high = Math.BigMul(Key(32) ^ Key(40) ^ first ^ last, PrimeA, out var low);
            low += (ulong)(b.Length - 1) << 54;
            high += (two >> 32 << 32) + ((uint)two * Prime32B);
            low ^= BinaryPrimitives.ReverseEndianness(high);
            var top = Math.BigMul(low, PrimeB, out low);
            return new(Avalanche(top + (high * PrimeB)), Avalanche(low));
        }
    }

    static Fingerprint To240(ReadOnlySpan<byte> b) {
        var (one, two) = (unchecked((ulong)b.Length * PrimeA), 0UL);
        // Mix two 16-byte chunks with 32 bytes of secret; each lane XORs the other chunk's word sum.
        void Mix(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y, int key) {
            unchecked {
                one = (one + Fold(Word(x, 0) ^ Key(key), Word(x, 8) ^ Key(key + 8))) ^ (Word(y, 0) + Word(y, 8));
                two = (two + Fold(Word(y, 0) ^ Key(key + 16), Word(y, 8) ^ Key(key + 24))) ^ (Word(x, 0) + Word(x, 8));
            }
        }
        if (b.Length <= 128) {
            for (var i = (b.Length - 1) >> 5; i >= 0; i--) {
                Mix(b[(16 * i)..], b[(b.Length - (16 * i) - 16)..], 32 * i);
            }
        } else {
            for (var i = 0; i < 4; i++) {
                Mix(b[(32 * i)..], b[((32 * i) + 16)..], 32 * i);
            }
            (one, two) = (Avalanche(one), Avalanche(two));
            for (var i = 4; i < b.Length >> 5; i++) {
                Mix(b[(32 * i)..], b[((32 * i) + 16)..], (32 * (i - 4)) + 3);
            }
            Mix(b[^16..], b[^32..], 103);
        }
        return unchecked(new(0 - Avalanche((one * PrimeA) + (two * PrimeD) + ((ulong)b.Length * PrimeB)), Avalanche(one + two)));
    }

    static Fingerprint Long(ReadOnlySpan<byte> b) {
        ulong[] lanes = [Prime32C, PrimeA, PrimeB, PrimeC, PrimeD, Prime32B, PrimeE, Prime32A];
        // Process all stripes except the last (which always reads the final 64 bytes, overlapping if needed).
        // Scramble lanes after each full 16-stripe block only when more input follows.
        for (var n = 0; n < (b.Length - 1) / Stripe; n++) {
            Accumulate(lanes, b[(n * Stripe)..], n % StripesInBlock * 8);
            if (n % StripesInBlock == StripesInBlock - 1) {
                for (var i = 0; i < 8; i++) {
                    lanes[i] = unchecked((lanes[i] ^ (lanes[i] >> 47) ^ Key(Secret.Length - 64 + (8 * i))) * Prime32A);
                }
            }
        }
        Accumulate(lanes, b[^Stripe..], Secret.Length - 71);
        unchecked {
            return new(Merge(lanes, ~((ulong)b.Length * PrimeB), Secret.Length - 75), Merge(lanes, (ulong)b.Length * PrimeA, 11));
        }
    }

    static void Accumulate(ulong[] lanes, ReadOnlySpan<byte> stripe, int key) {
        for (var i = 0; i < 8; i++) {
            var value = Word(stripe, 8 * i) ^ Key(key + (8 * i));
            unchecked {
                lanes[i ^ 1] += Word(stripe, 8 * i);
                lanes[i] += (uint)value * (value >> 32);
            }
        }
    }

    static ulong Merge(ulong[] lanes, ulong start, int key) {
        for (var i = 0; i < 8; i += 2) {
            start = unchecked(start + Fold(lanes[i] ^ Key(key + (8 * i)), lanes[i + 1] ^ Key(key + (8 * i) + 8)));
        }
        return Avalanche(start);
    }
}
