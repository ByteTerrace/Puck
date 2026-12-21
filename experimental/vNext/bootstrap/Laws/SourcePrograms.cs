using System.Numerics;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Generate Kit and Fuzz (spec/lang.md §10) and require compilation within 80 rounds of edits. For 6 initial
// states, compare final memory from linked PIR with inlined PIR, PIR with range checks and both native builds.
// Compare native return values with linked PIR for work and run. In linked PIR, odd flags mismatches between
// executed matches and equality checks on variants and payloads. No shaders, migrations or world composition.
public static class SourcePrograms {
    // Enum or flag set definition: underlying integer type, variant/flag values, and whether explicitly numbered.
    sealed record Names(string Whole, (string Name, BigInteger Number)[] Values, bool Said = true);

    sealed class Generator(Random rng, bool walks) {
        static readonly string[] Whole = ["i8", "i16", "i32", "i64", "i128", "i256", "u8", "u16", "u32", "u64", "u128", "u256"];
        static readonly string[] Types = [.. Whole, "i32", "u32", "i64", "u64", "fixed64", "fixed64", "fixed32", "bool", "fixed64x2", "u64x4", "Pair", "Hue", "Hue", "Phase", "Mask", "Duo"];
        // Enums and flag set by name: Phase is local to Fuzz; Hue and Mask live in Kit.
        public Dictionary<string, Names> Named { get; } = [];
        // True while generating Kit, which refers to its own declarations unqualified.
        bool kit;
        // True when generated matches assert their chosen arm against == into odd.
        bool asks;
        // True for raw node code operating on a pointer-backed Room struct instead of simulation state.
        readonly bool node = !walks && rng.Next(3) == 0;
        // True when pointer parameter p is in scope.
        bool memory;
        readonly StringBuilder sb = new();
        readonly List<(string Name, string Type, bool Mutable)> scope = [];
        readonly List<(string Name, string Type)> counters = [];
        int next, depth, loops;
        // Variable prefix separating fn-local copies from state fields.
        string own = "";
        const int Items = 8, Numbers = 16;
        const string Arrays = "items: [Item; 8] = 0\n  words: [u64; 16] = 0\n  bytes: [u8; 16] = 0";
        const string TickArrays = "marks: [Mark; 8]\n  grid: [[u8; 8]; 2]";

        string Pick(params string[] a) => a[rng.Next(a.Length)];
        void Line(string s) => sb.Append(' ', 2 * (depth + 1)).Append(s).Append('\n');
        // Qualify symbols imported from Kit when emitting Fuzz.
        string Said(string name) => !kit && name is "Hue" or "Mask" or "Duo" or "hues" or "weights" or "most" or "pick" or "turn" or "hue_of" or "Case" or "same" or "again" ? "Kit." + name : name;

        static BigInteger Low(string whole) => Int.MinOf(Kinds.Named(whole)!.Value);
        static BigInteger High(string whole) => Int.MaxOf(Kinds.Named(whole)!.Value);

        // Distinct discriminant values covering type endpoints, sequential runs, and random values.
        Names Numbered(int count) {
            if (rng.Next(3) == 0) return new Names("u8", [.. Enumerable.Range(0, count).Select(i => ($"k{i}", (BigInteger)i))], Said: false);
            var whole = Pick("i8", "i16", "i32", "i64", "u8", "u16", "u32", "u64");
            var numbers = new List<BigInteger>();
            var at = rng.Next(3) == 0 ? Low(whole) : 0;
            while (numbers.Count < count) {
                at = rng.Next(6) switch {
                    0 => Low(whole), 1 => High(whole), 2 => ((new BigInteger(rng.NextInt64()) << 1) >> rng.Next(64 - 7, 64)) * (whole[0] == 'i' && rng.Next(2) == 0 ? -1 : 1), _ => at + 1,
                };
                if (at >= Low(whole) && at <= High(whole) && !numbers.Contains(at)) numbers.Add(at);
            }
            return new Names(whole, [.. numbers.Select((n, i) => ($"k{i}", n))]);
        }

        // Flag set with none, bit 0, top bit, middle bit, and a combined two-bit flag.
        Names Bits() {
            var whole = Pick("i8", "i32", "i64", "u8", "u16", "u32", "u64");
            var width = int.Parse(whole[1..], System.Globalization.CultureInfo.InvariantCulture);
            BigInteger Bit(int at) => at == width - 1 && whole[0] == 'i' ? Low(whole) : BigInteger.One << at;
            return new Names(whole, [("none", 0), ("k0", Bit(0)), ("k1", Bit(width - 1)), ("k2", Bit(width / 2)), ("k3", Bit(1) + Bit(2))]);
        }

        // Helper converting an integer to a numbered enum, defaulting unknown values to .k0.
        string Made(string named) => named == "Hue" ? Said("hue_of") : "phase_of";
        string Maker(string named) => Named[named] is { Said: true } of ? $"fn {named.ToLowerInvariant()}_of(n: {of.Whole}) -> {named} {{ return {named}(n) else .k0 }}\n" : "";
        // Explicitly numbered enums and flag sets whose values can be converted to/from integers.
        string[] Counted => [.. (kit ? new[] { "Hue", "Mask" } : ["Hue", "Phase", "Mask"]).Where(n => Named[n].Said)];

        string Any(string named) => Named[named] is var of && (named != "Mask" || rng.Next(4) != 0) ? $"{Said(named)}.{of.Values[rng.Next(of.Values.Length)].Name}"
            : $"{Said(named)}({Pick("0", "1", "5", $"{High(of.Whole)}", $"{Low(of.Whole)}")})";

        // Use a loop index, literal, masked u32 or capped u8/u32. Compiler edits repair unproved bounds.
        string Index(int count) {
            var near = scope.Where(v => v.Name[0] == 'i').Select(v => v.Name).ToList();
            if (near.Count > 0 && rng.Next(5) != 0) {
                var i = near[^(1 + rng.Next(Math.Min(2, near.Count)))];
                return rng.Next(6) switch { 0 => $"min({i} + 1, {count - 1})", 1 => $"{i} & {count - 1}", 2 => $"min({i} * 2, {count - 1})", _ => i };
            }
            return rng.Next(3) switch { 0 => rng.Next(count).ToString(), 1 => $"{Value("u32", 1)} & {count - 1}", _ => $"min({Value(Pick("u32", "u8"), 1)}, {count - 1})" };
        }
        // Array element or struct member expression, or null if no array holds this type.
        string? Element(string type) => type switch {
            "u32" => $"block.items[{Index(Items)}].{Pick("flags", "value", "step")}", "i64" => $"block.items[{Index(Items)}].score",
            "u64" => $"block.words[{Index(Numbers)}]", "u8" => rng.Next(2) == 0 ? $"block.bytes[{Index(Numbers)}]" : $"block.items[{Index(Items)}].kind", _ => null,
        };

