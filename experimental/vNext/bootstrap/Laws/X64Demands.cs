using System.Runtime.CompilerServices;
using Puck.Compiler;
using Puck.Formats;
using Puck.Compiler.X64;

namespace Puck.Laws;

// What an operation demands binds the allocator. The x86/programs programs compile with demands drawn at random beyond what each form
// makes (Emitter.Asked): registers held at the read, at the definition or at both, temps, and definitions kept apart from inputs read
// after them. The emitter fills each register so asked for with a mark at its phases, so a value the allocator left there is lost and
// the program no longer agrees with the interpreter. A definition and an input it is kept apart from never share a register; temps are
// distinct; a callee-saved register asked for is saved.
public static class X64Demands {
    static readonly Gpr[] Gprs = [Gpr.Rcx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.Rdx, Gpr.Rbx, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15];

    public static void Demands() => Run(13, 60);

    public static void Run(int seed, int programs) {
        var drawn = new ConditionalWeakTable<Operation, object>();
        var (asked, apart, temps) = (0, 0, 0);
        Demand Draw(Operation o) {
            // Drawn from the operation itself, so the same program asks the same each time it is compiled, and a reduced one nearly so.
            var h = 14695981039346656037UL ^ (ulong)seed;
            void Mix(ulong v) => h = (h ^ v) * 1099511628211UL;
            Mix((ulong)o.Code);
            Mix((ulong)o.Kind);
            foreach (var x in o.Defines) Mix((ulong)x);
            foreach (var u in o.Uses) {
                Mix((ulong)u.Register);
                Mix(u.Constant);
            }
            var rng = new Random((int)(h ^ h >> 32));
            if (o.Code is not (Code.Arith or Code.Unary or Code.Convert or Code.Load or Code.Store or Code.Select or Code.Compare or Code.Address
                or Code.Accumulate or Code.MultiplyWide or Code.Carry or Code.Checksum or Code.MultiplyCarryless) || rng.Next(3) == 0) {
                return Demand.None;
            }
            ulong Some(int n) {
                var m = 0UL;
                for (var k = rng.Next(n); k > 0; k--) {
                    m |= rng.Next(3) == 0 ? Demand.Bit((Xmm)rng.Next(14)) : Demand.Bit(Gprs[rng.Next(Gprs.Length)]);
                }
                return m;
            }
            ulong[]? late = null;
            if (o.Defines.Length > 0 && o.Uses.Length > 1 && rng.Next(2) == 0) {
                late = new ulong[o.Defines.Length];
                late[rng.Next(late.Length)] = (ulong)rng.Next(1, 1 << Math.Min(o.Uses.Length, 6));
            }
            var d = new Demand(Some(2), Some(2), Some(3), rng.Next(3) == 0 ? rng.Next(1, 3) : 0, rng.Next(4) == 0 ? 1 : 0, late);
            asked++;
            temps += d.Temps + d.VectorTemps;
            return d;
        }
        Emitter.Asked.Value = o => (Demand)drawn.GetValue(o, x => Draw(x));
        Emitter.Watch.Value = e => {
            for (var i = 0; i < e.Function.Operations.Count; i++) {
                var o = e.Function.Operations[i];
                if (!drawn.TryGetValue(o, out var got) || (Demand)got == Demand.None) {
                    continue;
                }
                var d = (Demand)got;
                var own = Emitter.Demands(o);
                if (e.Homes.Temps.TryGetValue(i, out var given)) {
                    Assert.True(given.Length == own.Temps + own.VectorTemps, $"{e.Function.Name}: operation {i} has {given.Length} temps, not {own.Temps + own.VectorTemps}");
                    Assert.True(given[..own.Temps].Distinct().Count() == own.Temps && given[own.Temps..].Distinct().Count() == own.VectorTemps, $"{e.Function.Name}: operation {i} has a temp twice");
                }
                foreach (var r in Gprs.Where(r => (d.Held & Demand.Bit(r)) != 0 && Abi.Preserved.Select(Places.Register).Contains(r))) {
                    Assert.True(e.Homes.Saved.Contains(r), $"{e.Function.Name}: operation {i} holds {r}, which is not saved");
                }
                if (d.Late is not { } late) continue;
                for (var k = 0; k < late.Length; k++) {
                    for (var left = late[k]; left != 0; left &= left - 1) {
                        var u = o.Uses[System.Numerics.BitOperations.TrailingZeroCount(left)];
                        foreach (var x in u.IsMemory ? u.Index is { } ix ? new[] { o.Uses[u.From], o.Uses[ix] } : [o.Uses[u.From]] : [u]) {
                            if (!x.IsRegister || x.Register == o.Defines[k]) continue;
                            var (h, g) = (e.Homes.Homes[o.Defines[k]], e.Homes.Homes[x.Register]);
                            if (h.InRegister && g.InRegister && e.Function.IsFloat[o.Defines[k]] == e.Function.IsFloat[x.Register]) {
                                Assert.True(h.Number != g.Number, $"{e.Function.Name}: operation {i} defines into register {h.Number}, where an input it reads later lives");
                                apart++;
                            }
                        }
                    }
                }
            }
        };
        try {
            X64Programs.Differ(programs, seed);
        } finally {
            Emitter.Asked.Value = null;
            Emitter.Watch.Value = null;
        }
        Assert.True(asked > 0 && apart > 0 && temps > 0, $"the law asked too little: {asked} operations, {apart} pairs kept apart, {temps} temps");
        Console.WriteLine($"x86/demands: {asked} operations asked for more, {temps} temps, {apart} pairs kept apart (seed {seed})");
    }
}
