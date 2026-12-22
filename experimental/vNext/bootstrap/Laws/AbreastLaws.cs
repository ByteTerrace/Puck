using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>x86/abreast: a loop over numbers of 8, 16, 32 or 64 bits that <see cref="Abreast"/> runs in blocks leaves the same bytes as before, and is not dearer.</summary>
/// <remarks>
/// Each program reads <c>a</c> and leaves its result there. The interpreter runs it after every pass and the machine code runs it natively. <c>a</c> lies at the
/// very beginning and at the very end of the interpreter's memory, so a lane that reads past it stops the run.
/// </remarks>
static class AbreastLaws {
    /// <summary>Numbers in <c>a</c>, and bytes of the interpreter's memory behind or before it that stack buffers need.</summary>
    const int Size = 200, Room = 8192;
    const int Drawn = 160;

    /// <summary>Loops that only wider numbers than bytes turn, written for <c>u8</c> as the others are.</summary>
    static readonly string[] Wider = [
        "for i in 0..100 { own[i] = wrap(a[i] * a[i + 1]) }",
        "for i in 0..k { own[i] = wrap(a[i] * 5 + 3) }",
        "for i in 0..100 { own[i] = (a[i] >> 3) ^ wrap(a[i] << 2) }",
        "for i in 0..k { own[i] = a[i] / 8 }",
        "for i in 0..31 { own[i] = a[i] }",
        "for i in 0..16 { own[i + 19] = ((if m > 7 then 188 else max(n, n)) & min(n, 19)) }",  // two numbers in one table of logic, each in every lane
        "for i in 0..k { own[i] = wrap((a[i] & b[i]) + ((a[i] ^ b[i]) >> 1)) }",
        "for i in 0..k { let low: u8' = wrap(a[i]) own[i] = if low < 9 then u8(low) else b[i] }",
    ];