        string Value(string type, int deep) {
            if (walks && !kit && rng.Next(4) == 0 && Element(type) is { } element) return element;
            var have = scope.Where(v => v.Type == type).Select(v => v.Name).ToList();
            if (deep <= 0 || rng.Next(5) == 0) {
                return have.Count > 0 && rng.Next(4) != 0 ? have[rng.Next(have.Count)] : type switch {
                    "bool" => Pick("true", "false"), "fixed64" or "fixed32" => Pick("0.5", "-2", "0", "3.25", "1000"), "u8" => Pick("0", "1", "7", "255"),
                    "i8" => Pick("0", "1", "-1", "5", "-128", "127"), "i16" => Pick("0", "1", "-1", "300", "-32768", "32767"), "u16" => Pick("0", "1", "255", "65535"),
                    "u32" => Pick("0", "1", "3", "31", "4000000000"), "u64" => Pick("0", "1", "63", "18446744073709551615"),
                    "Hue" or "Phase" or "Mask" => Any(type), "Duo" => $"{Said("Duo")}(hue = {Any("Hue")}, n = {Pick("0", "-1", "7")}, mask = {Any("Mask")})",
                    "fixed64x2" => Pick("(0.5, -2)", "(0, 0)", "(3.25, 1000)"), "u64x4" => Pick("(0, 1, 2, 18446744073709551615)", "(4294967295, 5, 4294967295, 7)"), "Pair" => Pick("Pair(n = 1, f = 0.5, w = 3)", "Pair(n = -1, f = 0, w = 0)"),
                    "u128" => Pick("0", "1", "64", "18446744073709551616", "340282366920938463463374607431768211455"), "i128" => Pick("0", "-1", "64", "-18446744073709551616", "170141183460469231731687303715884105727"),
                    "u256" => Pick("0", "1", "192", "340282366920938463463374607431768211456", $"{Int.MaxOf(Kind.U256)}"), "i256" => Pick("0", "-1", "192", "-340282366920938463463374607431768211456", $"{Int.MaxOf(Kind.I256)}", $"{Int.MinOf(Kind.I256)}"), _ => Pick("0", "1", "-1", "5", "-2147483647", "2147483647"),
                };
            }
            string V(string t) => Value(t, deep - 1);
            if (type is "u32" or "u64" && rng.Next(6) == 0) {
                return rng.Next(2) == 0 ? $"{Pick("rotl", "rotr")}({V(type)}, {V(type)})" : $"{Pick("bswap", "popcount", "lzcnt", "tzcnt")}({V(type)})";
            }
            if (memory && rng.Next(6) == 0 && type is "i64" or "i32" or "fixed64" or "u64" or "Pair" or "u8") {
                return type switch {
                    "i64" => $"Room(p).seats[{V("u32")}]", "i32" => $"Room(p).pairs[{V("u32")}].n", "fixed64" => $"Room(p).pairs[{V("u32")}].f", "u64" => $"Room(p).pairs[{V("u32")}].w", "u8" => $"load(u8, p + {rng.Next(64)})", _ => $"Room(p).pairs[{V("u32")}]",
                };
            }
            if (memory && rng.Next(5) == 0 && type is "Hue" or "Phase" or "Duo") {
                return type switch {
                    "Hue" => Pick($"Room(p).duos[{V("u32")}].hue", $"load({Said("Hue")}, address(Room(p).duos[{V("u32")}].hue))"), "Phase" => $"Room(p).phases[{V("u32")}]", _ => $"Room(p).duos[{V("u32")}]",
                };
            }
            if (rng.Next(12) == 0 && type is "u32" or "i16") return type == "u32" ? Said("most") : $"{Said("weights")}[{V("u32")}]";
            if (rng.Next(9) == 0 && type is "i32" or "fixed64" or "u64") {
                return type == "i32" ? $"({V(kit || rng.Next(2) == 0 ? "Duo" : "Pair")}).n" : kit ? Value(type, 0) : type == "u64" ? $"({V("Pair")}).w" : rng.Next(3) == 0 ? $"({V("Pair")}).f" : $"({V("fixed64x2")}).{Pick("x", "y")}";
            }
            return type switch {
                "fixed64x2" => rng.Next(9) switch {
                    0 or 1 => $"({V("fixed64")}, {V("fixed64")})", 2 => $"({V("fixed64x2")} * {V("fixed64")})", 3 => $"{Pick("min", "max")}({V("fixed64x2")}, {V("fixed64x2")})", 4 => $"clamp({V("fixed64x2")}, (-4, -1), (4, 1))",
                    5 => $"(if {V("bool")} then {V("fixed64x2")} else {V("fixed64x2")})", 6 => Pick($"(-{V("fixed64x2")})", $"abs({V("fixed64x2")})"), 7 => $"({V("fixed64x2")} / {V("fixed64")})", _ => $"({V("fixed64x2")} {Pick("+", "-")} {V("fixed64x2")})",
                },
                // Emit non-native u64x4 operations too; the compiler edit rewrites them lane by lane.
                "u64x4" => (rng.Next(12), Value(type, 0), Value(Pick(type, "u64"), 0)) switch {
                    (0, _, _) => $"({V("u64")}, {V("u64")}, {V("u64")}, {V("u64")})", (1, _, _) => $"(if {V("bool")} then {V(type)} else {V(type)})", (2, var a, _) => $"({a} {Pick("<<", ">>")} {Value("u64", 0)})", (3, var a, var b) => $"({a} {Pick("&", "|", "^")} {b})",
                    (4, var a, var b) => Pick($"{Pick("min", "max")}({a}, {b})", $"(~{a})", $"bswap({a})", $"clamp({a}, 1, 100)"), (5, var a, var b) => $"{Pick("sat", "wrap")}({a} {Pick("+", "-", "*")} {b})",
                    (6, var a, _) => $"({a} {Pick("/", "%")} {Value("u64", 0)})", (7, _, _) => $"wrap({V(type)} + {V(Pick(type, "u64"))})", (8, _, _) => $"(({V(type)} & 4294967295) * ({V(type)} >> {rng.Next(32, 64)}))",
                    (9, _, _) when scope.Where(v => v.Type == type).Select(v => v.Name).FirstOrDefault() is { } v => $"({string.Join(", ", Enumerable.Range(0, 4).Select(_ => $"{v}.{Pick("x", "y", "z", "w")}"))})",
                    (10, _, _) => $"({V(type)} {Pick("&", "^")} {V(Pick(type, "u64"))})", _ => $"({V(type)} {Pick("<<", ">>")} {rng.Next(64)})",
                },
                "Hue" or "Phase" => rng.Next(kit ? 5 : 7) switch {
                    0 or 1 => $"(if {V("bool")} then {V(type)} else {V(type)})", 2 when Named[type].Said => $"{Made(type)}({V(Named[type].Whole)})", 3 => $"{(type == "Hue" ? Said("hues") : "phases")}[{V("u32")}]",
                    4 when type == "Hue" => $"({V("Duo")}).hue", 5 when type == "Hue" => $"{Said("pick")}({V("Hue")}, {V("Mask")}, {V("i32")})", _ => Value(type, 0),
                },
                "Mask" => rng.Next(8) switch {
                    0 => $"(if {V("bool")} then {V("Mask")} else {V("Mask")})", 1 => $"{Said("Mask")}({V(Named["Mask"].Whole)})", 2 => $"(~{V("Mask")})", 3 => $"({V("Duo")}).mask", _ => $"({V("Mask")} {Pick("&", "|", "^")} {V("Mask")})",
                },
                "Duo" => rng.Next(4) == 0 ? $"(if {V("bool")} then {V("Duo")} else {V("Duo")})" : $"{Said("Duo")}(hue = {V("Hue")}, n = {V("i32")}, mask = {V("Mask")})",
                "Pair" => rng.Next(4) == 0 ? $"(if {V("bool")} then {V("Pair")} else {V("Pair")})" : $"Pair(n = {V("i32")}, f = {V("fixed64")}, w = {V("u64")})",
                "bool" => rng.Next(7) switch {
                    5 => Pick(kit ? ["Hue", "Mask"] : ["Hue", "Phase", "Mask"]) is var e ? $"({V(e)} {Pick("==", "!=")} {V(e)})" : "", 6 => $"({V("Mask")} & {V("Mask")} {Pick("==", "!=")} {Said("Mask")}.none)",
                    4 => $"add_carry(a = {V("u64")}, b = {V("u64")}, carry = {V("bool")}).carry",
                    0 => $"({V("bool")} and {V("bool")})", 1 => $"({V("bool")} or {V("bool")})", 2 => $"(not {V("bool")})",
                    _ => Pick([.. Whole, "i32", "u32", "fixed64", "fixed64", "fixed32"]) is var t ? $"({V(t)} {Pick("<", "<=", ">", ">=", "==", "!=")} {V(t)})" : "",
                },
                "fixed64" => rng.Next(10) switch {
                    0 => $"clamp({V("fixed64")}, -4, 4)", 1 => $"({V("fixed64")} / {V("fixed64")})", 2 => $"fixed64({V(Pick(Whole))})", 3 => $"abs({V("fixed64")})",
                    4 => $"(if {V("bool")} then {V("fixed64")} else {V("fixed64")})", 5 => $"{Pick("min", "max")}({V("fixed64")}, {V("fixed64")})", 6 => $"(-{V("fixed64")})", 7 => $"fixed64({V("fixed32")})",
                    _ => $"({V("fixed64")} {Pick("+", "-", "*")} {V("fixed64")})",
                },
                // Fixed-point 32-bit arithmetic requires widening to fixed64 first (T005).
                "fixed32" => rng.Next(6) switch {
                    0 => $"clamp({V("fixed32")}, -4, 4)", 1 => $"{Pick("min", "max")}({V("fixed32")}, {V("fixed32")})", 2 => $"(if {V("bool")} then {V("fixed32")} else {V("fixed32")})", 3 => $"abs({V("fixed32")})",
                    _ => $"fixed32({V("fixed64")})",
                },
                _ => rng.Next(18) switch {
                    16 => Pick(Counted) is var of ? Pick($"{type}({V(of)})", $"wrap({type}({V(of)}))", $"sat({type}({V(of)}))") : "",
                    // Enum discriminants are valid array indices only when the converted integer is proved in bounds.
                    17 when type == "u32" && scope.Where(v => v.Type is "Hue" or "Phase" && Named[v.Type].Said).Select(v => (v.Name, Named[v.Type].Whole)).ToList() is { Count: > 0 } all && all[rng.Next(all.Count)] is var (n, whole) =>
                        $"(if {whole}({n}) {Pick("<", "<=")} {rng.Next(1, 6)}{(whole[0] == 'i' ? $" and {whole}({n}) >= {rng.Next(-1, 2)}" : "")} then primes[{whole}({n})] else {V(type)})",
                    0 => $"({V(type)} / {V(type)})", 1 => $"({V(type)} % {V(type)})", 2 => $"({V(type)} {Pick("<<", ">>")} {V(type)})", 3 => $"({V(type)} {Pick("&", "|", "^")} {V(type)})",
                    4 => $"wrap({V(type)} {Pick("+", "-", "*")} {V(type)})", 5 => $"sat({V(type)} {Pick("+", "-", "*")} {V(type)})", 6 => $"{Pick("min", "max")}({V(type)}, {V(type)})",
                    7 => $"(if {V("bool")} then {V(type)} else {V(type)})", 8 when type == "i64" => $"{Pick("round", "floor")}({V("fixed64")})", 8 when type == "u32" => Pick($"primes[{V("u32")}]", $"crc32({V("u32")}, {V("u64")})"),
                    8 when type == "u128" => $"{Pick("mul_wide", "clmul")}({V("u64")}, {V("u64")})", 8 when type == "i128" => $"mul_wide({V("i64")}, {V("i64")})",
                    8 when type == "u64" => $"sub_borrow(a = {V("u64")}, b = {V("u64")}, borrow = {V("bool")}).difference", 8 => $"sat({Pick("round", "floor")}({V("fixed64")}))",
                    9 or 10 => Pick([.. Whole.Where(w => w != type)]) is var from ? Pick($"{type}({V(from)})", $"wrap({type}({V(from)}))", $"sat({type}({V(from)}))") : "",
                    11 => $"clamp({V(type)}, 1, 100)", 12 => $"clamp({V(type)}, {V(type)}, {V(type)})", 13 => type[0] == 'i' ? Pick($"abs({V(type)})", $"(-{V(type)})") : $"(~{V(type)})",
                    _ => $"({V(type)} {Pick("+", "-", "*")} {V(type)})",
                },
            };
        }

