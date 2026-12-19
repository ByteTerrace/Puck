using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The proved operation count of a function's longest path (spec/budget.md §2): each instruction counts one per lane of
/// its result (a store, of what it stores; a sum with its carry is one); a constant, a fact, a move between lanes and a region's end count nothing; an
/// if costs its dearer arm and one; a loop its body and two, times its bound; a call the callee and one.
/// </summary>
public static class Cost {
    public static ulong Operations(Module module, string function, Func<External, ulong>? imports = null) {
        var f = module.Functions.First(x => x.Name == function);
        ulong Of(Region r) => r.Body.Aggregate(0UL, (sum, i) => Add(sum, One(i)));
        ulong One(Instr i) => i switch {
            If x => Add(1, Math.Max(Of(x.Then), x.Else is null ? 0 : Of(x.Else))),
            Loop { Bound: 0 } => ulong.MaxValue,
            Loop l => Times(Add(2, Of(l.Body)), (ulong)l.Bound),
            Call c when module.Externals.FirstOrDefault(e => e.Name == c.Callee) is { } e => Add(1, e.Convention == Convention.Puck ? imports?.Invoke(e) ?? 0 : 0),
            Call c => Add(1, Operations(module, c.Callee, imports)),
            _ => Own(i),
        };
        return Of(f.Body);
    }

    /// <summary>What one instruction counts by itself, without a region or a callee.</summary>
    public static ulong Own(Instr i) => i switch {
        Const or Prove or Construct or Extract or Insert or Yield or Next or Return => 0,
        Pir.Store s => (ulong)s.Stored.Type.Lanes,
        Carry or CallPointer => 1,
        _ => (ulong)i.Defines.Sum(d => d.Type.Lanes),
    };

    static ulong Add(ulong a, ulong b) => a + b < a ? ulong.MaxValue : a + b;
    static ulong Times(ulong a, ulong b) => a != 0 && b > ulong.MaxValue / a ? ulong.MaxValue : a * b;
}
