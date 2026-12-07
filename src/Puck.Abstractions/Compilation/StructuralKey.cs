using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Abstractions.Compilation;

/// <summary>
/// The structural key of a typed graph node. It hashes the node's immediate data and its ordered child keys.
/// Each node contributes its own words once, regardless of the size of its subgraph.
/// </summary>
public static class StructuralKey {
    private const int HeaderBytes = (5 * sizeof(uint));
    // The most bytes a key hashes from a stack buffer; a larger node's bytes are laid out in the calling thread's
    // scratch. Either way the node's bytes are hashed in one call.
    private const int StackBytes = 1024;

    /// <summary>Returns the key of a node: the 128-bit xxHash of its header (kind, type, immediate and the two counts,
    /// each little-endian), its payload words, and its operands' keys, each little-endian, laid out once and hashed in one
    /// call.</summary>
    /// <param name="kind">What the node is: its op in its graph's own numbering.</param>
    /// <param name="type">Its result type in its graph's own numbering, zero where the graph has one.</param>
    /// <param name="immediate">Its immediate operand, zero for none.</param>
    /// <param name="words">Its payload words.</param>
    /// <param name="operands">Its operands' keys, in the order the node reads them.</param>
    /// <returns>The key.</returns>
    public static UInt128 Of(uint kind, uint type, uint immediate, ReadOnlySpan<uint> words, ReadOnlySpan<UInt128> operands) {
        var length = (HeaderBytes + (words.Length * sizeof(uint)) + (operands.Length * 16));

        if (length <= StackBytes) {
            Span<byte> bytes = stackalloc byte[length];

            return Hash(bytes: bytes, immediate: immediate, kind: kind, operands: operands, type: type, words: words);
        }

        using var held = ScratchContext.OfThread.List<byte>(capacity: length);

        return Hash(bytes: held.Append(count: length), immediate: immediate, kind: kind, operands: operands, type: type, words: words);
    }
    // Lays a node's bytes out in a buffer of exactly their length and hashes them.
    private static UInt128 Hash(Span<byte> bytes, uint kind, uint type, uint immediate, ReadOnlySpan<uint> words, ReadOnlySpan<UInt128> operands) {
        BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes, value: kind);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes[4..], value: type);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: bytes[8..], value: immediate);
        BinaryPrimitives.WriteInt32LittleEndian(destination: bytes[12..], value: words.Length);
        BinaryPrimitives.WriteInt32LittleEndian(destination: bytes[16..], value: operands.Length);

        var payload = bytes.Slice(HeaderBytes, words.Length * sizeof(uint));
        var keys = bytes[(HeaderBytes + payload.Length)..];

        if (BitConverter.IsLittleEndian) {
            MemoryMarshal.AsBytes(span: words).CopyTo(destination: payload);
            MemoryMarshal.AsBytes(span: operands).CopyTo(destination: keys);
        } else {
            for (var index = 0; index < words.Length; index++) {
                BinaryPrimitives.WriteUInt32LittleEndian(destination: payload[(index * sizeof(uint))..], value: words[index]);
            }
            for (var index = 0; (index < operands.Length); index++) {
                BinaryPrimitives.WriteUInt128LittleEndian(destination: keys[(index * 16)..], value: operands[index]);
            }
        }

        return IdentityKeyBuilder.Of(bytes);
    }
    /// <summary>Appends the raw bits of a word-aligned payload, including signed zeros and NaN payloads.</summary>
    /// <typeparam name="T">The payload type, whose layout contains whole words of initialized data.</typeparam>
    /// <param name="words">The payload words, a borrowed list the key is built in.</param>
    /// <param name="value">The payload to append.</param>
    public static void AddBits<T>(ScratchList<uint> words, in T value) where T : unmanaged =>
        words.AddRange(MemoryMarshal.Cast<T, uint>(new ReadOnlySpan<T>(in value)));
}

/// <summary>A hash-consing table: one node per <see cref="StructuralKey"/>, made the first time its key is asked
/// for and shared by every later ask. The table belongs to the graph's compile scope.</summary>
/// <typeparam name="TNode">The graph's node.</typeparam>
public sealed class StructuralInterner<TNode> where TNode : class {
    private readonly Dictionary<UInt128, TNode> m_nodes = [];

    /// <summary>Gets the distinct nodes the table holds.</summary>
    public int Count => m_nodes.Count;
    /// <summary>Gets the asks a node already held answered.</summary>
    public int Shared { get; private set; }

    /// <summary>Returns the node of a key, made by <paramref name="make"/> when the table holds none.</summary>
    /// <typeparam name="TState">What <paramref name="make"/> reads.</typeparam>
    /// <param name="key">The node's key.</param>
    /// <param name="state">What <paramref name="make"/> reads.</param>
    /// <param name="make">Makes the node of a key the table does not hold.</param>
    /// <returns>The one node of <paramref name="key"/>.</returns>
    public TNode Intern<TState>(UInt128 key, TState state, Func<UInt128, TState, TNode> make) where TState : allows ref struct {
        ArgumentNullException.ThrowIfNull(argument: make);

        ref var node = ref CollectionsMarshal.GetValueRefOrAddDefault(dictionary: m_nodes, key: key, exists: out var exists);

        if (exists) {
            Shared++;
        } else {
            node = make(arg1: key, arg2: state);
        }

        return node!;
    }
    /// <summary>Returns whether the table holds a node of a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="node">The node, when held.</param>
    /// <returns><see langword="true"/> when held.</returns>
    public bool TryGet(UInt128 key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(returnValue: false)] out TNode node) => m_nodes.TryGetValue(key: key, value: out node);
}
