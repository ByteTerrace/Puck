using System.Numerics;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Prices the <c>usual</c> blocks of a module (spec/lang.md, "Documentation"; spec/budget.md §2). Each block draws its cases from a seeded stream, runs them in
/// the interpreter and prices the copy of its call that a caller gets, with each jump's share and each loop's turns from those runs.
/// </summary>
public static class Usuals {
    /// <summary>Cases that a block's price stands on.</summary>
    public const int Cases = 1000;
    /// <summary>A block that has to draw more than this many times its cases is refused: it rejects most of its draws.</summary>
    const int Draws = 2;

    /// <summary>A block's price in picoseconds, what its cases did, and why it is refused, if it is.</summary>
    /// <param name="Jumps">The share of cases in which each question of the copy held, in the order of the code, the compiler's own checks left out.</param>
    /// <param name="None">The share of calls that gave <c>none</c>, or null if the function cannot.</param>
    /// <param name="Turns">The turns that each loop of the copy took on average.</param>
    public sealed record Priced(string Function, string? Name, ulong Usual, ulong Longest, double Redraws, double? None, IReadOnlyList<double> Jumps, IReadOnlyList<double> Turns,
        FunctionSymbol Block, string? Refused = null) {
        /// <summary>What the cases did, for the board.</summary>
        public string Shares {
            get {
                var said = new List<string>();
                if (Jumps.Count > 0) said.Add("jumps " + string.Join(" ", Jumps.Select(j => j.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))));
                if (None is { } none) said.Add($"none {none.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
                if (Turns.Count > 0) said.Add("turns " + string.Join(" ", Turns.Select(t => t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
                if (Redraws > 0) said.Add($"redraws {Redraws.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
                return string.Join(", ", said);
            }
        }
    }

    /// <summary>True for the function of a <c>usual</c> block that draws a case (not its copy).</summary>
    public static bool IsBlock(string name) => name.Contains(FunctionSymbol.Usual, StringComparison.Ordinal) && !name.EndsWith(FunctionSymbol.Copy, StringComparison.Ordinal);

    /// <summary>The function a block stands beside, and the block's name.</summary>
    public static (string Function, string? Name) Beside(string block) {
        var at = block.IndexOf(FunctionSymbol.Usual, StringComparison.Ordinal);
        var rest = block[(at + FunctionSymbol.Usual.Length)..];
        return (block[..at], rest.StartsWith('.') ? rest[1..] : null);
    }

    /// <summary>Prices every <c>usual</c> block of <paramref name="module"/>, each alone.</summary>
    public static List<Priced> Price(IReadOnlyDictionary<string, ModuleProduct> modules, ModuleProduct module) {
        if (module.Examples is not { } examples || !examples.Functions.Any(f => IsBlock(f.Name))) return [];
        var pir = Lowering.Lower(examples);
        Module Linked(string root) => Bodies.Linked(pir, [root], n => modules.GetValueOrDefault(n)?.Pir);
        var all = examples.Functions.Where(f => IsBlock(f.Name)).Select(f => One(f, Linked(f.Name), Inliner.Run(WorkedOut.In(Linked(f.Name + FunctionSymbol.Copy)), [f.Name + FunctionSymbol.Copy]), modules)).ToList();
        if (!Plants.Has(Plants.Blended)) return all;
        // Planted: one price for all the blocks of a function, as a law must notice.
        return [.. all.GroupBy(p => p.Function).SelectMany(g => g.Select(p => p with { Usual = (ulong)g.Average(o => (double)o.Usual) }))];
    }

    static Priced One(FunctionSymbol block, Module prepare, Module copy, IReadOnlyDictionary<string, ModuleProduct> modules) {
        var (function, name) = Beside(block.Name);
        var call = block.Name + FunctionSymbol.Copy;
        var cases = new List<(BigInteger[][] Args, (byte[], int) Stacked)>();
        BigInteger[][]? caught = null;
        var stacked = (Array.Empty<byte>(), 0);
        // One memory for both: views and references that the lines make point into it, and the copy reads them there.
        var memory = new byte[1 << 16];
        Interpreter? draws = null;
        draws = new Interpreter(prepare, memory) { MemoryBase = 4096, Calling = (to, args) => { if (to == call) (caught, stacked) = (args, draws!.Stacked); } };
        var parameters = block.Parameters.SkipLast(1).ToList();
        var random = Pcg32.Seed(Seed(block.Name), 1);
        var (drawn, redrawn) = (0, 0);
        while (cases.Count < Cases && drawn < Draws * Cases) {
            drawn++;
            caught = null;
            draws.Steps = 10_000_000;
            var given = parameters.Select(p => Draw(p.Type, ref random)).Append([4096]).ToArray();
            var line = draws.Call(block.Name, given)[0][0];
            if (line != 0 || caught is null) {
                redrawn++;
                continue;
            }
            cases.Add((caught, stacked));
        }
        var redraws = drawn == 0 ? 0 : (double)redrawn / drawn;
        if (cases.Count < Cases) {
            return new(function, name, 0, 0, redraws, null, [], [], block, $"it drew {drawn} cases and kept {cases.Count}, so most of its draws are rejected");
        }

        // Run the copy over the cases: how often each question holds and how many turns each loop takes.
        var (truths, valued) = (new Dictionary<Instr, int>(ReferenceEqualityComparer.Instance), new Dictionary<Instr, int>(ReferenceEqualityComparer.Instance));
        var (held, asked, turned, loops) = (new Dictionary<If, int>(ReferenceEqualityComparer.Instance), new Dictionary<If, int>(ReferenceEqualityComparer.Instance),
            new Dictionary<Loop, long>(ReferenceEqualityComparer.Instance), new Dictionary<Loop, int>(ReferenceEqualityComparer.Instance));
        var run = new Interpreter(copy, memory) {
            MemoryBase = 4096,
            Chose = (i, holds) => { asked[i] = asked.GetValueOrDefault(i) + 1; if (holds) held[i] = held.GetValueOrDefault(i) + 1; },
            Turned = (l, n) => { turned[l] = turned.GetValueOrDefault(l) + n; loops[l] = loops.GetValueOrDefault(l) + 1; },
            Valued = (i, v) => {
                if (i is Compare or Binary { Result.Type.Kind: Kind.Bool, Result.Type.Lanes: 1 }) { valued[i] = valued.GetValueOrDefault(i) + 1; if (!v[0].IsZero) truths[i] = truths.GetValueOrDefault(i) + 1; }
            },
        };
        var none = 0;
        var maybe = copy.Functions.First(f => f.Name == call).Results is [.., { Kind: Kind.Bool }] && block.Syntax is var _ && Returns(copy, call);
        foreach (var (c, buffers) in cases) {
            run.Steps = 10_000_000;
            // The lines' `stack` buffers, as they were when the call was made: views among the arguments point into them.
            run.Stacked = buffers;
            var results = run.Call(call, c);
            if (maybe && results[^1][0].IsZero) none++;
        }
        // Planted: rejected draws counted as cases, so that every share is too small, as a law must notice.
        var counted = cases.Count + (Plants.Has(Plants.RedrawAsCase) ? redrawn : 0);
        var shared = Mapped(copy, i => i switch {
            If x when asked.TryGetValue(x, out var n) => x with { Holds = (double)held.GetValueOrDefault(x) * cases.Count / counted / n },
            Loop l when loops.TryGetValue(l, out var n) => l with { Usual = (double)turned[l] / n },
            Compare x when valued.TryGetValue(x, out var n) => x with { Holds = (double)truths.GetValueOrDefault(x) * cases.Count / counted / n },
            Binary x when valued.TryGetValue(x, out var n) => x with { Holds = (double)truths.GetValueOrDefault(x) * cases.Count / counted / n },
            _ => i,
        });
        var code = X64.Linker.Compile(shared, [call], false);
        var costs = new Dictionary<string, Cost>(StringComparer.Ordinal);
        Cost Of(ModuleProduct m) => costs.TryGetValue(m.Name, out var k) ? k : costs[m.Name] = new(m.Machine!) { Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
        var cost = new Cost(code) { Others = e => modules.TryGetValue(e.Library, out var x) ? Of(x) : null };
        var questions = shared.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<If>().Where(x => x.Answers != Answers.Mostly && x.Holds is not null).Select(x => x.Holds!.Value).ToList();
        var counts = shared.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<Loop>().Where(l => l.Usual is not null).Select(l => l.Usual!.Value).ToList();
        return new(function, name, cost.Time(call, false), cost.Time(call, true), redraws, maybe ? (double)none / counted : null, questions, counts, block);
    }

    /// <summary>Rebuilds a module with <paramref name="f"/> applied to each instruction, which it sees as it was, before its regions are rebuilt.</summary>
    static Module Mapped(Module m, Func<Instr, Instr> f) {
        Region In(Region r) => r with { Body = r.Body.Select(One).ToArray() };
        Instr One(Instr i) => f(i) switch {
            If x => x with { Then = In(x.Then), Else = x.Else is { } e ? In(e) : null },
            Loop l => l with { Body = In(l.Body) },
            var other => other,
        };
        return m with { Functions = m.Functions.Select(x => x with { Body = In(x.Body) }).ToArray() };
    }

    /// <summary>True if the copy gives an optional value: its result is the callee's, and the callee's ends in a presence flag.</summary>
    static bool Returns(Module copy, string call) => copy.Functions.First(f => f.Name == call).Results.Count > 1;

    static ulong Seed(string name) => BitConverter.ToUInt64(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    /// <summary>Draws one value of <paramref name="type"/> evenly within its range, each lane of a vector alone.</summary>
    static BigInteger[] Draw(Ty type, ref Pcg32 random) {
        var p = ((Ty.Plain)type).Type;
        var (low, high) = p.Kind == Kind.Bool ? (BigInteger.Zero, BigInteger.One) : (type.Domain.Low, type.Domain.High);
        var size = high - low + 1;
        var lanes = new BigInteger[p.Lanes];
        for (var k = 0; k < lanes.Length; k++) {
            BigInteger n = 0;
            for (var w = 0; w < 5; w++) n = n << 32 | random.Next();
            lanes[k] = low + n % size;
        }
        return lanes;
    }
}
