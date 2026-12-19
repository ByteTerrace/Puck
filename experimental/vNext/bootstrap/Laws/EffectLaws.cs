using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>What code of each effect holds and calls (spec/pir.md §4, spec/lang.md §5 and §9), asked of every case there is.</summary>
public static class EffectLaws {
    static readonly string[] All = ["pure", "sim", "floats", "present", "node", "gpu"];
    const string Cpu = "pure sim floats present node", Node = "node";

    static readonly (string Instruction, string In)[] Holds = [
        ("%x = const float32 1", "floats present node gpu"), ("%x = load u32, %p + 0", "sim present node"), ("store %one, %p + 0", "sim present node"),
        ("%x = const u64 1", Cpu), ("%x = const fixed64 1", Cpu), ("%x = lookup u32, @t, %one", Cpu), ("%x = rem %two, %two", Cpu), ("%x = rem %one, %one", $"{Cpu} gpu"),
        ("%x = mul.wide %w, %w", Cpu), ("%x = clmul %w, %w", Cpu), ("%x = crc32 %one, %w", Cpu), ("%x, %y = add.carry %w, %w, %no", Cpu),
        ("%x = const ptr null", Cpu), ("%x = address @t", "sim present node"), ("%x = stack 16", Node), ("%x = address @c", Node), ("%x = convert u64, %p", Node), ("%x = convert ptr, %w", Node),
        ("%x = atomic.add u32, %p + 0, %one", Node), ("%x = callptr puck %p() -> (u32)", Node), ("%x = cpuid %one, %one", Node), ("%x = xcr0", Node),
        ("%x = sha256.rnds2 %v, %v, %v", Node), ("%x = sha256.msg1 %v, %v", Node), ("%x = sha256.msg2 %v, %v", Node),
    ];

    static readonly Dictionary<string, string> Calls = new() {
        ["pure"] = "pure", ["sim"] = "pure sim", ["floats"] = "pure floats", ["present"] = "pure sim floats present", ["node"] = Cpu, ["gpu"] = "pure floats gpu",
    };

    static bool Has(string list, string effect) => list.Split(' ').Contains(effect);

    static void Ask(bool may, string text) {
        string? refused = null;
        try {
            Verifier.Verify(Parser.Parse($"module m\n\ntable @t u32 [1, 2]\n\ncell @c\n\n{text}"));
        } catch (Refusal r) {
            refused = r.Code;
        }
        Assert.True(may ? refused is null : refused is "PIR08" or "PIR09" or "PIR11", $"{(may ? "holds" : "is refused")}, not {refused ?? "taken"}:\n{text}");
    }

    /// <summary>A function with one instruction and the constants that it needs, and no others: they have types too.</summary>
    static string Body(string name, string effect, string instruction) {
        var given = new[] { ("%one", "const u32 1"), ("%two", "const i32 2"), ("%w", "const u64 1"), ("%no", "const bool false"), ("%v", "const u32x4 (1, 2, 3, 4)") };
        return $"fn @{name}({(instruction.Contains("%p", StringComparison.Ordinal) ? "%p: ptr" : "")}) -> () effect {effect} {{\n"
            + string.Concat(given.Where(g => instruction.Contains(g.Item1, StringComparison.Ordinal)).Select(g => $"  {g.Item1} = {g.Item2}\n")) + $"  {instruction}\n  return\n}}\n";
    }

    [Law("pir/effects")]
    public static void Verified() {
        foreach (var effect in All) {
            foreach (var (instruction, list) in Holds) {
                Ask(Has(list, effect), Body("f", effect, instruction));
                // The GPU takes a helper's code, and the helper's helper's, so its rule is theirs.
                if (Has("pure floats", effect) && Has(list, effect)) {
                    Ask(Has(list, "gpu"), $"{Body("h", effect, instruction)}\n{Body("g", effect, "call @h() -> ()")}\n{Body("f", "gpu", "call @g() -> ()")}");
                }
            }
            foreach (var callee in All) {
                Ask(Has(Calls[effect], callee), $"{Body("g", callee, "%x = const u32 1")}\n{Body("f", effect, "call @g() -> ()")}");
                Ask(effect != "gpu" && Has(Calls[effect], callee), $"extern @g puck \"M\" \"g\" () -> () effect {callee}\n\n{Body("f", effect, "call @g() -> ()")}");
                Ask(effect == Node && callee == Node, $"extern @g win64 \"k.dll\" \"g\" () -> () effect {callee}\n\n{Body("f", effect, "call @g() -> ()")}");
            }
        }
    }

    // ---- the language

    [Flags]
    enum Fact { None = 0, Floats = 1, Node = 2, Wide = 4, Views = 8 }

