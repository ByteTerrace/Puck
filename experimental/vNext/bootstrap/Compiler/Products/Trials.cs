using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Generates boundary and randomized test inputs for <c>every</c> property tests (<c>spec/lang.md</c>, "Documentation").</summary>
static class Edges {
    /// <summary>Seeded cases per test with inputs. For one scalar, add these only if known values do not exhaust the domain.</summary>
    const int Cases = 400;
    /// <summary>Exclusive upper bound on generated view lengths, in elements.</summary>
    const int Longest = 40;

    /// <summary>Input slot descriptor for one scalar or view element type, with domain bounds and boundary constants.</summary>
    public sealed record Part(PType Type, Range Domain, bool Many, IReadOnlyList<BigInteger> Known) {
        /// <summary>Gets whether known values suffice, including sparse enums whose unnamed numbers are invalid.</summary>
        public bool Whole => Closed || Known.Count == Domain.High - Domain.Low + 1;
        /// <summary>Gets whether sampling is restricted strictly to <see cref="Known"/> (such as enum variants).</summary>
        public bool Closed { get; init; }
    }

    public static bool Makes(Ty t) => t switch {
        Ty.Plain { Type: var p } => p.IsInt || p.IsFixed || p.Kind is Kind.Bool or Kind.Snorm16,
        Ty.Enum e => !e.Holds,
        Ty.Record { InPlace: false } r => r.Members.All(m => Makes(m.Type)),
        Ty.Maybe m => m.Of is not Ty.View && Makes(m.Of),
        Ty.View { Writes: false, Count: null, Element: Ty.Plain { Type: { IsVector: false } e } } => e.IsInt || e.IsFixed,
        _ => false,
    };

    static BigInteger One(PType t) => t.IsFixed ? Fixed.Scale(t.Kind) : 1;

    /// <summary>Returns all values for domains of at most 400 values, otherwise candidates near both ends, zero, ±1 step, ±1 unit, 2, 3, a half and a quarter.</summary>
    static IEnumerable<BigInteger> Of(PType t, Range domain) {
        var (low, high, one) = (domain.Low, domain.High, One(t));
        return high - low < Cases ? Enumerable.Range(0, (int)(high - low) + 1).Select(n => low + n)
            : [0, 1, -1, one, -one, 2 * one, 3 * one, one / 2, one / 4, low, low + 1, high, high - 1];
    }

    /// <summary>Flattens parameter types into scalar and view <see cref="Part"/> descriptors enriched with constants from the code.</summary>
    public static List<Part> Parts(IEnumerable<Ty> types, IReadOnlyList<BigInteger> numbers) {
        var parts = new List<Part>();
        void Add(Ty t, IEnumerable<BigInteger> names) {
            switch (t) {
                case Ty.Record r: foreach (var m in r.Members) Add(m.Type, []); break;
                case Ty.Maybe m: Add(m.Of, []); Add(Ty.Bool, []); break;
                case Ty.Enum { Set: false } e: parts.Add(new(e.Whole, e.Numbers, false, e.Values.Select(v => v.Number).ToArray()) { Closed = true }); break;
                case Ty.Enum e: Add(e.Number, e.Values.Select(v => v.Number)); break;
                case Ty.View v: parts.Add(new(v.Element.Pir!, v.Element.Domain, true, Within(v.Element.Domain, numbers.SelectMany(n => new[] { n - 1, n, n + 1 })))); break;
                default:
                    var lane = t.Pir!.Element;
                    var known = Within(t.Domain, names.Concat(Of(lane, t.Domain)).Concat(numbers.SelectMany(n => new[] { n, n - 1, n + 1 })));
                    parts.AddRange(Enumerable.Repeat(new Part(lane, t.Domain, false, known), t.Pir.Lanes));
                    break;
            }
        }
        foreach (var t in types) Add(t, []);
        return parts;
    }

    static List<BigInteger> Within(Range domain, IEnumerable<BigInteger> all) => [.. all.Where(n => n >= domain.Low && n <= domain.High).Distinct()];

    public static int Count(List<Part> parts) => parts is [{ Many: false } only] ? only.Known.Count + (only.Whole ? 0 : Cases) : Cases;

