using Puck.Compiler;

namespace Puck.Laws;

/// <summary>What is proved of a view, and what is refused (spec/lang.md §11). <see cref="ViewPrograms"/> looks for what nobody thought of.</summary>
public static class ViewLaws {
    /// <summary>
    /// Every way there is to tell of two numbers, then of one of them and a view's length, and then each use of what was told. The right answer is had by
    /// counting: a use is taken exactly when it lies inside for every a, b and length for which the code comes there. What cannot come there says nothing.
    /// </summary>
    [Law("front/view-facts")]
    public static void Facts() {
        (string Op, Func<int, int, bool> Holds)[] ops = [("<", (x, y) => x < y), ("<=", (x, y) => x <= y), (">", (x, y) => x > y), (">=", (x, y) => x >= y), ("==", (x, y) => x == y), ("!=", (x, y) => x != y)];
        static IEnumerable<int> If(bool holds, int i) => holds ? [i] : [];
        (string Text, string End, string Name, Func<int, int, IEnumerable<int>> Gives)[] firsts = [
            .. ops.SelectMany(o => new[] { 0, 1 }.Select(k => ($"if a + {k} {o.Op} b {{", "}", "a", (Func<int, int, IEnumerable<int>>)((a, b) => If(o.Holds(a + k, b), a))))),
            .. ops.Select(o => ($"if b {o.Op} a {{ return 0 }}", "", "a", (Func<int, int, IEnumerable<int>>)((a, b) => If(!o.Holds(b, a), a)))),
            ("if a < b and b < 3 {", "}", "a", (a, b) => If(a < b && b < 3, a)), ("if a < min(3, b) {", "}", "a", (a, b) => If(a < Math.Min(3, b), a)), ("if not (a < b or a == 3) {", "}", "a", (a, b) => If(!(a < b || a == 3), a)),
            ("let i = b + 1", "", "i", (a, b) => [b + 1]), ("let i = min(a, b)", "", "i", (a, b) => [Math.Min(a, b)]), ("var i = a i = b", "", "i", (a, b) => [b]), ("var i = a if a < b { i = b }", "", "i", (a, b) => [Math.Max(a, b)]),
            ("for i in a..b {", "}", "i", (a, b) => Enumerable.Range(a, Math.Max(0, b - a))), ("for i in 0..min(a, b) {", "}", "i", (a, b) => Enumerable.Range(0, Math.Min(a, b))),
            ("var i = a while i < b bound 4 {", "i = i + 1 }", "i", (a, b) => Enumerable.Range(a, Math.Max(0, b - a))), ("var i = a while i < b bound 2 { i = i + 1 }", "", "i", (a, b) => [Math.Max(a, Math.Min(a + 2, b))]),
        ];
        (string Text, string End, Func<int, int, bool> Holds)[] seconds = [
            .. ops.SelectMany(o => new[] { 0, 1 }.Select(k => ($"if b + {k} {o.Op} length(v) {{", "}", (Func<int, int, bool>)((b, n) => o.Holds(b + k, n))))),
            ("let w = v[b..] else { return 0 }", "", (b, n) => b <= n), ("let c = v[b] else { return 0 }", "", (b, n) => b < n), ("", "", (_, _) => true),
        ];
        (string Text, Func<int, int, int, bool> Inside)[] uses = [
            ("u64(v[$])", (i, _, n) => i < n), ("u64(v[$ + 1])", (i, _, n) => i + 1 < n), ("length(v[$..])", (i, _, n) => i <= n), ("length(v[$..b])", (i, b, n) => i <= b && b <= n), ("u64(load(u16, v[$..]))", (i, _, n) => i + 2 <= n),
        ];
        var (taken, refused) = (0, 0);
        foreach (var (first, firstEnd, name, gives) in firsts) {
            // Right code is refused that rests on a loop's having ended, on two numbers not being the same, or on a sum of two that are both unknown.
            var loose = first.EndsWith("i + 1 }", StringComparison.Ordinal);
            foreach (var (second, secondEnd, holds) in seconds) {
                var comes = (from a in Enumerable.Range(0, 4) from b in Enumerable.Range(0, 4) from n in Enumerable.Range(0, 9) where holds(b, n) from i in gives(a, b) select (i, b, n)).ToList();
                foreach (var (use, inside) in uses) {
                    var unsaid = use.Contains("load", StringComparison.Ordinal) || $"{first}{second}".Contains("!=", StringComparison.Ordinal) || first.Contains("b == a {", StringComparison.Ordinal);
                    var text = $"module Facts\nexport fn f(v: [u8], x: u64, y: u64) -> u64 {{\nlet a = x & 3\nlet b = y & 3\n{second}\n{first}\nlet z = {use.Replace("$", name, StringComparison.Ordinal)}\nif z > 0 {{ return z }}\n{firstEnd}\n{secondEnd}\nreturn 0\n}}\n";
                    var right = comes.TrueForAll(c => inside(c.i, c.b, c.n));
                    var c = FrontLaws.Compile(text);
                    Assert.True(c.Succeeded || c.Diagnostics.All(d => d.Code is "R011" or "R012" || loose && d.Code == "R001"), $"it is asked of nothing but a view's end:\n{text}\n{string.Join("\n", c.Diagnostics)}");
                    Assert.True(comes.Count == 0 || c.Succeeded == right || (loose || unsaid) && !c.Succeeded, $"it {(right ? "lies inside, and is refused" : "may lie outside, and is taken")}:\n{text}\n{string.Join("\n", c.Diagnostics)}");
                    _ = c.Succeeded ? taken++ : refused++;
                }
            }
        }
        Console.WriteLine($"front/view-facts: {taken} uses taken, {refused} refused");

        // Count the evaluations too. A part uses its start twice, and another part may need only its address or only its length.
        const string parts = """
            module Parts
            struct First { pad: [u8; 4] }
            struct Boxed { rest: [u8] }
            struct Cursor { calls: u64 rest: [u8] pad: [u8; 4] }
            fn addr(f: &First) -> ptr { return address(f.pad) }
            fn next(c: &Cursor) -> u64 { c.calls = wrap(c.calls + 1) return c.calls }
            fn some(c: &Cursor) -> [u8]? { return c.rest }
            fn left(r: &Cursor, c: Boxed, b: u64, d: u64, i: i64) -> u64 {
              if i < 0 {
                let gone = sat(length(c.rest[0..i]) - 1) + length(some(&r)) else { return u64(u32(length(c.rest))) + length(r.pad) }
                return gone
              }
              if b <= d and d <= length(c.rest) { return u64(u32(size(c.rest[0..b]))) + length(c.rest) }
              return 0
            }
            export fn run() -> u64 {
              let c = stack(Cursor)
              let data = stack([u8; 4])
              c.rest = data[min(next(&c), 4)..]
              let first = c.rest
              if c.calls != 1 or length(first) != 3 { return 0 }
              let empty = first[0..min(next(&c), length(first))][0..0]
              if length(c.rest[0..]) != 3 { return 0 }
              if left(&c, Boxed(rest = first), 2, 3, -1) != 7 or left(&c, Boxed(rest = first), 2, 3, 0) != 5 { return 0 }
              return c.calls
            }
            """;
        var made = new Session().Compile([new Source("parts.puck", parts)], false);
        Assert.True(made.Succeeded, string.Join("\n", made.Diagnostics));
        _ = Lowering.Believed(made.Modules["Parts"].Symbol!);
        var pir = made.Modules["Parts"].Pir!;
        Assert.Equal(2L, (long)new Pir.Interpreter(pir, []).Call("run")[0][0], "each end runs once");
    }

