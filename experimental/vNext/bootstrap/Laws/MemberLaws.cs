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
/// Every member of <see cref="Arith"/>, <see cref="UnaryOp"/> and <see cref="Code"/> runs through the interpreter, the range pass and the
/// emitter, so that an operation cannot land wired into some of them only; and a value of those enums that names no member is refused by
/// each with a thrown error, never computed as some other operation.
/// </summary>
/// <remarks>
/// Each operation is accepted on some type and, on every type the verifier accepts, the interpreter and native code agree (the forms of
/// <c>x86/forms</c> that start with its word). Each two-operand operation also runs over proved operand ranges, so that the range pass
/// (<see cref="Values"/> and <see cref="Range.Arith"/>) meets it: the range holds what the interpreter computes and native code agrees.
/// Each machine code is emitted at least once while the node, the stub, the worlds and those forms compile. A switch over these enums
/// names every member, so the build refuses one that a new member misses (CS8509); this law covers the switch statements and the paths
/// behind them.
/// </remarks>
static class MemberLaws {
    public static void Members() => Run(7);

    public static void Run(int seed) {
        var codes = new ConcurrentDictionary<Code, int>();
        Emitter.Watch.Value = e => {
            foreach (var o in e.Function.Operations) codes.AddOrUpdate(o.Code, 1, (_, n) => n + 1);
        };
        var (forms, cases) = (0, 0);
        try {
            foreach (var op in Enum.GetValues<Arith>().Cast<Enum>().Concat(Enum.GetValues<UnaryOp>().Cast<Enum>())) {
                var word = op.ToString().ToLowerInvariant();
                int some, ran;
                try {
                    (some, _, ran) = X64Forms.Ran(seed, 1, w => w == word);
                } catch (Exception e) when (e is not LawFailure) {
                    var at = new System.Diagnostics.StackTrace(e).GetFrame(0)?.GetMethod();
                    throw new LawFailure($"`{word}` ({op.GetType().Name}.{op}): {at?.DeclaringType?.Name}.{at?.Name} threw {e.GetType().Name}: {e.Message}");
                }
                Assert.True(some > 0, $"`{word}` ({op.GetType().Name}.{op}): no form of it parses and verifies, so nothing runs it");
                Assert.True(ran > 0, $"`{word}` ({op.GetType().Name}.{op}): {some} forms are accepted but no case ran through the interpreter and native code");
                (forms, cases) = (forms + some, cases + ran);
            }
            // The other forms (comparisons, conversions, wide products, checksums) give the emitter their machine codes.
            var words = Enum.GetValues<Arith>().Cast<Enum>().Concat(Enum.GetValues<UnaryOp>().Cast<Enum>()).Select(op => op.ToString().ToLowerInvariant()).ToHashSet();
            X64Forms.Ran(seed, 1, w => !words.Contains(w));
            var rng = new Random(seed);
            foreach (var op in Enum.GetValues<Arith>()) {
                Ranged(op, rng);
            }
            foreach (var sources in new[] {
                MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu"),
                MappedModules.Sources([.. Directory.GetFiles(Path.Combine(Paths.Root, "src", "stub"), "*.puck"), $"src/stub/{(OperatingSystem.IsWindows() ? "win" : "linux")}", "src/stub/test-root", "src/std"]),
                MappedModules.Sources("worlds", "src/std"),
            }) {
                var c = new Session().Compile(sources, true);
                Assert.True(c.All.Count == 0, string.Join('\n', c.All.Take(5)));
            }
            // pdep and pext belong to the upper end: the low end lowers every deposit and extract to plain operations (Lower/Deposits.cs).
            foreach (var op in new[] { "bits.deposit", "bits.extract" }) {
                var upper = Parser.Parse($"module upper\nfn @g(%x: u64, %m: u64) -> (u64) effect node {{\n  %r = {op} %x, %m\n  return %r\n}}\n");
                Linker.Compile(upper, ["g"], false, tier: Tier.Upper);
            }
        } finally {
            Emitter.Watch.Value = null;
        }
        var missing = Enum.GetValues<Code>().Where(c => !codes.ContainsKey(c)).ToList();
        Assert.True(missing.Count == 0, $"the emitter never emitted {string.Join(", ", missing)}, so nothing shows it is wired");
        Unnamed();
        Console.WriteLine($"x86/members: {Enum.GetValues<Arith>().Length} arithmetic and {Enum.GetValues<UnaryOp>().Length} unary operations in {forms} forms and {cases} cases,"
            + $" each over proved ranges; {Enum.GetValues<Code>().Length} machine codes emitted; a member with no name is refused at each stage (seed {seed})");
    }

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
              %r = {op.ToString().ToLowerInvariant()} %x, %y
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
            Assert.True(Range.Exactly(want).Within(bound), $"{op} of {a} and {b} gives {want}, outside the range pass's {bound.Low}..={bound.High}");
            var got = native.Call("f", (long)(ulong)(a & ulong.MaxValue), (long)(ulong)(b & ulong.MaxValue));
            Assert.Equal((long)(ulong)(want & ulong.MaxValue), got, $"{op} of {a} and {b} natively");
        }
    }

    /// <summary>A value past the last member of each enum is refused by the verifier, the interpreter, the range pass and the emitter.</summary>
    static void Unnamed() {
        var arith = (Arith)Enum.GetValues<Arith>().Length;
        var unary = (UnaryOp)Enum.GetValues<UnaryOp>().Length;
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

            """);
        Verifier.Verify(module);
        Instr Renamed(Instr i) => i switch { Binary b => b with { Op = arith }, Unary u => u with { Op = unary }, _ => i };
        var planted = module with { Functions = module.Functions.Select(f => f with { Body = f.Body with { Body = f.Body.Body.Select(Renamed).ToArray() } }).ToArray() };
        var (two, one) = (planted.Functions[0], planted.Functions[1]);
        var x = new Value("x", PType.Of(Kind.I64));
        var y = new Value("y", PType.Of(Kind.I64));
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

        Refused("the verifier", arith, () => Verifier.Verify(planted with { Functions = new[] { two } }));
        Refused("the verifier", unary, () => Verifier.Verify(planted with { Functions = new[] { one } }));
        Refused("the interpreter", arith, () => Interpreter.Evaluate(new Binary(new("r", x.Type), arith, Mode.Proved, x, y), _ => [5]));
        Refused("the interpreter", unary, () => Interpreter.Evaluate(new Unary(new("r", x.Type), unary, x), _ => [5]));
        Refused("the range pass", arith, () => Range.Arith(arith, new(0, 10), new(1, 10)));
        Refused("the range pass", arith, () => Values.Run(planted, two));

        // Select the named operations, then rename them in the machine function the emitter takes.
        MachineFunction Selected(Function f, Func<Operation, Operation> rename) {
            var m = Selector.Select(module, f, false, Native.Platform);
            var at = m.Operations.FindIndex(o => o.Code is Code.Arith or Code.Unary);
            Assert.True(at >= 0, $"@{f.Name} selects no arithmetic to rename");
            m.Operations[at] = rename(m.Operations[at]);
            return m;
        }
        Refused("the emitter", arith, () => Emitter.Emit(Selected(module.Functions[0], o => o.With(o.Uses, arith: arith))));
        Refused("the emitter", unary, () => Emitter.Emit(Selected(module.Functions[1], o => new Operation(o.Code, o.Defines, o.Uses) { Kind = o.Kind, UnaryOp = unary })));
        Refused("the emitter", code, () => Emitter.Emit(Selected(module.Functions[0], o => new Operation(code, o.Defines, o.Uses) { Kind = o.Kind })));
        Assert.True(took.Count == 0, $"a value that names no member was taken as an operation instead of refused: {string.Join("; ", took)}");
    }
}
