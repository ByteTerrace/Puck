using System.Collections.Concurrent;
using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;
using Code = Puck.Compiler.X64.Code;
using Parser = Puck.Pir.Parser;
using Range = Puck.Compiler.Range;

namespace Puck.Laws;

/// <summary>
/// Verifies every member of <see cref="Arith"/>, <see cref="UnaryOp"/>, <see cref="Cmp"/>, <see cref="ConvertOp"/>,
/// <see cref="Mode"/>, <see cref="Kind"/>, <see cref="Code"/>, and <see cref="PackedOp"/> runs through the interpreter,
/// range pass, and emitter where applicable, and that out-of-range enum values throw instead of aliasing another operation.
/// </summary>
/// <remarks>
/// Exhaustive switches already fail compilation on missing members (CS8509); this test covers switch statements
/// with throwing <c>default</c> arms and runtime paths. Excludes <see cref="Kind.Ptr"/> (covered by loads/stores),
/// <see cref="Kind.Float16"/> (GPU-only) and <see cref="Kind.Open"/> (closed before anything runs, <c>OpenLaws</c>).
/// </remarks>
static class MemberLaws {
    public static void Members() => Run(7);

    /// <summary>The operations whose word starts their forms in <c>x86/forms</c>.</summary>
    static readonly Enum[] Operations = [
        .. Enum.GetValues<Arith>().Cast<Enum>(), .. Enum.GetValues<UnaryOp>().Cast<Enum>(), .. Enum.GetValues<Cmp>().Cast<Enum>(), .. Enum.GetValues<ConvertOp>().Cast<Enum>(),
    ];

    static string Word(Enum e) => e.ToString().ToLowerInvariant();

