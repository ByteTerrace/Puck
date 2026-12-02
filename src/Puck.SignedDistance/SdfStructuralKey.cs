using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.SignedDistance;

/// <summary>
/// The structural key every SDF compiler graph interns its nodes by: a 128-bit digest of a node's kind, type and
/// immediate, its payload words, and its operands' keys in order. Shade programs (<see cref="SdfShadeProgram"/>) and the
/// field graph (<see cref="SdfFieldGraph"/>) both name a node this way, so a key says what a node is and never where it
/// was written: equal subgraphs share one key, and one node, wherever they occur. A key reads its operands' keys rather
/// than their subgraphs, so it costs its own node's words alone.
/// </summary>
/// <remarks>A key is a 128-bit hash, the width the mesh store keys a geometry by: two nodes of one key are taken as one
/// node, which a collision would merge, at odds no compile reaches.</remarks>
public static class SdfStructuralKey {
    [ThreadStatic] private static XxHash128? Hasher;

    /// <summary>Returns the key of a node.</summary>
    /// <param name="kind">What the node is: its op in its graph's own numbering.</param>
    /// <param name="type">Its result type in its graph's own numbering, zero where the graph has one.</param>
    /// <param name="immediate">Its immediate operand, zero for none.</param>
    /// <param name="words">Its payload words.</param>
    /// <param name="operands">Its operands' keys, in the order the node reads them.</param>
    /// <returns>The key.</returns>
    public static UInt128 Of(uint kind, uint type, uint immediate, ReadOnlySpan<uint> words, ReadOnlySpan<UInt128> operands) {
        var hash = (Hasher ??= new XxHash128());
        Span<byte> header = stackalloc byte[(5 * sizeof(uint))];

        hash.Reset();
        BinaryPrimitives.WriteUInt32LittleEndian(destination: header, value: kind);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: header[4..], value: type);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: header[8..], value: immediate);
        BinaryPrimitives.WriteInt32LittleEndian(destination: header[12..], value: words.Length);
        BinaryPrimitives.WriteInt32LittleEndian(destination: header[16..], value: operands.Length);
        hash.Append(source: header);
        hash.Append(source: MemoryMarshal.AsBytes(span: words));
        if (BitConverter.IsLittleEndian) {
            hash.Append(source: MemoryMarshal.AsBytes(span: operands));
        } else {
            Span<byte> bytes = stackalloc byte[16];

            foreach (var operand in operands) {
                BinaryPrimitives.WriteUInt128LittleEndian(destination: bytes, value: operand);
                hash.Append(source: bytes);
            }
        }

        return hash.GetCurrentHashAsUInt128();
    }
    /// <summary>Appends a vector's components to a key's payload words, each as its bits, so a key tells apart every
    /// value a reader can tell apart (signed zeros and NaN payloads included).</summary>
    /// <param name="words">The payload words.</param>
    /// <param name="value">The vector.</param>
    public static void AddBits(List<uint> words, Vector2 value) {
        ArgumentNullException.ThrowIfNull(argument: words);
        words.Add(item: BitConverter.SingleToUInt32Bits(value: value.X));
        words.Add(item: BitConverter.SingleToUInt32Bits(value: value.Y));
    }
    /// <inheritdoc cref="AddBits(List{uint}, Vector2)"/>
    public static void AddBits(List<uint> words, Vector3 value) {
        AddBits(value: new Vector2(x: value.X, y: value.Y), words: words);
        words.Add(item: BitConverter.SingleToUInt32Bits(value: value.Z));
    }
    /// <inheritdoc cref="AddBits(List{uint}, Vector2)"/>
    public static void AddBits(List<uint> words, Vector4 value) {
        AddBits(value: new Vector3(x: value.X, y: value.Y, z: value.Z), words: words);
        words.Add(item: BitConverter.SingleToUInt32Bits(value: value.W));
    }
}

/// <summary>A hash-consing table: one node per <see cref="SdfStructuralKey"/>, made the first time its key is asked
/// for and shared by every later ask. The table every SDF compiler graph interns through.</summary>
/// <typeparam name="TNode">The graph's node.</typeparam>
public sealed class SdfInterner<TNode> where TNode : class {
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
    public TNode Intern<TState>(UInt128 key, TState state, Func<UInt128, TState, TNode> make) {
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