    /// <summary>A number from a number, and what it does beside.</summary>
    static readonly (string Of, Fact Does)[] Does = [
        ("$ & 7", Fact.None), ("if float32($) > 0.5 then 1 else 0", Fact.Floats), ("if float32(3) > 0.5 then $ else 0", Fact.Floats), ("i32(i64($) & 1)", Fact.Wide), ("i32(clmul(3, 5) & 1)", Fact.Wide), ("i32(crc32(3, 5) & 1)", Fact.Wide), ("i32(load(u32, four) & 1)", Fact.Views), ("i32(load(u32, null) & 1)", Fact.Node),
        ("i32(load(u32, stack(16)) & 1)", Fact.Node), ("i32(load(u32x4, null).x & 1)", Fact.Node), ("i32(cpuid(leaf = 0, subleaf = 0).x & 1)", Fact.Node), ("i32(wrap(u32(xcr0())) & 1)", Fact.Node),
        ("i32(sha256_rnds2(hgdc = (1, 2, 3, 4), feba = (1, 2, 3, 4), words = (1, 2, 3, 4)).x & 1)", Fact.Node), ("i32(sha256_msg1(words = (1, 2, 3, 4), next = (1, 2, 3, 4)).x & 1)", Fact.Node), ("i32(sha256_msg2(words = (1, 2, 3, 4), last = (1, 2, 3, 4)).x & 1)", Fact.Node),
        ("if float32($) > 0.5 then i32(load(u32, null) & 1) else 0", Fact.Floats | Fact.Node),
    ];

    /// <summary>How one function reaches the next: in its module, through an import, or through an interface that says pure or does not.</summary>
    enum Hop { Here, Import, Pure, Interface }

    static readonly (string Name, string Argument, string Text)[] Callers = [
        ("tick", "n", "tick { n = $ }"), ("migrate", "5", "migrate { n = $ }"),
        ("shader", "i", "pass p: graphics(screen, clear = (0, 0, 0, 1)) {\n  vertex(i: vertex_index) -> position { (corner(i), 0, float32($)) }\n  fragment -> color0 { (1, 1, 1, 1) }\n  draw 3\n}"),
    ];

    /// <summary>
    /// Whatever a tick, a migrate or a shader reaches, at once or through functions, modules and interfaces, it is refused for what it may not
    /// do and for nothing else, and the fix offered makes a program that checks.
    /// </summary>
    [Law("front/effects")]
    public static void Inferred() {
        IEnumerable<Hop[]> chains = [[], .. Enum.GetValues<Hop>().Select(h => new[] { h }), .. Enum.GetValues<Hop>().SelectMany(a => Enum.GetValues<Hop>().Select(b => new[] { a, b }))];
        foreach (var chain in chains) {
            foreach (var (of, does) in Does) {
                foreach (var (caller, argument, text) in Callers) {
                    var (program, reached, outside, wider) = Program(chain, of, does);
                    program += $"state {{ n: i32 = 0 }}\n{text.Replace("$", Reached(chain, of, argument), StringComparison.Ordinal)}\n";
                    var (floats, node) = (reached.HasFlag(Fact.Floats), reached.HasFlag(Fact.Node));
                    // Its own code is told of both, a call of the worse.
                    var want = caller == "shader" ? outside || node || (reached & (Fact.Wide | Fact.Views)) != 0 ? "E003" : ""
                        : floats && node && chain.Length == 0 ? "E001 E002" : node ? "E002" : floats ? "E001" : "";
                    want = wider ? $"E010 {want}".Trim() : want;
                    var c = FrontLaws.Compile(program);
                    Assert.Equal(want, string.Join(' ', c.Diagnostics.Select(d => d.Code).Distinct()), $"{program}\n{string.Join("\n", c.Diagnostics)}");
                    Assert.True(wider || FrontLaws.Fixed(program).Last.Succeeded, $"the fix makes a program that checks:\n{program}");
                }
            }
        }
    }

    const string Table = "const four: [u8; 4] = (1, 2, 3, 4)\n";

    static string Reached(Hop[] chain, string of, string argument) {
        var last = chain.Length - 1;
        return last < 0 ? of.Replace("$", argument, StringComparison.Ordinal) : $"{chain[last] switch { Hop.Here => "", Hop.Import => $"M{last}.", _ => $"I{last}." }}f{last}(a = {argument})";
    }

    /// <summary>The functions of a chain, from the one that does something to the module that the caller goes in; what the caller reaches by them, and whether an interface says less.</summary>
    static (string Program, Fact Reached, bool Outside, bool Wider) Program(Hop[] chain, string of, Fact does) {
        var (done, imports, module, outside, wider) = ("", "", "", false, false);
        for (var i = 0; i < chain.Length; i++) {
            var function = $"fn f{i}(a: i32) -> i32 {{ return {Reached(chain[..i], of, "a")} }}\n";
            if (chain[i] == Hop.Here) {
                module += function;
                continue;
            }
            var declared = chain[i] != Hop.Import;
            done += (declared ? $"interface I{i} {{\n  fn f{i}(a: i32) -> i32{(chain[i] == Hop.Pure ? " pure" : "")}\n  cost {{ operations {65536 << 2 * i}, stack {256 << 2 * i} KiB }}\n}}\n" : "")
                + $"module M{i}{(declared ? $" implements I{i}" : "")}\n{imports}{Table}{module}export {function}";
            wider |= chain[i] == Hop.Pure && (does & (Fact.Node | Fact.Floats)) != 0;
            does = chain[i] switch { Hop.Pure => Fact.None, Hop.Interface => Fact.Node, _ => does };
            (imports, module, outside) = ($"import {(declared ? "I" : "M")}{i}\n", "", true);
        }
        return ($"{done}module Main\n{imports}{Table}{module}", does, outside, wider);
    }
}
