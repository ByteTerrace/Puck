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
/// <c>src/compiler/held.puck</c> counts those (<see cref="Front.Holding"/>). The shape of a value is that of <c>Numbers.shape</c> in
/// <c>src/compiler/numbers.puck</c>, which counts the constants (<see cref="Front.Tally"/>). A held number is shaped in the width of
/// its operation, so that <c>-1</c> in a 32-bit operation is every bit below one, as <c>0xFFFFFFFF</c> is where it is written; how many
/// of those are every bit of their width is said beside the table.
/// </remarks>
public static class MadeNumbers {
    /// <summary>The shapes by their number in <c>Numbers.Shape</c>.</summary>
    static readonly string[] Shapes = ["0", "1", "another single bit", "every bit below one", "none of these"];

    /// <summary>A form that is longer than its number needs, by its shape or because the function holds the number already, and what would do, in the order of <c>Held.Case</c>.</summary>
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
        var (found, placed, bytes) = (new Front.Found(), 0, 0L);
        var longs = Long.Select(_ => new Dictionary<string, int>(StringComparer.Ordinal)).ToArray();
        var by = new Dictionary<(string Mnemonic, int Shape), int>();
        foreach (var m in modules) {
            if ((upper ? m.Machines?.Upper : m.Machines?.Low) is not { } code) continue;
            var (longer, holders) = Front.Holding(code.Text, code.Functions, ref found);
            foreach (var h in holders) by[(h.Mnemonic, h.Shape)] = by.GetValueOrDefault((h.Mnemonic, h.Shape)) + h.Count;
            for (var f = 0; f < code.Functions.Count; f++) {
                placed++;
                bytes += code.Functions[f].Size;
                for (var c = 0; c < Front.Cases; c++) {
                    if (longer[Front.Cases * f + c] is > 0 and var times) longs[c][$"{m.Name}.{code.Functions[f].Name}"] = (int)times;
                }
            }
        }
        // The numbers of a shape that 1, 4 or 8 bytes hold, by the place of those bytes among the three.
        var held = new int[Shapes.Length, 3];
        unsafe {
            for (var k = 0; k < held.Length; k++) held[k / 3, k % 3] = (int)found.Held[k];
        }
        int Shaped(int shape) => held[shape, 0] + held[shape, 1] + held[shape, 2];
        int Sized(int size) => Enumerable.Range(0, Shapes.Length).Sum(k => held[k, size]);
        var numbers = Enumerable.Range(0, Shapes.Length).Sum(Shaped);
        say("");
        say($"What the machine code of {N(placed)} functions ({N(bytes)} bytes) holds, counted from its instructions: every number that an instruction holds, by the bytes that hold it and by its shape in the width of the operation.");
        say("Offsets into memory, the targets of jumps and calls and the controls of vector instructions are not counted, and no constant is followed to the instruction that carries it.");
        say("");
        say($"{"shape",-22} {"8 bits",9} {"32 bits",9} {"64 bits",9} {"all",9} {"share",7}");
        for (var k = 0; k < Shapes.Length; k++) {
            say($"{Shapes[k],-22} {N(held[k, 0]),9} {N(held[k, 1]),9} {N(held[k, 2]),9} {N(Shaped(k)),9} {Share(Shaped(k), numbers),7}");
        }
        say($"{"all",-22} {N(Sized(0)),9} {N(Sized(1)),9} {N(Sized(2)),9} {N(numbers),9}");
        say($"Of those that are every bit below one, {N(found.Whole)} are every bit of their width (-1).");
        say("The instructions that hold each shape most:");
        for (var k = 0; k < Shapes.Length; k++) {
            var most5 = by.Where(b => b.Key.Shape == k).Select(b => (b.Key.Mnemonic, Count: b.Value)).OrderByDescending(g => g.Count).ThenBy(g => g.Mnemonic, StringComparer.Ordinal).Take(6);
            say($"  {Shapes[k],-22} {string.Join(", ", most5.Select(g => $"{g.Mnemonic} {N(g.Count)}"))}");
        }
        say("");
        say("Forms that make or use a number without holding it:");
        say($"  {N(found.Zeroed),7}  `xor r, r` for 0");
        say($"  {N(found.Tested),7}  `test r, r` against 0");
        say($"  {N(found.Sets),7}  `setcc` for the 0 or 1 of a comparison");
        say($"  {N(found.Scaled),7}  `lea` with a scale of 2, 4 or 8, a single bit");
        say($"  {N(found.Extended),7}  `movzx` for the low 8 or 16 bits");
        say($"  {N(found.Low),7}  `bzhi` for every bit below one");
        say($"  {N(found.Tables),7}  numbers read from a table beside the code, {N(found.VectorTables)} vectors, and {N(found.Addresses)} addresses of tables");
        if (found.Unread > 0) say($"  The code of {N(found.Unread)} functions was read only up to an instruction that the reader does not know.");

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
