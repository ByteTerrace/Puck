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

    // std's two `blank` test vectors against zero (ptest) in their loops. One of the set's two vector registers is held where a vector is
    // made and the other where it is tested, so none can hold it across: it spills, and its test must reload it, never read it in its slot
    // as a general value may be. Every general register stays, for the cpuid of the feature checks they reach.
    static unsafe void Blank(Random rng, ulong mask, Dictionary<string, Pir.Module> std) {
        var vectors = mask & ~0xFFFFUL;
        var tested = vectors & (0 - vectors);
        var kept = vectors & ~tested;
        // No drawn demands: one could ask for the vector in a register and hide a form that does not.
        var asked = Emitter.Asked.Value;
        (Allocator.Narrow.Value, Emitter.Asked.Value) = (0xFFFFUL | vectors, o => o.Code switch {
            Code.Packed => new Demand(Written: kept),
            Code.JumpUnless or Code.Compare => new Demand(Read: tested),
            _ => Demand.None,
        });
        using var bytes = Native.Enter([std["Bytes"]], ["blank"]);
        using var views = Native.Enter([std["Views"]], ["blank"]);
        (Allocator.Narrow.Value, Emitter.Asked.Value) = (mask, asked);
        var memory = new byte[300];
        fixed (byte* m = memory) {
            for (var n = 0; n <= 260; n += rng.Next(1, 12)) {
                var at = rng.Next(-1, n);
                Array.Clear(memory);
                if (at >= 0) memory[at] = (byte)rng.Next(1, 256);
                var want = at < 0 ? 1 : 0;
                Assert.Equal(want, (int)bytes.Call("blank", (long)m, n), $"Bytes.blank of {n} bytes with byte {at} set");
                Assert.Equal(want, (int)views.Call("blank", (long)m, n), $"Views.blank of {n} bytes with byte {at} set");
            }
        }
    }

    public static void Run(int seed, int sets, int programs) {
        var rng = new Random(seed);
        var shown = new List<string>();
        // Made before any set narrows the registers: making std runs code of its own.
        var std = StdLaws.StdModules();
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
                // Two vector registers, the fewest that hold a carry-less product's two factors (Code.MultiplyCarryless).
                foreach (var x in Enumerable.Range(0, 16).OrderBy(_ => rng.Next()).Take(2)) mask |= Demand.Bit((Xmm)x);
                Allocator.Narrow.Value = mask;
                shown.Add($"{mask:X}");
                try {
                    X64Programs.Differ(programs, seed * 31 + k);
                    Blank(rng, mask, std);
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
        Console.WriteLine($"x86/pressure: {sets} sets of {programs} programs and std's two `blank`, registers {string.Join(", ", shown)}; {loaded} reloads and {stored} stores in {functions} functions, {again} of them allocated again (seed {seed})");
    }
}
