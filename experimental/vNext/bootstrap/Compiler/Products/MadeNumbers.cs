using System.Globalization;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc numbers --made [--upper]</c>: the numbers that the back end sees, beside those that the sources write, and what
/// the machine code does with each shape of them. It is a report: it decides nothing and changes no code.
/// </summary>
/// <remarks>
/// The constants are those of each module's PIR after the passes that run before instructions are chosen. What becomes of them is
/// counted from the emitted instructions alone, since a constant is not followed to the instruction that carries it: every number
/// that an instruction holds, by the bytes that hold it and by its shape, and the forms that make or use a number without holding it.
/// The shape of a value is that of <c>Numbers.shape</c> in <c>src/compiler/numbers.puck</c>, which also does the counting
/// (<see cref="Front.Tally"/>). A held number is shaped in the width of its operation, so that <c>-1</c> in a 32-bit operation is every
/// bit below one, as <c>0xFFFFFFFF</c> is where it is written; how many of those are every bit of their width is said beside the table.
/// </remarks>
public static class MadeNumbers {
    /// <summary>The shapes by their number in <c>Numbers.Shape</c>.</summary>
    static readonly string[] Shapes = ["0", "1", "another single bit", "every bit below one", "none of these"];

    /// <summary>A form that is longer than its number needs, by its shape or because the function holds the number already, and what would do.</summary>
    static readonly (string Name, string Instead)[] Long = [
        ("`mov r, 0` (5 or 7 bytes)", "`xor r, r` (2 or 3 bytes) does it wherever no flag is still needed, which this count does not look at"),
        ("`movabs r, n` (10 bytes) of a number that fits 32 bits", "`mov r32, n` (5 bytes) does it"),
        ("`movabs r, n` (10 bytes) of a negative number that fits 32 bits", "`mov r64, n` with a 32-bit number (7 bytes) does it"),
        ("`movabs r, n` (10 bytes) of a single bit", "`xor r, r` and `bts r, k` (7 or 8 bytes, two instructions) do it"),
        ("`movabs r, n` (10 bytes) of every bit below one", "`or r, -1` and `shr r, k` (8 bytes, two instructions) do it, or `bzhi` where a register holds the count"),
        ("a 32-bit number in an instruction where 8 bits hold it", "the form with an 8-bit number is 3 bytes shorter"),
        ("`and r, 0xFF` or `and r, 0xFFFF` (6 bytes)", "`movzx` (3 or 4 bytes) does it"),
        ("`cmp r, 0`", "`test r, r` is a byte shorter"),
        ("`imul r, r, n` with n a single bit (3 cycles)", "`shl` or `lea` does it in 1"),
        ("`movabs r, n` (10 bytes) of a number that the same function has loaded before", "a register that keeps it saves the load"),
        ("`movabs r, n` (10 bytes) of a number that a register holds on every way there", "the load can go, or be a copy of 3 bytes"),
    ];

