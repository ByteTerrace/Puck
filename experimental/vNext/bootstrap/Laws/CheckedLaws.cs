using System.Collections.Concurrent;
using Puck.Compiler;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/checked: the checker written in Puck (<c>src/compiler/checker.puck</c>) gives the PIR and the interface that the one in C# gives, byte for byte, for each module
/// that it takes. It is given the interfaces of all modules that this one hangs on, as the one in C# makes them. It takes none that the other refuses. What stopped it for
/// all others is counted by reason. Three modules that import each other are taken whole.
/// </summary>
static class CheckedLaws {
    static readonly string[] Folders = ["src", "worlds", "cases"];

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
        var files = Folders.SelectMany(f => Directory.EnumerateFiles(Path.Combine(Paths.Root, f), "*.puck", SearchOption.AllDirectories)).Order(StringComparer.Ordinal).ToList();
        var (stops, wrong) = (new ConcurrentBag<(string Folder, string Why, string At)>(), new ConcurrentBag<string>());
        var (taken, functions) = (new ConcurrentBag<string>(), 0);
        static Compiled Of(IReadOnlyList<string> found) {
            var root = Files.Root(found);
            return new Session { Uncoded = true }.Check([.. found.Select(f => Files.Read(root, f))]);
        }
        // Most modules import only these, which are checked once for all.
        var standard = new Lazy<Compiled>(() => Of([.. files.Where(f => Path.GetRelativePath(Paths.Root, f).Split(Path.DirectorySeparatorChar) is ["src", not ("stub" or "selector"), ..])]));
        Parallel.ForEach(files, file => {
            var source = Files.Read(Paths.Root, file);
            var folder = source.Path.Replace('\\', '/').Split('/') is [var a, var b, _, ..] ? $"{a}/{b}" : "cases";
            var said = new Diagnostics();
            using var tree = Front.Parse(source, said);
            // What the parser refuses never gets to a checker.
            if (said.All.Count > 0) return;
            Compiled? all = null;
            Compiled All() => all ??= folder.StartsWith("src/", StringComparison.Ordinal) ? standard.Value : Of(Files.Find([file]));
            var name = tree.Root.Nodes is [var module, ..] ? Checker.NameOf(module, 1) : null;
            var imports = tree.Root.Nodes is [var it, ..] ? Checker.ImportsOf(it).Select(i => i.Name).ToList() : [];
            var others = imports.Count == 0 ? [] : (imports.All(standard.Value.Modules.ContainsKey) ? standard.Value : All()).Modules.Values.Select(m => m.Interface).Where(i => i.Module != name).ToList();
            var (pir, face, why, at) = Front.Checked(tree, others);
            if (why is not null) {
                stops.Add((folder, why, $"{source.Path}:{source.Position(Math.Min(at, source.Text.Length)).Line}"));
                return;
            }
            taken.Add(folder);
            Compare(source, All(), name!, pir, face);
        });
        var beside = Together.Select((t, i) => new Source($"together{i}.puck", t)).ToList();
        var made = new Session { Uncoded = true }.Check([.. beside]);
        foreach (var source in beside) {
            using var tree = Front.Parse(source, new Diagnostics());
            var name = Checker.NameOf(tree.Root.Nodes[0], 1)!;
            var (pir, face, why, at) = Front.Checked(tree, [.. made.Modules.Values.Select(m => m.Interface).Where(i => i.Module != name)]);
            if (why is null) Compare(source, made, name, pir, face);
            else wrong.Add($"{source.Path}:{source.Position(Math.Min(at, source.Text.Length)).Line}: {why}");
        }

        void Compare(Source source, Compiled all, string name, string pir, byte[] face) {
            if (!all.Succeeded || all.Modules.GetValueOrDefault(name) is not { } other) {
                wrong.Add($"{source.Path}: the checker in Puck takes a module that is refused:\n{string.Join('\n', all.Diagnostics)}\n{pir}");
                return;
            }
            var unpassed = Lowering.Unpassed(other.Symbol!);
            Interlocked.Add(ref functions, unpassed.Functions.Count);
            if (Differs(Printer.Print(unpassed), pir) is { } line) wrong.Add($"{source.Path}: {line}");
            var bytes = other.Interface.Encode();
            if (!bytes.AsSpan().SequenceEqual(face)) wrong.Add($"{source.Path}: the interfaces differ from byte {bytes.AsSpan().CommonPrefixLength(face)} on:\n{Convert.ToHexString(bytes)}\n{Convert.ToHexString(face)}");
        }

        Assert.True(wrong.IsEmpty, $"{wrong.Count} answers of the checker in Puck are wrong:\n{string.Join("\n\n", wrong.Order(StringComparer.Ordinal))}");
        Console.WriteLine($"front/checked: the checker in Puck takes {taken.Count} of {taken.Count + stops.Count} modules ({functions} functions) and gives the PIR and the interface of the one in C#. What stopped it:");
        foreach (var reason in stops.GroupBy(s => s.Why).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)) {
            var own = reason.Where(s => s.Folder != "cases/refused" && s.Folder != "cases/shown" && s.Folder != "cases/missing").ToList();
            Console.WriteLine($"  {reason.Count(),4} {reason.Key} ({own.Count} of them outside of the refused cases{(own.Count > 0 ? $", first {own.MinBy(s => s.At, StringComparer.Ordinal).At}" : "")})");
        }
    }

    /// <summary>The first line in which two texts differ, with some around it.</summary>
    static string? Differs(string wanted, string got) {
        if (wanted == got) return null;
        var (a, b) = (wanted.Split('\n'), got.Split('\n'));
        var at = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        static string Around(string[] lines, int at) => string.Join('\n', lines.Skip(Math.Max(at - 12, 0)).Take(24));
        return $"line {at + 1} differs. C#:\n{Around(a, at)}\nPuck:\n{Around(b, at)}";
    }
}