    public static void Run(int seed) {
        var codes = new ConcurrentDictionary<Code, int>();
        var packed = new ConcurrentDictionary<PackedOp, int>();
        Emitter.Watch.Value = e => {
            foreach (var o in e.Function.Operations) {
                codes.AddOrUpdate(o.Code, 1, (_, n) => n + 1);
                if (o.Code == Code.Packed) packed.AddOrUpdate(o.PackedOp, 1, (_, n) => n + 1);
            }
        };
        var (forms, cases) = (0, 0);
        var arith = Enum.GetValues<Arith>().Select(op => Word(op)).ToHashSet();
        var modes = new ConcurrentDictionary<Mode, int>();
        var kinds = new ConcurrentDictionary<Kind, int>();
        void Ran(string name, PType type, PType[] operands) {
            // `add.wrap` names its mode and `add` is proved; `mul.wide` is no mode of `mul`.
            if (name.Split(' ')[0].Split('.') is [var op, .. var rest] && arith.Contains(op) && (rest is [] || Enum.TryParse<Mode>(rest[0], true, out _))) {
                modes.AddOrUpdate(rest is [var mode] ? Enum.Parse<Mode>(mode, true) : Mode.Proved, 1, (_, n) => n + 1);
            }
            foreach (var t in operands.Append(type)) kinds.AddOrUpdate(t.Kind, 1, (_, n) => n + 1);
        }
        try {
            foreach (var op in Operations) {
                var word = Word(op);
                int some, ran;
                try {
                    (some, _, ran) = X64Forms.Ran(seed, 1, w => w == word, Ran);
                } catch (Exception e) when (e is not LawFailure) {
                    throw new LawFailure($"`{word}` ({op.GetType().Name}.{op}): {Stage(e)} threw {e.GetType().Name}: {e.Message}");
                }
                Assert.True(some > 0, $"`{word}` ({op.GetType().Name}.{op}): no form of it parses and verifies, so nothing runs it");
                Assert.True(ran > 0, $"`{word}` ({op.GetType().Name}.{op}): {some} forms are accepted but no case ran through the interpreter and native code");
                (forms, cases) = (forms + some, cases + ran);
            }
            // The other forms (selects, clamps, lanes, wide products, checksums) give the emitter their machine codes.
            var words = Operations.Select(Word).ToHashSet();
            X64Forms.Ran(seed, 1, w => !words.Contains(w), Ran);
            var unrun = Enum.GetValues<Mode>().Where(m => !modes.ContainsKey(m)).ToList();
            Assert.True(unrun.Count == 0, $"no form of mode {string.Join(", ", unrun)} ran through the interpreter and native code");
            // An address and a half are no operands, and a type left open is closed before (`front/any-type`).
            var untyped = Enum.GetValues<Kind>().Where(k => k is not (Kind.Ptr or Kind.Float16 or Kind.Open) && !k.IsWide && !kinds.ContainsKey(k)).ToList();
            Assert.True(untyped.Count == 0, $"no form over {string.Join(", ", untyped)} ran through the interpreter and native code");
            var rng = new Random(seed);
            foreach (var op in Enum.GetValues<Arith>()) {
                Ranged(op, rng);
            }
            foreach (var mode in Enum.GetValues<Mode>()) {
                Moded(mode, rng);
            }
            var compared = Compared(rng);
            Shuffled(rng);
            foreach (var sources in new[] {
                MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"),
                MappedModules.Sources([.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"]),
                MappedModules.Sources("worlds", "src/std"),
            }) {
                var c = new Session().Compile(sources, true);
                Assert.True(c.All.Count == 0, string.Join('\n', c.All.Take(5)));
            }
            // `pdep` and `pext` target Zen 4 (`Tier.Upper`); Zen 2 lowers deposit/extract to plain operations (`Lower/Deposits.cs`).
            foreach (var op in new[] { "bits.deposit", "bits.extract" }) {
                var upper = Parser.Parse($"module upper\nfn @g(%x: u64, %m: u64) -> (u64) effect node {{\n  %r = {op} %x, %m\n  return %r\n}}\n");
                Linker.Compile(upper, ["g"], false, tier: Tier.Upper);
            }
            // Operations on 32 bytes at once come only from a loop that `Abreast` turns. What they leave is held by `x86/abreast`.
            foreach (var (each, top) in new[] { ("u8", byte.MaxValue), ("u16", ushort.MaxValue), ("u32", uint.MaxValue) }) {
                var bytes = new Session().Compile([new Source("bytes.puck", $$"""
                    raw module Bytes
                    export fn f(a: [{{each}}; 200], n: {{each}}) -> u32 {
                      let own = stack([{{each}}; 200])
                      for i in 0..90 { own[i] = {{each}}(min(u64(a[i]) + a[i + 9], {{top}})) }
                      for i in 0..90 { own[i] = sat(own[i] - a[i + 9]) }
                      for i in 0..90 { own[i] = if a[i] == n then own[i] else a[i + 1] }
                      var sum: u32 = 0
                      for i in 0..90 { sum = wrap(sum + u32(own[i])) }
                      var least: {{each}} = {{top}}
                      for i in 0..90 { least = min(least, own[i]) }
                      return wrap(sum + u32(least))
                    }
                    """)], false);
                Assert.True(bytes.Succeeded, string.Join('\n', bytes.Diagnostics.Take(3)));
                Linker.Compile(bytes.Modules["Bytes"].Pir!, ["f"], false);
            }
            var missing = Enum.GetValues<Code>().Where(c => !codes.ContainsKey(c)).ToList();
            Assert.True(missing.Count == 0, $"the emitter never emitted {string.Join(", ", missing)}, so nothing shows it is wired");
            var unpacked = Enum.GetValues<PackedOp>().Where(p => !packed.ContainsKey(p)).ToList();
            Assert.True(unpacked.Count == 0, $"the emitter never emitted packed {string.Join(", ", unpacked)}, so nothing shows it is wired");
            Unnamed();
            Console.WriteLine($"x86/members: {Enum.GetValues<Arith>().Length} arithmetic, {Enum.GetValues<UnaryOp>().Length} unary, {Enum.GetValues<Cmp>().Length} comparison and"
                + $" {Enum.GetValues<ConvertOp>().Length} conversion operations in {forms} forms and {cases} cases, each arithmetic one over proved ranges;"
                + $" {Enum.GetValues<Mode>().Length} modes and {kinds.Count} kinds run; {compared} comparison cases over ranges, branches and intervals;"
                + $" {Enum.GetValues<Code>().Length} machine codes and {Enum.GetValues<PackedOp>().Length} packed operations emitted; a member with no name is refused at each stage (seed {seed})");
        } finally {
            Emitter.Watch.Value = null;
        }
    }

    /// <summary>The method that threw <paramref name="e"/>, named by its type and name.</summary>
    static string Stage(Exception e) => new System.Diagnostics.StackTrace(e).GetFrame(0)?.GetMethod() is { } at ? $"{at.DeclaringType?.Name}.{at.Name}" : "an unnamed stage";

    /// <summary>Runs <paramref name="op"/> over proved operand ranges through the verifier, the range pass, the interpreter and native code.</summary>
    static void Ranged(Arith op, Random rng) {
        var rotates = op is Arith.Rotl or Arith.Rotr;
        var kind = rotates ? "u64" : "i64";
        var (x, y) = op switch {
            Arith.Shl or Arith.Shr => (new Range(-1000, 1000), new Range(0, 7)),
            Arith.Div or Arith.Rem => (new Range(-1000, 1000), new Range(1, 50, true)),
            Arith.Rotl or Arith.Rotr => (new Range(0, 1000), new Range(0, 63)),
            Arith.Add or Arith.Sub or Arith.Mul or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor => (new Range(-1000, 1000), new Range(-900, 1100)),
        };
        var module = Parser.Parse($"""
            module ranged
            fn @f(%x0: {kind}, %y0: {kind}) -> ({kind}) effect node {"{"}
              %x = prove %x0, {x.Low}, {x.High}
              %y = prove %y0, {y.Low}, {y.High}{(y.NotZero ? ", nonzero" : "")}
              %r = {Word(op)} %x, %y
              return %r
            {"}"}

            """);
        Verifier.Verify(module);
        var bound = Range.Arith(op, x, y);
        Values.Run(module, module.Functions[0]);
        using var native = Native.Load(module, ["f"]);
        for (var i = 0; i < 16; i++) {
            BigInteger Pick(Range r) => i switch { 0 => r.Low, 1 => r.High, _ => r.Low + rng.NextInt64((long)(r.High - r.Low + 1)) };
            var (a, b) = (Pick(x), Pick(y));
            var want = new Interpreter(module, new byte[64]).Call("f", [a], [b])[0][0];
            Assert.True(Range.Exactly(want).Within(bound), $"{op}({a}, {b}) returned {want}, outside inferred range {bound.Low}..={bound.High}");
            var got = native.Call("f", (long)(ulong)(a & ulong.MaxValue), (long)(ulong)(b & ulong.MaxValue));
            Assert.Equal((long)(ulong)(want & ulong.MaxValue), got, $"{op} of {a} and {b} natively");
        }
    }

    /// <summary>
    /// Runs <c>add</c>, <c>sub</c>, and <c>mul</c> under <paramref name="mode"/> on <c>i8</c> operands whose exact result overflows the type on
    /// one side, so the range pass derives the result range from the mode, and compares with constants near both ends.
    /// </summary>
    static void Moded(Mode mode, Random rng) {
        // Proved ops stay inside type bounds; `wrap` and `sat` run where the exact result overflows.
        (Arith Op, Range X, Range Y)[] shapes = mode switch {
            Mode.Proved => [(Arith.Add, new(50, 60), new(50, 60)), (Arith.Sub, new(-60, -50), new(50, 60)), (Arith.Mul, new(8, 11), new(8, 11))],
            Mode.Wrap or Mode.Sat => [(Arith.Add, new(100, 120), new(100, 120)), (Arith.Sub, new(-120, -100), new(100, 120)), (Arith.Mul, new(20, 30), new(20, 30))],
        };
        var suffix = mode == Mode.Proved ? "" : "." + Word(mode);
        var edges = new BigInteger[] { -128, -127, -56, -16, 0, 100, 121, 126, 127 };
        foreach (var (op, x, y) in shapes) {
            var module = Parser.Parse($$"""
                module moded
                fn @f(%x0: i8, %y0: i8) -> (i8) effect node {
                  %x = prove %x0, {{x.Low}}, {{x.High}}
                  %y = prove %y0, {{y.Low}}, {{y.High}}
                  %r = {{Word(op)}}{{suffix}} %x, %y
                  return %r
                }
                {{string.Concat(edges.Select((k, i) => $$"""
                    fn @c{{i}}(%x0: i8, %y0: i8) -> (bool) effect node {
                      %x = prove %x0, {{x.Low}}, {{x.High}}
                      %y = prove %y0, {{y.Low}}, {{y.High}}
                      %r = {{Word(op)}}{{suffix}} %x, %y
                      %k = const i8 {{k}}
                      %c = eq %r, %k
                      return %c
                    }

                    """))}}
                """);
            Verifier.Verify(module);
            using var native = Native.Load(module, [.. module.Functions.Select(f => f.Name)]);
            for (var i = 0; i < 12; i++) {
                BigInteger Pick(Range r) => i switch { 0 => r.Low, 1 => r.High, _ => r.Low + rng.NextInt64((long)(r.High - r.Low + 1)) };
                var (a, b) = (Pick(x), Pick(y));
                foreach (var f in module.Functions) {
                    var want = new Interpreter(module, new byte[64]).Call(f.Name, [a], [b])[0][0];
                    var got = native.Call(f.Name, (long)a, (long)b);
                    Assert.Equal((long)want, f.Name == "f" ? (sbyte)got : (long)(byte)got, $"{Word(op)}{suffix} of {a} and {b} in @{f.Name} natively");
                }
            }
        }
    }

    /// <summary>
    /// Runs each comparison through the range pass and native code: over operand ranges that decide it either way, touch or leave it
    /// open, against a constant on either side; under a branch on each comparison, whose arms compare again (the facts the branch
    /// teaches, and in the other arm the inverse comparison's); and joined with each comparison into one interval test. Returns the cases run.
    /// </summary>
    static int Compared(Random rng) {
        var all = Enum.GetValues<Cmp>();
        var text = new System.Text.StringBuilder("module compared\n");
        var functions = new List<(string Name, Range X, Range Y, string What)>();
        void Add(string what, Range x, Range y, string body) {
            var name = $"f{functions.Count}";
            text.Append($"fn @{name}(%x0: i64, %y0: i64) -> (bool) effect node {{\n  %x = prove %x0, {x.Low}, {x.High}\n  %y = prove %y0, {y.Low}, {y.High}\n{body}  return %r\n}}\n");
            functions.Add((name, x, y, what));
        }
        (Range, Range)[] pairs = [
            (new(0, 10), new(11, 20)), (new(0, 10), new(10, 20)), (new(0, 10), new(5, 15)), (new(5, 5), new(5, 5)), (new(0, 10), new(0, 10)),
            (new(11, 20), new(0, 10)), (new(10, 20), new(0, 10)), (new(-10, -1), new(1, 10)), (new(1, 10), new(0, 0)),
        ];
        foreach (var op in all) {
            foreach (var (x, y) in pairs) {
                Add($"{Word(op)} of x in {x.Low}..={x.High} and y in {y.Low}..={y.High}", x, y, $"  %r = {Word(op)} %x, %y\n");
                foreach (var k in new BigInteger[] { x.Low - 1, x.Low, x.High, x.High + 1 }) {
                    Add($"{Word(op)} of x in {x.Low}..={x.High} and {k}", x, y, $"  %k = const i64 {k}\n  %r = {Word(op)} %x, %k\n");
                    Add($"{Word(op)} of {k} and x in {x.Low}..={x.High}", x, y, $"  %k = const i64 {k}\n  %r = {Word(op)} %k, %x\n");
                }
            }
            var (wide, other) = (new Range(-20, 20), new Range(-20, 20));
            foreach (var then in all) {
                Add($"{Word(then)} under a branch on {Word(op)}", wide, other, $$"""
                      %c = {{Word(op)}} %x, %y
                      %r = if %c -> (bool) {
                        %d = {{Word(then)}} %x, %y
                        yield %d
                      } else {
                        %e = {{Word(then)}} %y, %x
                        yield %e
                      }

                    """);
                foreach (var join in new[] { "and", "or" }) {
                    Add($"{Word(op)} against -5 {join} {Word(then)} against 5", wide, other, $"  %p = const i64 -5\n  %q = const i64 5\n  %a = {Word(op)} %x, %p\n  %b = {Word(then)} %x, %q\n  %r = {join} %a, %b\n");
                    Add($"{Word(op)} from -5 {join} {Word(then)} from 5", wide, other, $"  %p = const i64 -5\n  %q = const i64 5\n  %a = {Word(op)} %p, %x\n  %b = {Word(then)} %q, %x\n  %r = {join} %a, %b\n");
                }
            }
        }
        var module = Parser.Parse(text.ToString());
        Verifier.Verify(module);
        using var native = Native.Load(module, [.. functions.Select(f => f.Name)]);
        var cases = 0;
        foreach (var (name, x, y, what) in functions) {
            for (var i = 0; i < 12; i++) {
                BigInteger Pick(Range r) => i switch { 0 => r.Low, 1 => r.High, _ => r.Low + rng.NextInt64((long)(r.High - r.Low + 1)) };
                var (a, b) = (Pick(x), Pick(y));
                var want = new Interpreter(module, new byte[64]).Call(name, [a], [b])[0][0];
                var got = (long)(byte)native.Call(name, (long)a, (long)b);
                Assert.Equal((long)want, got, $"{what}, x {a} and y {b}, natively");
                cases++;
            }
        }
        return cases;
    }

    /// <summary>
    /// Builds <c>u32x4</c> vectors from lanes of one or two others, which selection matches as a shuffle, an alignment and a pair of halves
    /// (<see cref="PackedOp.Shuffle"/>, <see cref="PackedOp.Align"/>, <see cref="PackedOp.Halves"/>), and runs each through the interpreter
    /// and native code.
    /// </summary>
    static unsafe void Shuffled(Random rng) {
        (string Name, (char Of, int Lane)[] Lanes)[] built = [
            ("shuffle", [('a', 3), ('a', 0), ('a', 2), ('a', 1)]),
            ("align", [('a', 1), ('a', 2), ('a', 3), ('b', 0)]),
            ("halves", [('a', 1), ('a', 0), ('b', 3), ('b', 2)]),
        ];
        var text = new System.Text.StringBuilder("module shuffled\n");
        foreach (var (name, lanes) in built) {
            text.Append($"fn @{name}(%self: ptr) -> () effect node {{\n  %a = load u32x4, %self + 0\n  %b = load u32x4, %self + 16\n");
            for (var k = 0; k < 4; k++) text.Append($"  %p{k} = extract %{lanes[k].Of}, {lanes[k].Lane}\n");
            text.Append("  %r = vec u32x4, %p0, %p1, %p2, %p3\n  store %r, %self + 32\n  return\n}\n");
        }
        var module = Parser.Parse(text.ToString());
        Verifier.Verify(module);
        using var native = Native.Load(module, [.. built.Select(b => b.Name)]);
        foreach (var (name, _) in built) {
            for (var i = 0; i < 4; i++) {
                var memory = new byte[64];
                rng.NextBytes(memory.AsSpan(0, 32));
                var machine = (byte[])memory.Clone();
                new Interpreter(module, memory).Call(name, [0]);
                fixed (byte* m = machine) {
                    native.Call(name, (nint)m);
                }
                Assert.True(memory.AsSpan(32, 16).SequenceEqual(machine.AsSpan(32, 16)), $"@{name} of {Convert.ToHexString(memory, 0, 32)}: the interpreter gives {Convert.ToHexString(memory, 32, 16)}, native code {Convert.ToHexString(machine, 32, 16)}");
            }
        }
    }

    /// Checks that values past the last enum member throw in the verifier, interpreter, range pass, and emitter.
    static void Unnamed() {
        var arith = (Arith)Enum.GetValues<Arith>().Length;
        var unary = (UnaryOp)Enum.GetValues<UnaryOp>().Length;
        var cmp = (Cmp)Enum.GetValues<Cmp>().Length;
        var mode = (Mode)Enum.GetValues<Mode>().Length;
        var convert = (ConvertOp)Enum.GetValues<ConvertOp>().Length;
        var code = (Code)Enum.GetValues<Code>().Length;
        var module = Parser.Parse("""
            module unnamed
            fn @two(%x0: i64, %y0: i64) -> (i64) effect node {
              %x = prove %x0, 0, 10
              %y = prove %y0, 1, 10
              %r = add %x, %y
              return %r
            }
            fn @one(%x: i64) -> (i64) effect node {
              %r = neg %x
              return %r
            }
            fn @compare(%x0: i64, %y0: i64) -> (bool) effect node {
              %x = prove %x0, 0, 10
              %y = prove %y0, 20, 30
              %r = lt %x, %y
              return %r
            }
            fn @branch(%x: i64, %y: i64) -> (bool) effect node {
              %c = lt %x, %y
              %r = if %c -> (bool) {
                %d = le %x, %y
                yield %d
              } else {
                %e = ge %x, %y
                yield %e
              }
              return %r
            }
            fn @moded(%x0: i8, %y0: i8) -> (i8) effect node {
              %x = prove %x0, 100, 120
              %y = prove %y0, 100, 120
              %r = add.wrap %x, %y
              return %r
            }
            fn @convert(%x: i64) -> (i32) effect node {
              %r = narrow i32, %x
              return %r
            }

            """);
        Verifier.Verify(module);
        Instr Renamed(Instr i) => i switch {
            Binary b => b with { Op = b.Mode == Mode.Wrap ? b.Op : arith, Mode = b.Mode == Mode.Wrap ? mode : b.Mode },
            Unary u => u with { Op = unary },
            Compare c => c with { Op = cmp },
            Conversion c => c with { Op = convert },
            _ => i,
        };
        Function Planted(Function f) => f with { Body = Within(f.Body) };
        Region Within(Region r) => r with { Body = r.Body.Select(i => Renamed(i is If f ? f with { Then = Within(f.Then), Else = f.Else is { } e ? Within(e) : null } : i)).ToArray() };
        Function Named(string name) => module.Functions.Single(f => f.Name == name);
        var planted = module with { Functions = module.Functions.Select(Planted).ToArray() };
        Function Plant(string name) => planted.Functions.Single(f => f.Name == name);
        var x = new Value("x", PType.Of(Kind.I64));
        var y = new Value("y", PType.Of(Kind.I64));
        var real = new Value("x", PType.Of(Kind.Float32));
        var took = new List<string>();
        void Refused(string stage, Enum member, Action run) {
            try {
                run();
            } catch (LawFailure) {
                throw;
            } catch (Exception) {
                return;
            }
            took.Add($"{stage} took {member.GetType().Name} {Convert.ToInt32(member)}");
        }
        Module Alone(string name) => planted with { Functions = new[] { Plant(name) } };

        Refused("the verifier", arith, () => Verifier.Verify(Alone("two")));
        Refused("the verifier", unary, () => Verifier.Verify(Alone("one")));
        Refused("the verifier", cmp, () => Verifier.Verify(Alone("compare")));
        Refused("the verifier", mode, () => Verifier.Verify(Alone("moded")));
        Refused("the verifier", convert, () => Verifier.Verify(Alone("convert")));
        Refused("the interpreter", arith, () => Interpreter.Evaluate(new Binary(new("r", x.Type), arith, Mode.Proved, x, y), _ => [5]));
        Refused("the interpreter", unary, () => Interpreter.Evaluate(new Unary(new("r", x.Type), unary, x), _ => [5]));
        Refused("the interpreter", cmp, () => Interpreter.Evaluate(new Compare(new("r", PType.Bool), cmp, x, y), _ => [5]));
        Refused("the interpreter on float32", cmp, () => Interpreter.Evaluate(new Compare(new("r", PType.Bool), cmp, real, real), _ => [0x3F800000]));
        Refused("the interpreter's single lane", cmp, () => new Interpreter(Alone("compare"), new byte[64]).Call("compare", [5], [25]));
        Refused("the interpreter", mode, () => Interpreter.Evaluate(new Binary(new("r", x.Type), Arith.Add, mode, x, y), _ => [5]));
        Refused("the interpreter", convert, () => Interpreter.Evaluate(new Conversion(new("r", PType.Of(Kind.I32)), convert, x), _ => [5]));
        Refused("the range pass", arith, () => Range.Arith(arith, new(0, 10), new(1, 10)));
        Refused("the range pass", arith, () => Values.Run(planted, Plant("two")));
        Refused("the range pass", cmp, () => Values.Run(planted, Plant("compare")));
        Refused("the range pass's branch facts", cmp, () => Values.Run(planted, Plant("branch")));
        Refused("the range pass", mode, () => Values.Run(planted, Plant("moded")));

        // Select the named operations, then rename them in the machine function the emitter takes.
        MachineFunction Selected(Function f, Func<Operation, bool> which, Func<Operation, Operation> rename) {
            var m = Selector.Select(module, f, false, Native.Platform);
            var at = m.Operations.FindIndex(o => which(o));
            Assert.True(at >= 0, $"@{f.Name} selects no operation to rename");
            m.Operations[at] = rename(m.Operations[at]);
            return m;
        }
        static bool Arithmetic(Operation o) => o.Code is Code.Arith or Code.Unary;
        Refused("the emitter", arith, () => Emitter.Emit(Selected(Named("two"), Arithmetic, o => o.With(o.Uses, arith: arith))));
        Refused("the emitter", unary, () => Emitter.Emit(Selected(Named("one"), Arithmetic, o => new Operation(o.Code, o.Defines, o.Uses) { Kind = o.Kind, UnaryOp = unary })));
        Refused("the emitter", code, () => Emitter.Emit(Selected(Named("two"), Arithmetic, o => new Operation(code, o.Defines, o.Uses) { Kind = o.Kind })));
        Refused("the emitter", cmp, () => Emitter.Emit(Selected(Named("branch"), o => o.Code is Code.Compare or Code.JumpUnless or Code.Select, o => o.With(o.Uses, cmp: cmp))));
        Refused("the emitter", mode, () => Emitter.Emit(Selected(Named("moded"), o => o.Code == Code.Arith,
            o => new Operation(o.Code, o.Defines, o.Uses) { Kind = o.Kind, Arith = o.Arith, Mode = mode })));
        Refused("the emitter", convert, () => Emitter.Emit(Selected(Named("convert"), o => o.Code == Code.Convert,
            o => new Operation(o.Code, o.Defines, o.Uses) { Kind = o.Kind, From = o.From, ConvertOp = convert })));
        Assert.True(took.Count == 0, $"a value that names no member was taken as an operation instead of refused: {string.Join("; ", took)}");
    }
}