    /// <summary>
    /// How many moves of ten bytes in the function at <paramref name="from"/> load a number that some register holds on every way to the move,
    /// by what its instructions may write (<see cref="Assembler.Written"/>) and where its jumps go. Null for a function that cannot be read whole.
    /// </summary>
    static int? Still(ReadOnlySpan<byte> text, int from, int size) {
        var steps = new List<Instruction>();
        var index = new Dictionary<int, int>();
        try {
            for (var at = from; at < from + size;) {
                var i = Instruction.Read(text, at);
                // A jump through a register goes where this count cannot follow.
                if ((i.Map, i.Opcode, i.Extension) == (0, 0xFF, 4)) return null;
                index[at] = steps.Count;
                steps.Add(i);
                at = i.Next;
            }
        } catch (Exception e) when (e is InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException) {
            return null;
        }
        // What the registers hold where each instruction begins: null where no way has come yet.
        var known = new (int Mask, ulong[] Numbers)?[steps.Count + 1];
        known[0] = (0, new ulong[16]);
        var due = new Stack<int>([0]);
        void Reach(int to, (int Mask, ulong[] Numbers) with) {
            if (to >= steps.Count) return;
            if (known[to] is not { } was) {
                known[to] = (with.Mask, (ulong[])with.Numbers.Clone());
                due.Push(to);
                return;
            }
            var mask = was.Mask & with.Mask;
            for (var r = 0; r < 16; r++) {
                if ((mask >> r & 1) != 0 && was.Numbers[r] != with.Numbers[r]) mask &= ~(1 << r);
            }
            if (mask != was.Mask) {
                known[to] = (mask, was.Numbers);
                due.Push(to);
            }
        }
        static bool Loads(Instruction i, out ulong number) {
            number = (i.Map, i.Opcode) is (0, >= 0xB8 and < 0xC0) ? i.Wide ? (ulong)i.Immediate : (uint)i.Immediate : (ulong)i.Immediate;
            return !i.Vex && !i.Evex && ((i.Map, i.Opcode) is (0, >= 0xB8 and < 0xC0) || (i.Map, i.Opcode, i.Extension) == (0, 0xC7, 0) && !i.Memory && i.Wide);
        }
        while (due.Count > 0) {
            var k = due.Pop();
            var (i, (mask, numbers)) = (steps[k], known[k]!.Value);
            numbers = (ulong[])numbers.Clone();
            if (Loads(i, out var number)) {
                (mask, numbers[i.Rm]) = (mask | 1 << i.Rm, number);
            } else if (!i.IsJump) {
                mask &= ~Assembler.Written(i);
            }
            if (i.IsJump && index.TryGetValue(i.Target, out var target)) Reach(target, (mask, numbers));
            if (!(i.IsJump && !i.IsConditional) && !i.IsReturn && !i.IsFault) Reach(k + 1, (mask, numbers));
        }
        var still = 0;
        for (var k = 0; k < steps.Count; k++) {
            if (steps[k] is { Map: 0, Opcode: >= 0xB8 and < 0xC0, Wide: true } i && known[k] is var (mask, numbers) && Enumerable.Range(0, 16).Any(r => (mask >> r & 1) != 0 && numbers[r] == (ulong)i.Immediate)) still++;
        }
        return still;
    }

    /// <summary>The bytes of the number that <paramref name="i"/> holds, or 0: jumps and calls hold a target, and vector instructions a control.</summary>
    static int Held(Instruction i) => i.Vex || i.Evex ? 0 : (i.Map, i.Opcode) switch {
        (0, 0xF6 or 0xF7) when i.Extension >= 2 => 0,
        (0, 0x80 or 0x83 or 0x6B or 0xC1 or 0xF6) => 1,
        (0, 0x81 or 0x69 or 0xC7 or 0xF7) => 4,
        (0, >= 0xB8 and < 0xC0) => i.Wide ? 8 : 4,
        (1, 0xBA or 0xA4 or 0xAC) => 1,
        _ => 0,
    };

    /// <summary>Whether the held number counts bits (a shift or the place of a bit), so that its own 8 bits are its width.</summary>
    static bool Counts(Instruction i) => (i.Map, i.Opcode) is (0, 0xC1) or (1, 0xBA or 0xA4 or 0xAC);

