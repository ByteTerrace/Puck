using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>front/apart: what <see cref="Apart"/> says of a loop is so.</summary>
/// <remarks>
/// The interpreter runs each loop that is said to be free. No step may touch a byte that another one writes, unless a pair of <c>Unless</c> overlaps. Then it runs again,
/// and each step gets only what <see cref="Apart"/> promises it: a count from the number of the step, a sum from nothing, and in every other place a wrong value. The results have to be the same.
/// </remarks>
static class ApartLaws {
    const int Room = 4096;

    /// <summary>Loops with the answer they must get. <c>a</c> and <c>b</c> are 64 numbers each, and <c>n</c> is any number of them.</summary>
    static readonly (string Answer, string Text)[] Fixed = [
        ("free", "let own = stack([u32; 64]) for i in 0..64 { a[i] = own[i] }"),
        ("free", "for i in 0..64 { a[i] = wrap(a[i] * 3 + i) }"),
        ("free", "for i in 0..32 { a[i] = a[i + 32] }"),
        ("a step may write what another one reads", "for i in 0..33 { a[i] = a[i + 31] }"),
        ("a step may write what another one reads", "for i in 0..63 { a[i + 1] = a[i] }"),
        ("a step may write what another one reads", "for i in 0..63 { a[i] = a[i + 1] }"),
        ("free", "for i in 0..32 { a[2 * i] = a[2 * i + 1] }"),
        ("a step may write what another one writes", "for i in 0..32 { a[2 * i] = i a[i + 7] = 1 }"),
        ("two steps may write the same place", "for i in 0..64 { a[i / 2] = i }"),
        ("two steps may write the same place", "for i in 0..64 { a[7] = i }"),
        ("a step may write what another one reads", "for i in 0..64 { a[i] = wrap(a[7] + 1) }"),
        ("free", "for i in 0..8 { for k in 0..8 { a[i * 8 + k] = wrap(k + i) } }"),
        ("two steps may write the same place", "for i in 0..7 { for k in 0..9 { a[i * 8 + k] = wrap(k + i) } }"),
        // Two views that a caller gives may overlap.
        ("free unless 1", "for i in 0..64 { a[i] = b[i] }"),
        ("free unless 1", "for i in 0..n { a[i] = wrap(b[i] + 1) }"),
        ("free unless 1", "for i in 0..32 { a[i] = b[2 * i + 1] }"),
        ("free unless 1", "for i in 0..60 { a[i + 1] = wrap(b[i] + b[i + 3]) }"),
        // What goes from step to step.
        ("free sums Add", "for i in 0..64 { t = wrap(t + a[i]) }"),
        ("free sums Add", "for i in 0..n { if a[i] > 9 { t = wrap(t + 1) } }"),
        ("free sums Max", "for i in 0..64 { t = max(t, a[i]) }"),
        ("free sums Xor", "for i in 0..n { t = t ^ a[i] }"),
        ("free sums Add", "for i in 0..8 { for k in 0..8 { t = wrap(t + a[i * 8 + k]) } }"),
        ("free sums Add", "for i in 0..64 { t = wrap(t - a[i]) }"),
        ("free sums Add", "var c: u32 in 0..=64 = 0 for i in 0..64 { if a[i] > 9 { c += 1 } } t = c"),
        ("a step reads what the step before it left", "for i in 0..64 { t = wrap(a[i] - t) }"),
        ("a step reads what the step before it left", "for i in 0..64 { t = wrap(t + t) }"),
        ("a step reads what the step before it left", "for i in 0..64 { t = wrap(max(t, a[i]) + 1) }"),
        ("a step reads what the step before it left", "for i in 0..64 { t = wrap(t + a[i]) a[i] = t }"),
        ("a step reads what the step before it left", "for i in 0..64 { if a[i] > 9 { t = i } }"),
        ("free", "for i in 0..64 { t = a[i] }"),
        ("a step reads what the step before it left", "var last: u32 = 0 for i in 0..64 { t = last last = a[i] }"),
        // A step that leaves.
        ("free leaves", "for i in 0..64 { if a[i] == 5 { return i } }"),
        ("free leaves", "for i in 0..n { if a[i] == 5 { t = i break } }"),
        ("free leaves", "for i in 0..64 { let k: u32 in 0..64 = a[i] else { return 7 } a[i] = k }"),
        ("free", "for i in 0..64 { if a[i] == 5 { continue } a[i] = 5 }"),
        ("free leaves sums Add", "for i in 0..n { if a[i] == 5 { break } t = wrap(t + a[i]) }"),
        // Buffers.
        ("every step writes this buffer, and it outlives the step. Declare it inside the loop", "let own = stack([u32; 4]) for i in 0..64 { own[i % 4] = a[i] a[i] = own[0] }"),
        ("free", "for i in 0..64 { let own = stack([u32; 4]) own[i % 4] = a[i] a[i] = own[0] }"),
        ("free", "let own = stack([u32; 64]) for i in 0..64 { own[i] = a[63 - i] } t = own[3]"),
        // Functions: what they touch through what they are given.
        ("free", "for i in 0..64 { put(to = &a[i..i + 1], v = i) }"),
        ("free", "for i in 0..64 { let pair = stack([u32; 2]) pair[0] = a[i] pair[1] = i a[i] = second(v = pair) }"),
        ("free", "for i in 0..64 { let own = stack([u32; 8]) fill(to = &own, v = a[i]) a[i] = own[a[i] % 8] }"),
        ("every step writes this buffer, and it outlives the step. Declare it inside the loop", "let own = stack([u32; 8]) for i in 0..64 { fill(to = &own, v = a[i]) a[i] = own[a[i] % 8] }"),
        ("free", "for i in 0..64 { let own = stack([u32; 8]) fill(to = &own, v = i) if own[7] == a[i] { a[i] = 0 } }"),
        // The shape of `Moths.steer`: a query into a buffer of the step, leaves on the way, and one element of the result.
        ("free leaves", "let next = stack([u32; 64]) for i in 0..64 { let own = stack([u32; 8]) fill(to = &own, v = a[i]) let some: u32 in 0..=8 = own[0] else { return 7 } var s: u32 = 0 for k in 0..some { let j: u32 in 0..64 = own[k] else { return 8 } s = wrap(s + a[j]) } next[i] = s } t = next[3]"),
        ("free", "for i in 0..8 { let first: u32 in 0..=56 = 8 * i fill(to = &a[first..first + 8], v = i) }"),
        ("a step may write what another one reads", "for i in 0..64 { a[i] = total(v = a) }"),
        // With the body of `total` in its place, the slice says how often its loop turns, and so what it reaches.
        ("nothing says which bytes this reaches | free unless 1", "for i in 0..64 { a[i] = total(v = b[0..8]) }"),
        ("a step may stop here with a fault", "for i in 0..64 { a[i] = stop(v = a[i]) }"),
    ];

