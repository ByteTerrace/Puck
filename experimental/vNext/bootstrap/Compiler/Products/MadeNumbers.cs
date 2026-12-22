using System.Globalization;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The part of <c>puckc uses numbers [--upper]</c> that the code says: the numbers that the back end sees, beside those that the sources write,
/// and what the machine code does with each shape of them. It is a report: it decides nothing and changes no code.
/// </summary>
/// <remarks>
/// The constants are those of each module's PIR after the passes that run before instructions are chosen. What becomes of them is
/// counted from the emitted instructions alone, since a constant is not followed to the instruction that carries it: every number
/// that an instruction holds, by the bytes that hold it and by its shape, and the forms that make or use a number without holding it.
/// <c>src/compiler/held.puck</c> counts those (<see cref="Front.Holding"/>). The shape of a value is that of <c>Uses.shape</c> in
/// <c>src/compiler/uses.puck</c>, which counts the constants (<see cref="Front.Tally"/>). A held number is shaped in the width of
/// its operation, so that <c>-1</c> in a 32-bit operation is every bit below one, as <c>0xFFFFFFFF</c> is where it is written; how many
/// of those are every bit of their width is said beside the table.
/// </remarks>
internal sealed class MadeNumbers {
    /// <summary>The shapes by their number in <c>Uses.Shape</c>.</summary>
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

    /// <summary>What the numbers are of.</summary>
    public required string Scope { get; init; }
    /// <summary>How often the code holds each number, after the passes.</summary>
    public required IReadOnlyDictionary<ulong, int> Values { get; init; }
    /// <summary>The same by shape.</summary>
    public required IReadOnlyList<int> ByShape { get; init; }
    internal required Front.Found Found { get; init; }
    public required Dictionary<string, int>[] Longs { get; init; }
    public required Dictionary<(string Mnemonic, int Shape), int> By { get; init; }

