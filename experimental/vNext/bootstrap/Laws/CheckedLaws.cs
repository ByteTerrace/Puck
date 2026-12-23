using Puck.Compiler;

namespace Puck.Laws;

/// <summary>The checker in Puck must finish these imports and refuse each loss of width. Stopping at an unsupported construct does not count.</summary>
static class CheckedLaws {
    /// <summary>Functions with a <c>wrap</c> or a <c>sat</c> that becomes wider than it was worked out (T050), of values and of numbers that are known.</summary>
    static readonly string[] Narrow = [
        "fn f(a: u32, b: u32) -> u64 { return wrap(a * b) + 1 }",
        "fn f(a: u32, b: u32, c: u64) -> bool { return c > wrap(a + b) }",
        "fn f(a: u32, b: u32) -> u64 { let next = wrap(a + b) return next }",
        "fn f(a: u32, b: u32 in 0..=9, c: u64) -> u64 { return (a << b) | c }",
        "fn f(a: u32, c: u64) -> u64 { return ~a & c }",
        "fn f(a: u32, b: u32, c: u64) -> u64 { return sat(a + b) & c }",
        "fn f() -> u16 { return clamp(sat(i8(-128) - 127), 0, 3) }",
        "fn f() -> i32 { return -sat(i8(-128) - 127) }",
        "fn f(x: i8) -> i32 { let m = min(x, sat(i8(100) + 100)) return m }",
        "fn f(x: i8) -> i32 { var m = sat(i8(100) + 100) if x > 1 { m = 3 } return m }",
        "fn f(y: u32) -> u32 { return y & wrap(u8(200) + 100) }",
    ];

    /// <summary>Modules that show each other what the checker in Puck knows: constants with a type and without, structs in structs, functions by name and by order, and calls behind a value.</summary>
    static readonly string[] Together = ["""
        module Orders
        export const most: u32 = 64
        export const bare = 12
        export const half = 0.5
        export const below = -3
        export const least = -0.125
        export const one: Order = Order(price = 3, count = 4)
        export struct Span { low: fixed64 = 0.5 high: fixed64 in 0..=1 = 1 }
        export struct Order { price: u32 count: u32 in 0..=9 = 2 }
        struct Own { at: u8 }
        export fn total(of: Order) -> u64 { return u64(of.price) * of.count }
        export fn add(to: Order, count: u32 in 0..=100) -> u32 in 0..=109 { return to.count + count }
        export positional fn twice(x: i32 in -5..=5) -> i32 in -10..=10 { return x * 2 }
        export fn narrow(x: u8) -> u8 { return x }
        export fn again(x: i32) -> i32 { return x % 3 }
        export fn idle() { }
        export fn named(x: u32) { let four = 4 }
        """, """
        module Shop
        import Orders
        export struct Line { order: Orders.Order at: u32 in 0..=Orders.most = Orders.most span: Orders.Span = Orders.Span() }
        export const nothing: Orders.Order = Orders.Order(price = 0)
        export const two = Orders.bare + 1
        export fn total(line: Line) -> u64 { return line.order.total() / 2 }
        export fn far(line: Line, x: fixed64 in 0..=100) -> i32 {
          let y = x + Orders.half
          if y > 3 { return Orders.twice(3) + Orders.below + Orders.bare }
          if line.order == Orders.one { return Orders.twice(clamp(i32(line.order.add(3)), -5, 5)) }
          return i32(line.total() & 7)
        }
        export fn small(x: u32 in 0..=9) -> u32 { return Orders.narrow(x = x) }
        """, """
        module Far
        import Shop
        fn whole(line: Shop.Line) -> u32 in 0..=109 { return line.order.add(line.at) }
        fn less(x: fixed64 in 0..=1) -> i32 { return Shop.far(line = Shop.Line(order = Shop.nothing), x = x) / Shop.two }
        fn again(line: Shop.Line, left: u32 in 0..=9) -> u64 depth left + 1 {
          if left == 0 { return line.order.total() }
          return again(line = line, left = left - 1)
        }
        """];

    public static void Hold() {
        var sources = Together.Select((t, i) => new Source($"together{i}.puck", t)).ToList();
        var made = new Session { Uncoded = true }.Check(sources);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics));
        foreach (var source in sources) {
            using var tree = Front.Parse(source, new Diagnostics());
<<<<<<< HEAD
            var name = tree.Root.Nodes[0].Name(1)!;
            var (_, face, why, at, _, _, _) = Front.Checked(tree, [.. made.Modules.Values.Select(m => m.Interface).Where(i => i.Module != name)]);
=======
            var name = tree.Root.Nodes[0].Name(1)!;
            var (_, face, why, at, _, _) = Front.Checked(tree, [.. made.Modules.Values.Select(m => m.Interface).Where(i => i.Module != name)]);
>>>>>>> wide-search
            if (why is not null) throw new LawFailure($"{source.Path}:{source.Position(Math.Min(at, source.Text.Length)).Line}: {why}");
            var wanted = made.Modules[name].Interface;
            if (!wanted.Encode().AsSpan().SequenceEqual(face)) throw new LawFailure($"{name}: interfaces differ {Both.Apart(wanted, face)}");
        }
        foreach (var text in Narrow) {
            var source = new Source("narrow.puck", $"module Narrow\n{text}\n");
            using var tree = Front.Parse(source, new Diagnostics());
            Assert.True(new Session { Uncoded = true }.Check([source]).Diagnostics.Any(d => d.Code == "T050"), $"C# did not report T050 for {text}");
            var why = Front.Checked(tree, []).Why;
            Assert.True(why?.StartsWith("not proved", StringComparison.Ordinal) == true, $"Puck gave {why ?? "no refusal"} for {text}");
        }
        Console.WriteLine($"front/checked: the checkers agree on the interfaces of {sources.Count} modules and refuse {Narrow.Length} losses of width");
    }
}