        // Match statement that may omit a variant until fixed; optionally verifies arm selection against ==.
        void Match() {
            var type = kit || rng.Next(2) == 0 ? "Hue" : "Phase";
            var held = scope.Where(v => v.Type == type).Select(v => v.Name).ToList();
            var subject = held.Count > 0 && rng.Next(2) == 0 ? held[rng.Next(held.Count)] : Value(type, 2);
            var (was, arm) = ($"s{next}", $"arm{next++}");
            Line($"let {was} = {subject}");
            Line($"var {arm}: u32 = 0");
            Line($"match {Pick(was, subject)} {{");
            var left = Named[type].Values.Select(v => v.Name).OrderBy(_ => rng.Next()).ToList();
            if (rng.Next(6) == 0) left.RemoveAt(0);
            var arms = new List<string[]>();
            while (left.Count > 0) {
                var take = Math.Min(left.Count, rng.Next(1, 4));
                arms.Add([.. left.Take(take)]);
                left.RemoveRange(0, take);
            }
            for (var i = 0; i < arms.Count; i++) {
                Line($"{string.Join(", ", arms[i])} {{ {arm} = {i + 1}");
                Block(i < 4 ? rng.Next(0, 3) : 0);
                Line("}");
            }
            Line("}");
            if (asks) {
                string Is(IEnumerable<string> names) => string.Join(" or ", names.Select(n => $"{was} == {Said(type)}.{n}"));
                for (var i = 0; i < arms.Count; i++) Line($"if ({Is(arms[i])}) != ({arm} == {i + 1}) {{ {own}odd = true }}");
            }
        }