    /// <summary>What a pointer <c>%q</c> is before a loop that writes the buffer <c>%s</c> and reads one number ahead through <c>%q</c>. <c>%a</c> holds numbers, <c>%b</c> room for a pointer.</summary>
    static readonly (string Answer, string Text)[] Pointers = [
        ("free unless 1", "%c = load bool, %a + 0\n%q = if %c -> (ptr) {\nyield %s\n} else {\nyield %a\n}"),
        ("free unless 1", "store %s, %b + 0\n%q = load ptr, %b + 0"),
        ("free", "store %a, %b + 0\n%q = load ptr, %b + 0"),
        ("free unless 1", "%one = const u64 1\n%z = index %b, %one, 8\nstore %s, %z + 0\n%q = load ptr, %b + 8"),
        ("free unless 1", "call @keep(%s, %b) -> ()\n%q = load ptr, %b + 0"),
        ("free", "call @look(%s, %b) -> ()\nstore %a, %b + 0\n%q = load ptr, %b + 0"),
    ];

    /// <summary>Each of 4 steps touches the bytes of its row of 32, and what <c>%q</c> says of the place in the row holds only under a condition.</summary>
    static readonly (string Answer, string Text)[] Proofs = [
        // In lanes a step writes back what stands where it does not store (Abreast), so a proof does not keep two writes apart.
        ("two steps may write the same place", "store %v, %y + 0"),
        // It does keep a read from a write.
        ("free", "%z = load u8, %y + 0\nstore %z, %o + 128"),
    ];