    /// <summary>Programs that would reach memory not their own, each with the code that refuses it and no other. The fix offered makes one that checks.</summary>
    internal static readonly (string Code, string Body)[] Wrong = [
        // what is no fact
        ("R011", "export fn f(v: [u8], a: u64) -> u8 { if wrap(a + 1) <= length(v) { return v[a] } return 0 }"),
        ("R011", "export fn f(v: [u8], a: u64, b: u64) -> u8 { if sat(a + 1) <= b and b <= a { return v[999999] } return 0 }"),
        ("R011", "export fn f(v: [u8], a: u64, b: u64) -> u8 { if a < b and b < a { return v[a] } return 0 }"),  // a circle, which proves nothing and ends
        ("R011", "export fn f(v: [u8], a: u64, x: u32, y: u32) -> u8 { let b = u64(x) let c = u64(y) if a <= b + 9223372036854775808 and b <= c + 9223372036854775808 and c <= length(v) { return v[a] } return 0 }"),  // 2^64 in all
        ("R011", "export fn f(v: [u8], i: i64) -> u8 { if i >= -1 and i < 4 and length(v) >= 4 { return v[i] } return 0 }"),
        ("R011", "export fn f(v: [u8], x: i64) -> u8 { if x < 4 and length(v) >= 4 { return v[wrap(u64(x))] } return 0 }"),
        ("R011", "fn f(v: [u8], p: vec2<u64>) -> u8 { if p.x < length(v) { return v[p.y] } return 0 }"),
        ("R011", "fn f(r: &Box) -> u8 { if length(r.view) > 0 { return r.view[0] } return 0 }"),  // memory is read each time, and may be another's between
        ("R011", "export fn f(v: [u8], i: u64, first: bool) -> u8 { if first { if i >= length(v) { return 0 } } return v[i] }"),
        ("R011", "export fn f(data: [u8]) -> u8 { var v = data var c: u8 = 0 for i in 0..length(v) bound 100 { c = v[i] v = data[0..0] } return c }"),
        ("R011", "export fn f(data: [u8]) -> u8 { var v = data var c: u8 = 0 for i in 0..length(v) bound 100 { c = v[i] for j in 0..2 { v = data[0..0] } } return c }"),
        ("R011", "export fn f(to: &[u8], at: u64, text: [u8]) { if at <= length(to) { let room = to[at..] for i in 0..length(text) bound 65536 { room[i] = text[i] } } }"),  // what Http.put did
        ("R011", "export fn f(v: &[u8]) { if length(v) >= 3 { store(u32, v, 1) } }"),
        ("R011", "export fn f(p: ptr, n: u64) -> u64 { return length(claim([u8], p, n)) }"), ("R011", "export fn f(p: ptr) -> u64 { return length(claim([u32], p, 1073741824)) }"),  // a view has 2^32 - 1 bytes at most
        ("R008", "export fn f(v: [u32; 1073741824]) -> u64 { return size(v) }"),
        ("R008", "struct Huge { a: [u32; 1073741824] }\nexport fn f(h: &Huge) -> u64 { return size(h.a) }"),
        ("R008", "struct Giant { a: [[u8; 65536]; 65536] }\nexport fn f(g: &Giant) -> u64 { return size(g.a) }"),
        ("R012", "export fn f(v: [u8], a: u64, b: u64) -> u64 { if a <= length(v) and b <= length(v) { return length(v[a..b]) } return 0 }"),
        // what has no answer, and what leaves
        ("T032", "fn first(v: [u8]) -> u8? { if length(v) == 0 { return none } return v[0] }\nexport fn f(v: [u8]) -> u8 { let c = first(v) return c }"), ("T032", "fn f(n: u64?) -> u64 { return 0 }"),
        ("A011", "export fn f(v: [u8], i: u64) -> u8 { let c = v[i] else { let nothing = 0 } return c }"),
        // what bytes are not, and who may write
        ("T031", "export fn f(v: [u8]) -> bool { if length(v) == 0 { return false } return load(bool, v) }"), ("T031", "export fn f(v: [u8]) -> i32 { if length(v) < 8 { return 0 } return round(load(fixed, v)) }"),
        ("T031", "export fn f(p: ptr) -> u64 { return length(Box(p).view) }"),
        ("N011", "export fn f(v: [u8]) { if length(v) > 0 { v[0] = 1 } }"), ("N011", "export fn f(v: [u8]) { if length(v) > 4 { store(u32, v, 1) } }"),
        ("N011", "export struct Writer { to: &[u8] }\nexport fn f(all: [Writer]) { if length(all) == 0 { return } let to = all[0].to if length(to) > 0 { to[0] = 1 } }"),
        ("T001", "fn fill(all: &[[u8]]) { if length(all) > 0 { all[0] = \"constant\" } }\nexport fn f(all: &[&[u8]]) { if length(all) > 0 { fill(&all) let line = all[0] if length(line) > 0 { line[0] = 1 } } }"),
        ("N011", "export fn f(all: [&[u8]]) { if length(all) > 0 { let to = all[0] if length(to) > 0 { to[0] = 1 } } }"),
        ("N011", "export struct Writer { to: &[u8] }\nexport fn f(all: [Writer]) { if length(all) > 0 { let copy = all[0] let to = copy.to if length(to) > 0 { to[0] = 1 } } }"),
        // where a view may stand
        ("T026", "struct Eight { to: &[u64; 8] }\nexport fn f() { let box = stack(Eight) }"), ("T026", "struct All { boxes: &[Box] }\nfn f(all: &All) -> u64 { return length(all.boxes) }"),
        ("T026", "fn f(r: &Box) -> u64 { var w = &r return length(w.view) }"),
        ("T008", "state { seen: [u8] = \"\" }\nexport fn f(desk: &State, text: [u8]) { desk.seen = text }"), ("T012", "foreign puck { fn run(text: [u8]) -> u32 }\nexport fn f(entry: ptr, text: [u8]) -> u32 { return run(entry, text) }"),
        ("T017", "export struct Two { a: [u8] b: [u8] }\nexport fn f(v: [u8]) -> Two { return Two(a = v, b = v) }"), ("T020", "export fn f(n: u32) -> u64 { return length(n[1..3]) }"),
        ("T011", "fn f() -> [u8; 4]? { return none }"), ("T011", "struct Arr { a: [u8; 4] }\nfn f() -> Arr? { return none }"),
        ("T029", "struct Hidden { x: u32 }\nexport fn f(v: [Hidden]) -> u64 { return length(v) }"), ("T029", "enum Hidden: u32 { a = 0 }\nexport fn f() -> Hidden? { return none }"),
        // what outlives the function that its buffer ends with
        ("E011", "export fn f() -> [u8] { let buffer = stack([u8; 64]) return buffer[0..8] }"), ("E011", "fn f(box: &Box) { box.view = stack([u8; 64]) }"),
        ("E011", "export fn f(all: &[[u8]]) { if length(all) > 0 { all[0] = stack([u8; 64]) } }"), ("E011", "fn put(box: &Box, text: [u8]) { box.view = text }\nfn f(box: &Box) { put(&box, stack([u8; 64])) }"),
        ("E011", "fn pick(a: [u8], b: [u8], first: bool) -> [u8] { if first { return a } return b }\nexport fn f(data: [u8]) -> [u8] { return pick(data, stack([u8; 64]), false) }"),
        ("E011", "export fn f() -> [u8] { let all = stack([[u8]; 2]) all[0] = stack([u8; 64]) return all[0] }"), ("E011", "export fn f() -> [u8] { let mine = stack(Box) let w = &mine w.view = stack([u8; 64]) return mine.view }"),
        ("E011", "struct Named { view: [u8] name: [u8; 64] }\nfn keep(box: &Named) { box.view = box.name }\nexport fn f() -> [u8] { let mine = stack(Named) keep(&mine) return mine.view }"),
        ("E011", "struct Named { name: [u8; 64] }\nfn f(box: &Box) { let mine = stack(Named) box.view = mine.name }"),
    ];

    [Law("front/wrong-views")]
    public static void Refused() {
        foreach (var (code, body) in Wrong) {
            var text = $"module Wrong\nstruct Box {{ view: [u8] }}\n{body}\n";
            var c = FrontLaws.Compile(text);
            Assert.Equal(code, string.Join(' ', c.Diagnostics.Select(d => d.Code).Distinct()), $"{body}\n{string.Join("\n", c.Diagnostics)}");
            var (after, last, _) = FrontLaws.Fixed(text);
            Assert.True(last.Succeeded, $"the fixes of\n{body}\nmake a program that checks:\n{after}\n{string.Join("\n", last.Diagnostics)}");
        }
    }
}