        // Payload variant names and types for Kit.Case.
        static readonly (string Name, string Type)[] Cases = [("small", "i8"), ("half", "i16"), ("whole", "u32"), ("long", "i64"), ("wide", "i128"), ("part", "fixed32"), ("real", "fixed64"), ("spot", "fixed64x2"), ("flag", "bool"), ("tone", "Hue"), ("duo", "Duo")];

        // Check that a payload survives construction and extraction, sometimes via Kit.same or Kit.again.
        void Kept() {
            var (name, type) = Cases[rng.Next(Cases.Length)];
            var n = next++;
            Line($"let w{n}: {Said(type)} = {Value(type, 1)}");
            Line($"let k{n}: {Said("Case")} = {Pick($".{name}(w{n})", $"{Said("same")}(of = .{name}(w{n}))", $"{Said("again")}(of = .{name}(w{n})) else .none")}");
            Line($"if k{n} != .{name}(w{n}) or k{n} == .none {{ {own}odd = true }}");
            Line($"match k{n} {{");
            Line($"  {name}(v{n}) {{ if {(type switch { "fixed64x2" => $"v{n}.x != w{n}.x or v{n}.y != w{n}.y", "Duo" => $"v{n}.hue != w{n}.hue or v{n}.n != w{n}.n or v{n}.mask != w{n}.mask", _ => $"v{n} != w{n}" })} {{ {own}odd = true }} }}");
            Line($"  {string.Join(", ", Cases.Select(c => c.Name).Where(c => c != name).Append("none"))} {{ {own}odd = true }}");
            Line("}");
        }

        // Declare a variable modified only by steps inside loops so its range follows from iteration counts.
        void Counter() {
            var (name, type) = ($"n{next++}", Pick("u32", "i64", "fixed64"));
            Line($"var {name}: {type} = {Pick("0", "3")}");
            scope.Add((name, type, false));
            counters.Add((name, type));
        }

        void Statement() {
            if (loops > 0 && counters.Count > 0 && rng.Next(4) == 0) {
                var (name, type) = counters[rng.Next(counters.Count)];
                Line($"{name} = {name} {(type == "u32" ? "+" : Pick("+", "-"))} {(type == "fixed64" ? $"clamp({Value(type, 1)}, -1, 2) * {Pick("0.625", "1")}" : Pick("1", "2", $"({Value(type, 1)} & 7)"))}");
                return;
            }
            if (asks && depth < 3 && rng.Next(12) == 0) {
                Kept();
                return;
            }
            if (walks && !kit && rng.Next(3) == 0) {
                var type = Pick("u32", "u32", "i64", "u64", "u8");
                var to = Element(type)!;
                Line(rng.Next(5) switch {
                    0 => $"{to} = wrap({to} {Pick("+", "-", "*")} {Value(type, 1)})", 1 => $"raise(item = &block.items[{Index(Items)}], by = {Value("u32", 1)})",
                    2 => $"if {Element("u32")} & {Pick("1", "4", "128", "65535")} {Pick("!=", "==")} 0 {{ {to} = {Value(type, 1)} }}", _ => $"{to} = {Value(type, 2)}",
                });
                return;
            }
            if (memory && rng.Next(8) == 0) {
                Line(rng.Next(6) switch {
                    0 => $"Room(p).duos[{Value("u32", 2)}].{Pick($"hue = {Value("Hue", 2)}", $"mask = {Value("Mask", 2)}", $"n = {Value("i32", 2)}")}", 1 => $"Room(p).duos[{Value("u32", 1)}] = {Value("Duo", 2)}", 2 => $"Room(p).phases[{Value("u32", 2)}] = {Value("Phase", 2)}",
                    3 when Named["Phase"].Whole is "u32" or "u64" && Named["Phase"].Said => $"{Pick("", "let x" + next++ + " = ")}atomic_exchange(Phase, address(Room(p).phases[{Value("u32", 1)}]), {Value("Phase", 2)})",
                    4 => $"store({Said("Hue")}, address(Room(p).duos[{Value("u32", 1)}].hue), {Value("Hue", 2)})", _ => $"if {Said("turn")}(&Room(p).duos[{Value("u32", 1)}], {Value("i32", 1)}) {{ {own}odd = true }}",
                });
                return;
            }
            if (memory && rng.Next(5) == 0) {
                Line(rng.Next(6) switch {
                    0 => $"Room(p).seats[{Value("u32", 2)}] = {Value("i64", 2)}", 1 => $"Room(p).pairs[{Value("u32", 2)}].n = {Value("i32", 2)}", 2 => $"Room(p).pairs[{Value("u32", 1)}] = {Value("Pair", 2)}",
                    3 => $"Room(p).pairs[{Value("u32", 2)}].f = {Value("fixed64", 2)}", 4 => $"{Pick("atomic_add", "atomic_exchange")}(u64, address(Room(p).pairs[{Value("u32", 1)}].w), {Value("u64", 2)})", _ => $"atomic_compare_exchange(u64, at = address(Room(p).pairs[{Value("u32", 1)}].w), expected = {Value("u64", 1)}, value = {Value("u64", 1)})",
                });
                return;
            }
            string Out() => own switch { "" => "return", "m" => "return 0", "f" => walks ? $"return {Value("i64", 1)}" : $"return {Gives()}", "h" => $"return {Value("Hue", 1)}", _ => "return todd" };
            string Bound(int most) => $" bound {most} else {{ {(loops > 0 && rng.Next(2) == 0 ? "break" : Out())} }}";
            switch (rng.Next(depth < 4 ? 12 : 5)) {
                case 11: Match(); break;
                case 5 or 6: {
                    Line($"if {Value("bool", 2)} {{");
                    Block(rng.Next(1, 4));
                    if (rng.Next(2) == 0) {
                        Line("} else {");
                        Block(rng.Next(1, 4));
                    }
                    Line("}");
                    break;
                }
                case 7: {
                    if (rng.Next(2) == 0) Counter();
                    var n = $"i{next++}";
                    // With two untyped integer endpoints the counter defaults to u32, or i32 if either is negative (spec/lang.md §4).
                    var signed = rng.Next(4) == 0;
                    var (from, to) = signed ? (Pick("-4", "-1", "1 - 3"), Pick("-1", "2", "5")) : (Pick("0", "1", "2", own + "b"), Pick("3", "5", own + "b", own + "c", "(" + own + "b | 15)"));
                    // The R009 edit inserts bound 1024. Two such nested loops can cost minutes in the interpreter.
                    Line($"for {n} in {from}..{to}{(signed || (char.IsDigit(from[0]) && char.IsDigit(to[0])) ? Pick("", Bound(4), Bound(7)) : Pick(Bound(4), Bound(7)))} {{");
                    loops++;
                    scope.Add((n, signed ? "i32" : "u32", false));
                    Block(rng.Next(1, 4), n);
                    loops--;
                    Line("}");
                    break;
                }
                case 8:
                    if (rng.Next(2) == 0) Counter();
                    Line($"while {Value("bool", 2)}{Bound(rng.Next(1, 6))} {{");
                    loops++;
                    Block(rng.Next(1, 4));
                    loops--;
                    Line("}");
                    break;
                case 9 when loops > 0:
                    Line($"if {Value("bool", 1)} {{ {Pick("break", "continue", Out())} }}");
                    break;
                case 10: Line($"none(v = {Value("i32", 1)})"); break;
                case 0: {
                    var (n, t) = ($"n{next++}", Pick(kit ? [.. Types.Where(t => t is not ("Pair" or "Phase"))] : Types));
                    var var = rng.Next(2) == 0;
                    Line($"{(var ? "var" : "let")} {n}: {Said(t)} = {Value(t, 3)}");
                    scope.Add((n, t, var));
                    break;
                }
                default: {
                    var targets = scope.Where(v => v.Mutable).ToList();
                    var (name, type, _) = targets[rng.Next(targets.Count)];
                    if (type is "fixed64x2" or "u64x4" or "Pair" or "Duo" && rng.Next(2) == 0) {
                        var (part, of) = type switch { "fixed64x2" => (Pick("x", "y"), "fixed64"), "u64x4" => (Pick("x", "y", "z", "w"), "u64"), "Duo" => Pick("hue", "n", "mask") is var d ? (d, d switch { "hue" => "Hue", "n" => "i32", _ => "Mask" }) : default, _ => Pick("n", "f", "w") is var m ? (m, m switch { "n" => "i32", "f" => "fixed64", _ => "u64" }) : default };
                        Line($"{name}.{part} = {Value(of, 3)}");
                        break;
                    }
                    Line($"{name} = {Value(type, 3)}");
                    break;
                }
            }
        }