    const string Header = """
        raw module X
        fn put(to: &[u32; 1], v: u32) { to[0] = wrap(v * 7) }
        fn second(v: [u32; 2]) -> u32 { return v[1] }
        fn fill(to: &[u32; 8], v: u32) { for k in 0..8 { to[k] = wrap(v + k) } }
        fn total(v: [u32]) -> u32 { var t: u32 = 0 for k in 0..length(v) { t = wrap(t + v[k]) } return t }
        fn stop(v: u32) -> u32 { var t = v while t > 0 bound 80 { t = t - 1 } return t }

        """;

    public static void Check() => Check(1, 60);

    public static void Check(int seed) => Check(seed, 1000);

    static void Check(int seed, int drawn) {
        var rng = new Random(seed);
        var (loops, free, runs, drawnFree, drawnMet, refusedMet) = (0, 0, 0, 0, 0, 0);
        for (var k = 0; k < Fixed.Length; k++) {
            var (answers, body) = Fixed[k];
            var text = $"{Header}export fn f(a: &[u32; 64], b: [u32; 64], n: u32 in 0..=64) -> u32 {{ var t: u32 = 0 {body} return t }}\n";
            var made = new Session().Compile([new Source("apart.puck", text)], false);
            Assert.True(made.Succeeded, $"{body}\n{string.Join('\n', made.All.Take(3))}");
            // Behind a bar stands what is known once bodies stand in place of calls, where that is more.
            foreach (var (module, answer) in new[] { (made.Modules["X"].Pir!, answers.Split(" | ")[0]), (Inliner.Run(made.Modules["X"].Pir!, ["f"]), answers.Split(" | ")[^1]) }) {
                var f = module.Functions.First(x => x.Name == "f");
                var l = Rewrite.All(f.Body).OfType<Loop>().First();
                var said = Said(Apart.Of(module, f, l));
                Assert.True(said == answer, $"`{body}` is `{answer}`, and the answer is `{said}`\n{Printer.Print(module)}");
                loops++;
                if (!answer.StartsWith("free")) continue;
                free++;
                foreach (var n in new[] { 0, 1, 2, 9, 63, 64 }) {
                    // `b` starts at, before and behind `a`, by any number of bytes.
                    foreach (var shift in answer.Contains("unless") ? Enumerable.Range(-270, 541).Where(s => s % 28 == 0 || Math.Abs(s) % 128 is < 10 or > 118) : [400]) {
                        var memory = Memory(rng);
                        Held(module, f.Name, [new BigInteger[] { 1024 }, [1024 + shift], [n]], memory, $"`{body}` with n = {n} and b {shift} bytes from a");
                        runs++;
                    }
                }
            }
        }
        foreach (var (answer, body) in Proofs) {
            var module = Pir.Parser.Parse($$"""
                module X

                fn @f(%a: ptr 400) -> () effect sim {
                  %row = const u64 32
                  loop %i bound 4 {
                    %wide = convert u64, %i
                    %r = index %a, %wide, 32
                    %o = index %a, %wide, 1
                    loop %k bound 40 {
                      %w = convert u64, %k
                      %in = lt %w, %row
                      if %in {
                        %q = prove %w, 0, 31
                        %y = index %r, %q, 1
                        %v = const u8 1
                        {{body.Replace("%o + 128", "%o + 128")}}
                        yield
                      }
                      next
                    }
                    next
                  }
                  return
                }
                """);
            var f = module.Functions[0];
            var said = Said(Apart.Of(module, f, Rewrite.All(f.Body).OfType<Loop>().First()));
            Assert.True(said == answer, $"`{body}` under a proof is `{answer}`, and the answer is `{said}`");
        }
        foreach (var (answer, body) in Pointers) {
            var module = Pir.Parser.Parse($$"""
                module X

                fn @keep(%p: ptr, %to: ptr) -> () effect sim {
                  store %p, %to + 0
                  return
                }

                fn @look(%p: ptr, %to: ptr) -> () effect sim {
                  %v = load u32, %p + 0
                  store %v, %to + 0
                  return
                }

                fn @f(%a: ptr, %b: ptr) -> (u32) effect sim {
                  %s = stack 64
                  {{body}}
                  loop %k bound 8 {
                    %u = convert u64, %k
                    %x = index %s, %u, 4
                    %y = index %q, %u, 4
                    %v = load u32, %y + 4
                    %w = xor %v, %k
                    store %w, %x + 0
                    next
                  }
                  %o = load u32, %s + 8
                  return %o
                }
                """);
            var f = module.Functions.First(x => x.Name == "f");
            var said = Said(Apart.Of(module, f, Rewrite.All(f.Body).OfType<Loop>().First()));
            Assert.True(said == answer, $"`{body}` is `{answer}`, and the answer is `{said}`");
            Held(module, "f", [new BigInteger[] { 1024 }, [2048]], Memory(rng), body);
        }
        for (var k = 0; k < drawn; k++) {
            var text = Drawn(rng);
            var module = Pir.Parser.Parse(text);
            var f = module.Functions.First(x => x.Name == "f");
            if (Apart.Of(module, f, Rewrite.All(f.Body).OfType<Loop>().First()) is Apart.Free) drawnFree++;
            foreach (var shift in new[] { 0, rng.Next(-40, 41), 200 }) {
                var met = Held(module, "f", [new BigInteger[] { 1024 }, [1024 + 4 * shift]], Memory(rng), $"seed {seed}:\n{text}\nwith b {shift} numbers from a");
                if (Apart.Of(module, f, Rewrite.All(f.Body).OfType<Loop>().First()) is Apart.Free) drawnMet += met ? 1 : 0;
                else refusedMet += met ? 1 : 0;
            }
        }
        Assert.True(drawnFree > drawn / 10 && drawnFree < drawn * 9 / 10 && drawnMet >= drawn / 100 && refusedMet > drawn / 10, $"seed {seed}: of {drawn} drawn loops {drawnFree} are free, {drawnMet} of their runs meet, and {refusedMet} runs of the others; too few to verify");
        Console.WriteLine($"front/apart: seed {seed}, {loops} written loops with their answers, {free} of them free and run {runs} times; {drawnFree} of {drawn} drawn loops free, {drawnMet} of their runs with buffers that overlap as asked, and {refusedMet} of {3 * drawn} runs of the others had steps that meet");
    }

