using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/restart: <c>own = State()</c> leaves the bytes that the layout says a state begins with, whatever stood there. Of a population the number and the
/// generations stay as they were, or a name from before could come to mean somebody new, and one of another instance somebody here.
/// </summary>
static class RestartLaws {
    public static void Hold() => Hold(1, 6);

    public static void Hold(int seed) => Hold(seed, 100);

    static void Hold(int seed, int modules) {
        const int states = 4;
        var (bytes, kept) = (0L, 0);
        for (var round = 0; round < modules; round++) {
            var rng = new Random((seed * 1009) + round);
            var text = Drawn(rng);
            var made = new Session().Compile([new Source("again.puck", text), Standard("populations"), Standard("views")], true);
            Assert.True(made.Succeeded, $"seed {seed}: {string.Join('\n', made.Diagnostics)}\n{text}");
            var product = made.Modules["Again"];
            var layout = product.State!;
            var linked = made.Linked(product.Pir!, ["restart"]);
            using var native = Native.Load(linked, ["restart"]);
            for (var k = 0; k < states; k++) {
                var (now, begun) = (new byte[layout.Size + Beside], (byte[])layout.Defaults.Clone());
                rng.NextBytes(now);
                foreach (var (pool, at, _) in Measure.Pools(layout.Root, layout.Rule)) {
                    Peopled(rng, now.AsSpan(at), pool);
                    // From the first generation up to the number, that included.
                    var (from, until) = (at + Measure.Pool(pool, layout.Rule).Generations, at + Measure.Number(pool, layout.Rule) + sizeof(ulong));
                    now.AsSpan(from, until - from).CopyTo(begun.AsSpan(from));
                    kept++;
                }
                var (told, ran) = ((byte[])now.Clone(), (byte[])now.Clone());
                new Interpreter(linked, told).Call("restart", [[0]]);
                var pin = GCHandle.Alloc(ran, GCHandleType.Pinned);
                try {
                    native.Call("restart", pin.AddrOfPinnedObject());
                } finally {
                    pin.Free();
                }
                foreach (var (how, after) in new[] { ("the interpreter", told), ("the machine", ran) }) {
                    var wrong = begun.AsSpan().CommonPrefixLength(after);
                    Assert.True(wrong == layout.Size, $"seed {seed}: byte {wrong} of {layout.Size} is {(wrong < after.Length ? after[wrong] : -1)} after the state started over on {how}\n{text}");
                    Assert.True(after.AsSpan(layout.Size).SequenceEqual(now.AsSpan(layout.Size)), $"seed {seed}: bytes behind the state are written on {how}\n{text}");
                }
                bytes += layout.Size;
            }
        }
        Assert.True(kept > 0, "no state had a population");
        Console.WriteLine($"front/restart: seed {seed}; {modules * states} states of {modules} modules start over as they begin, {bytes} bytes, {kept} populations with their number and generations");
    }

    /// <summary>Bytes behind a state that must stay as they are.</summary>
    const int Beside = 64;

    static Source Standard(string name) => new($"std/{name}.puck", File.ReadAllText(Path.Combine(Paths.Root, "src", "std", $"{name}.puck")).ReplaceLineEndings("\n")) { Standard = true };

    /// <summary>Makes a population of any bytes one that can be: nobody lives beyond the last place, and the bytes of a place where nobody lives are zero.</summary>
    static void Peopled(Random rng, Span<byte> at, PoolType pool) {
        var (words, _, _, slots, stride, size) = Measure.Pool(pool, LayoutRule.State);
        var number = Measure.Number(pool, LayoutRule.State) + sizeof(ulong);
        at[number..slots].Clear();
        for (var place = 0; place < words * 64; place++) {
            var lives = place < pool.Capacity && rng.Next(3) == 0;
            var bit = (byte)(1 << (place % 8));
            at[place / 8] = (byte)(lives ? at[place / 8] | bit : at[place / 8] & ~bit);
            if (!lives && place < pool.Capacity) at.Slice(slots + (place * stride), stride).Clear();
        }
        at[(slots + (pool.Capacity * stride))..size].Clear();
    }

    /// <summary>A module whose fields are drawn: numbers, vectors, arrays with one start value or with a list of them, structs with arrays, populations, structs with these, and scripts.</summary>
    static string Drawn(Random rng) {
        T One<T>(params T[] of) => of[rng.Next(of.Length)];
        var (tables, fields, scripts) = (new StringBuilder(), new List<string>(), new StringBuilder());
        for (var k = 0; k < rng.Next(1, 10); k++) {
            var count = rng.Next(1, 90);
            switch (rng.Next(9)) {
                case 0: fields.Add($"f{k}: {One("u8", "u16", "u32", "u64", "u128", "u256", "i256", "i32")} = {rng.Next(256)}"); break;
                case 1: fields.Add($"f{k}: {One("bool = true", "bool = false", "fixed64 = -1.5", "fixed64x3 = (1, 0, -2)", "u32x2 = (0, 7)", "u8? = 3", "u16? = none", "Kind = .mid", "u32 in 3..=9 = 4")}"); break;
                case 2: fields.Add($"f{k}: [{One("u8", "u16", "u64")}; {count}]{One("", $" = {rng.Next(256)}")}"); break;
                case 3:
                    var type = One("u8", "u16", "u32", "u64");
                    tables.AppendLine($"const t{k}: [{type}; {count}] = [{string.Join(", ", Enumerable.Range(0, count).Select(_ => rng.Next(3) == 0 ? 0 : rng.Next(256)))}]");
                    fields.Add($"f{k}: [{type}; {count}] = t{k}");
                    break;
                case 4: fields.Add($"f{k}: [Side; {rng.Next(1, 20)}]"); break;
                case 5: fields.Add($"f{k}: {One("Side", "Camp", $"[Camp; {rng.Next(1, 9)}]")}"); break;
                case 6:
                    scripts.AppendLine($"script s{k}(n: u64 in 0..99) {{ wait 2 ticks f = u8(n) }}");
                    break;
                default: fields.Add($"f{k}: [{One("Unit", "u8", "u64")}; ..={One(1, 63, 64, 65, 130, count)}]"); break;
            }
        }
        return $$"""
            module Again
            enum Kind { low mid high }
            struct Unit { hp: u8 = 9 at: u32x2 = (1, 2) }
            struct Inner { a: u8 = 1 b: u64 = 0 }
            struct Side { gold: u16 = 40 row: [u8; 5] = 7 inner: [Inner; 3] kind: Kind = .high name: u32 }
            struct Camp { gold: u8 = {{rng.Next(2)}} army: [Unit; ..={{rng.Next(1, 70)}}] row: [u16; 3] = 2 ids: [u8; ..=9] first: Camp.ids.Id }
            {{tables}}
            state { f: u8 = 5 {{string.Join(' ', fields)}} }
            {{scripts}}
            export fn restart(own: &State) { own = State() }

            """.ReplaceLineEndings("\n");
    }
}