    /// <summary>Loops and whether they are turned. <c>a</c> is <see cref="Size"/> bytes, <c>own</c> a buffer as large, <c>n</c> any byte and <c>m</c> a number up to 8.</summary>
    static readonly (bool Turned, string Text)[] Fixed = [
        (true, "for i in 0..32 { own[i] = a[i] }"),
        (true, "for i in 0..33 { own[i] = a[i] }"),
        (true, "for i in 0..200 { own[i] = wrap(a[i] + 200) }"),
        (true, "for i in 0..100 { a[i] = wrap(a[i] * 1 + n) }"),
        (true, "for i in 0..67 { a[i] = a[i + 67] }"),
        (true, "for i in 0..190 { own[i + 7] = max(a[i], n) }"),
        (true, "for i in 0..90 { own[i] = max(a[i] - a[i + 9], 0) }"),
        (true, "for i in 0..90 { own[i] = min(a[i] + a[i + 9], 255) }"),
        (true, "for i in 0..90 { own[i] = min(a[i] + a[i + 9], 77) }"),
        (true, "for i in 0..90 { own[i] = if a[i] < a[i + 1] then a[i] else n }"),
        (true, "for i in 0..90 { own[i] = if a[i] > 127 then 1 else a[i + 100] }"),
        (true, "for i in 0..90 { if a[i] == n { own[i] = 3 continue } own[i] = wrap(a[i] - 1) }"),
        (true, "for i in 0..200 { let p = a[i - 1] else 9 let q = a[i + 1] else 8 own[i] = max(p, q) }"),
        (true, "for i in 0..60 { own[i] = if a[i] > 200 and n < 9 then 5 else a[i + 9] }"),
        (false, "for i in 0..60 { let s: i8 = wrap(a[i]) own[i] = if s < 5 then 1 else a[i + 9] }"),
        (true, "for i in 0..60 { own[i] = if m > 3 then a[i + 40] else a[i] }"),
        (true, "for y in 0..5 { for x in 0..40 { own[y * 40 + x] = if y > 0 then max(a[y * 40 + x], a[y * 40 + x - 40]) else 7 } }"),
        // A length that is known only when it runs, and two views that may overlap.
        (true, "for i in 0..k { own[i] = a[i] }"),
        (true, "for i in 0..k { a[i] = b[i] }"),
        (true, "for i in 0..k { a[i] = max(a[i], b[i]) }"),
        (true, "for i in 0..=m * 20 { a[i] = wrap(b[i + 7] + n) }"),
        (true, "for i in 0..150 { a[i] = b[i + 9] }"),
        (true, "for i in 0..k { a[i] = wrap(a[i] + 1) }"),
        (true, "for i in m..k { own[i] = if a[i] < b[i] then a[i] else n }"),
        (true, "var at: u32 in 0..=200 = 0 for i in 0..k { own[i] = b[i] at += 1 } own[0] = u8(at)"),
        (true, "for i in 0..k { if a[i] == n { own[i] = 3 continue } own[i] = b[i] }"),
        // One that stores may have stored behind the step that leaves.
        (false, "for i in 0..k { if a[i] == n { break } own[i] = b[i] }"),
        // A store that only some steps make.
        (true, "for i in 0..200 { if a[i] > 9 { own[i] = 1 } }"),
        (true, "for i in 0..200 { if a[i] > n { a[i] = n } }"),
        (true, "for i in 0..k { if b[i] != 0 { a[i] = b[i] } }"),
        (true, "for i in 0..k { if a[i] < 9 { if b[i] > n { own[i] = 3 } else { a[i] = 0 } } }"),
        (true, "for i in 0..100 { if a[i] > n { own[i] = 1 own[i + 100] = b[i] } else { own[i + 100] = 2 } }"),
        (true, "for i in 0..200 { if a[i] == n { own[i] = 5 if b[i] < 9 { a[i] = b[i] } } }"),
        (false, "for i in 0..200 { if a[i] > 5 { own[i] = b[i] if b[i] < 9 { let z = own[i] a[i] = z } } }"),
        // Sums: how many, how much, the brightest and the darkest.
        (true, "var s: u32 = 0 for i in 0..200 { if a[i] == n { s += 1 } } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (true, "var s: u32 = 0 for i in 0..k { s = wrap(s + u32(a[i])) } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (true, "var s: u32 = n for i in 0..k { if a[i] > b[i] { s = wrap(s + 1) } else { s = wrap(s - u32(b[i])) } } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (true, "var s: u8 = n for i in 0..200 { s = max(s, a[i]) } own[0] = s"),
        (true, "var s: u8 = n for i in 0..k { if b[i] != 0 { s = min(s, a[i]) } } own[0] = s"),
        (true, "var s: u32 = 700 for i in 0..k { s = min(s, u32(a[i])) } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (true, "var s: u32 = 0 for i in 0..k { if a[i] < 9 { s = max(s, u32(a[i])) } } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (false, "var s: u32 = 700 for i in 0..k { if a[i] < 9 { s = min(s, u32(a[i])) } } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (true, "var s: u8 = 0 for i in 0..199 { s = wrap(s + a[i]) } own[0] = s"),
        (true, "var s: u32 = n for i in 0..k { own[i] = a[i] s = wrap(s - 1000000007) } own[0] = wrap(s) own[1] = wrap(s / 256)"),
        (true, "var s: u32 = 0 var most: u8 = 0 for i in 0..k { own[i] = max(a[i], n) if a[i] > n { s += 1 } most = max(most, a[i]) } own[0] = most own[1] = wrap(s)"),
        (true, "var last: u8 = n for i in 0..k { last = a[i] own[i] = b[i] } own[0] = last"),
        // The first of them, and whether there is one.
        (true, "for i in 0..200 { if a[i] == n { return i } }"),
        (true, "for i in 0..k { if a[i] == n { return i } }"),
        (true, "for i in 0..k { if a[i] != 0 { own[i] = 1 break } }"),
        (true, "var one = false for i in 0..k { if a[i] != 0 { one = true break } } if one { own[0] = 1 }"),
        (true, "for i in 0..190 { if a[i] > b[i + 10] and a[i] < n { return i } }"),
        (true, "var at: u32 = 999 for i in 0..k { if a[i] == 0 { at = i break } } own[0] = wrap(at) own[1] = wrap(at / 256)"),
        // A second count that a step may leave by.
        (false, "var at: u32 in 0..=63 = 0 for i in 0..200 { if a[i] == n { break } if at == 63 { break } at += 1 } own[0] = u8(at)"),
        // Light that spreads from four neighbours, and none behind a wall.
        (true, "let from = stack([[u8; 40]; 5]) let to = stack([[u8; 40]; 5]) for y in 0..5 { for x in 0..40 { from[y][x] = a[y * 40 + x] } } for y in 0..5 { for x in 0..40 { if from[y][x] < 9 { to[y][x] = 0 continue } var best = from[y][x] for i in 0..4 { let there = from[y + side[i].y][x + side[i].x] else 0 best = max(best, there) } to[y][x] = max(best - 1, 0) } } for y in 0..5 { for x in 0..40 { own[y * 40 + x] = to[y][x] } }"),
        // Whether the place lies in `a` depends on both loops, and lanes ask about one.
        (false, "for y in 0..5 { for x in 0..40 { let up = a[y * 40 + x - 40] else 0 own[y * 40 + x] = max(a[y * 40 + x], up) } }"),
        (true, "for i in 0..90 { own[i] = if a[i] > n then n + 1 else 0 }"),
        // Fewer steps than a block, a place read as it is written, bytes that lie apart, and steps that need more than a byte.
        (false, "for i in 0..31 { own[i] = a[i] }"),
        (false, "for i in 0..100 { a[i + 1] = a[i] }"),
        (false, "for i in 0..100 { own[2 * i] = a[i] }"),
        (false, "for i in 0..100 { own[i] = a[199 - i] }"),
        (false, "for i in 0..100 { own[i] = wrap(a[i] * a[i + 1]) }"),
        (false, "for i in 0..100 { own[i] = wrap((a[i] + a[i + 1]) / 2) }"),
        (false, "for i in 0..100 { own[i] = wrap(i) }"),
        (false, "for i in 0..90 { if a[i] > 99 { own[i] = a[i + 100] a[i] = max(own[i], own[i + 90]) } else { own[i] = 1 a[i] = 2 } }"),
    ];

    /// <summary>
    /// The same for <c>v</c> and <c>w</c>, two views of any length. A lane may read ahead, or write back, only what the length says is there: by itself, through a call that
    /// stands in the function, or by what the code asks before the loop.
    /// </summary>
    static readonly (bool Turned, string Text)[] Views = [
        (true, "for i in 0..length(v) { if v[i] == n { return i } } return 999"),
        (true, "for i in 0..length(v) { if v[i] == n { v[i] = 1 } } return 0"),
        (true, "var s: u32 = 0 for i in 0..length(w) { if w[i] > n { s = wrap(s + 1) } } return s"),
        (true, "if length(v) != length(w) { return 9 } for i in 0..length(w) { if w[i] > n { v[i] = w[i] } } return 0"),
        (true, "if k > length(v) { return 9 } for i in 0..k { if v[i] == n { return i } } return 999"),
        (true, "if k < length(v) and m <= length(v) - k { for i in 0..m { if v[k + i] == n { return i } } } return 999"),
        (true, "return first(of = v, that = n)"),
        (true, "if k > length(v) { return 9 } return first_from(of = v[k..], that = n)"),
        (true, "if k > m or m > length(v) { return 9 } return first_part(of = v[k..m], that = n)"),
        (true, "return any_first(of = v, that = n)"),
        // What is proved of the second count holds only for steps that the loop reaches, and lanes run ahead.
        (false, "if length(v) < 64 { return 9 } var at: u32 in 0..=63 = 0 for i in 0..200 { if v[at] == n { break } if at == 63 { break } at += 1 } return at"),
        (true, "var at: u32 = m for i in 0..length(v) { if v[i] == n { return at } at = wrap(at - 1) } return 999"),
        (false, "var at: u32 = m for i in 0..length(v) { let x = w[at] else { return i } if x == n { return at } at = wrap(at - 1) } return 999"),
        (false, "var at: u32 = 0 for i in 0..length(v) { if v[i] == n { return at } if at >= length(w) { break } if w[at] > 200 { return i } at += 1 } return 999"),
        // A view that gets shorter, and places and lengths that a step reads.
        (false, "var rest = w for i in 0..200 { let x = rest[0] else { break } if x == n { return i } rest = rest[1..] } return 999"),
        (false, "for i in 0..length(v) { let at = v[i] let x = w[at] else { break } if x == n { return i } } return 999"),
        (true, "for i in 0..min(k, length(v)) { let few = v[i] if few > 200 or few > length(w) { return 7 } for j in 0..few { if w[j] == n { return i * 256 + j } } } return 999"),
        // The check that `i` lies in `w` is made at each step, and the loop goes on behind it.
        (false, "for i in 0..length(v) { if i < length(w) { if w[i] == n { return i } } } return 999"),
        (false, "if k > length(v) + 1 { return 9 } for i in 0..k { let x = v[i] else { return 7 } if x == n { return i } } return 999"),
    ];

    static ulong Number(Random rng, ulong top, int kind) => kind switch {
        0 => (ulong)rng.Next(12),
        1 => top == ulong.MaxValue ? (ulong)rng.NextInt64() << 1 | (uint)rng.Next(2) : (ulong)rng.NextInt64((long)top + 1),
        _ => rng.Next(2) == 0 ? (ulong)rng.Next(4) : top - (ulong)rng.Next(4),
    };

    /// <summary>Some numbers of <paramref name="size"/> bytes, one after the other: small ones, any, or any at either end.</summary>
    static void Fill(Random rng, Span<byte> into, int size, int kind) {
        var top = ulong.MaxValue >> (64 - 8 * size);
        for (var i = 0; i < into.Length; i += size) BitConverter.GetBytes(Number(rng, top, kind)).AsSpan(0, size).CopyTo(into[i..]);
    }

    /// <summary>Runs <see cref="Views"/> where nothing lies behind a view, or nothing before it.</summary>
    static int OfAnyLength(Random rng, string each, int size) {
        var made = new Session().Compile([new Source("views.puck", $$"""
            raw module V
            {{string.Concat(new[] { "first", "first_from", "first_part" }.Select(f => $"fn {f}(of: [{each}], that: {each}) -> u32 {{ for i in 0..length(of) {{ if of[i] == that {{ return i }} }} return 999 }}\n"))}}
            fn any_first(of: [T], that: T) -> u32 where T in any { for i in 0..length(of) { if of[i] == that { return i } } return 999 }
            {{string.Concat(Views.Select((p, k) => $"export fn f{k}(v: &[{each}], w: [{each}], n: {each}, m: u32 in 0..={Size}, k: u32 in 0..={Size}) -> u32 {{ {p.Text} }}\n"))}}
            """)], false);
        Assert.True(made.Succeeded, string.Join('\n', made.All.Take(3)));
        // Each is called once, so it stands in the function that calls it.
        string[] roots = [.. Views.Select((_, k) => $"f{k}")];
        var module = Inliner.Run(made.Modules["V"].Pir!, roots);
        using var native = Native.Load(module, roots);
        var runs = 0;
        foreach (var ((turned, body), root) in Views.Zip(roots)) {
            var alone = module with { Functions = new[] { module.Functions.First(f => f.Name == root) } };
            var ready = Selector.Passes.TakeWhile(p => p.Name != "Abreast").Aggregate(alone.Functions[0], (f, p) => p.Run(module, f, new Asking(Tier.Low)));
            Assert.True(turned != ReferenceEquals(Abreast.Run(module, ready), ready), $"`{body}` is {(turned ? "not " : "")}turned for {each}\n{Printer.Print(alone)}");
            var passes = new Passes(alone);
            foreach (var length in new[] { 0, 1, 31, 32, 33, 64, 65, rng.Next(Size), Size }) {
                foreach (var last in new[] { true, false }) {
                    var other = rng.Next(3) == 0 ? rng.Next(Size) : length;
                    var (v, w) = last ? (Room - length * size, 0) : (0, Room - other * size);
                    var memory = new byte[Room];
                    var kind = rng.Next(3);
                    Fill(rng, memory, size, kind);
                    var (n, m, k) = (Number(rng, ulong.MaxValue >> (64 - 8 * size), kind), rng.Next(length + 1), rng.Next(3) == 0 ? rng.Next(Size) : rng.Next(length + 1));
                    var after = (byte[])memory.Clone();
                    BigInteger[][] args = [[v], [length], [w], [other], [n], [m], [k]];
                    var where = $"{each}: `{body}`, v at {v} of {length}, w at {w} of {other}, n = {n}, m = {m}, k = {k}";
                    var result = new Interpreter(alone, after).Call(root, args)[0][0];
                    if (passes.Differs(root, memory, args, after, result) is { } wrong) throw new LawFailure($"{where}: {wrong}");
                    long got;
                    unsafe { fixed (byte* p = memory) got = native.Call(root, (long)p + v, length, (long)p + w, other, (long)n, m, k); }
                    Assert.True((uint)got == (uint)result && memory.AsSpan().SequenceEqual(after), $"{where}: the machine code leaves other bytes, or returns {(uint)got} and not {result}");
                    runs++;
                }
            }
        }
        return runs;
    }

    /// <summary>
    /// Whether a load that only some lanes make can be made for all: how far from <c>%p</c> each of 40 steps loads, in a parameter that holds 100 bytes, in a <c>stack</c> of
    /// 100, and in a parameter that says nothing. Only the load of a step whose byte is above 9 happens, so nothing but the bytes behind the pointer can answer this.
    /// The same places for a store.
    /// </summary>
    static readonly (bool Turned, string Pointer, int From)[] Edges = [
        (true, "%a", 0), (true, "%a", 60), (false, "%a", 61), (false, "%a", -1), (true, "%s", 60), (false, "%s", 61), (false, "%s", -1), (false, "%b", 0),
    ];

    /// <summary><c>%n - 9</c> is claimed to fit where a byte is above 9. No byte is, and <c>%n</c> is 5: worked out for all lanes, it may claim nothing.</summary>
    static void UnderAMask() {
        var module = Pir.Parser.Parse("""
            module E

            fn @f(%a: ptr 100, %n: u32) -> () effect sim {
              %nine = const u8 9
              %much = const u32 9
              loop %k bound 40 {
                %w = convert u64, %k
                %x = index %a, %w, 1
                %v = load u8, %x + 0
                %c = gt %v, %nine
                %r = if %c -> (u8) {
                  %d = sub %n, %much
                  %e = wrap u8, %d
                  yield %e
                } else {
                  yield %nine
                }
                store %r, %x + 0
                next
              }
              return
            }
            """);
        var f = module.Functions[0];
        var made = Abreast.Run(module, f);
        Assert.True(!ReferenceEquals(made, f), "a loop with a sum under a mask is not turned");
        var memory = new byte[Room];
        new Interpreter(module with { Functions = new[] { made } }, memory).Call("f", [[0], [5]]);
        Assert.True(memory.AsSpan(0, 41).SequenceEqual((byte[])[.. Enumerable.Repeat((byte)9, 40), 0]), "a loop with a sum under a mask leaves other bytes");
    }

    static void AtTheEdge() {
        foreach (var (turned, pointer, from) in Edges) {
            var module = Pir.Parser.Parse($$"""
                module E

                fn @f(%a: ptr 100, %b: ptr) -> () effect sim {
                  %s = stack 100
                  %o = stack 40
                  %nine = const u8 9
                  loop %k bound 40 {
                    %w = convert u64, %k
                    %x = index %a, %w, 1
                    %v = load u8, %x + 0
                    %c = gt %v, %nine
                    %r = if %c -> (u8) {
                      %y = index {{pointer}}, %w, 1
                      %z = load u8, %y + {{from}}
                      yield %z
                    } else {
                      yield %nine
                    }
                    %t = index %o, %w, 1
                    store %r, %t + 0
                    next
                  }
                  return
                }
                """);
            var f = module.Functions[0];
            Assert.True(ReferenceEquals(Abreast.Run(module, f), f) != turned, $"a load under a mask, from {pointer} + {from} on for 40 bytes of 100, is {(turned ? "not " : "")}made for all lanes");
        }
        foreach (var (turned, pointer, from) in Edges) {
            var module = Pir.Parser.Parse($$"""
                module E

                fn @f(%a: ptr 100, %b: ptr) -> () effect sim {
                  %s = stack 100
                  %nine = const u8 9
                  loop %k bound 40 {
                    %w = convert u64, %k
                    %x = index %a, %w, 1
                    %v = load u8, %x + 0
                    %c = gt %v, %nine
                    if %c {
                      %y = index {{pointer}}, %w, 1
                      store %nine, %y + {{from}}
                      yield
                    }
                    next
                  }
                  return
                }
                """);
            var f = module.Functions[0];
            Assert.True(ReferenceEquals(Abreast.Run(module, f), f) != turned, $"a store under a mask to {pointer} + {from}, for 40 bytes of 100, {(turned ? "does not write" : "writes")} back what stands there");
        }
    }

    public static void Check() => Check(Random.Shared.Next(1_000_000));

    public static void Check(int seed) {
        AtTheEdge();
        UnderAMask();
        Check(seed, "u8", 1, Drawn);
        Check(seed, "u16", 2, Drawn / 2);
        Check(seed, "u32", 4, Drawn / 2);
        Check(seed, "u64", 8, Drawn / 2);
        Plants.Now = Plants.TopKept;
        try {
            var caught = false;
            try {
                Check(seed, "u64", 8, 0);
            } catch (LawFailure) {
                caught = true;
            }
            Assert.True(caught, "planted: the least or greatest of two lanes of 64 bits compared with their top bits as signs must differ in some loop");
        } finally {
            Plants.Now = null;
        }
    }

    static void Check(int seed, string each, int size, int drawn) {
        var rng = new Random(seed);
        var ofViews = OfAnyLength(rng, each, size);
        string Of(string body, int k) => $$"""
            export fn f{{k}}(a: &[{{each}}; {{Size}}], b: [{{each}}; {{Size}}], n: {{each}}, m: u32 in 0..=8, k: u32 in 0..={{Size}}) -> u32 {
              let own = stack([{{each}}; {{Size}}])
              {{body}}
              var t: u32 = m
              for i in 0..{{Size}} { {{(size == 8 ? "let x: u32 = wrap(own[i] ^ (own[i] >> 32))" : "let x = u32(own[i])")}} t = wrap(t * 31 + x) }
              return t
            }

            """;
        // The loops are written for bytes. Which of them wider numbers turn is another question, but each has to leave what it did.
        string Typed(string text) => size == 1 ? text : text.Replace("u8'", "byte").Replace("u8", each).Replace("byte", "u8");
        var programs = Fixed.Select(p => (Turned: size == 1 ? (bool?)p.Turned : null, Text: Typed(p.Text))).ToList();
        // Lanes of 64 bits have no product.
        if (size > 1) programs.AddRange(Wider.Select(text => (size == 8 && text.Contains('*') ? null : (bool?)true, Typed(text))));
        // What a loop over bytes makes of a number as `u32` may not hold one of 64 bits: such loops are left out.
        if (size == 8) programs = [.. programs.Where(p => new Session().Compile([new Source("abreast.puck", $"raw module A\nconst side: [i32x2; 4] = [(-1, 0), (1, 0), (0, -1), (0, 1)]\n{Of(p.Text, 0)}")], false).Succeeded)];
        var written = programs.Count;
        var tries = 0;
        while (programs.Count < written + drawn) {
            Assert.True(++tries <= 50 * drawn, $"seed {seed}: {programs.Count - written} of {tries} drawn loops check; the generator writes loops that the checker refuses");
            // A read with `else` that always lies in `a` is an error of its own (T032), and a number of 64 bits may not fit `u32` (R001). Such a loop is drawn again.
            var body = Typed(Loop(rng));
            var alone = new Session().Compile([new Source("abreast.puck", $"raw module A\nconst side: [i32x2; 4] = [(-1, 0), (1, 0), (0, -1), (0, 1)]\n{Of(body, 0)}")], false);
            Assert.True(alone.Succeeded || alone.All.All(d => d.ToString()!.Contains("T032") || size == 8 && d.ToString()!.Contains("R001")), $"seed {seed}: `{body}`\n{string.Join('\n', alone.All.Take(3))}");
            if (alone.Succeeded) programs.Add((null, body));
        }
        var made = new Session().Compile([new Source("abreast.puck", $"raw module A\nconst side: [i32x2; 4] = [(-1, 0), (1, 0), (0, -1), (0, 1)]\n{string.Concat(programs.Select((p, k) => Of(p.Text, k)))}")], false);
        Assert.True(made.Succeeded, $"seed {seed}: {string.Join('\n', made.All.Take(3))}");
        string[] roots = [.. programs.Select((_, k) => $"f{k}")];
        // A loop whose length nothing says is priced at 100 steps.
        static Region Counted(Region r) => r with { Body = r.Body.Select(i => Rewrite.Map(i, v => v, v => v, Counted) is var x && x is Loop { Usual: null } l && ((Next)l.Body.Body[^1]).While is not null ? l with { Usual = 100 } : x).ToArray() };
        var module = Inliner.Run(made.Modules["A"].Pir!, roots);
        module = module with { Functions = module.Functions.Select(f => f with { Body = Counted(f.Body) }).ToArray() };
        using var native = Native.Load(module, roots);
        // Where this processor has ISA 2, the same loops with their logic in tables (Compiler.Tables).
        using var upper = Tier.UpperRuns ? Native.Load(module, roots, tier: Tier.Upper) : null;
        var (now, before) = (new Cost(Linker.Compile(module, roots, false), Zen2.Core), (Cost?)null);
        try {
            Abreast.Left = true;
            before = new Cost(Linker.Compile(module, roots, false), Zen2.Core);
        } finally {
            Abreast.Left = false;
        }
        var (turned, dearer, runs, was, isNow, drawnWas, drawnNow) = (0, 0, 0, 0UL, 0UL, 0UL, 0UL);
        for (var k = 0; k < programs.Count; k++) {
            var (want, body) = programs[k];
            var what = $"seed {seed}, {each}: `{body}`";
            var f = module.Functions.First(x => x.Name == roots[k]);
            var alone = module with { Functions = new[] { f } };
            var ready = f;
            foreach (var (_, pass) in Selector.Passes.TakeWhile(p => p.Name != "Abreast")) ready = pass(module, ready, new Asking(Tier.Low));
            var turns = !ReferenceEquals(Abreast.Run(module, ready), ready);
            Assert.True(want is null || want == turns, $"{what} is {(turns ? "" : "not ")}turned\n{Printer.Print(alone)}");
            if (turns) {
                turned++;
                // A search that finds something at its first steps began the lanes for nothing. It is held to the one that finds nothing.
                var all = body.Contains("break") || body.Contains("return i");
                var (old, one) = (before.Time(roots[k], all), now.Time(roots[k], all));
                // A loop written for this law is judged alone. Of the drawn ones a short search may be dearer in lanes, so they are judged together.
                if (want is null) (drawnWas, drawnNow, dearer) = (drawnWas + old, drawnNow + one, dearer + (one > old ? 1 : 0));
                else Assert.True(one <= old, $"{what} takes {one} ps in lanes, and {old} ps step by step");
                (was, isNow) = (was + old, isNow + one);
            }
            var passes = new Passes(alone);
            var (views, lengths) = (body.Contains("b["), body.Contains("..k"));
            // `b` lies at the other end of memory, or it starts at, before or behind `a`.
            // A drawn program runs with some of them, the written ones with all.
            T[] Some<T>(T[] all, int count) => want is null ? rng.GetItems(all, count) : all;
            foreach (var (at, second) in new[] { (0, Room - Size * size), (Room - Size * size, 0) }.Concat(views ? new[] { 0, 1, -1, 31, 32, 33, -32, rng.Next(-220, 220) }.Select(s => (Room / 2, Room / 2 + s * size)).ToArray() is var all ? Some(all, 2) : [] : [])) {
                foreach (var length in lengths ? Some([0, 1, 31, 32, 33, 64, rng.Next(Size), Size], 3) : [rng.Next(Size)]) {
                    var m = rng.Next(2) * 8;
                    var memory = new byte[Room];
                    var kind = rng.Next(3);
                    Fill(rng, memory, size, kind);
                    var n = Number(rng, ulong.MaxValue >> (64 - 8 * size), kind);
                    var after = (byte[])memory.Clone();
                    BigInteger[][] args = [[at], [second], [n], [m], [length]];
                    var where = $"{what}, a at {at}, b at {second}, n = {n}, m = {m}, k = {length}";
                    var result = new Interpreter(alone, after).Call(roots[k], args)[0][0];
                    if (passes.Differs(roots[k], memory, args, after, result) is { } wrong) throw new LawFailure($"{where}: {wrong}");
                    foreach (var code in new[] { native, upper }.OfType<Native>()) {
                        var bytes = memory.AsSpan().ToArray();
                        long got;
                        unsafe { fixed (byte* p = bytes) got = code.Call(roots[k], (long)p + at, (long)p + second, (long)n, m, length); }
                        Assert.True((uint)got == (uint)result && bytes.AsSpan().SequenceEqual(after), $"{where}: the machine code{(code == upper ? " for ISA 2" : "")} leaves other bytes, or returns {(uint)got} and not {result}");
                    }
                    runs++;
                }
            }
        }
        Assert.True(turned > programs.Count / 4, $"seed {seed}: only {turned} loops over {each} are turned");
        Assert.True(drawnNow <= drawnWas, $"seed {seed}: the drawn loops over {each} together take {drawnNow} ps in lanes, and {drawnWas} ps step by step");
        Console.WriteLine($"x86/abreast: seed {seed}, {each}: {turned} of {programs.Count} loops turned, {dearer} of them dearer by themselves, {runs} runs and {ofViews} over views; together they take {isNow / 1000} ns, and {was / 1000} ns step by step");
    }

    /// <summary>A loop of up to 70 steps or over rows, whose steps work out a byte in a way that lanes may follow.</summary>
    static string Loop(Random rng) {
        var rows = rng.Next(4) == 0;
        var asked = !rows && rng.Next(4) == 0;
        var (count, first) = (rows ? rng.Next(32, 50) : rng.Next(1, 71), asked ? 0 : rng.Next(0, 40));
        var at = rows ? $"y * {count} + i" : first == 0 ? "i" : $"i + {first}";

        var (reads, names) = (new StringBuilder(), 0);

        string Byte(int deep) => rng.Next(deep <= 0 ? 4 : 12) switch {
            0 => "n",
            1 => $"{rng.Next(256)}",
            2 or 3 => Read(),
            4 => $"min({Byte(deep - 1)}, {Byte(deep - 1)})",
            5 => $"max({Byte(deep - 1)}, {Byte(deep - 1)})",
            6 => Named($": u8 = max({Byte(deep - 1)} - {Byte(deep - 1)}, 0)"),
            7 => Named($": u8 = min({Byte(deep - 1)} + {Byte(deep - 1)}, {rng.Next(256)})"),
            8 => $"({Byte(deep - 1)} {"&|^"[rng.Next(3)]} {Byte(deep - 1)})",
            _ => $"(if {Truth(deep - 1)} then {Byte(deep - 1)} else {Byte(deep - 1)})",
        };
        string Truth(int deep) => rng.Next(deep <= 0 ? 3 : 4) switch {
            0 => $"i {Compared()} {rng.Next(70)}",
            1 => $"m {Compared()} {rng.Next(9)}",
            2 => $"{Byte(0)} {Compared()} {Byte(deep)}",
            _ => $"({Truth(deep - 1)} {(rng.Next(2) == 0 ? "and" : "or")} {Truth(deep - 1)})",
        };
        string Compared() => new[] { "==", "!=", "<", "<=", ">", ">=" }[rng.Next(6)];

        // A sum that needs more than a byte, and a place that may lie outside `a`, get a statement of their own.
        string Named(string what) {
            reads.Append($"let v{++names}{what} ");
            return $"v{names}";
        }
        string Read() => asked ? $"{"ab"[rng.Next(2)]}[i]" : Named($" = {"ab"[rng.Next(2)]}[{at}{(rng.Next(3) == 0 ? "" : $" {(rng.Next(2) == 0 ? "+" : "-")} {rng.Next(1, 60)}")}] else {rng.Next(256)}");
        string Written(int deep) {
            var outer = reads;
            reads = new();
            var condition = deep > 0 && rng.Next(3) == 0 ? Truth(1) : null;
            var step = condition is null ? $"own[{at}] = {Byte(3)}" : $"if {condition} {{ {Written(deep - 1)} }} else {{ {Written(deep - 1)} }}";
            (step, reads) = ($"{reads}{step}", outer);
            return step;
        }

        // Now and then a sum goes along, or the loop looks for something and stores nothing.
        var kind = rng.Next(6);
        var step = kind == 5 ? Gained($"if {Truth(2)} {{ at = i break }}") : Written(2);
        var (before, after) = kind switch {
            < 3 => ("", ""),
            5 => ("var at: u32 = 999 ", " own[0] = wrap(at) own[1] = wrap(at / 256)"),
            _ => ("var s: u32 = n var most: u8 = n ", " own[0] = wrap(s) own[1] = wrap(s / 256) own[2] = most"),
        };
        if (kind is 3 or 4) {
            step += Gained(rng.Next(3) switch {
                0 => $" if {Truth(1)} {{ s = wrap(s + 1) }}",
                1 => $" s = wrap(s {"+-"[rng.Next(2)]} u32({Byte(2)}))",
                _ => $" if {Truth(1)} {{ most = {(rng.Next(2) == 0 ? "max" : "min")}(most, {Byte(1)}) }} else {{ s = wrap(s + u32({Byte(1)})) }}",
            });
        }
        return before + Whole() + after;

        string Gained(string what) {
            var all = $"{reads}{what}";
            reads.Clear();
            return $" {all}";
        }
        string Whole() => rows ? $"for y in 0..4 {{ for i in 0..{count} {{ {step} }} }}" : $"for i in 0..{(asked ? "k" : count)} {{ {step} }}";
    }
}
