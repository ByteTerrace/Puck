using Puck.Formats;

namespace Puck.Laws;

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadLayout(byte[] bytes) {
        var d = LayoutDescriptor.Decode(bytes);
        var (_, _, offsets) = Measure.Struct(d.Root, d.Rule);
        yield return V("rule", d.Rule.ToString().ToLowerInvariant());
        yield return V("size", d.Size);
        yield return V("align", d.Align);
        yield return V("fields", string.Join(' ', d.Root.Fields.Select((f, i) => $"{f.Key}@{offsets[i]}:{f.Type}")));
        yield return V("default-runs", d.DefaultRuns.Count);
    }

    static partial void RegisterLayout() {
        Reader("layout", ReadLayout);
        Reader("restore", (bytes, expect) => {
            var layoutVector = All.First(v => v.Dir == "layout" && v.Name == expect["in.layout"]);
            Restore.Check(LayoutDescriptor.Decode(layoutVector.Bytes), bytes);
            return [V("restored", "ok")];
        });
        Reader("present", (b, e) => {
            var size = int.Parse(e["in.present-size"]);
            var slot = PresentSlot.Decode(b, size);
            Assert.Bytes(b, slot.Encode(), "present slot re-encoded");
            return [V("publication", slot.Publication), V("tick", slot.Tick), V("flags", slot.Flags)];
        });
        Source(LayoutVectors);
        Source(PresentVectors);
        Source(RestoreVectors);
    }

    static Vector Accepted(string dir, string name, byte[] bytes, string meaning, Func<byte[], IEnumerable<(string, string)>> read) =>
        new(dir, name, bytes, meaning, "accept") { Values = [.. read(bytes)] };

    static IEnumerable<Vector> LayoutVectors() {
        const string D = "layout";
        var shape = Slice.Shape.Encode();
        yield return Accepted(D, "slice-shape", shape, "the slice's shape block: pos and vel, fixed64x2 each, 32 bytes; its SHA-256 is shape's layout hash", ReadLayout);
        yield return Accepted(D, "slice-world", Slice.WorldBlock.Encode(), "the slice's world block: the seat pad's Stick command at offset 0 (spec/layout.md §6)", ReadLayout);
        yield return Accepted(D, "stick", Slice.StickLayout.Encode(), "std.input's Stick seat type: x, y snorm16 and buttons u16, 6 bytes", ReadLayout);
        yield return Accepted(D, "push-draw", Slice.Push.Encode(), "the draw pass's push block by the gpu rule: at float32x2 @0, size float32 @8, color float32x4 @16 (std430), 32 bytes", ReadLayout);
        yield return Accepted(D, "rich", Slice.Rich.Encode(), "a pool of 3 structs, a handle into it, a stream, an i16 array, a bool defaulting to true, a fixed defaulting to 0.5 renamed from 'velocity', and a retired key", ReadLayout);
        yield return Accepted(D, "slice-shape-renamed", Slice.ShapeRenamed.Encode(), "the shape block after 'position: fixed64x2 = (0, 0) from pos': key position, was [pos] (form A's lineage)", ReadLayout);
        yield return Accepted(D, "slice-shape-spin", Slice.ShapeWithSpin.Encode(), "the layout edit: shape with spin: fixed64 added, 40 bytes", ReadLayout);
        yield return Accepted(D, "wide", Slice.Wide.Encode(), "128-bit integers: a u128 at 16 after a bool, an i128 defaulting to -1, an i128x2, and a pool of two u128, 16-aligned like them", ReadLayout);
        yield return Accepted(D, "ports-world", Plans.PortsWorldBlock.Encode(), "plan/ports: seat, arrivals, departures and visitor, with next_seq initially 1", ReadLayout);
        yield return Accepted(D, "position", Plans.Position.Encode(), "plan/ports: pos exports only the position pair, 16 bytes", ReadLayout);

        var named = Slice.Named.Encode();
        yield return Accepted(D, "enum", named, "enums over u32, i16 and a set over u64: numbers sorted, a renamed and a retired value, one in a struct in an array, and a default no name has", ReadLayout);
        EnumType Two(Int128 a, Int128 b) => new(Kind.U8, false, new[] { new EnumValue("a", a, Seq<string>.Empty), new EnumValue("b", b, Seq<string>.Empty) }, Seq<EnumValue>.Empty);
        yield return RefusedBytes(D, "refuse-enum-number", LayoutDescriptor.EncodeUnchecked(LayoutRule.State, new StructType(new Field("e", Two(3, 3)))), "LAY15", "two values of an enum with the number 3", "a and b are both 3");
        yield return RefusedBytes(D, "refuse-enum-range", LayoutDescriptor.EncodeUnchecked(LayoutRule.State, new StructType(new Field("e", Two(3, 256)))), "LAY15", "a number outside the enum's u8", "b is 256");
        yield return RefusedBytes(D, "refuse-enum-order", LayoutDescriptor.EncodeUnchecked(LayoutRule.State, new StructType(new Field("e", Two(4, 3)))), "LAY99", "an enum's values out of the order of their numbers", "a is 4 and b is 3");
        yield return RefusedBytes(D, "refuse-enum-gpu", LayoutDescriptor.EncodeUnchecked(LayoutRule.Gpu, new StructType(new Field("e", Two(3, 4)))), "LAY04", "an enum in a push block, which holds its number instead", "field e is an enum under the gpu rule");

        // slice-shape: header 0..32, type 0 (fixed) 32..36, type 1 (fixed64x2: kind, 3 zeros, u32 element at 40, u32 width) 36..48, type 2 (the struct) from 48.
        var velOffset = OffsetOfFieldOffset(shape, "vel");
        yield return Refused(D, "refuse-magic", shape, b => b[7] = 2, "LAY02", "a descriptor whose magic says version 2", "byte 7 (the version) is 02");
        yield return RefusedBytes(D, "refuse-truncated", shape[..^3], "LAY01", "slice-shape cut short", "the last 3 bytes are missing");
        yield return Refused(D, "refuse-offset", shape, b => PutU32(b, velOffset, 24), "LAY05", "vel recorded at offset 24, where the rules put it at 16", $"the u32 at {velOffset} (vel's offset) is 24");
        yield return Refused(D, "refuse-size", shape, b => PutU32(b, 12, 40), "LAY05", "a block size that disagrees with its fields", "the size at byte 12 is 40");
        yield return Refused(D, "refuse-forward", shape, b => PutU32(b, 40, 5), "LAY03", "fixed64x2's element points at type 5, which is not earlier in the table", "the u32 at 40 (fixed64x2's element) is 5");
        yield return RefusedBytes(D, "refuse-float-state", LayoutDescriptor.EncodeUnchecked(LayoutRule.State,
            new StructType(new Field("x", LType.Of(Kind.Float32)))), "LAY04", "a state block holding a float32: state holds no floats", "field x is float32 under the state rule");
        yield return RefusedBytes(D, "refuse-fixed-gpu", LayoutDescriptor.EncodeUnchecked(LayoutRule.Gpu,
            new StructType(new Field("x", LType.Of(Kind.Fixed64)))), "LAY04", "a push block holding a fixed64: GPU blocks hold i32, u32, float32 and float16 only", "field x is fixed64 under the gpu rule");
        yield return RefusedBytes(D, "refuse-duplicate-key", LayoutDescriptor.EncodeUnchecked(LayoutRule.State,
            new StructType(new Field("a", LType.Of(Kind.U32)), new Field("a", LType.Of(Kind.U32)))), "LAY06", "two fields with the key 'a'", "fields 0 and 1 share the key a");
        yield return RefusedBytes(D, "refuse-reused-key", LayoutDescriptor.EncodeUnchecked(LayoutRule.State,
            new StructType(new Seq<Field>([new Field("a", LType.Of(Kind.U32))]), new Seq<string>(["a"]))), "LAY06", "a field whose key is also retired: keys are never reused", "field a's key is in the retired list");
        yield return RefusedBytes(D, "refuse-key-chars", LayoutDescriptor.EncodeUnchecked(LayoutRule.State,
            new StructType(new Field("pos-x", LType.Of(Kind.U32)))), "LAY11", "a key with a '-' in it", "field key pos-x");
        var withDefault = Slice.Rich.Encode();
        yield return RefusedBytes(D, "refuse-trailing", [.. shape, 0], "LAY99", "slice-shape with one byte after its end", "one zero byte appended");
        yield return Refused(D, "refuse-kind", shape, b => b[32] = 15, "LAY99", "a type record of kind 15, which no type has", "byte 32 (the first type's kind) is 15");
        yield return Refused(D, "refuse-default-run", withDefault, b => PutU32(b, withDefault.Length - 9, 0), "LAY12", "rich with its last default run moved to offset 0, out of order", $"the u32 at {withDefault.Length - 9} (the last run's offset) is 0");
        yield return RefusedBytes(D, "refuse-stream-array", LayoutDescriptor.EncodeUnchecked(LayoutRule.State,
            new StructType(new Field("rngs", new ArrayType(new StreamType(), 2)))), "LAY14", "an array of streams, which would share one seed", "field rngs is [stream; 2]");
        yield return RefusedBytes(D, "refuse-handle", LayoutDescriptor.EncodeUnchecked(LayoutRule.State,
            new StructType(new Field("count", LType.Of(Kind.U32)), new Field("h", new HandleType("count")))), "LAY13", "a handle naming a u32 field, not a pool", "field h is handle<count> and count is a u32");
    }

    /// <summary>The byte offset of a root field's recorded offset in an encoded descriptor (found by its key).</summary>
    static int OffsetOfFieldOffset(byte[] descriptor, string key) {
        var k = System.Text.Encoding.UTF8.GetBytes(key);
        for (var i = 0; i + 2 + k.Length <= descriptor.Length; i++) {
            if (descriptor[i] == k.Length && descriptor[i + 1] == 0 && descriptor.AsSpan(i + 2, k.Length).SequenceEqual(k)) {
                // key str, then name str (same text in these models), then u32 type, then u32 offset
                var nameAt = i + 2 + k.Length;
                var nameLen = descriptor[nameAt] | descriptor[nameAt + 1] << 8;
                return nameAt + 2 + nameLen + 4;
            }
        }
        throw new InvalidOperationException($"no key {key}");
    }

    static IEnumerable<Vector> RestoreVectors() {
        const string D = "restore";
        static Vector Ok(string name, byte[] bytes, string layout, string meaning) =>
            new(D, name, bytes, meaning, "accept") { Inputs = [("in.layout", layout)], Values = [V("restored", "ok")] };
        static Vector Bad(string name, byte[] bytes, string layout, string meaning, string defect) =>
            new(D, name, bytes, meaning, "refuse LAY10") { Inputs = [("in.layout", layout)], Defect = defect };

        var shape = new byte[32];
        PutU64(shape, 0, (ulong)Fixed.Literal(Kind.Fixed64, "0.25"));
        PutU64(shape, 16, unchecked((ulong)-Fixed.Literal(Kind.Fixed64, "0.004")));
        yield return Ok("shape", shape, "slice-shape", "a shape block with pos.x = 0.25 and vel.x = -0.004, accepted");
        yield return Bad("shape-min", Set(shape, b => PutU64(b, 8, 0x8000000000000000)), "slice-shape", "pos.y holds fixed64 MIN, which is not a value", "the i64 at 8 is MIN");

        var rich = (byte[])Slice.Rich.Defaults.Clone();
        var d = Slice.Rich;
        var (people, _) = d.Locate("people");
        var (count, _) = d.Locate("count");
        var (alive, _) = d.Locate("alive");
        var (rng, _) = d.Locate("rng");
        var pool = Measure.Pool((PoolType)d.Locate("people").Type, LayoutRule.State);
        PutU32(rich, count, 1);
        rich[people] = 0b001;                                   // slot 0 live
        PutU32(rich, people + pool.Generations, 1);             // generation 1
        PutU32(rich, people + pool.Slots + 16, 100);            // people[0].hp = 100
        var g = Pcg32.SeedField(Digest.Zero, "rich", "rng");
        PutU64(rich, rng, g.State);
        PutU64(rich, rng + 8, g.Inc);
        yield return Ok("rich", rich, "rich", "the rich block with one live person (slot 0, generation 1, hp 100) and a seeded stream");
        yield return Bad("rich-bool", Set(rich, b => b[alive] = 2), "rich", "alive holds 2, which is not a bool", $"byte {alive} is 2");
        yield return Bad("rich-free-slot", Set(rich, b => b[people + pool.Slots + pool.Stride] = 1), "rich", "free pool slot 1 holds a non-zero byte: free slots are zeroed", $"byte {people + pool.Slots + pool.Stride} is 1");
        yield return Bad("rich-occupancy", Set(rich, b => b[people] = 0b1001), "rich", "occupancy bit 3 is set in a pool of 3", $"byte {people} is 0x09");
        yield return Bad("rich-stream", Set(rich, b => PutU64(b, rng + 8, 2)), "rich", "the stream's inc is even", $"the u64 at {rng + 8} is 2");
        yield return Bad("rich-padding", Set(rich, b => b[alive + 1] = 7), "rich", "a padding byte after alive is not zero", $"byte {alive + 1} is 7");
    }

    static IEnumerable<Vector> PresentVectors() {
        const string D = "present";
        var pos = new byte[16];
        PutU64(pos, 0, 262);
        var before = new byte[16];
        var slot = new PresentSlot(7, 2, Plans.Slice.PresentSchema, 0, PresentSlot.PreviousValid, before, pos);
        var inputs = new[] { ("in.present-size", "16") };
        yield return new Vector(D, "slice", slot.Encode(), "a slot of the slice's 16-byte present block (shape.pos): publication 7, tick 2, the slice's present schema, previous half valid; latest would be (7 << 2) | slot", "accept") {
            Inputs = inputs, Values = [V("publication", 7), V("tick", 2), V("flags", 1)] };
        var switched = slot with { Flags = 0, Previous = pos };
        yield return new Vector(D, "after-switch", switched.Encode(), "the first slot after a switch that changed the schema: flags 0, so the frame draws the current half alone", "accept") {
            Inputs = inputs, Values = [V("publication", 7), V("tick", 2), V("flags", 0)] };
        yield return new Vector(D, "refuse-flags", Set(slot.Encode(), b => b[52] = 3), "flags with bit 1 set", "refuse LAY10") { Inputs = inputs, Defect = "byte 52 is 3" };
    }

    static byte[] Set(byte[] good, Action<byte[]> change) {
        var b = (byte[])good.Clone();
        change(b);
        return b;
    }
}
