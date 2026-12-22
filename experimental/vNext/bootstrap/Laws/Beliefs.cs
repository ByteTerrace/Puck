using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;
using Range = Puck.Compiler.Range;

namespace Puck.Laws;

// Counts endpoint hits by rule across non-singleton ranges checked at runtime (Lowering.Believed).
// Hits at both ends may come from different expressions.
public sealed class Beliefs {
    /// <summary>How many programs were drawn, and how many of them the checker took as drawn, refusing neither their syntax nor a name.</summary>
    public (int Drawn, int AsDrawn) Programs;

    // Rule categories tracked by range tests (Checker.Expressions.cs, Checker.Calls.cs, Types.cs).
    public static readonly string[] Rules = [
        "name", "field or counter narrowed", "add", "sub", "mul", "div", "rem", "and", "or", "xor", "shl", "shr", "rotl", "rotr", "not", "min", "max", "add.wrap", "sub.wrap", "mul.wrap", "shl.wrap", "add.sat", "sub.sat", "mul.sat",
        "fixed64 add", "fixed64 sub", "fixed64 mul", "fixed64 div", "fixed64 min", "fixed64 max", "fixed64 neg", "fixed64 abs", "fixed64 clamp", "abs", "popcount", "lzcnt", "tzcnt", "bswap", "clamp", "if",
        "widened", "wrapped, fits", "wrapped", "saturated", "whole to fixed64", "fixed32 to fixed64", "fixed64 to fixed32", "round", "floor", "table", "mul_wide", "clmul", "number to enum", "enum to number",
    ];

    readonly Dictionary<string, (long Tried, long Low, long High)> rules = new(StringComparer.Ordinal);
    /// <summary>Constant-argument calls folded to their results during compilation.</summary>
    public int Folded { get; set; }

    static string Rule(Expr e) {
        var real = e.Type.Held!.IsFixed;
        static string Word(Enum w) => w.ToString().ToLowerInvariant();
        return e switch {
            Read r => e.Range == Range.Of(r.Type.Held!) ? "name" : "field or counter narrowed",
            Operate o => (real ? "fixed64 " : "") + Word(o.Op) + (o.Mode == Mode.Proved ? "" : "." + Word(o.Mode)),
            Apply a => (real ? "fixed64 " : "") + Word(a.Op),
            Choose => "if",
            Limit => real ? "fixed64 clamp" : "clamp",
            Cast { Op: ConvertOp.Round or ConvertOp.Floor } c => Word(c.Op),
            Cast c when real => c.A.Type.Pir!.IsInt ? "whole to fixed64" : c.Type.Pir!.Kind == Kind.Fixed64 ? "fixed32 to fixed64" : "fixed64 to fixed32",
            Cast { Op: ConvertOp.Convert } => "widened",
            Cast { Op: ConvertOp.Narrow } => "saturated",
            Cast c => c.A.Range.Within(Range.Of(c.Type.Pir!)) ? "wrapped, fits" : "wrapped",
            TableRead => "table",
            WideProduct p => p.Carryless ? "clmul" : "mul_wide",
            Retyped r => r.Type is Ty.Enum ? "number to enum" : "enum to number",
            _ => "name",
        };
    }

    /// <summary>Adds what a claim of the range of <paramref name="e"/> met while its code ran.</summary>
    public void Add(Expr e, Interpreter.Claim met) {
        if (e.Range.Low == e.Range.High) return; // singleton range cannot be tightened further
        var rule = Rule(e);
        var t = rules.GetValueOrDefault(rule);
        rules[rule] = (t.Tried + (long)met.Times, t.Low + ((BigInteger)met.Least == e.Range.Low ? 1 : 0), t.High + ((BigInteger)met.Greatest == e.Range.High ? 1 : 0));
    }

    public void Add(Beliefs other) {
        Folded += other.Folded;
        foreach (var (rule, o) in other.rules) {
            var t = rules.GetValueOrDefault(rule);
            rules[rule] = (t.Tried + o.Tried, t.Low + o.Low, t.High + o.High);
        }
    }

    public IEnumerable<string> Unseen => Rules.Where(r => !rules.ContainsKey(r));
    // Observed rules missing a low or high hit across all their ranges.
    public IEnumerable<string> Short => Rules.Where(r => rules.TryGetValue(r, out var t) && (t.Low == 0 || t.High == 0));

    public override string ToString() {
        static string Share(long n, long all) => $"{100.0 * n / all:0.0}";
        return $"{Programs.AsDrawn} of {Programs.Drawn} drawn programs accepted; {Folded} calls folded; {Rules.Length - Unseen.Count()} of {Rules.Length} range rules put to a value{(Unseen.Any() ? $" (not: {string.Join(", ", Unseen)})" : "")}, {Rules.Length - Unseen.Count() - Short.Count()} at both ends{(Short.Any() ? $" (not: {string.Join(", ", Short)})" : "")}; " +
            "tried, and % at the low and the high end: " + string.Join(", ", rules.OrderBy(r => Array.IndexOf(Rules, r.Key)).Select(r => $"{r.Key} {r.Value.Tried} {Share(r.Value.Low, r.Value.Tried)}/{Share(r.Value.High, r.Value.Tried)}"));
    }
}