        void Block(int n, string? counter = null) {
            var kept = scope.Count;
            depth++;
            for (var i = 0; i < n; i++) Statement();
            depth--;
            scope.RemoveRange(kept, scope.Count - kept);
            counters.RemoveAll(c => !scope.Exists(v => v.Name == c.Name));
            if (counter is not null) scope.RemoveAll(v => v.Name == counter);
        }
        // Returns step's value and whether any match check set fodd.
        string Gives() => $"Given(value = {Value("i64", 2)}, odd = fodd)";

        string Declared(string kind, string name) {
            var of = Named[name];
            var values = of.Values.Select((v, i) => $"{v.Name}{(of.Said ? $" = {v.Number}" : "")}{(kind == "enum" && i == 0 && rng.Next(3) == 0 ? " from first" : "")}");
            return $"{kind} {name}{(of.Said ? $": {of.Whole}" : "")} {{ {string.Join(' ', values)} }}\n";
        }

        // Emits the imported Kit module defining Hue, Mask, Duo, Case, constants, and helper functions.
        void Neighbour() {
            kit = true;
            sb.Append("module Kit\nexport ").Append(Declared("enum", "Hue")).Append("export ").Append(Declared(Planted ? "set" : "flags", "Mask"));
            sb.Append($"export struct Duo {{ hue: Hue n: i32 mask: Mask }}\nexport enum Case {{ none {string.Join(' ', Cases.Select(c => $"{c.Name}({c.Type})"))} }}\nexport fn same(of: Case) -> Case {{ return of }}\nexport fn again(of: Case?) -> Case? {{ return of }}\nexport const most: u32 = 3\nexport const weights: [i16; 4] = [-5, 0, 300, 32767]\n");
            sb.Append($"export const hues: [Hue; 3] = [{Any("Hue")}, {Any("Hue")}, {Any("Hue")}]\nconst primes: [u32; 5] = [2, 3, 5, 7, 11]\nfn none(v: i32) {{ let same = v }}\n");
            if (Named["Hue"].Said) sb.Append("export ").Append(Maker("Hue"));
            void Code(string name, params (string Name, string Type)[] holds) {
                own = name;
                scope.Clear();
                counters.Clear();
                scope.AddRange(holds.Select(h => (name + h.Name, h.Type, true)));
                for (var i = 0; i < 3; i++) Statement();
            }
            sb.Append("export fn pick(hue: Hue, mask: Mask, n: i32) -> Hue {\n  var hhue = hue\n  var hmask = mask\n  var hb = wrap(u32(n))\n  var hc: u8 = 3\n");
            Code("h", ("hue", "Hue"), ("mask", "Mask"), ("b", "u32"), ("c", "u8"));
            Line($"return {Value("Hue", 2)}");
            sb.Append("}\nexport fn turn(duo: &Duo, n: i32) -> bool {\n  var todd = false\n  var tduo: Duo = duo\n  var tb = wrap(u32(n))\n  var tc: u8 = 4\n");
            asks = true;
            Code("t", ("duo", "Duo"), ("b", "u32"), ("c", "u8"));
            Line($"duo.hue = {Value("Hue", 2)}");
            Line("duo.mask = tduo.mask");
            Line("duo.n = tduo.n");
            Line("return todd");
            sb.Append("}\n\n");
            kit = false;
        }

