using Puck.Compiler.X64;
using Code = Puck.Compiler.X64.Code;

namespace Puck.Laws;

// Spills under pressure. The x86/programs programs compile with only a few registers to allocate (Allocator.Narrow), so most values live
// in spill slots, across back edges and calls too, and must still agree with the interpreter. Each operation also takes some of its
// inputs and outputs only in registers (Demand.Inputs and Outputs, drawn through Emitter.Asked), so the allocator must find registers for
// their reloads and stores, reserving them in later rounds where none is free.
public static class X64Pressure {
    static readonly Gpr[] Gprs = [Gpr.Rax, Gpr.Rcx, Gpr.Rdx, Gpr.Rbx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.R10, Gpr.R11, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15];

    public static void Pressure() => Run(17, 4, 25);

    public static void Run(int seed, int sets, int programs) {
        var rng = new Random(seed);
        var shown = new List<string>();
        var (functions, loaded, stored, again) = (0, 0, 0, 0);
        Emitter.Asked.Value = o => {
            if (o.Code is Code.Moves or Code.Parameters or Code.Call or Code.Return or Code.Turn) return Demand.None;
            // Drawn from the operation itself, so a program asks the same each time it compiles.
            var h = 14695981039346656037UL ^ (ulong)seed;
            void Mix(ulong v) => h = (h ^ v) * 1099511628211UL;
            Mix((ulong)o.Code);
            foreach (var x in o.Defines) Mix((ulong)x);
            foreach (var u in o.Uses) {
                Mix((ulong)u.Register);
                Mix(u.Constant);
            }
            var r = new Random((int)(h ^ h >> 32));
            return new Demand(Inputs: (ulong)r.NextInt64() & ((1UL << Math.Min(o.Uses.Length, 63)) - 1), Outputs: (ulong)r.NextInt64() & ((1UL << Math.Min(o.Defines.Length, 63)) - 1));
        };
        Emitter.Watch.Value = e => {
            functions++;
            if (e.Homes.Rounds > 1) again++;
            foreach (var r in e.Homes.Reloads.Values.SelectMany(x => x)) {
                if (r.Before) loaded++;
                if (r.After) stored++;
            }
        };
        try {
            for (var k = 0; k < sets; k++) {
                var mask = 0UL;
                foreach (var r in Gprs.OrderBy(_ => rng.Next()).Take(rng.Next(1, 4))) mask |= Demand.Bit(r);
                foreach (var x in Enumerable.Range(0, 16).OrderBy(_ => rng.Next()).Take(rng.Next(1, 3))) mask |= Demand.Bit((Xmm)x);
                Allocator.Narrow.Value = mask;
                shown.Add($"{mask:X}");
                try {
                    X64Programs.Differ(programs, seed * 31 + k);
                } catch (LawFailure f) {
                    throw new LawFailure($"with registers {mask:X} only: {f.Message}");
                }
            }
        } finally {
            Allocator.Narrow.Value = null;
            Emitter.Watch.Value = null;
            Emitter.Asked.Value = null;
        }
        Assert.True(loaded > 0 && stored > 0 && again > 0, $"the law spilled too little: {loaded} reloads and {stored} stores in {functions} functions, {again} allocated again");
        Console.WriteLine($"x86/pressure: {sets} sets of {programs} programs, registers {string.Join(", ", shown)}; {loaded} reloads and {stored} stores in {functions} functions, {again} of them allocated again (seed {seed})");
    }
}
