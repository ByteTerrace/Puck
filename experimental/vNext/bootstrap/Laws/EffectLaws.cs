namespace Puck.Laws;

// Checks distinct diagnostic codes for the listed expressions across all 0..=2-hop chains (Here, Import, Pure, Interface)
// from tick, migrate and vertex shaders (spec/pir.md §4, spec/lang.md §5 and §9).
public static class EffectLaws {
    [Flags]
    enum Fact { None = 0, Floats = 1, Node = 2, CpuOnly = 4, Views = 8 }

    // Expressions returning an integer, paired with the effects they require.
    static readonly (string Of, Fact Does)[] Does = [
        ("$ & 7", Fact.None), ("if float32($) > 0.5 then 1 else 0", Fact.Floats), ("if float32(3) > 0.5 then $ else 0", Fact.Floats), ("i32(i64($) & 1)", Fact.None),
        ("i32(clmul(3, 5) & 1)", Fact.None), ("i32(crc32(3, 5) & 1)", Fact.None),
        ("i32(clmul(wrap(u64($)), 5) & 1)", Fact.CpuOnly), ("i32(crc32(3, wrap(u64($))) & 1)", Fact.CpuOnly), ("i32(load(u32, four) & 1)", Fact.Views), ("i32(load(u32, null) & 1)", Fact.Node),
        ("i32(load(u32, stack(16)) & 1)", Fact.Node), ("i32(load(u32x4, null).x & 1)", Fact.Node), ("i32(cpuid(leaf = 0, subleaf = 0).x & 1)", Fact.Node), ("i32(wrap(u32(xcr0())) & 1)", Fact.Node),
        ("i32(sha256_rnds2(hgdc = (1, 2, 3, 4), feba = (1, 2, 3, 4), words = (1, 2, 3, 4)).x & 1)", Fact.Node), ("i32(sha256_msg1(words = (1, 2, 3, 4), next = (1, 2, 3, 4)).x & 1)", Fact.Node), ("i32(sha256_msg2(words = (1, 2, 3, 4), last = (1, 2, 3, 4)).x & 1)", Fact.Node),
        ("if float32($) > 0.5 then i32(load(u32, null) & 1) else 0", Fact.Floats | Fact.Node),
    ];

    // Call edge kind: same module, imported module, interface marked pure, or unmarked interface.
    enum Hop { Here, Import, Pure, Interface }

    static readonly (string Name, string Argument, string Text)[] Callers = [
        ("tick", "n", "tick { n = $ }"), ("tick", "n", "tick { n = 0 n += $ }"), ("tick", "n", "tick { seen[$ & 3] *= 1 }"), ("migrate", "5", "migrate { n = $ }"),
        ("shader", "i", "pass p: graphics(screen, clear = (0, 0, 0, 1)) {\n  vertex(i: vertex_index) -> position { (corner(i), 0, float32($)) }\n  fragment -> color0 { (1, 1, 1, 1) }\n  draw 3\n}"),
    ];

    // Verifies that each caller rejects only the effects it forbids and that offered edits produce valid code
    // unless the failure is an interface effect mismatch (E010).
    public static void Inferred() {
        IEnumerable<Hop[]> chains = [[], .. Enum.GetValues<Hop>().Select(h => new[] { h }), .. Enum.GetValues<Hop>().SelectMany(a => Enum.GetValues<Hop>().Select(b => new[] { a, b }))];
        foreach (var chain in chains) {
            foreach (var (of, does) in Does) {
                foreach (var (caller, argument, text) in Callers) {
                    var (program, reached, outside, wider) = Program(chain, of, does);
                    program += $"state {{ n: i32 = 0 seen: [i32; 4] }}\n{text.Replace("$", Reached(chain, of, argument), StringComparison.Ordinal)}\n";
                    var (floats, node) = (reached.HasFlag(Fact.Floats), reached.HasFlag(Fact.Node));
                    // For tick and migrate, expect both float and node errors directly, only the node error through a call.
                    var want = caller == "shader" ? outside || node || (reached & (Fact.CpuOnly | Fact.Views)) != 0 ? "E003" : ""
                        : floats && node && chain.Length == 0 ? "E001 E002" : node ? "E002" : floats ? "E001" : "";
                    want = wider ? $"E010 {want}".Trim() : want;
                    var c = FrontLaws.Compile(program);
                    Assert.Equal(want, string.Join(' ', c.Diagnostics.Select(d => d.Code).Distinct()), $"{program}\n{string.Join("\n", c.Diagnostics)}");
                    Assert.True(wider || FrontLaws.Fixed(program).Last.Succeeded, $"offered fixes did not yield a valid program:\n{program}");
                }
            }
        }
    }

    const string Table = "const four: [u8; 4] = [1, 2, 3, 4]\n";

    static string Reached(Hop[] chain, string of, string argument) {
        var last = chain.Length - 1;
        return last < 0 ? of.Replace("$", argument, StringComparison.Ordinal) : $"{chain[last] switch { Hop.Here => "", Hop.Import => $"M{last}.", Hop.Pure or Hop.Interface => $"I{last}." }}f{last}(a = {argument})";
    }

    // Builds the module chain from the effectful leaf to Main, returning reached effects, whether an interface
    // boundary was crossed, and whether a pure interface hides forbidden effects.
    static (string Program, Fact Reached, bool Outside, bool Wider) Program(Hop[] chain, string of, Fact does) {
        var (done, imports, module, outside, wider) = ("", "", "", false, false);
        for (var i = 0; i < chain.Length; i++) {
            var function = $"fn f{i}(a: i32) -> i32 {{ return {Reached(chain[..i], of, "a")} }}\n";
            if (chain[i] == Hop.Here) {
                module += function;
                continue;
            }
            var declared = chain[i] != Hop.Import;
            done += (declared ? $"interface I{i} {{\n  fn f{i}(a: i32) -> i32{(chain[i] == Hop.Pure ? " pure" : "")}\n}}\n" : "")
                + $"raw module M{i}{(declared ? $" implements I{i}" : "")}\n{imports}{Table}{module}export {function}";
            wider |= chain[i] == Hop.Pure && (does & (Fact.Node | Fact.Floats)) != 0;
            does = chain[i] switch { Hop.Pure => Fact.None, Hop.Interface => Fact.Node, Hop.Here or Hop.Import => does };
            (imports, module, outside) = ($"import {(declared ? "I" : "M")}{i}\n", "", outside || declared);
        }
        return ($"{done}raw module Main\n{imports}{Table}{module}", does, outside, wider);
    }
}