    static string Said(Apart a) => a switch {
        Apart.Not n => n.Why,
        Apart.Free f => $"free{(f.Leaves ? " leaves" : "")}{(f.Sums.Count == 0 ? "" : " sums " + string.Join(' ', f.Sums.Select(s => s.Op)))}{(f.Unless.Count == 0 ? "" : $" unless {f.Unless.Count}")}",
        _ => "",
    };

    internal static byte[] Memory(Random rng) {
        var memory = new byte[Room];
        // Small numbers, so that a test for one of them holds now and then.
        for (var k = 0; k < Room; k += 4) memory[k] = (byte)rng.Next(rng.Next(2) == 0 ? 12 : 90);
        return memory;
    }

    /// <summary>A loop over the views <c>a</c> and <c>b</c> and one buffer, in PIR, with indices of any kind.</summary>
    /// <param name="guarded">Adds a count that indexes, and lies in the memory only because the step at its limit leaves the loop.</param>
    internal static string Drawn(Random rng, bool guarded = false) {
        var (text, names) = (new StringBuilder(), 0);
        var turns = rng.Next(1, 12);
        var carries = rng.Next(3);
        text.Append("module X\n\nfn @f(%a: ptr, %b: ptr) -> (u32) effect sim {\n  %s = stack 512\n  %zero = const u32 0\n");
        var values = new List<string> { "%zero" };
        string[] carried = [.. Enumerable.Range(0, carries).Select(k => $"{k}"), .. guarded ? ["g"] : Array.Empty<string>()];
        text.Append($"  {(carried.Length == 0 ? "" : string.Join(", ", carried.Select(k => $"%r{k}")) + " = ")}loop %k bound {turns}{(carried.Length == 0 ? "" : $" carry({string.Join(", ", carried.Select(k => $"%c{k}: u32 = %zero"))}) -> ({string.Join(", ", carried.Select(_ => "u32"))})")} {{\n");
        values = ["%k", .. Enumerable.Range(0, carries).Where(_ => rng.Next(4) == 0).Select(k => $"%c{k}")];
        // One more than the most that this count may be lies past the end of the memory.
        var most = rng.Next(1, 5);
        if (guarded) {
            text.Append($"    %gm = const u32 {((Room - 1024) / 4 + most) / (most + 1)}\n    %gx = mul %cg, %gm\n    %gu = convert u64, %gx\n    %ga = index %a, %gu, 4\n    %gl = load u32, %ga + 0\n");
            values.Add("%gl");
        }
        Body("    ", 0, ["%k"]);
        var (ends, stays) = (new List<string>(), "");
        for (var k = 0; k < carries; k++) {
            var name = $"%e{k}";
            switch (rng.Next(6)) {
                case 0: text.Append($"    {name} = add.wrap %c{k}, {values[rng.Next(values.Count)]}\n"); break;
                case 1: text.Append($"    {name} = max %c{k}, {values[rng.Next(values.Count)]}\n"); break;
                case 2: text.Append($"    {name}o = const u32 3\n    {name} = add %c{k}, {name}o\n"); break;
                case 3: text.Append($"    {name}q = add.wrap {values[rng.Next(values.Count)]}, %c{k}\n    {name} = xor {name}q, %k\n"); break;
                case 4: name = $"%c{rng.Next(carries)}"; break;
                default: name = values[rng.Next(values.Count)]; break;
            }
            ends.Add(name);
        }
        if (rng.Next(4) == 0) {
            text.Append($"    %h = const u32 {rng.Next(5, 90)}\n    %d = lt {values[rng.Next(values.Count)]}, %h\n");
            stays = " while %d";
        }
        if (guarded) {
            text.Append($"    %gh = const u32 {most}\n    %go = const u32 1\n    %gs = lt %cg, %gh\n    %eg = add %cg, %go\n");
            ends.Add("%eg");
            if (stays != "") text.Append("    %gd = and %gs, %d\n");
            stays = stays == "" ? " while %gs" : " while %gd";
        }
        text.Append($"    next{(ends.Count == 0 ? "" : " " + string.Join(", ", ends))}{stays}\n  }}\n");
        text.Append($"  %o = load u32, %s + {4 * rng.Next(8)}\n");
        var last = "%o";
        foreach (var k in carried) {
            text.Append($"  %t{k} = add.wrap {last}, %r{k}\n");
            last = $"%t{k}";
        }
        return text.Append($"  return {last}\n}}\n").ToString();

        void Body(string pad, int depth, List<string> counts) {
            for (var n = rng.Next(1, 4); n > 0; n--) {
                var id = names++;
                if (depth == 0 && rng.Next(5) == 0) {
                    text.Append($"{pad}loop %i{id} bound {rng.Next(1, 5)} {{\n");
                    var had = values;
                    values = [.. values, $"%i{id}"];
                    Body(pad + "  ", 1, [.. counts, $"%i{id}"]);
                    values = had;
                    text.Append($"{pad}  next\n{pad}}}\n");
                    continue;
                }
                // The index: a count times something, plus something, and now and then a value out of memory.
                var (count, times, plus) = (counts[rng.Next(counts.Count)], new[] { 0, 1, 1, 1, 2, 3, 4, 5 }[rng.Next(8)], rng.Next(6));
                text.Append($"{pad}%m{id} = const u32 {times}\n{pad}%p{id} = const u32 {plus}\n{pad}%x{id} = mul {count}, %m{id}\n{pad}%y{id} = add %x{id}, %p{id}\n");
                var index = $"%y{id}";
                if (counts.Count > 1 && rng.Next(2) == 0) {
                    text.Append($"{pad}%n{id} = const u32 {rng.Next(1, 6)}\n{pad}%q{id} = mul %k, %n{id}\n{pad}%z{id} = add %y{id}, %q{id}\n");
                    index = $"%z{id}";
                }
                if (rng.Next(8) == 0) {
                    text.Append($"{pad}%v{id} = const u32 7\n{pad}%w{id} = and {values[rng.Next(values.Count)]}, %v{id}\n");
                    index = $"%w{id}";
                }
                text.Append($"{pad}%u{id} = convert u64, {index}\n{pad}%g{id} = index %{"aabs"[rng.Next(4)]}, %u{id}, 4\n");
                if (rng.Next(2) == 0) {
                    text.Append($"{pad}%l{id} = load u32, %g{id} + {4 * rng.Next(3)}\n");
                    values.Add($"%l{id}");
                } else {
                    var store = $"store {values[rng.Next(values.Count)]}, %g{id} + {4 * rng.Next(3)}\n";
                    text.Append(rng.Next(4) != 0 ? pad + store : $"{pad}%j{id} = lt {values[rng.Next(values.Count)]}, %m{id}\n{pad}if %j{id} {{\n{pad}  {store}{pad}  yield\n{pad}}}\n");
                }
            }
        }
    }

