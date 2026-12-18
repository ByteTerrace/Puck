using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// State that node code keeps (spec/lang.md §6): arrays and structs in a declared state block, reached through
/// references, at the offsets the block's descriptor gives.
/// </summary>
public static unsafe class ReferenceLaws {
    const string Source = """
        module Desk
        struct Seat { name: [u8; 5] taken: u32 at: vec2 score: i64 }
        struct Table { seats: [Seat; 3] open: bool }
        struct Loose { where: ptr count: u16 }
        state {
          rounds: u16 = 7
          tables: [Table; 2] = 0
          last: Seat = 0
          total: fixed = 0.5
        }
        const second: u32 = 1

        fn take(seat: &Seat, name: ptr, score: i64) {
          for i in 0..5 { seat.name[i] = load(u8, name + i) }
          seat.taken = wrap(seat.taken + 1)
          seat.at = (1.5, -2)
          seat.at.y = seat.at.y * 2
          seat.score = score
        }
        fn best(table: &Table) -> i64 {
          var most: i64 = 0
          for i in 0..3 { most = max(most, table.seats[i].score) }
          return most
        }
        export fn run(desk: &State, name: ptr, spare: ptr) -> i64 {
          take(&desk.tables[second].seats[2], name, 40)
          take(&desk.last, address(desk.tables[second].seats[2].name), -3)
          for t in 0..2 {
            let table = t & 1
            desk.tables[table].open = t == 1
            desk.tables[table].seats[0].score = i64(t) * 100
          }
          desk.rounds = wrap(desk.rounds + u16(size(Seat)))
          desk.total = desk.total + desk.last.at.x
          Loose(spare).where = address(desk.last)
          Loose(spare).count = 9
          Seat(load(ptr, spare)).taken = u32(Loose(spare).count)
          if best(&desk.tables[0]) != 0 { return -1 }
          return wrap(best(&desk.tables[1]) * 1000 + i64(size(desk.tables)))
        }
        """;

    static Compiled Compile(string text) => new Session().Compile([new Source("desk.puck", text)], false);

    /// <summary>The program's writes land where the state block's own descriptor says each field lies.</summary>
    [Law("front/references")]
    public static void References() {
        var c = Compile(Source);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var m = c.Modules["Desk"];
        var layout = LayoutDescriptor.Decode(m.Bytes[m.State.Hash]);
        Assert.Equal("{rounds: u16, tables: [{seats: [{name: [u8; 5], taken: u32, at: vec2<fixed>, score: i64}; 3], open: bool}; 2], last: {name: [u8; 5], taken: u32, at: vec2<fixed>, score: i64}, total: fixed}",
            layout.Root.ToString(), "the state's layout");
        Assert.Equal((7, 32768L), (BinaryPrimitives.ReadUInt16LittleEndian(layout.Defaults), BinaryPrimitives.ReadInt64LittleEndian(layout.Defaults.AsSpan(layout.Locate("total").Offset))), "the defaults");
        using var native = Native.Load(m.Pir!, ["run"]);
        // Words, so the block is 8-aligned as an arena's are.
        var block = new ulong[(layout.Size + 7) / 8];
        System.Buffer.BlockCopy(layout.Defaults, 0, block, 0, layout.Size);
        var (name, spare) = ("alice"u8.ToArray(), new ulong[2]);
        fixed (ulong* b = block, s = spare) {
            fixed (byte* n = name) {
                Assert.Equal((100 * 1000) + Measure.Of(layout.Locate("tables").Type, LayoutRule.State).Size, (int)native.Call("run", (long)b, (long)n, (long)s), "what run gives");
                Assert.Equal((ulong)b + (ulong)layout.Locate("last").Offset, s[0], "an address in raw memory seen as a struct");
            }
        }
        var bytes = new byte[layout.Size];
        System.Buffer.BlockCopy(block, 0, bytes, 0, bytes.Length);
        var want = (byte[])layout.Defaults.Clone();
        var (seat, table) = (new LayoutDescriptor(LayoutRule.State, (StructType)layout.Locate("last").Type), (StructType)((ArrayType)layout.Locate("tables").Type).Element);
        var (tableSize, _, offsets) = Measure.Struct(table, LayoutRule.State);
        void Seat(int at, uint taken, long score) {
            name.CopyTo(want, at);
            BinaryPrimitives.WriteUInt32LittleEndian(want.AsSpan(at + seat.Locate("taken").Offset), taken);
            BinaryPrimitives.WriteInt64LittleEndian(want.AsSpan(at + seat.Locate("at").Offset), 3 << 15);
            BinaryPrimitives.WriteInt64LittleEndian(want.AsSpan(at + seat.Locate("at").Offset + 8), -4 << 16);
            BinaryPrimitives.WriteInt64LittleEndian(want.AsSpan(at + seat.Locate("score").Offset), score);
        }
        var tables = layout.Locate("tables").Offset;
        Seat(tables + tableSize + offsets[0] + (2 * seat.Size), 1, 40);
        Seat(layout.Locate("last").Offset, 9, -3);
        want[tables + tableSize + offsets[1]] = 1;
        BinaryPrimitives.WriteInt64LittleEndian(want.AsSpan(tables + tableSize + offsets[0] + seat.Locate("score").Offset), 100);
        BinaryPrimitives.WriteUInt16LittleEndian(want, (ushort)(7 + seat.Size));
        BinaryPrimitives.WriteInt64LittleEndian(want.AsSpan(layout.Locate("total").Offset), 2 << 16);
        Assert.Bytes(want, bytes, "the block after run, by its descriptor");
        Restore.Check(layout, bytes);
    }

    /// <summary>A host and a reference pass to another module as the addresses they are.</summary>
    [Law("front/references-cross")]
    public static void Cross() {
        var c = Compile("""
            module Main
            import Log
            state { count: u32 = 0 }
            export fn run(host: Host, own: &State) -> u32 {
              own.count = 5
              Log.line(host, &own)
              return own.count
            }

            module Log
            struct Counter { count: u32 }
            export fn line(host: Host, counter: &Counter) {
              counter.count = wrap(counter.count + 1) & 7
              if u64(counter.count) == 9 { host.log("never", length("never")) }
            }
            """);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        Assert.Equal("fn(ptr,ptr)->()", new Signature(Convention.Puck, new[] { AbiType.Ptr, AbiType.Ptr }, null, false).Text, "what line's signature is");
        Assert.Equal(Signature.Parse("fn(ptr,ptr)->()").Hash, c.Modules["Log"].Code!.Exports[0].Signature, "line takes two addresses");
    }
}