        // Generates a tick, a pointer-backed node function, or (when walks is true) an array-walking state function.
        public string Program() {
            var fields = Fields;
            void Code(string name) {
                own = name;
                scope.Clear();
                counters.Clear();
                scope.AddRange(fields.Where(f => f.Name != "odd").Select(f => (own + f.Name, f.Type, true)));
                for (var i = 0; i < 8; i++) Statement();
            }
            Named["Hue"] = Numbered(rng.Next(1, 6));
            Named["Mask"] = Bits();
            // More than 16 matched variant numbers exercise binary search in Checker.Arms.
            Named["Phase"] = Numbered(rng.Next(4) == 0 ? rng.Next(17, 41) : rng.Next(1, 8));
            Neighbour();
            sb.Append("raw module Fuzz\nimport Kit\n").Append(Declared("enum", "Phase")).Append(Maker("Phase")).Append("struct Pair { n: i32 f: fixed64 w: u64 }\nstruct Given { value: i64 odd: bool }\n");
            if (!node && !walks) sb.Append("struct Mark { pos: fixed64x2 active: bool phase: Phase = .k0 }\nfn first(row: [Mark; 8]) -> fixed64 { return row[0].pos.x }\n");
            sb.Append(node ? $"struct Room {{ {string.Concat(fields.Select(f => $"{f.Name}: {Said(f.Type)} "))}seats: [i64; 5] pairs: [Pair; 3] duos: [Kit.Duo; 2] phases: [Phase; 3] }}\n"
                : $"state {{\n{string.Concat(fields.Select(f => $"  {f.Name}: {Said(f.Type)} = {f.Type switch { "bool" => "false", "fixed64x2" => "(0, 0)", "u64x4" => "(0, 0, 0, 0)", "Pair" => "Pair(n = 0, f = 0, w = 0)", "Hue" or "Phase" => $"{Said(f.Type)}.k0", "Mask" => "Kit.Mask.none", "Duo" => "Kit.Duo(hue = Kit.Hue.k0, n = 0, mask = Kit.Mask.none)", _ => "0" }}\n"))}  {(walks ? Arrays : TickArrays)}\n}}\n");
            sb.Append($"const primes: [u32; 5] = [2, 3, 5, 7, 11]\nconst phases: [Phase; 3] = [{Any("Phase")}, {Any("Phase")}, {Any("Phase")}]\nfn none(v: i32) {{ let same = v }}\n");
            if (walks) {
                sb.Append("struct Item { flags: u32 value: u32 kind: u8 step: u32 score: i64 }\nfn raise(item: &Item, by: u32) { if item.flags & 1 == 0 { item.value = wrap(item.value + by + item.step) } }\n");
                sb.Append($"export fn run(block: &State) -> i64 {{\n{string.Concat(fields.Select(f => $"  var f{f.Name} = block.{f.Name}\n"))}");
                Code("f");
                fields.ToList().ForEach(f => Line($"block.{f.Name} = f{f.Name}"));
                Line($"return {Value("i64", 2)}");
                return sb.Append("}\n").ToString();
            }
            // Pass only one u64x4 lane so step does not trigger the R013 inline-size limit.
            sb.Append($"fn step({string.Join(", ", fields.Select(f => $"p{f.Name}: {(f.Type == "u64x4" ? "u64" : Said(f.Type))}"))}) -> Given {{\n{string.Concat(fields.Select(f => $"  var f{f.Name} = {(f.Type == "u64x4" ? $"(p{f.Name}, 0, 5, p{f.Name})" : "p" + f.Name)}\n"))}");
            Code("f");
            Line($"return {Gives()}");
            if (node) {
                // Copy non-array Room members into locals and write them back on fall-through. Access arrays in place.
                sb.Append($"}}\nexport fn work(p: ptr) -> i64 {{\n{string.Concat(fields.Select(f => $"  var m{f.Name} = Room(p).{f.Name}\n"))}");
                memory = true;
                Code("m");
                foreach (var f in fields) Line($"Room(p).{f.Name} = m{f.Name}");
                Line($"let gave = step({string.Join(", ", fields.Select(f => $"p{f.Name} = m{f.Name}{(f.Type == "u64x4" ? ".x" : "")}"))})");
                Line("if gave.odd { Room(p).odd = true }");
                Line("return gave.value");
            } else {
                sb.Append("}\ntick {\n");
                Code("");
                Line("for slot in 0..length(marks) {");
                Line($"  marks[slot] = Mark(pos = {Value("fixed64x2", 1)}, active = {Value("bool", 1)}, phase = {Value("Phase", 1)})");
                Line("  marks[slot].pos.x = marks[slot].pos.x + first(row = marks[..])");
                Line($"  if marks[slot].active {{ grid[{rng.Next(2)}][slot] = sat(grid[1][{Index(8)}] + {Value("u8", 1)}) }}");
                Line("}");
                Line($"let gave = step({string.Join(", ", fields.Select(f => $"p{f.Name} = {f.Name}{(f.Type == "u64x4" ? ".w" : "")}"))})");
                Line("if gave.odd { odd = true }");
                Line("d = gave.value");
            }
            return sb.Append("}\n").ToString();
        }
    }

    static readonly (string Name, string Type)[] Fields = [("a", "i32"), ("b", "u32"), ("c", "u8"), ("d", "i64"), ("x", "fixed64"), ("y", "fixed64"), ("w", "u128"), ("v", "i128"), ("far", "u256"), ("deep", "i256"), ("on", "bool"), ("h", "i16"), ("g", "fixed32"), ("s", "fixed64x2"), ("l", "u64x4"), ("q", "Pair"),
        ("hue", "Hue"), ("phase", "Phase"), ("mask", "Mask"), ("duo", "Duo"), ("odd", "bool")];

    // Enumerate scalar leaves of Fields and the Room arrays, with variant values for enums. Skip state arrays.
    static IEnumerable<(int At, PType Type, Names? Names)> Leaves(ModuleProduct product, ModuleProduct kit, Dictionary<string, Names> named, bool ticks) {
        var (pair, duo) = (product.Symbol!.Placement("Pair"), kit.Symbol!.Placement("Duo"));
        IEnumerable<(int, PType, Names?)> Of(int at, string type) => named.TryGetValue(type, out var of) ? Of(at, of.Whole).Select(l => (l.Item1, l.Item2, type == "Mask" ? null : of)) : type switch {
            "Duo" => Of(at + duo.Offsets["hue"], "Hue").Concat(Of(at + duo.Offsets["n"], "i32")).Concat(Of(at + duo.Offsets["mask"], "Mask")),
            "bool" => [(at, PType.Bool, null)],
            "fixed64x2" => [(at, PType.Fixed64, null), (at + 8, PType.Fixed64, null)],
            "u64x4" => Enumerable.Range(0, 4).Select(k => (at + (8 * k), PType.Of(Kind.U64), (Names?)null)),
            "Pair" => [(at + pair.Offsets["n"], PType.I32, null), (at + pair.Offsets["f"], PType.Fixed64, null), (at + pair.Offsets["w"], PType.Of(Kind.U64), null)],
            _ => [(at, PType.Of(Kinds.Named(type)!.Value), null)],
        };
        var leaves = Fields.SelectMany(f => Of(ticks ? product.State.Locate(f.Name).Offset : product.Symbol.Placement("Room").Offsets[f.Name], f.Type));
        if (ticks) return leaves;
        IEnumerable<(int, PType, Names?)> Array(string name, string type, int size, int count) => Enumerable.Range(0, count).SelectMany(i => Of(product.Symbol.Placement("Room").Offsets[name] + (size * i), type));
        return leaves.Concat(Array("seats", "i64", 8, 5)).Concat(Array("pairs", "Pair", pair.Size, 3)).Concat(Array("duos", "Duo", duo.Size, 2)).Concat(Array("phases", "Phase", Of(0, "Phase").Single().Item2.Width / 8, 3));
    }