    // ---- holding an answer to a run

    /// <summary>Every loop that is run, by the answer it got. A loop said to be free is watched, and run again with nothing but what the answer promises. True if steps of the first loop met.</summary>
    static bool Held(Module module, string name, BigInteger[][] args, byte[] before, string what) {
        var f = module.Functions.First(x => x.Name == name);
        var first = Rewrite.All(f.Body).OfType<Loop>().First();
        var answer = Apart.Of(module, f, first);
        var watch = new Watch(first);
        var (plain, results) = Run(module, new() { }, watch);
        var overlap = watch.Overlapped(answer as Apart.Free);
        Assert.True(answer is not Apart.Free || overlap || watch.Met is null, $"{what}: {watch.Met}, and the loop is said to be free\n{Printer.Print(module)}");
        if (answer is not Apart.Free free || overlap) return watch.Met is not null;

        // Partial sums keep no claim that was proved of the whole.
        var through = free.Sums.SelectMany(s => s.Through).ToHashSet(ReferenceEqualityComparer.Instance);
        Loop? target = null;
        Instr Open(Instr i) {
            var made = Rewrite.Map(i, v => v, v => v, r => new(r.Params, r.Body.Select(Open).ToArray()));
            if (ReferenceEquals(i, first)) target = (Loop)made;
            return !through.Contains(i) ? made : made switch {
                Binary b when b.Mode == Mode.Proved => b with { Mode = Mode.Wrap },
                Prove p => new Binary(p.Result, Arith.Or, Mode.Wrap, p.A, p.A),
                _ => made,
            };
        }
        var opened = module with { Functions = module.Functions.Select(x => x == f ? x with { Body = new(x.Body.Params, x.Body.Body.Select(Open).ToArray()) } : x).ToArray() };
        var (again, same) = Run(opened, new(target!, free), null);
        Assert.True(results.SequenceEqual(same) && plain.AsSpan().SequenceEqual(again), $"{what}: the results are {string.Join(", ", results)}, and with nothing but what the answer promises {string.Join(", ", same)}\n{Printer.Print(module)}");
        return false;

        (byte[] Memory, BigInteger[] Results) Run(Module of, Promise promise, Watch? seen) {
            var memory = (byte[])before.Clone();
            var machine = new Pir.Interpreter(of, memory) {
                Steps = 2_000_000,
                Reached = seen is null ? null : seen.Reached,
                Handing = (l, step, read, carried) => {
                    seen?.Step(l, step, read);
                    return promise.Hand(l, step, carried);
                },
            };
            try {
                return (memory, [.. machine.Call(name, args).Select(r => r[0])]);
            } catch (Refusal r) {
                throw new LawFailure($"{what}: {r.Message}\n{Printer.Print(of)}");
            }
        }
    }

