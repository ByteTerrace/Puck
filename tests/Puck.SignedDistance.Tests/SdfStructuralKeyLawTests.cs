using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;

using Xunit;

using Puck.Abstractions.Compilation;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// A structural key is the 128-bit xxHash of its node's bytes laid out once (<see cref="StructuralKey.Of"/>): the
/// header words, the payload words and the operands' keys, little-endian, the same bytes whether the node is small
/// enough to lay out on the stack or large enough to need scratch. The reference streams the same bytes through an
/// incremental hasher, so the key the mesh store files a geometry under is the one every earlier build computed.
/// </summary>
public sealed class SdfStructuralKeyLawTests {
    [Fact]
    public void KeyIsTheStreamedHashOfItsLayout() {
        var random = new Random(Seed: 20261202);

        // Node sizes from empty through both sides of the stack layout's limit.
        foreach (var (wordCount, operandCount) in ((int, int)[])[(0, 0), (1, 0), (0, 1), (7, 3), (60, 1), (251, 0), (240, 4), (300, 20), (5, 400)]) {
            var words = new uint[wordCount];
            var operands = new UInt128[operandCount];

            for (var index = 0; (index < words.Length); index++) { words[index] = (uint)random.NextInt64(); }
            for (var index = 0; (index < operands.Length); index++) { operands[index] = new UInt128(upper: (ulong)random.NextInt64(), lower: (ulong)random.NextInt64()); }

            var kind = (uint)random.Next();
            var type = (uint)random.Next();
            var immediate = (uint)random.Next();

            Assert.Equal(expected: Streamed(immediate: immediate, kind: kind, operands: operands, type: type, words: words),
                actual: StructuralKey.Of(immediate: immediate, kind: kind, operands: operands, type: type, words: words));
        }
    }

    private static UInt128 Streamed(uint kind, uint type, uint immediate, uint[] words, UInt128[] operands) {
        var hash = new XxHash128();
        Span<byte> header = stackalloc byte[20];
        Span<byte> key = stackalloc byte[16];

        BinaryPrimitives.WriteUInt32LittleEndian(destination: header, value: kind);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: header[4..], value: type);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: header[8..], value: immediate);
        BinaryPrimitives.WriteInt32LittleEndian(destination: header[12..], value: words.Length);
        BinaryPrimitives.WriteInt32LittleEndian(destination: header[16..], value: operands.Length);
        hash.Append(source: header);
        hash.Append(source: MemoryMarshal.AsBytes(span: words.AsSpan()));
        foreach (var operand in operands) {
            BinaryPrimitives.WriteUInt128LittleEndian(destination: key, value: operand);
            hash.Append(source: key);
        }
        return hash.GetCurrentHashAsUInt128();
    }
}