    // Picks an initial value near constants appearing in source, at type bounds, or randomly.
    static BigInteger Start(Random rng, PType t, IReadOnlyList<BigInteger> said) {
        var (low, high) = t.Kind == Kind.Bool ? (0, 1) : t.IsFixed ? (-Formats.Fixed.Max(t.Kind == Kind.Fixed64 ? Kind.Fixed64 : Kind.Fixed32), Formats.Fixed.Max(t.Kind == Kind.Fixed64 ? Kind.Fixed64 : Kind.Fixed32))
            : (Int.MinOf(t.Kind), Int.MaxOf(t.Kind));
        var v = rng.Next(5) switch {
            0 => low, 1 => high,
            2 or 3 when said.Count > 0 => (said[rng.Next(said.Count)] * (t.IsFixed ? 65536 : 1)) + rng.Next(-1, 2),
            _ => ((new BigInteger(rng.NextInt64()) << 64) + rng.NextInt64()) * (rng.Next(2) == 0 ? 1 : -1) >> rng.Next(128 - Math.Min(127, t.Width), 128) << rng.Next(Math.Max(1, t.Width - 127)),
        };
        return BigInteger.Min(BigInteger.Max(v, low), high);
    }

    // Runs 200 programs (100 tick/raw-struct and 100 array-walking), iteratively repaired with compiler edits.
    // The interpreter also runs each one after every pass of the back end, which finds a pass that claims an unproved result (Passes).
    public static void ProofsHold() {
        var beliefs = Check(100, 3);
        // The generator writes `set` where the language says `flags`, as it did after the rename: every program is refused as drawn.
        Planted = true;
        try {
            Assert.True(Refused(() => Check(2, 3)), "front/proofs-hold: drawn programs that the checker refuses as drawn, and that its edits then mend, pass unnoticed");
        } finally {
            Planted = false;
        }
        Console.WriteLine($"front/proofs-hold: {beliefs}; a generator whose programs are all refused as drawn is noticed");
    }

    /// <summary>The mistake that `front/proofs-hold` plants in the generator: `set` in place of `flags`.</summary>
    static bool Planted;

    static bool Refused(Action check) {
        try {
            check();
            return false;
        } catch (LawFailure e) when (e.Message.Contains("is accepted as drawn", StringComparison.Ordinal)) {
            return true;
        }
    }