    /// <summary>Generates case <paramref name="nth"/> deterministically. A lone scalar starts with known values. Other draws may cluster within one step of earlier values.</summary>
    public static BigInteger[][] Input(List<Part> parts, int nth) {
        if (parts is [{ Many: false } only] && nth < only.Known.Count) {
            return [[only.Known[nth]]];
        }
        var random = Pcg32.Seed((ulong)nth, 1);
        int Next(int below) => (int)(random.Next() % (uint)below);
        var near = new List<BigInteger>();
        return [.. parts.Select(p => p.Many ? Elements(p) : [Number(p)])];

        BigInteger Number(Part p) {
            if (p.Closed) {
                return p.Known[Next(p.Known.Count)];
            }
            var one = One(p.Type);
            var n = Next(6) switch {
                0 => p.Known[Next(p.Known.Count)],
                1 when near.Count > 0 => near[Next(near.Count)] + Next(3) - 1,
                2 or 3 => (Next(9) - 4) * one,
                4 => (Next(512) - 256) * one / 64,
                _ => ((((BigInteger)random.Next() << 32 | random.Next()) << 32 | random.Next()) << 32 | random.Next()) * (Next(2) == 0 ? 1 : -1) >> (128 - p.Type.Width + Next(p.Type.Width)),
            };
            // Wrap out-of-range random draws back into the declared domain.
            var (low, size) = (p.Domain.Low, p.Domain.High - p.Domain.Low + 1);
            n = n >= low && n <= p.Domain.High ? n : low + ((n - low) % size + size) % size;
            near.Add(n);
            return n;
        }

        // Choose zero or a known length below Longest. With probability 1/2, restrict draws to at most three adjacent gaps in the sorted values.
        BigInteger[] Elements(Part p) {
            var lengths = p.Known.Where(n => n >= 0 && n < Longest).Append(0).Order().ToList();
            var length = (int)lengths[Next(lengths.Count)];
            var known = p.Known.Order().ToList();
            if (known.Count == 0) known = [p.Domain.Low, p.Domain.High];
            var plain = Next(2) == 0;
            var from = Next(known.Count);
            var to = plain ? Math.Min(known.Count - 1, from + 1 + Next(3)) : Next(known.Count);
            var (low, high) = (BigInteger.Min(known[from], known[to]), BigInteger.Max(known[from], known[to]));
            return [.. Enumerable.Range(0, length).Select(_ => !plain && Next(8) == 0 ? known[Next(known.Count)] : low + ((BigInteger)random.Next() << 32 | random.Next()) % (high - low + 1))];
        }
    }

    /// <summary>Shrinks a failing input toward zero, unit values, known constants, and shorter views while preserving failure.</summary>
    public static BigInteger[][] Smaller(List<Part> parts, BigInteger[][] now, Func<BigInteger[][], bool> fails) {
        bool Less(int at, BigInteger[] with) {
            BigInteger[][] next = [.. now[..at], with, .. now[(at + 1)..]];
            if (!fails(next)) return false;
            now = next;
            return true;
        }
        for (var again = true; again;) {
            again = false;
            for (var k = 0; k < parts.Count; k++) {
                if (parts[k].Many) {
                    again |= Enumerable.Range(0, now[k].Length).Any(cut => Less(k, [.. now[k][..cut], .. now[k][(cut + 1)..]]));
                    continue;
                }
                var (n, one, range) = (now[k][0], One(parts[k].Type), parts[k].Domain);
                again |= new[] { 0, one, -one, n / one * one, n / 2 }.Concat(parts[k].Known.OrderBy(BigInteger.Abs)).Any(m => BigInteger.Abs(m) < BigInteger.Abs(n) && m >= range.Low && m <= range.High && (!parts[k].Closed || parts[k].Known.Contains(m)) && Less(k, [m]));
            }
        }
        return now;
    }

