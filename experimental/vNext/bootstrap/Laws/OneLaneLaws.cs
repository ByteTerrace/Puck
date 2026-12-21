using System.Numerics;
using Puck.Compiler;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks each expression and statement three ways. In the reference program parentheses take the place of scalar reductions.
/// The other two programs keep the calls, once with a number and once with a lane parameter.
/// </summary>
static class OneLaneLaws {
    public static void Check() {
        // Loop fault messages embed the version name as a byte array.
        var saved = Checker.Nameless.Value;
        try {
            Checker.Nameless.Value = true;
            Compare();
        } finally {
            Checker.Nameless.Value = saved;
        }
    }

    static void Compare() {
        var spelling = FrontLaws.Compile("raw module M\nfn f(v: i32x1) -> i32 { return v }\n");
        Assert.True(spelling.Diagnostics.Any(d => d.Code == "N001" && d.Message.Help?.Contains("`i32`", StringComparison.Ordinal) == true),
            "The diagnostic for `i32x1` must suggest `i32`.");
        // Count the parsed shapes. Declarations, types, punctuation and error recovery have no numeric operand.
        var syntax = Enum.GetValues<SyntaxKind>().ToHashSet();
        syntax.ExceptWith([
            SyntaxKind.File, SyntaxKind.Module, SyntaxKind.Raw, SyntaxKind.Takes, SyntaxKind.Import, SyntaxKind.Input, SyntaxKind.State,
            SyntaxKind.Field, SyntaxKind.Lineage, SyntaxKind.Retired, SyntaxKind.Constant, SyntaxKind.Struct, SyntaxKind.Member, SyntaxKind.Enum,
            SyntaxKind.EnumValue, SyntaxKind.Begin, SyntaxKind.Tick, SyntaxKind.Migrate, SyntaxKind.Script, SyntaxKind.Wait, SyntaxKind.Until, SyntaxKind.Function, SyntaxKind.Parameters, SyntaxKind.Parameter,
            SyntaxKind.Foreign, SyntaxKind.ForeignFunction, SyntaxKind.Cell, SyntaxKind.Entry, SyntaxKind.Random, SyntaxKind.Pass, SyntaxKind.Vertex,
            SyntaxKind.Fragment, SyntaxKind.Draw, SyntaxKind.World, SyntaxKind.Rate, SyntaxKind.Seat, SyntaxKind.Port, SyntaxKind.Export,
            SyntaxKind.Instance, SyntaxKind.Budget, SyntaxKind.BudgetItem, SyntaxKind.Node, SyntaxKind.Platform, SyntaxKind.Limit, SyntaxKind.NodeEntry,
            SyntaxKind.Interface, SyntaxKind.InterfaceFunction, SyntaxKind.Where, SyntaxKind.Fact, SyntaxKind.Depth, SyntaxKind.Bound, SyntaxKind.Handed, SyntaxKind.BehaviourType, SyntaxKind.NamedType, SyntaxKind.RangedType, SyntaxKind.ArrayType, SyntaxKind.ViewType,
            SyntaxKind.ReferenceType, SyntaxKind.MaybeType, SyntaxKind.Missing, SyntaxKind.Error,
        ]);
        var operators = Enum.GetValues<TokenKind>().Where(k => k >= TokenKind.Assign).ToHashSet();
        var words = Checker.BuiltInCalls.Select(call => call.Key).ToHashSet(StringComparer.Ordinal);
        void Visit(Syntax s) {
            syntax.Remove(s.Kind);
            if (s.Kind == SyntaxKind.Invoke && s.Nodes[0].Kind == SyntaxKind.Name) words.Remove(s.Nodes[0].Text);
            foreach (var child in s.Nodes) Visit(child);
        }

        void Try(string body, string type = "i32", string result = "i32", string before = "", string after = "", string? expect = null) {
            string Program(bool lanes, bool calls) {
                var input = lanes ? "TxN" : "T";
                var where = lanes ? ", N in 1..=1" : "";
                var text = $"raw module M\n{before}\nfn f(v: {input}) -> {result} where T in {type}{where} {{ {body} }}\n{after}\nfn c(v: {type}) -> {result} {{ return f(v = v) }}\n";
                if (!lanes) text = System.Text.RegularExpressions.Regex.Replace(text.Replace("xN", ""), @"\bN\b", "1");
                return text.Replace("S(", calls ? "sum(" : "(").Replace("A(", calls ? "all(" : "(").Replace("Y(", calls ? "any(" : "(");
            }
            var lane = Program(true, true);
            var tree = Compiler.Front.Parse(new Source("slice.puck", lane), new Diagnostics());
            Visit(tree.Root);
            operators.ExceptWith(tree.Tokens.Select(t => t.Kind));
            var plain = Program(false, false);
            var reference = Run(plain);
            Assert.True(expect is null || reference.Errors == expect, $"Expected [{expect}], found [{reference.Errors}].\n{plain}");
            foreach (var other in new[] { lane, Program(false, true) }) {
                var actual = Run(other);
                Assert.True(reference == actual, $"The verdict, PIR or answers differ.\n{plain}{reference}\n{other}{actual}");
            }
        }

        Try("return fixed64xN(v / 2) * 2", "fixed64", "fixed64", expect: "");
        Try("return sat(S(v))", expect: "T019");
        Try("let q = v + S(v) return q <= v", result: "bool", expect: "");
        Try("return v >= S(v * v)", "i128", "bool", expect: "");
        Try("return sat(S(v + v))", expect: "");
        Try("return i64xN(S(v))", result: "i64", expect: "");
        Try("return A(v <= 0) and Y(v >= 0)", result: "bool", expect: "");
        Try("return sat(S(clamp(v, v, v)))", expect: "T019");
        Try("return sat(S(v % 0))", expect: "T019");
        Try("return sat(S(v << 33))", expect: "T019");
        Try("return sat(S(i8xN(v)))", result: "i8", expect: "");
        Try("return S(S(v))", expect: "");
        Try("return v", "fixed64", "fixed64", after: "fn f(v: float32xK) -> float32 where K in 1..=2 { return sum(v) }", expect: "");
        Try("return S(g(x = 1))", before: "fn g(x: T) -> T where T in i32, i64 { return x }", expect: "");
        Try("return S(g(x = 1))", before: "fn g(x: TxK) -> TxK where T in i32, i64, K in 1..=2 { return x }", expect: "");
        Try("return S(v)", after: "fn bad(x: i32) -> i32 { return f(v = (x, x)) }", expect: "T001");
        Try("return wrap(S(v) + y)", before: "const x = S(0)\nconst y: i32 = S(x)", expect: "");
        Try("return S(v)", after: "fn g(v: i32) -> i32 { return S(v) }", expect: "");
        Try("return S(v)", after: "fn g(v: i32x2) -> i32 { return wrap(sum(v)) }", expect: "");
        Try("return wrap(sum((v, v)))", expect: "");
        Try("return wrap(sum(v) + sum((v, v)))", expect: "");
        Try("return g(x = v)", before: "fn g(x: i32xK) -> i32 where K in 1..=4 { return wrap(sum(x)) }", expect: "");
        Try("return S(v) == S(0.5)", "fixed64", "bool", expect: "");
        Try("return S(v)", "unit64", "unit64", expect: "");
        Try("return S(v + v)", "i8", "i8", expect: "R001");
        Try("return S(v)", "i64", "i64", expect: "");
        Try("return i32xN(S(v))", "i8", expect: "");
        Try("return sat(i8xN(S(v)))", result: "i8", expect: "");
        Try("return sum(x = v)", before: "fn sum(x: i32) -> i32 { return wrap(x + 1) }");
        Try("return wrap(sum((S(v), v)))");
        Try("return all((v, v) >= S(v))", result: "bool");
        Try("return S(0.25) + S(v / 2)", "fixed64", "fixed64");
        Try("return raw(fixed64xN(S(v)))", "fixed64", "i64");
        Try("return bits(TxN)");
        Try("return TxN(N)", expect: "");
        Try("return S(v) + S(N) > v", result: "bool", expect: "");
        Try("return S(v)[0]", expect: "T020");
        Try("return S(v).x");
        Try("return S(v) + 1", expect: "R001");
        Try("return S(v) / 0");
        Try("return S(v) + true");
        Try("return sum(true)");
        Try("return all(v)");
        Try("return any(v)");
        Try("return sum(bad = v)", expect: "T033");
        Try("return sum(v, v)");

        foreach (var op in "+ - * / % & | ^ << >>".Split()) {
            foreach (var e in new[] { $"S(v) {op} 2", $"2 {op} S(v)" }) {
                Try($"return wrap({e})");
                Try($"return S({e}) >= v", result: "bool");
                Try($"let x: i32 = S({e}) else {{ return 0 }} return x");
            }
        }
        foreach (var op in "== != < <= > >=".Split()) {
            Try($"return A(S(v + v) {op} v) or Y(v {op} S(v * v))", result: "bool");
            Try($"return A(v {op} S(v + v))", "i128", "bool");
        }
        foreach (var e in new[] { "-S(v)", "~S(v)", "abs(S(v))", "min(S(v), v)", "max(v, S(v))", "clamp(S(v), -1, 1)",
                                  "clamp(v, S(v), v)", "clamp(v, v, S(v))", "if A(v < 0) then S(v) else S(v + v)" }) {
            Try($"return S({e})");
            Try($"return S({e}) <= v", result: "bool");
            Try($"return sat(S({e}))");
        }
        Try("let q = S(v) var r: i32 = S(q) r = S(v) return r");
        Try("var x = S(v) x += S(v) else { return 0 } return x");
        Try("if not Y(v == 0) { return 1 / S(v) } else { return 0 }");
        Try("for i in S(0)..S(2) { if A(v > 1) { break } continue } return v");
        Try("while Y(v > 1) bound 2 { break } return S(v)");
        Try("return a[S(v & 1)]", before: "const a: [i32; 2] = [1, 2]");
        Try("return i32(length(a[S(0)..S(v & 1)]))", before: "const a: [i32; 2] = [1, 2]");
        Try("let x = S(v) else 0 return x");
        Try("let s: Box(1) = Box(x = S(v)) return s.x", before: "struct Box { x: i32xK } where K in 1..=2");
        Try("let x: E = .a(S(v)) match x { a(p) { return p } else { return v } }", before: "enum E { a(i32) b }");
        Try("let x: E = .a(S(v)) match x { a(p) { return p } b { return v } }", before: "enum E { a(i32) b }", expect: "");
        Try("g(x = S(v)) return v", before: "fn g(x: i32) { }");
        Try("return S(v)", after: "property(v: TxN) {\n  f(v = v) == S(v)\n}\nworkload(v: i32 in 0..8) { f(v = S(v)) }", expect: "");
        // The interpreter runs the function called by the shader. Compare the shader itself in PIR.
        Try("return S(v)", "i64", "i64", before: "state { samples: [i64; 2] }", after: """
            pass copy: compute(2) {
              kernel(i: element_index) -> i64 { f(v = S(latest(samples[S(i)]))) }
            }
            """, expect: "");
        Try("return S(v)", "float32", "float32", after: """
            pass p: graphics(screen) {
              vertex(i: vertex_index) -> position { (corner(i), 0, 1) }
              fragment -> color0 {
                let v = f(v = 1)
                if A(v < 0) { discard }
                let angle = angle_turns((S(v), 1))
                (sin_turns(S(v)), cos_turns(S(angle)), pow(S(v), exp(S(v))), smoothstep(0, 1, fract(S(v))))
              }
              draw 3
            }
            """, expect: "");
        Try("let x = \"a\" return S(v)");
        // Exercise every argument position of the other built-ins, including type errors and calls restricted to specific blocks.
        foreach (var (names, type, result) in new[] {
            ("round floor unit_vector", "fixed64", "i32"), ("sqrt", "fixed64", "fixed64"),
            ("from_raw", "i64", "fixed64"), ("unit_from_raw", "i64", "unit64"),
            ("isqrt bswap popcount lzcnt tzcnt rotl rotr deposit extract crc32", "u32", "u32"),
            ("mul_wide clmul", "u64", "u128"), ("add_carry sub_borrow", "u64", "u64"),
            ("size stack address latest shown shown_now shown_before random_at load store atomic_exchange atomic_add atomic_compare_exchange view_from_pointer", "u32", "u32"),
            ("sha256_msg1 sha256_msg2 sha256_rnds2 cpuid", "u32", "u32"),
        }) {
            foreach (var word in names.Split()) {
                var count = Checker.BuiltInCalls.First(call => call.Key == word).Value;
                for (var i = 0; i < count; i++) {
                    var args = string.Join(", ", Enumerable.Range(0, count).Select(j => j == i ? "S(v)" : "1"));
                    Try($"return {word}({args})", type, result);
                }
            }
        }
        // These calls have no numeric operand.
        words.Remove("next_random");
        words.Remove("xcr0");
        words.Remove("greatest");
        words.Remove("least");
        Assert.True(syntax.Count + operators.Count + words.Count == 0,
            $"Add one-lane examples for {string.Join(", ", syntax)}, {string.Join(", ", operators)}, {string.Join(", ", words)}.");
    }

    static (string Errors, string Code, string Answers) Run(string text) {
        var c = FrontLaws.Compile(text);
        Assert.True(!c.All.Any(d => d.Code.StartsWith('S')), $"The example failed to parse.\n{text}\n{string.Join('\n', c.All)}");
        var errors = string.Join(", ", c.All.Select(d => d.Code).Distinct());
        if (!c.Succeeded) return (errors, "", "");
        var m = c.Modules["M"].Pir!;
        var code = System.Text.RegularExpressions.Regex.Replace(Printer.Print(m), @"('\w+?)x1\b", "$1");
        var machine = new Interpreter(m, new byte[512]);
        var type = m.Functions.Single(f => f.Name == "c").Params[0].Type;
        BigInteger[] inputs = type.IsFloat ? [0, 0x3f800000, 0xbf800000] : [0, 1, 3, Compiler.Range.Of(type).Low, Compiler.Range.Of(type).High];
        var answers = inputs.SelectMany(i => machine.Call("c", [i])).SelectMany(a => a);
        return (errors, code, string.Join(", ", answers));
    }
}