    public static IReadOnlyList<Diagnostic> Say(IReadOnlyList<string> paths, bool upper, int most, Action<string> say) {
        var (tier, end) = upper ? (Tier.Upper, "upper target") : (Tier.Low, "baseline target");
        var files = Files.Find(paths.Count > 0 ? paths : [Programs.Standard!]);
        var root = Files.Root(files);
        var sources = files.Select(f => Files.Read(root, f)).ToList();
        var made = new Session().Compile(sources, false);
        if (made.All.Count > 0) return made.All;
        // The modules that were asked for: those of the paths, and not the standard ones that they import, unless only those were given.
        var given = made.Modules.Values.Where(m => m.Symbol is { Source.Standard: false }).ToList();
        var modules = (given.Count > 0 ? given : [.. made.Modules.Values]).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        var asked = modules.Select(m => m.Symbol?.Source).OfType<Source>().Distinct().ToList();
        var written = Front.Count(asked, out _);
        string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
        static string Worth(ulong v) => v < 1_000_000_000_000 ? v.ToString("N0", CultureInfo.InvariantCulture) : $"0x{v:X}";
        static string Share(long part, long whole) => (100.0 * part / Math.Max(1, whole)).ToString("F1", CultureInfo.InvariantCulture) + "%";

        // ---- the constants of the PIR after the passes
        var (values, inFunctions) = (new List<ulong>(), new Dictionary<ulong, HashSet<string>>());
        var (functions, vectors, floats, past, small, failed) = (0, 0, 0, 0, 0, 0);
        foreach (var m in modules) {
            if (m.Pir is not { } pir) continue;
            foreach (var f in pir.Functions) {
                Function g;
                try {
                    g = Optimizer.Clean(Selector.Passed(pir, f, new Asking(tier)));
                } catch (Exception e) when (e is not OutOfMemoryException) {
                    failed++;
                    continue;
                }
                functions++;
                foreach (var c in Rewrite.All(g.Body).OfType<Const>()) {
                    var type = c.Result.Type;
                    if (type.IsVector) vectors++;
                    else if (type.IsFloat) floats++;
                    else if (type.Width > 64 || type.IsWide) past++;
                    else {
                        var value = (ulong)(c.Lanes[0] & ulong.MaxValue);
                        values.Add(value);
                        (inFunctions.TryGetValue(value, out var names) ? names : inFunctions[value] = []).Add($"{m.Name}.{f.Name}");
                        if (Literals.Value(type, c.Lanes[0]) is var signed && signed >= -128 && signed <= 127) small++;
                    }
                }
            }
        }
        var counted = Front.Tally(values);
        say($"The numbers of {N(modules.Count)} {(modules.Count == 1 ? "module" : "modules")} for the {end}: what the sources write, and the constants of the code after the passes that run before instructions are chosen, each module by itself.");
        say($"{N(counted.Written)} constants in {N(functions)} functions are {N(counted.Rows.Count)} values; {Share(small, counted.Written)} of them fit 8 bits with their sign."
            + $" Not counted: {N(vectors)} vectors, {N(floats)} floating-point numbers, {N(past)} past 64 bits{(failed > 0 ? $", and {N(failed)} functions that the passes refused by themselves" : "")}.");
        say("");
        say($"{"shape",-22} {"written",9} {"share",7} {"made",9} {"share",7}");
        for (var k = 0; k < Shapes.Length; k++) {
            say($"{Shapes[k],-22} {N(written.Shapes[k]),9} {Share(written.Shapes[k], written.Written),7} {N(counted.Shapes[k]),9} {Share(counted.Shapes[k], counted.Written),7}");
        }
        say("");
        say("The values that the code holds most:");
        say($"{"value",18} {"made",9} {"share",7} {"functions",10}");
        foreach (var n in counted.Rows.Take(most)) {
            say($"{Worth(n.Value),18} {N(n.Count),9} {Share(n.Count, counted.Written),7} {N(inFunctions[n.Value].Count),10}");
        }

        // ---- what the machine code holds, by size and shape
        var held = new List<(ulong Value, int Bytes, bool Whole)>();
        var (zeroed, tested, sets, scaled, extended, low, tables, vectorTables, addresses, unread, placed, bytes) = (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0L);
        var longs = Long.Select(_ => new Dictionary<string, int>(StringComparer.Ordinal)).ToArray();
        var wideSingle = new List<(ulong Value, string In)>();
        var by = new Dictionary<(ulong Value, string Mnemonic), int>();
        foreach (var m in modules) {
            if ((upper ? m.Machines?.Upper : m.Machines?.Low) is not { } code) continue;
            foreach (var f in code.Functions) {
                placed++;
                bytes += f.Size;
                var name = $"{m.Name}.{f.Name}";
                void Longer(int which) => longs[which][name] = longs[which].GetValueOrDefault(name) + 1;
                var loaded = new HashSet<ulong>();
                if (Still(code.Text, f.Offset, f.Size) is > 0 and var still) longs[10][name] = still;
                for (var at = f.Offset; at < f.Offset + f.Size;) {
                    Instruction i;
                    try {
                        i = Instruction.Read(code.Text, at);
                    } catch (Exception e) when (e is InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException) {
                        // A form that the reader of instructions refuses: the rest of the function is left out, and said.
                        unread++;
                        break;
                    }
                    at = i.Next;
                    if (i.IsJump || i.IsCall || i.IsReturn || i.IsFault) continue;
                    if (i.Memory && i.Base == -1) {
                        // An address beside the code: a table of the image, of numbers or of vectors, or the address itself.
                        if ((i.Map, i.Opcode) == (0, 0x8D) && !i.Vex && !i.Evex) addresses++; else if (i.Vex || i.Evex || i.Size >= 16) vectorTables++; else tables++;
                    }
                    if (!i.Vex && !i.Evex) {
                        if ((i.Map, i.Opcode) is (0, 0x31 or 0x33) && !i.Memory && i.Reg == i.Rm) zeroed++;
                        if ((i.Map, i.Opcode) is (0, 0x84 or 0x85) && !i.Memory && i.Reg == i.Rm) tested++;
                        if (i.Map == 1 && i.Opcode is >= 0x90 and < 0xA0) sets++;
                        if ((i.Map, i.Opcode) == (0, 0x8D) && i.Index >= 0 && i.Scale > 1) scaled++;
                        if ((i.Map, i.Opcode) is (1, 0xB6 or 0xB7)) extended++;
                    } else if ((i.Map, i.Opcode, i.Prefix) == (2, 0xF5, 0)) {
                        low++;
                    }
                    var size = Held(i);
                    if (size == 0) continue;
                    // In the width of the operation: a count of bits is 8 bits wide, and a full 64-bit number is itself.
                    var width = Counts(i) ? 1 : size == 8 ? 8 : i.Size;
                    var mask = width >= 8 ? ulong.MaxValue : (1UL << (8 * width)) - 1;
                    var value = (ulong)i.Immediate & mask;
                    held.Add((value, size, !Counts(i) && value == mask));
                    var mnemonic = Listing.Text(i, code.Text, f.Offset).Split(' ')[0];
                    by[(value, mnemonic)] = by.GetValueOrDefault((value, mnemonic)) + 1;
                    var move = (i.Map, i.Opcode) is (0, >= 0xB8 and < 0xC0);
                    if ((move && !i.Wide || (i.Map, i.Opcode) == (0, 0xC7) && !i.Memory) && value == 0) Longer(0);
                    if (move && i.Wide) {
                        if (!loaded.Add(value)) Longer(9);
                        if (value <= uint.MaxValue) Longer(1);
                        else if (i.Immediate is < 0 and >= int.MinValue) Longer(2);
                        else wideSingle.Add((value, name));
                    }
                    if ((i.Map, i.Opcode) is (0, 0x81 or 0x69) && i.Immediate is >= -128 and <= 127) Longer(5);
                    if ((i.Map, i.Opcode, i.Extension) == (0, 0x81, 4) && !i.Memory && value is 0xFF or 0xFFFF) Longer(6);
                    if ((i.Map, i.Opcode) is (0, 0x80 or 0x81 or 0x83) && i.Extension == 7 && !i.Memory && i.Immediate == 0) Longer(7);
                    if ((i.Map, i.Opcode) is (0, 0x69 or 0x6B) && i.Immediate > 1 && (i.Immediate & (i.Immediate - 1)) == 0) Longer(8);
                }
            }
        }
        // The shapes of the held numbers, by the same rule and the same count as above.
        var shapes = Front.Tally([.. held.Select(h => h.Value)]).Rows.ToDictionary(r => r.Value, r => r.Shape);
        foreach (var (value, name) in wideSingle) {
            if (shapes[value] == 2) longs[3][name] = longs[3].GetValueOrDefault(name) + 1;
            if (shapes[value] == 3) longs[4][name] = longs[4].GetValueOrDefault(name) + 1;
        }
        say("");
        say($"What the machine code of {N(placed)} functions ({N(bytes)} bytes) holds, counted from its instructions: every number that an instruction holds, by the bytes that hold it and by its shape in the width of the operation.");
        say("Offsets into memory, the targets of jumps and calls and the controls of vector instructions are not counted, and no constant is followed to the instruction that carries it.");
        say("");
        say($"{"shape",-22} {"8 bits",9} {"32 bits",9} {"64 bits",9} {"all",9} {"share",7}");
        for (var k = 0; k < Shapes.Length; k++) {
            int Of(int size) => held.Count(h => shapes[h.Value] == k && h.Bytes == size);
            var all = held.Count(h => shapes[h.Value] == k);
            say($"{Shapes[k],-22} {N(Of(1)),9} {N(Of(4)),9} {N(Of(8)),9} {N(all),9} {Share(all, held.Count),7}");
        }
        say($"{"all",-22} {N(held.Count(h => h.Bytes == 1)),9} {N(held.Count(h => h.Bytes == 4)),9} {N(held.Count(h => h.Bytes == 8)),9} {N(held.Count),9}");
        say($"Of those that are every bit below one, {N(held.Count(h => h.Whole))} are every bit of their width (-1).");
        say("The instructions that hold each shape most:");
        for (var k = 0; k < Shapes.Length; k++) {
            var most5 = by.Where(b => shapes[b.Key.Value] == k).GroupBy(b => b.Key.Mnemonic).Select(g => (g.Key, Count: g.Sum(b => b.Value))).OrderByDescending(g => g.Count).ThenBy(g => g.Key, StringComparer.Ordinal).Take(6);
            say($"  {Shapes[k],-22} {string.Join(", ", most5.Select(g => $"{g.Key} {N(g.Count)}"))}");
        }
        say("");
        say("Forms that make or use a number without holding it:");
        say($"  {N(zeroed),7}  `xor r, r` for 0");
        say($"  {N(tested),7}  `test r, r` against 0");
        say($"  {N(sets),7}  `setcc` for the 0 or 1 of a comparison");
        say($"  {N(scaled),7}  `lea` with a scale of 2, 4 or 8, a single bit");
        say($"  {N(extended),7}  `movzx` for the low 8 or 16 bits");
        say($"  {N(low),7}  `bzhi` for every bit below one");
        say($"  {N(tables),7}  numbers read from a table beside the code, {N(vectorTables)} vectors, and {N(addresses)} addresses of tables");
        if (unread > 0) say($"  The code of {N(unread)} functions was read only up to an instruction that the reader does not know.");

        // ---- where the form is longer than the shape needs
        var cases = Long.Select((l, k) => (l.Name, l.Instead, Count: longs[k].Values.Sum(), In: longs[k])).Where(c => c.Count > 0).OrderByDescending(c => c.Count).ToList();
        say("");
        if (cases.Count == 0) {
            say("No place was found where the code is longer than its numbers need.");
            return [];
        }
        say("Where the code is longer than its numbers need, most frequent first, each with the function that has most of it:");
        foreach (var c in cases.Take(most)) {
            var (place, times) = c.In.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, x.Value)).First();
            say($"  {N(c.Count),7}  {c.Name} in {N(c.In.Count)} {(c.In.Count == 1 ? "function" : "functions")}; {c.Instead}. Most in {place} ({N(times)}).");
        }
        return [];
    }
}
