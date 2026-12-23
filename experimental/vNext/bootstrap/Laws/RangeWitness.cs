using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>The memory that arguments are drawn into, and how a run of <see cref="WitnessPrograms"/> can end but by returning.</summary>
sealed class RangeWitness {
    /// <summary>Code that the witness does not run.</summary>
    public sealed class Uncovered(string what) : Exception(what);
    /// <summary>The run used up its steps, or stopped as the program says it may (a limit reached, a fault).</summary>
    public sealed class Stopped(string why) : Exception(why);
    /// <summary>A value lies outside what the checker claims.</summary>
    public sealed class Underclaim(string words) : Exception(words);

    // A buffer is a number in the upper half of an address, so that no sum of an address leads into another one.
    const int BlockBits = 32;
    // No source has this number, and none is near it.
    const int FirstBuffer = 0x2F1D_3A57;
    readonly List<byte[]> blocks = [];

    /// <summary>What a struct says of its members that these do not satisfy, if anything.</summary>
    public static Fact? Broken(Ty.Record r, BigInteger[][] made) {
        int Leaf(FactName n) => r.Members.Take(n.Of).Sum(m => m.Type.Leaves.Count()) + n.Leaf;
        return r.Facts.FirstOrDefault(f => f.Names.Aggregate(f.Plus, (sum, n) => sum + n.Times * made[Leaf(n)][Math.Max(0, n.Lane)]) > 0);
    }

    /// <summary>Forgets the buffers of the last run.</summary>
    public void Clear() => blocks.Clear();

    public BigInteger Place(byte[] bytes) {
        blocks.Add(bytes);
        return (BigInteger)(FirstBuffer + blocks.Count - 1) << BlockBits;
    }

    /// <summary>Writes a value where nothing is checked, as the caller of a function would have made it.</summary>
    public static void Lay(byte[] bytes, int offset, Ty type, BigInteger[][] values) {
        var laid = type.InMemory();
        foreach (var (t, i) in type.Leaves.Select((t, i) => (t, i))) {
            var to = offset + ModuleSymbol.LeafOffset(laid, i, LayoutRule.State, out _);
            var size = t.Kind == Kind.Ptr ? 8 : t.Kind.Size;
            for (var k = 0; k < t.Lanes; k++) for (var b = 0; b < size; b++) bytes[to + k * size + b] = (byte)(values[i][k] >> (8 * b) & 255);
        }
    }

    /// <summary>The drawn buffers one after the other, which a run writes, and where an address lies in them.</summary>
    public (byte[] Memory, Func<ulong, int, int> Map) Copy() {
        var offsets = new int[blocks.Count];
        var sizes = blocks.Select(b => b.Length).ToArray();
        var bytes = new byte[sizes.Sum()];
        var next = 0;
        for (var i = 0; i < sizes.Length; i++) {
            offsets[i] = next;
            blocks[i].CopyTo(bytes, next);
            next += sizes[i];
        }
        int Map(ulong address, int size) {
            var block = (long)(address >> BlockBits) - FirstBuffer;
            var offset = (uint)address;
            if (block < 0 || block >= offsets.Length) throw new Uncovered("an address that no buffer gave");
            if (offset + (long)size > sizes[(int)block]) throw new Underclaim($"access of {size} bytes at {offset} past the end of buffer {block}");
            return offsets[block] + (int)offset;
        }
        return (bytes, Map);
    }
}