    /// <summary>Formats inputs for diagnostics. Byte views may contain display-only <c>\xNN</c> escapes.</summary>
    public static string Said(IEnumerable<Variable> of, BigInteger[][] input, Kind? chosen = null) {
        var at = 0;
        string One(PType t) => Literals.Print(t, Literals.Bits(t, input[at++][0]));
        string Value(Ty t) => t switch {
            Ty.Record r => $"{r}({string.Join(", ", r.Members.Select(m => $"{m.Name} = {Value(m.Type)}"))})",
            Ty.Maybe m when Value(m.Of) is var value => input[at++][0].IsZero ? "none" : value,
            Ty.Enum e => e.Spelled(input[at++][0]),
            Ty.View { Element.Pir.Kind: Kind.U8 } => $"\"{string.Concat(input[at++].Select(b => b >= 32 && b < 127 && b != '"' && b != '\\' ? $"{(char)(int)b}" : $"\\x{(int)b:X2}"))}\"",
            Ty.View v when input[at++] is var all => $"[{string.Join(", ", all.Select(n => Literals.Print(v.Element.Pir!, Literals.Bits(v.Element.Pir!, n))))}]",
            _ when t.Pir is { IsVector: true } v => $"({string.Join(", ", Enumerable.Range(0, v.Lanes).Select(_ => One(v.Element)))})",
            _ => One(t.Pir!),
        };
        return string.Join(", ", of.Select(v => $"{v.Name} = {(v.Type.Scalar is { } t && t.Kind == chosen ? $"{t}({Value(v.Type)})" : Value(v.Type))}"));
    }
}

/// <summary>Runs examples and <c>every</c> tests in the interpreter, caching by body and parameter types. Parallel trials shrink the lowest failing case index.</summary>
public sealed class Trials {
    /// <summary>Failure with input, 1-based line relative to the test declaration (0 if unknown), optional fault and a copy of interpreter memory.</summary>
    sealed record Found(BigInteger[][] Input, int Line, string? Stops, byte[] Report);

    readonly Dictionary<Digest, Found?> known = [];
    /// <summary>Last tested example module, lowered PIR, dependency digest, and root keys per module name.</summary>
    readonly Dictionary<string, (ModuleSymbol Examples, Module Pir, Digest Below, (string Name, Digest Code)[] Roots)> modules = new(StringComparer.Ordinal);

    /// <summary>Gets the number of uncached examples and properties executed in the last run.</summary>
    public int Tried { get; private set; }