    /// <summary>Compiles what <paramref name="paths"/> name, or the standard library for none, and counts.</summary>
    public static IReadOnlyList<Diagnostic> Of(IReadOnlyList<string> paths, bool upper, out MadeNumbers counted) {
        var (tier, end) = upper ? (Tier.Upper, "upper target") : (Tier.Low, "baseline target");
        var files = Files.Find(paths.Count > 0 ? paths : [Programs.Standard!]);
        var root = Files.Root(files);
        var sources = files.Select(f => Files.Read(root, f)).ToList();
        var made = new Session().Compile(sources, false);
        if (made.All.Count > 0) {
            counted = null!;
            return made.All;
        }
        // The modules that were asked for: those of the paths, and not the standard ones that they import, unless only those were given.
        var given = made.Modules.Values.Where(m => m.Symbol is { Source.Standard: false }).ToList();
        var modules = (given.Count > 0 ? given : [.. made.Modules.Values]).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();

        // ---- the constants of the PIR after the passes
        var values = new List<(ulong, string, ulong?, int)>();
        var (functions, vectors, floats, past, failed) = (0, 0, 0, 0, 0);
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
                    else values.Add(((ulong)(c.Lanes[0] & ulong.MaxValue), "", null, 1));
                }
            }
        }
        // ---- what the machine code holds, by size and shape
        var (found, placed, bytes) = (new Front.Found(), 0, 0L);
        var longs = Long.Select(_ => new Dictionary<string, int>(StringComparer.Ordinal)).ToArray();
        var by = new Dictionary<(string Mnemonic, int Shape), int>();
        foreach (var m in modules) {
            if ((upper ? m.Machines?.Upper : m.Machines?.Low) is not { } code) continue;
            PlacedFunction[] standing = [.. code.Standing];
            var (longer, holders) = Front.Holding(code.Text, standing, ref found);
            foreach (var h in holders) by[(h.Mnemonic, h.Shape)] = by.GetValueOrDefault((h.Mnemonic, h.Shape)) + h.Count;
            for (var f = 0; f < standing.Length; f++) {
                placed++;
                bytes += standing[f].Size;
                for (var c = 0; c < Front.Cases; c++) {
                    if (longer[Front.Cases * f + c] is > 0 and var times) longs[c][$"{m.Name}.{standing[f].Name}"] = (int)times;
                }
            }
        }
        var tallied = Front.Tally(values);
        counted = new() {
            Scope = $"{N(tallied.Uses)} constants in {N(functions)} functions of {(paths.Count > 0 ? "these modules" : "the standard library")} for the {end}, each module by itself, without {N(vectors)} vectors, {N(floats)} floating-point numbers and {N(past)} past 64 bits{(failed > 0 ? $", and without {N(failed)} functions that the passes refused by themselves" : "")}",
            Values = tallied.Rows.ToDictionary(r => r.Worth, r => r.All.Count), ByShape = tallied.Shapes, Found = found, Longs = longs, By = by, Placed = placed, Bytes = bytes,
        };
        return [];
    }

    public required int Placed { get; init; }
    public required long Bytes { get; init; }
    static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    static string Share(long part, long whole) => (100.0 * part / Math.Max(1, whole)).ToString("F1", CultureInfo.InvariantCulture) + "%";

    /// <summary>Prints the shapes, with how often each is <paramref name="written"/>, and the places where the code is longer than its numbers need.</summary>
    public unsafe void Say(IReadOnlyList<int> written, int most, Action<string> say) {
        // The numbers of a shape that 1, 4 or 8 bytes hold, by the place of those bytes among the three.
        var found = Found;
        var held = new int[Shapes.Length, 3];
        for (var k = 0; k < held.Length; k++) held[k / 3, k % 3] = (int)found.Held[k];
        say("");
        say($"By shape: how often each is written and made, and how many instructions hold one in 8, 32 or 64 bits, in the {N(Bytes)} bytes of machine code of {N(Placed)} functions:");
        say($"{"shape",-22} {"written",8} {"share",7} {"made",7} {"share",7} {"8 bits",8} {"32 bits",8} {"64 bits",8}  held most by");
        for (var k = 0; k < Shapes.Length; k++) {
            var holders = By.Where(b => b.Key.Shape == k).Select(b => (b.Key.Mnemonic, Count: b.Value)).OrderByDescending(g => g.Count).ThenBy(g => g.Mnemonic, StringComparer.Ordinal).Take(4);
            say($"{Shapes[k],-22} {N(written[k]),8} {Share(written[k], written.Sum()),7} {N(ByShape[k]),7} {Share(ByShape[k], ByShape.Sum()),7} {N(held[k, 0]),8} {N(held[k, 1]),8} {N(held[k, 2]),8}  {string.Join(", ", holders.Select(g => $"{g.Mnemonic} {N(g.Count)}"))}");
        }
        say("Offsets into memory, the targets of jumps and calls and the controls of vector instructions are not among those, and no constant is followed to the instruction that carries it.");
        say($"No number is held by {N(found.Zeroed)} `xor r, r` for 0, {N(found.Tested)} `test r, r` against 0, {N(found.Sets)} `setcc` for 0 or 1, {N(found.Scaled)} `lea` with a scale of 2, 4 or 8, {N(found.Extended)} `movzx` for the low 8 or 16 bits and {N(found.Low)} `bzhi` for every bit below one."
            + $" Tables beside the code give {N(found.Tables)} numbers and {N(found.VectorTables)} vectors.{(found.Unread > 0 ? $" The code of {N(found.Unread)} functions was read only up to an instruction that the reader does not know." : "")}");

        // ---- where the form is longer than the shape needs
        var cases = Long.Select((l, k) => (l.Name, l.Instead, Count: Longs[k].Values.Sum(), In: Longs[k])).Where(c => c.Count > 0).OrderByDescending(c => c.Count).ToList();
        if (cases.Count == 0) return;
        say("");
        say("Where the code is longer than its numbers need, each with the function that has most of it:");
        foreach (var c in cases.Take(most)) {
            var (place, times) = c.In.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, x.Value)).First();
            say($"  {N(c.Count),7}  {c.Name} in {N(c.In.Count)} {(c.In.Count == 1 ? "function" : "functions")}; {c.Instead}. Most in {place} ({N(times)}).");
        }
    }
}