    /// <summary>Hands each step of a loop what <see cref="Apart.Free"/> promises, and at the end the results that the steps make together.</summary>
    sealed class Promise(Loop? loop = null, Apart.Free? free = null) {
        BigInteger[][] starts = [], sums = [];

        public BigInteger[][] Hand(Loop l, long step, BigInteger[][] carried) {
            if (!ReferenceEquals(l, loop)) return carried;
            if (step == 0) (starts, sums) = (carried, carried);
            var made = new BigInteger[carried.Length][];
            for (var k = 0; k < made.Length; k++) {
                var t = l.Results[k].Type;
                BigInteger Fit(BigInteger v) => Literals.Value(t.Element, Literals.Bits(t.Element, v));
                if (free!.Sums.FirstOrDefault(s => s.Carry == k) is { } sum) {
                    var (low, high) = t.Kind == Kind.Bool ? (0, 1) : (Compiler.Range.Of(t.Element).Low, Compiler.Range.Of(t.Element).High);
                    var nothing = sum.Op switch { Arith.Min => high, Arith.Max => low, Arith.And => Fit(-1), _ => 0 };
                    if (step != 0) {
                        sums[k] = [.. sums[k].Zip(carried[k], (a, b) => Fit(sum.Op switch {
                            Arith.Add => a + b, Arith.Min => BigInteger.Min(a, b), Arith.Max => BigInteger.Max(a, b), Arith.And => a & b, Arith.Or => a | b, _ => a ^ b,
                        }))];
                    }
                    made[k] = step < 0 ? sums[k] : [.. carried[k].Select(_ => nothing)];
                } else if (step <= 0) {
                    made[k] = carried[k];
                } else if (free.Counts.FirstOrDefault(c => c.Carry == k) is { } count) {
                    made[k] = [.. starts[k].Select(v => Fit(v + step * count.Step))];
                } else {
                    made[k] = [.. carried[k].Select(v => Fit(t.Kind == Kind.Bool ? 1 - v : v ^ 0x5A5A5A5A))];
                }
            }
            return made;
        }
    }