    /// <summary>Executes uncached examples and <c>every</c> properties in <paramref name="c"/> and returns failing diagnostics sorted by location.</summary>
    public IReadOnlyList<Diagnostic> Try(Compiled c) {
        static Digest Hash(string text) => Digest.Of(System.Text.Encoding.UTF8.GetBytes(text));
        // Test standard-library examples only when checking std directly, not for importing worlds.
        var ours = c.Modules.Values.All(m => m.Source!.Standard);
        var all = c.Modules.Values.Where(m => m.Examples is not null && (ours || !m.Source!.Standard)).ToList();
        if (all.Count == 0) {
            Tried = 0;
            return [];
        }
        var linked = all.AsParallel().Select(m => {
            Digest? Body(External e) => c.Modules.TryGetValue(e.Library, out var p) && p.Bodies.TryGetValue(e.Symbol, out var body) ? body : null;
            var stands = modules.TryGetValue(m.Name, out var had) && ReferenceEquals(had.Examples, m.Examples);
            var pir = stands ? had.Pir : Lowering.Lower(m.Examples!);
            var below = Hash(string.Join('\n', pir.Externals.Select(Body)));
            if (stands && had.Below == below) return (Module: m, Pir: pir, Below: below, Roots: []);
            var bodies = Bodies.Of(pir, Body);
            // Hash parameter types alongside the body because declared ranges affect generated inputs.
            var roots = m.Examples!.Functions.Where(f => f.Name.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal) || f.Name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal));
            return (Module: m, Pir: pir, Below: below, Roots: roots.Select(f => (Function: f, Pir: pir, Key: Hash($"{bodies[f.Name]} {ModuleInterface.HashOf(f.Parameters.Select(p => p.Type))}"))).ToArray());
        }).ToList();
        var found = linked.SelectMany(l => l.Roots).DistinctBy(r => r.Key).Where(r => !known.ContainsKey(r.Key)).AsParallel().Select(r => {
            var code = c.Linked(r.Pir, [r.Function.Name]);
            return (r.Key, Found: Look(code, r.Function, Parts(code, r.Function)));
        }).ToList();
        foreach (var (key, how) in found) known.Add(key, how);
        Tried = found.Count;
        foreach (var l in linked.Where(l => l.Roots.Length > 0)) modules[l.Module.Name] = (l.Module.Examples!, l.Pir, l.Below, [.. l.Roots.Select(r => (r.Function.Name, r.Key))]);
        // Persist passing example results so unchanged modules skip re-execution.
        foreach (var l in linked.Where(l => l.Roots.Length > 0 && l.Roots.All(r => known[r.Key] is null))) l.Module.Held?.Invoke();
        var wrong = new Diagnostics();
        // A module whose only blocks are `usual` has nothing to try.
        foreach (var m in all.Where(m => modules.ContainsKey(m.Name))) {
            foreach (var (name, code) in modules[m.Name].Roots) {
                if (known[code] is { } how) Tell(wrong, m.Examples!.Functions.First(f => f.Name == name), how);
            }
        }
        return [.. wrong.All.OrderBy(d => d.Source.Path, StringComparer.Ordinal).ThenBy(d => d.Span.Start)];
    }

    static List<Edges.Part> Parts(Module code, FunctionSymbol f) {
        var numbers = code.Functions.SelectMany(g => Rewrite.All(g.Body)).OfType<Const>().Where(k => k.Result.Type is { IsFloat: false, Kind: not (Kind.Bool or Kind.Ptr) })
            .SelectMany(k => k.Lanes.Select(l => Literals.Value(k.Result.Type.Element, l))).Distinct().Order().ToList();
        return Edges.Parts(f.Parameters.SkipLast(1).Select(p => p.Type), numbers);
    }

    static Found? Look(Module code, FunctionSymbol f, List<Edges.Part> parts) {
        if (parts.Count == 0) {
            return new Runner(code, f, parts).Fails([]);
        }
        var found = Parallel.For(0, Edges.Count(parts), () => new Runner(code, f, parts), (n, state, runner) => {
            if (runner.Fails(Edges.Input(parts, n)) is not null) state.Break();
            return runner;
        }, _ => { });
        if (found.LowestBreakIteration is not { } first) return null;
        var one = new Runner(code, f, parts);
        return one.Fails(Edges.Smaller(parts, Edges.Input(parts, (int)first), input => one.Fails(input) is not null));
    }

    static void Tell(Diagnostics wrong, FunctionSymbol f, Found found) {
        var (source, begins) = (f.Syntax.Tree.Source, f.Syntax.Tree.Source.Position(f.Syntax.Span.Start).Line);
        // Place loop body statements before the loop header when both share a source line.
        static IEnumerable<Syntax> Lines(Syntax s) => s.Kind == SyntaxKind.For ? [.. s.Nodes[^1].Nodes.SelectMany(Lines), s] : [s];
        var lines = f.Syntax.Child(SyntaxKind.Block)!.Value.Nodes.SelectMany(Lines).ToList();
        var at = lines.Where(s => source.Position(s.Span.Start).Line - begins + 1 == found.Line).Select(s => s.Span).FirstOrDefault(f.Syntax.Span);
        static bool Holds(Span outer, Span inner) => outer.Start <= inner.Start && inner.End <= outer.End;
        UInt128 Bits(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt128LittleEndian(found.Report.AsSpan(offset));
        string Value(PType t, int offset) => t.IsVector ? $"({string.Join(", ", Enumerable.Range(0, t.Lanes).Select(k => Value(t.Element, offset + k * t.Width / 8)))})"
            : Literals.Print(t, Bits(offset) & (UInt128.MaxValue >> (128 - t.Width)));
        // Show preceding captured bindings and counters only while their enclosing loops still contain the failure.
        var lets = f.Lets.Select((v, k) => (v, k)).Where(l => l.v.Span.Start < at.Start && lines.All(x => x.Kind != SyntaxKind.For || !Holds(x.Span, l.v.Span) || Holds(x.Span, at))).Select(l => $"{l.v.Name} is {Value(l.v.Type.Held!, ExampleReport.Lets + ExampleReport.Let * l.k)}").ToList();
        if (found.Report[ExampleReport.Type] is not (0 or (byte)Kind.Bool)) {
            var type = PType.Of((Kind)found.Report[ExampleReport.Type]);
            lets.Add($"{Value(type, ExampleReport.Left)} is not {Value(type, ExampleReport.Right)}");
        }
        var why = found.Stops is { } stops ? $"Execution stopped: {stops}." : lets.Count > 0 ? $"Observed {string.Join(", ", lets)}." : "";
        // Clarify that `stack(State)` runs `begin` automatically when a `begin` block is declared.
        if (f.Syntax.Text.Contains("stack(State)", StringComparison.Ordinal) && f.Syntax.Tree.Root.Nodes.Any(m => m.Nodes.Any(n => n.Kind == SyntaxKind.Begin)))
            why = $"{why} `stack(State)` has run `begin`.".TrimStart();
        var input = Edges.Said(f.Parameters.SkipLast(1), found.Input, f.Chosen?.Kind);
        var chose = f.Chosen is { } chosen ? $" (with {string.Join(" and ", new[] { (chosen.Name, chosen.Kind.Name), (chosen.Span, $"{chosen.Lanes}") }.Where(p => p.Item1.Length > 0).Select(p => $"`{p.Item1} = {p.Item2}`"))})" : "";
        wrong.Add("X004", source, at, input == ""
            ? new("Example failed") { Note = why.Length > 0 ? why : null }
            : new($"`every` test failed{chose}") { Note = $"Failing input: `{input}`. {why}", Help = "Add an `example` after `every` with these inputs, spelling any `\\xNN` escapes as byte values." });
    }

    /// <summary>Per-thread interpreter runner for a single example or property function.</summary>
    sealed class Runner {
        const int Base = 4096, Room = 1024, Most = 10_000_000;
        readonly FunctionSymbol f;
        readonly List<Edges.Part> parts;
        readonly Interpreter interpreter;

        public Runner(Module code, FunctionSymbol f, List<Edges.Part> parts) {
            (this.f, this.parts) = (f, parts);
            interpreter = new Interpreter(code, new byte[ExampleReport.Size + Room * parts.Count(p => p.Many)]) { MemoryBase = Base };
        }

        /// <summary>Clears memory, allows ten million interpreter steps and returns failure details or null on success.</summary>
        public Found? Fails(BigInteger[][] input) {
            Array.Clear(interpreter.Memory);
            var (args, at) = (new List<BigInteger[]>(), ExampleReport.Size);
            for (var k = 0; k < parts.Count; k++) {
                if (!parts[k].Many) {
                    args.Add(input[k]);
                    continue;
                }
                var size = parts[k].Type.Width / 8;
                for (var n = 0; n < input[k].Length; n++) {
                    var bits = Literals.Bits(parts[k].Type, input[k][n]);
                    for (var b = 0; b < size; b++) interpreter.Memory[at + n * size + b] = (byte)(bits >> (8 * b));
                }
                args.AddRange([[Base + at], [input[k].Length]]);
                at += Room;
            }
            string? stops = null;
            var line = 0;
            interpreter.Steps = Most;
            try {
                line = (int)interpreter.Call(f.Name, [.. Lanes(args), [Base]])[0][0];
            } catch (Exception e) when (e is Refusal or InvalidOperationException or ArithmeticException or ArgumentException or IndexOutOfRangeException) {
                stops = e.Message;
                line = BitConverter.ToInt32(interpreter.Memory, ExampleReport.Line);
            }
            return line == 0 && stops is null ? null : new Found(input, line, stops, (byte[])interpreter.Memory.Clone());
        }

        /// <summary>Reassembles vector lanes from flattened scalar entries.</summary>
        IEnumerable<BigInteger[]> Lanes(List<BigInteger[]> each) {
            var at = 0;
            foreach (var leaf in f.Parameters.SkipLast(1).SelectMany(p => p.Type.Leaves)) {
                yield return leaf.IsVector ? [.. each[at..(at += leaf.Lanes)].Select(l => l[0])] : each[at++];
            }
        }
    }
}
