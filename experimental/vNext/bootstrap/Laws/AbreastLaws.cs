using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>x86/abreast: a loop that <see cref="Abreast"/> runs 32 steps at a time leaves the same bytes as before, and is not dearer.</summary>
/// <remarks>
/// Each program reads <c>a</c> and leaves its result there. The interpreter runs it after every pass and the machine code runs it natively. <c>a</c> lies at the
/// very beginning and at the very end of the interpreter's memory, so a lane that reads past it stops the run.
/// </remarks>
static class AbreastLaws {
    /// <summary>Bytes of <c>a</c>, and of the interpreter's memory behind or before it that stack buffers need.</summary>
    const int Size = 200, Room = 4096;
    const int Drawn = 160;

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
        // Light that spreads from four neighbours, and none behind a wall.
        (true, "let from = stack([[u8; 40]; 5]) let to = stack([[u8; 40]; 5]) for y in 0..5 { for x in 0..40 { from[y][x] = a[y * 40 + x] } } for y in 0..5 { for x in 0..40 { if from[y][x] < 9 { to[y][x] = 0 continue } var b = from[y][x] for i in 0..4 { let there = from[y + side[i].y][x + side[i].x] else 0 b = max(b, there) } to[y][x] = max(b - 1, 0) } } for y in 0..5 { for x in 0..40 { own[y * 40 + x] = to[y][x] } }"),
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
        (false, "for i in 0..100 { if a[i] > 9 { own[i] = 1 } }"),
        (false, "for i in 0..90 { if a[i] > 99 { own[i] = a[i + 100] a[i] = max(own[i], own[i + 90]) } else { own[i] = 1 a[i] = 2 } }"),
    ];

    /// <summary>
    /// Whether a load that only some lanes make can be made for all: how far from <c>%p</c> each of 40 steps loads, in a parameter that holds 100 bytes, in a <c>stack</c> of
    /// 100, and in a parameter that says nothing. Only the load of a step whose byte is above 9 happens, so nothing but the bytes behind the pointer can answer this.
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
    }

    public static void Check() => Check(Random.Shared.Next(1_000_000));

    public static void Check(int seed) {
        AtTheEdge();
        UnderAMask();
        var rng = new Random(seed);
        string Of(string body, int k) => $$"""
            export fn f{{k}}(a: &[u8; {{Size}}], n: u8, m: u32 in 0..=8) -> u32 {
              let own = stack([u8; {{Size}}])
              {{body}}
              var t: u32 = m
              for i in 0..{{Size}} { t = wrap(t * 31 + own[i]) }
              return t
            }

            """;
        var programs = Fixed.Select(p => (Turned: (bool?)p.Turned, p.Text)).ToList();
        while (programs.Count < Fixed.Length + Drawn) {
            // A read with `else` that always lies in `a` is an error of its own (T032). Such a loop is drawn again.
            var body = Loop(rng);
            var alone = new Session().Compile([new Source("abreast.puck", $"raw module A\nconst side: [i32x2; 4] = [(-1, 0), (1, 0), (0, -1), (0, 1)]\n{Of(body, 0)}")], false);
            Assert.True(alone.Succeeded || alone.All.All(d => d.ToString()!.Contains("T032")), $"seed {seed}: `{body}`\n{string.Join('\n', alone.All.Take(3))}");
            if (alone.Succeeded) programs.Add((null, body));
        }
        var made = new Session().Compile([new Source("abreast.puck", $"raw module A\nconst side: [i32x2; 4] = [(-1, 0), (1, 0), (0, -1), (0, 1)]\n{string.Concat(programs.Select((p, k) => Of(p.Text, k)))}")], false);
        Assert.True(made.Succeeded, $"seed {seed}: {string.Join('\n', made.All.Take(3))}");
        string[] roots = [.. programs.Select((_, k) => $"f{k}")];
        var module = Inliner.Run(made.Modules["A"].Pir!, roots);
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
        var (turned, runs, was, isNow) = (0, 0, 0UL, 0UL);
        for (var k = 0; k < programs.Count; k++) {
            var (want, body) = programs[k];
            var what = $"seed {seed}: `{body}`";
            var f = module.Functions.First(x => x.Name == roots[k]);
            var alone = module with { Functions = new[] { f } };
            var ready = f;
            foreach (var (_, pass) in Selector.Passes.TakeWhile(p => p.Name != "Abreast")) ready = pass(module, ready, new Asking(Tier.Low));
            var turns = !ReferenceEquals(Abreast.Run(module, ready), ready);
            Assert.True(want is null || want == turns, $"{what} is {(turns ? "" : "not ")}turned\n{Printer.Print(alone)}");
            if (turns) {
                turned++;
                var (old, one) = (before.Time(roots[k], false), now.Time(roots[k], false));
                Assert.True(one <= old, $"{what} takes {one} ps in lanes, and {old} ps step by step");
                (was, isNow) = (was + old, isNow + one);
            }
            var passes = new Passes(alone);
            foreach (var at in new[] { 0, Room - Size }) {
                foreach (var m in new[] { 0, 8 }) {
                    var memory = new byte[Room];
                    var small = rng.Next(2) == 0;
                    for (var i = 0; i < Size; i++) memory[at + i] = (byte)(small ? rng.Next(12) : rng.Next(256));
                    var n = small ? rng.Next(12) : rng.Next(256);
                    var after = (byte[])memory.Clone();
                    BigInteger[][] args = [[at], [n], [m]];
                    var result = new Interpreter(alone, after).Call(roots[k], args)[0][0];
                    if (passes.Differs(roots[k], memory, args, after, result) is { } wrong) throw new LawFailure($"{what}, a at {at}, n = {n}, m = {m}: {wrong}");
                    foreach (var code in new[] { native, upper }.OfType<Native>()) {
                        var bytes = memory.AsSpan(at, Size).ToArray();
                        long got;
                        unsafe { fixed (byte* p = bytes) got = code.Call(roots[k], (long)p, n, m); }
                        Assert.True((uint)got == (uint)result && bytes.AsSpan().SequenceEqual(after.AsSpan(at, Size)), $"{what}, n = {n}, m = {m}: the machine code{(code == upper ? " for ISA 2" : "")} leaves other bytes, or returns {(uint)got} and not {result}");
                    }
                    runs++;
                }
            }
        }
        Assert.True(turned > Drawn / 3, $"seed {seed}: only {turned} loops are turned");
        Console.WriteLine($"x86/abreast: seed {seed}, {turned} of {programs.Count} loops turned, {runs} runs; together they take {isNow / 1000} ns, and {was / 1000} ns step by step");
    }

    /// <summary>A loop of up to 70 steps or over rows, whose steps work out a byte in a way that lanes may follow.</summary>
    static string Loop(Random rng) {
        var rows = rng.Next(4) == 0;
        var (count, first) = (rows ? rng.Next(32, 50) : rng.Next(1, 71), rng.Next(0, 40));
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
        string Read() => Named($" = a[{at}{(rng.Next(3) == 0 ? "" : $" {(rng.Next(2) == 0 ? "+" : "-")} {rng.Next(1, 60)}")}] else {rng.Next(256)}");
        string Written(int deep) {
            var outer = reads;
            reads = new();
            var condition = deep > 0 && rng.Next(3) == 0 ? Truth(1) : null;
            var step = condition is null ? $"own[{at}] = {Byte(3)}" : $"if {condition} {{ {Written(deep - 1)} }} else {{ {Written(deep - 1)} }}";
            (step, reads) = ($"{reads}{step}", outer);
            return step;
        }

        var step = Written(2);
        return rows ? $"for y in 0..4 {{ for i in 0..{count} {{ {step} }} }}" : $"for i in 0..{count} {{ {step} }}";
    }
}