    /// <summary>Which step of a loop reads and writes which byte.</summary>
    sealed class Watch(Loop loop) {
        readonly Dictionary<long, (long Writer, long Reader, bool Many)> bytes = [];
        Func<Value, BigInteger[]>? read;
        long now = -1, steps;
        bool within;
        public string? Met { get; private set; }

        public void Step(Loop l, long step, Func<Value, BigInteger[]> values) {
            if (!ReferenceEquals(l, loop)) return;
            (within, now, read) = (step >= 0, step, values);
            if (within) steps = step + 1;
        }

        public void Reached(Instr i, long at, int size) {
            if (!within) return;
            for (var b = at; b < at + size; b++) {
                // A buffer that is made anew holds nothing of the steps before.
                if (i is Stack) {
                    bytes.Remove(b);
                    continue;
                }
                var (writer, reader, many) = bytes.GetValueOrDefault(b, (-1, -1, false));
                if (writer >= 0 && writer != now) Met ??= $"step {now} touches byte {b}, and step {writer} writes it";
                if (i is Pir.Store) {
                    if (reader >= 0 && (reader != now || many)) Met ??= $"step {now} writes byte {b}, and step {reader} reads it";
                    bytes[b] = (now, reader, many);
                } else {
                    bytes[b] = (writer, now, many || reader >= 0 && reader != now);
                }
            }
        }

        /// <summary>Whether a pair of buffers that the answer names overlaps, over the steps that ran.</summary>
        public bool Overlapped(Apart.Free? free) => free is not null && steps > 0 && free.Unless.Any(m => {
            var ((a, b), (c, d)) = (Whole(m.A), Whole(m.B));
            return a < d && c < b;
        });

        (BigInteger Low, BigInteger High) Whole(Apart.Span s) {
            var (at, far) = (read!(s.Base)[0], s.Step * (steps - 1));
            return (at + s.From + Math.Min(0, far), at + s.Past + Math.Max(0, far));
        }
    }
}
