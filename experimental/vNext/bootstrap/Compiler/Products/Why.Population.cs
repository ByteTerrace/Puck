using System.Buffers.Binary;
using System.Numerics;
using Puck.Formats;

namespace Puck.Compiler;

internal static partial class Why {
    // A number follows a place, a pair names one lifetime. A saved Id supplies both at the tick asked.
    sealed record Population(PoolType Type, int Offset, int Place, uint? Generation = null, int? Handle = null) {
        public readonly (int Words, int Generations, int Number, int Slots, int Stride, int Size) Layout = Measure.Pool(Type, LayoutRule.State);
        public bool Counted => Place == -1;
        public int Word => Offset + sizeof(ulong) * (Place / 64);
        public ulong Bit => 1UL << (Place % 64);
        public int Slot => Offset + Layout.Slots + Layout.Stride * Place;

        public uint Given(byte[] arena) => BinaryPrimitives.ReadUInt32LittleEndian(arena.AsSpan(Offset + Layout.Generations + Place * sizeof(uint)));
        public bool Taken(byte[] arena) => (BinaryPrimitives.ReadUInt64LittleEndian(arena.AsSpan(Word)) & Bit) != 0;
        public bool Gone(byte[] arena) => Given(arena) > Generation || (Given(arena) == Generation && !Taken(arena));
        public bool Present(byte[] arena) => Counted || Taken(arena) && (Generation == null || Given(arena) == Generation);

        public int Count(byte[] arena) {
            int count = 0;
            for (int i = 0; i < Layout.Words; i++)
                count += BitOperations.PopCount(BinaryPrimitives.ReadUInt64LittleEndian(arena.AsSpan(Offset + i * sizeof(ulong))));
            return count;
        }
    }

    static Population Member(WorldProduct world, Block block, PoolType pool, int offset, string prefix, string index) {
        var pair = index.Split(':');
        if (pair.Length == 1 && !int.TryParse(index, out _) && index.Length != 0) {
            var layout = world.Layout(block.Layout);
            var field = layout.Root.Fields.FirstOrDefault(f => f.Name == index);
            if (field?.Type is HandleType h && h.Pool == prefix[(prefix.LastIndexOf('.') + 1)..])
                return new(pool, offset, 0, Handle: (int)block.Offset + layout.Locate(field.Key).Offset);
        }
        if (!int.TryParse(pair[0], out var place) || (uint)place >= pool.Capacity)
            throw new IOException($"Use a place in `0..{pool.Capacity}` or a saved `{prefix}.Id` inside the brackets.");
        if (pair.Length == 1) return new(pool, offset, place);
        if (pair.Length != 2 || !uint.TryParse(pair[1], out var generation) || generation == 0)
            throw new IOException($"Give a positive generation, for example `{prefix}[{place}:1]`.");
        return new(pool, offset, place, generation);
    }

    sealed partial record Location {
        public Location Resolve(byte[] arena) {
            if (Pool is not { Handle: { } at } pool) return this;
            var resolved = pool with {
                Place = (int)BinaryPrimitives.ReadUInt32LittleEndian(arena.AsSpan(at)),
                Generation = BinaryPrimitives.ReadUInt32LittleEndian(arena.AsSpan(at + sizeof(uint))),
                Handle = null,
            };
            var move = resolved.Slot - pool.Slot;
            return this with { Pool = resolved, Offset = Offset + move, Tags = Tags?.Select(t => t + move).ToList() };
        }

        public bool Same(byte[] arena, Location target, byte[] other, ulong tick) {
            var a = Resolve(arena);
            var b = target.Resolve(other);
            if (a.Script is { Member.Length: > 0 } script) return script.Value(arena, a.Offset, tick) == b.Script!.Value(other, b.Offset, tick);
            if (a.Pool is { Counted: true } count) return count.Count(arena) == b.Pool!.Count(other);
            return a.Value(arena).SequenceEqual(b.Value(other));
        }
    }

    sealed partial class History {
        // Once this generation is gone, it stays gone. Start at the latest checkpoint
        // before that boundary, even if the same place has since changed hands again.
        public ulong Removal(Population member) {
            var start = points.LastOrDefault(p => !member.Gone(p.Bytes));
            if (start.Bytes == null) return 0;
            Restart(start);
            while (!member.Gone(Memory)) Advance();
            return now;
        }

        void Restart(Point start) {
            start.Bytes.CopyTo(Memory, 0);
            start.Times.CopyTo(Last, 0);
            now = start.Tick;
        }
    }
}