    // Checks 2 * programs generated two-module cases for the given seed.
    public static Beliefs Check(int programs, int seed) {
        // Each case seeds RNG from (seed, index), so running 4 in parallel preserves deterministic output.
        var (tried, failed) = (new Beliefs[2 * programs], new Exception?[2 * programs]);
        var drawn = new int[1];
        var refusals = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        Parallel.For(0, tried.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (n, loop) => {
            try {
                tried[n] = Case(n / 2, n % 2 != 0, seed, said => {
                    if (said is null) Interlocked.Increment(ref drawn[0]);
                    else refusals.AddOrUpdate(said, 1, (_, k) => k + 1);
                });
            } catch (Exception e) {
                failed[n] = e;
                loop.Break();  // let earlier cases finish so the lowest-indexed failure is always reported
            }
        });
        // The checker's edits mend ranges and types. A program whose syntax or names it refuses is written in words that the language
        // lacks, and if every drawn program is one, the law tests nothing that it means to. This comes first: such programs fail later too.
        Assert.True(drawn[0] > 0 || refusals.IsEmpty, $"seed {seed}: none of the {tried.Length} drawn programs is accepted as drawn: the checker refuses the syntax or a name of each, first {string.Join("; ", refusals.OrderByDescending(r => r.Value).Take(3).Select(r => $"{r.Value} times {r.Key}"))}");
        if (failed.FirstOrDefault(e => e is not null) is { } first) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
        }
        var all = new Beliefs();
        foreach (var t in tried) all.Add(t);
        all.Programs = (tried.Length, drawn[0]);
        return all;
    }

    static unsafe Beliefs Case(int p, bool walks, int seed, Action<string?> asDrawn) {
        var tried = new Beliefs();
        var generator = new Generator(new Random((seed * 100_003) + p), walks);
        var text = generator.Program();
        var first = text.Length;
        Compiled Compiled() {
            try {
                return FrontLaws.Compile(text);
            } catch (Exception e) when (e is not LawFailure) {
                throw new LawFailure($"program {p} of seed {seed}: the compiler says what is wrong or compiles, and here it threw: {e}\n{text}");
            }
        }
        var c = Compiled();
        // Edits mend ranges and types, as the generator expects. A refusal of its syntax or of a name says that it writes what the
        // language does not have, as `set` after the language said `flags`: such a program is not accepted as drawn.
        var changed = c.Diagnostics.FirstOrDefault(d => d.Code[0] is 'S' or 'L' or 'N') is { } unknown ? $"{unknown.Code} {unknown.Problem}" : null;
        for (var round = 0; round < 80 && !c.Succeeded; round++) {
            // Before each edit round, require the source to be shorter than four times its original length.
            Assert.True(text.Length < 4 * first, $"program {p} of seed {seed}: edits grew source from {first} to {text.Length} chars at {c.Diagnostics[0].Code} {c.Diagnostics[0].Problem}");
            var next = Diagnostics.Apply(c.Diagnostics[0].Source, c.Diagnostics);
            if (next == text) break;
            text = next;
            c = Compiled();
        }
        asDrawn(changed);
        Assert.True(c.Succeeded, $"program {p} of seed {seed} did not compile after edits:\n{string.Join("\n", c.Diagnostics)}\n{text}");
        var (product, kit) = (c.Modules["Fuzz"], c.Modules["Kit"]);
        var entry = walks ? "run" : product.Symbol!.Tick is null ? "work" : "tick";
        if (entry == "tick") Assert.True(text.Contains("0..length(marks)", StringComparison.Ordinal), "edits removed or altered the 0..length(marks) array loop");
        var linked = Compiler.X64.Linker.Merge([product.Pir!, kit.Pir!]);
        using var native = Native.Load(linked, [entry]);
        var inlined = Compiler.Inliner.Run(linked, [entry]);
        using var whole = Native.Load(inlined, [entry]);
        var passes = new Passes(inlined);
        // A build folds calls with constant arguments before it inlines. Nothing above did.
        var (plain, none) = WorkedOut.In(linked, 0);
        Assert.Equal(0, none, $"program {p} of seed {seed}: calls folded without a step");
        var (worked, calls) = WorkedOut.In(linked, WorkedOut.Patience);
        tried.Folded += calls;
        using var unfolded = Native.Load(Compiler.Inliner.Run(plain, [entry]), [entry]);
        // The folded one runs the code made for this processor, and all others the code that every processor runs.
        using var folded = Native.Load(Compiler.Inliner.Run(worked, [entry]), [entry], tier: Compiler.X64.Tier.UpperRuns ? Compiler.X64.Tier.Upper : Compiler.X64.Tier.Low);
        // Add runtime checks for inferred integer and fixed-point ranges (Lowering.Believed).
        var (own, others) = (Lowering.Believed(product.Symbol!), Lowering.Believed(kit.Symbol!));
        var believed = Compiler.X64.Linker.Merge([own.Module, others.Module]);
        static IEnumerable<Prove> Facts(Module m) => m.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<Prove>();
        // Linker preserves instruction order, so zipping maps each linked Prove back to its source expression.
        var beliefs = Facts(own.Module).Concat(Facts(others.Module)).Zip(Facts(believed), (was, now) => (now, Of: own.Beliefs.GetValueOrDefault(was) ?? others.Beliefs.GetValueOrDefault(was)))
            .Where(x => x.Of is not null).ToDictionary(x => x.now, x => x.Of!, (IEqualityComparer<Prove>)ReferenceEqualityComparer.Instance);
        Assert.Equal(own.Beliefs.Count + others.Beliefs.Count, beliefs.Count, "linked range checks mapped to expressions");
        var leaves = Leaves(product, kit, generator.Named, entry != "work").ToList();
        var bytes = entry != "work" ? (product.State.Size + 15) / 16 * 16 : product.Symbol!.Placement("Room").Size;
        var odd = entry != "work" ? product.State.Locate("odd").Offset : product.Symbol!.Placement("Room").Offsets["odd"];
        var rng = new Random(p);
        List<BigInteger> said = [.. System.Text.RegularExpressions.Regex.Matches(text, "(?<![\\w.])-?\\d+(?![\\w.])").Select(m => BigInteger.Parse(m.Value))];
        for (var run = 0; run < 6; run++) {
            var memory = new byte[bytes];
            if (walks) {
                rng.NextBytes(memory);  // array fields hold raw integers, so any byte pattern is valid
            }
            foreach (var (at, t, names) in leaves) {
                var value = names is not null ? names.Values[run == 0 ? 0 : rng.Next(names.Values.Length)].Number : run == 0 || at == odd ? 0 : Start(rng, t, said);
                for (var i = 0; i < t.Width / 8; i++) memory[at + i] = (byte)(value >> (8 * i) & byte.MaxValue);
            }
            // tick takes (self, env), with env zero here. work takes a Room pointer and run takes a state pointer.
            BigInteger Meaning(Module pir, byte[] over, Action<Prove, BigInteger[]>? tried = null) =>
                new Interpreter(pir, over) { Tried = tried }.Call(entry, entry == "tick" ? [[0], [0]] : [[0]]) is [var result] ? result[0] : 0;
            long Code(Native code, byte* over) => entry == "tick" ? code.Call(entry, (nint)over, 0) & 0 : code.Call(entry, (nint)over);
            var (machine, other, third, again) = ((byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone());
            var (without, with, start) = ((byte[])memory.Clone(), (byte[])memory.Clone(), (byte[])memory.Clone());
            try {
Meaning(believed, again, (f, v) => {
                    if (beliefs.TryGetValue(f, out var e)) tried.Add(e, v);
                });
            } catch (Refusal r) {
                throw new LawFailure($"program {p} of seed {seed}, run {run}: the checker believed a range that the value leaves: {r.Message}\n{text}");
            }
            BigInteger gives = 0;
            foreach (var (pir, state) in new[] { (inlined, other), (linked, memory) }) {
                try {
                    gives = Meaning(pir, state);
                } catch (Refusal r) {
                    throw new LawFailure($"program {p} of seed {seed}, run {run}: a proof does not hold: {r.Message}\n{text}\n{Printer.Print(pir)}");
                }
            }
            if (passes.Differs(entry, start, entry == "tick" ? [[0], [0]] : [[0]], memory, entry == "tick" ? null : gives) is { } wrong) {
                throw new LawFailure($"program {p} of seed {seed}, run {run}: {wrong}\n{text}");
            }
            long first_, second;
            fixed (byte* m = machine, w = third) {
                (first_, second) = (Code(native, m), Code(whole, w));
            }
            long unworked, answered;
            fixed (byte* m = without, w = with) {
                (unworked, answered) = (Code(unfolded, m), Code(folded, w));
            }
            Assert.Equal((first_, first_), (unworked, answered), $"program {p} of seed {seed}, run {run}: return value mismatch (0 folded calls vs. {calls})\n{text}");
            Assert.Bytes(without, with, $"program {p} of seed {seed}, run {run}: the state with {calls} calls folded against without\n{text}");
            Assert.Bytes(machine, without, $"program {p} of seed {seed}, run {run}: the state after folding without a step\n{text}");
            Assert.Equal((byte)0, memory[odd], $"program {p} of seed {seed}, run {run}: match arm or payload check failed against ==\n{text}");
            Assert.Equal(((long)gives, (long)gives), (first_, second), $"program {p} of seed {seed}, run {run}: return value mismatch (interpreter {gives}, native {first_}, inlined {second})\n{text}");
            Assert.Bytes(memory, again, $"program {p} of seed {seed}, run {run}: the state with every belief checked against without, in the interpreter\n{text}");
            Assert.Bytes(memory, machine, $"program {p} of seed {seed}, run {run}: the code's state against the interpreter's\n{text}");
            Assert.Bytes(memory, other, $"program {p} of seed {seed}, run {run}: the state with calls inlined against without, in the interpreter\n{text}");
            Assert.Bytes(memory, third, $"program {p} of seed {seed}, run {run}: the inlined code's state against the interpreter's\n{text}");
        }
        return tried;
    }
}
