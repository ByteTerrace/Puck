using Puck.Formats;

namespace Puck.Pir;

/// <summary>Transforms PIR instructions by remapping values and regions for copying or renaming passes.</summary>
public static class Rewrite {
    /// <summary>Tests for an expression without side effects or mutable reads. Moving it must preserve its operand and range proofs.</summary>
    public static bool IsExpression(Instr i) => i is Const or Binary or Unary or MultiplyWide or MatchLanes or BlendLanes or GatherLanes or Checksum or Deposit or Carry or Compare or Select or Clamp or Conversion or Prove or Construct or Extract or Insert or Lookup or AddressOf or Offset or Indexed;

    /// <summary>Returns a copy of <paramref name="i"/> with used values, defined values, and child regions mapped through the supplied callbacks.</summary>
    public static Instr Map(Instr i, Func<Value, Value> use, Func<Value, Value> define, Func<Region, Region> region) {
        Seq<Value> Uses(Seq<Value> values) => values.Select(use).ToArray();
        Seq<Value> Defines(Seq<Value> values) => values.Select(define).ToArray();
        return i switch {
            Const x => x with { Result = define(x.Result) },
            Binary x => x with { A = use(x.A), B = use(x.B), Result = define(x.Result) },
            MultiplyWide x => x with { A = use(x.A), B = use(x.B), Result = define(x.Result) },
            MatchLanes x => x with { A = use(x.A), B = use(x.B), Result = define(x.Result) },
            GatherLanes x => x with { A = use(x.A), Result = define(x.Result) },
            BlendLanes x => x with { Mask = use(x.Mask), A = use(x.A), B = use(x.B), Result = define(x.Result) },
            Disjoint x => x with { A = use(x.A), SizeA = use(x.SizeA), B = use(x.B), SizeB = use(x.SizeB), Result = define(x.Result) },
            Checksum x => x with { State = use(x.State), Word = use(x.Word), Result = define(x.Result) },
            Deposit x => x with { Bits = use(x.Bits), Mask = use(x.Mask), Result = define(x.Result) },
            Ternary x => x with { A = use(x.A), B = use(x.B), C = use(x.C), Result = define(x.Result) },
            Carry x => x with { A = use(x.A), B = use(x.B), In = use(x.In), Result = define(x.Result), Out = define(x.Out) },
            Unary x => x with { A = use(x.A), Result = define(x.Result) },
            Compare x => x with { A = use(x.A), B = use(x.B), Result = define(x.Result) },
            HashValues x => x with { Of = Uses(x.Of), Seed = x.Seed is null ? null : use(x.Seed), Result = define(x.Result) },
            Select x => x with { Cond = use(x.Cond), A = use(x.A), B = use(x.B), Result = define(x.Result) },
            Clamp x => x with { X = use(x.X), Lo = use(x.Lo), Hi = use(x.Hi), Result = define(x.Result) },
            Conversion x => x with { A = use(x.A), Result = define(x.Result) },
            Discard x => x,
            Shade x => x with { Args = Uses(x.Args), Result = define(x.Result) },
            Prove x => x with { A = use(x.A), Result = define(x.Result) },
            Construct x => x with { Parts = Uses(x.Parts), Result = define(x.Result) },
            Extract x => x with { Vector = use(x.Vector), Result = define(x.Result) },
            Insert x => x with { Vector = use(x.Vector), Part = use(x.Part), Result = define(x.Result) },
            Load x => x with { Address = use(x.Address), Result = define(x.Result) },
            Store x => x with { Stored = use(x.Stored), Address = use(x.Address) },
            Atomic x => x with { Address = use(x.Address), Expected = x.Expected is null ? null : use(x.Expected), Operand = use(x.Operand), Result = define(x.Result) },
            Sha256Step x => x with { Words = Uses(x.Words), Result = define(x.Result) },
            CpuId x => x with { Leaf = use(x.Leaf), Subleaf = use(x.Subleaf), Result = define(x.Result) },
            Xcr0 x => x with { Result = define(x.Result) },
            Offset x => x with { Address = use(x.Address), Holds = x.Holds.Times is { } n ? x.Holds with { Times = use(n) } : x.Holds, Result = define(x.Result) },
            PushLoad x => x with { Result = define(x.Result) },
            ShownLoad x => x with { Result = define(x.Result), Index = use(x.Index) },
            Lookup x => x with { Index = use(x.Index), Result = define(x.Result) },
            AddressOf x => x with { Result = define(x.Result) },
            Stack x => x with { Used = x.Used is null ? null : use(x.Used), Result = define(x.Result) },
            Indexed x => x with { Address = use(x.Address), Count = use(x.Count), Result = define(x.Result) },
            Call x => x with { Args = Uses(x.Args), Carried = Uses(x.Carried), Shared = Uses(x.Shared), Results = Defines(x.Results) },
            Split x => x with { Context = use(x.Context), Count = use(x.Count), Result = define(x.Result) },
            CallPointer x => x with { Target = use(x.Target), Args = Uses(x.Args), Results = Defines(x.Results) },
            If x => x with { Cond = use(x.Cond), Then = region(x.Then), Else = x.Else is null ? null : region(x.Else), Results = Defines(x.Results) },
            Loop x => x with { Inits = Uses(x.Inits), Body = region(x.Body), Results = Defines(x.Results) },
            Fault x => x with { At = use(x.At) },
            Yield x => x with { Values = Uses(x.Values) },
            Next x => x with { Values = Uses(x.Values), While = x.While is null ? null : use(x.While) },
            Return x => x with { Values = Uses(x.Values) },
            _ => throw new InvalidOperationException($"No PIR rewrite for instruction `{i.GetType().Name}`"),
        };
    }

    /// <summary>Returns <paramref name="i"/> with every defined value suffixed by <paramref name="suffix"/>, updating and reading <paramref name="now"/>.</summary>
    public static Instr Renamed(Instr i, Dictionary<string, Value> now, string suffix) {
        Value Define(Value v) => now[v.Name] = v with { Name = v.Name + suffix };
        return Map(i, v => now.GetValueOrDefault(v.Name, v), Define, r => new Region(r.Params.Select(Define).ToArray(), r.Body.Select(x => Renamed(x, now, suffix)).ToArray()));
    }

    /// <summary>Enumerates all instructions in <paramref name="r"/> and its nested regions in pre-order.</summary>
    public static IEnumerable<Instr> All(Region r) => r.Body.SelectMany(i => i.Regions.SelectMany(All).Prepend(i));
}
