using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Checks that a decimal literal infers its type only from expressions it interacts with (spec/lang.md §3).
/// </summary>
/// <remarks>
/// Perturbs every function in <c>src/std</c> by adding an unused <c>float32</c> or <c>fixed64</c> parameter and by flipping
/// each existing <c>fixed64</c>/<c>float32</c> parameter to the other type. Unreferenced decimal literals must keep their
/// inferred type, or the perturbed function must be rejected.
/// </remarks>
public static class DecimalLaws {
    /// <summary>Injected statements containing decimal literals whose types are fixed by annotation or suffix.</summary>
    const string Settled = " let half: unit64 = 0.5 let same = 0.1fixed64 + 0.2 == 0.3 let more = 0.25float32 < 0.5 ";
    /// <summary>Injected statements containing decimal literals with no local type constraint.</summary>
    static readonly string[] Alone = [" let alone = 0.1 + 0.2 == 0.3 ", " let alone = (sqrt(1), 0.1).y == 0 ", " let alone = either(x = either(x = 0.1)) == 0 "];
    const string Either = "\nfn either(x: fixed64) -> fixed64 { return x }\nfn either(x: float32) -> float32 { return x }\n";

    public static void Kept() {
        var sources = Files.Find([Path.Combine(Paths.Root, "src", "std")]).Select(f => Files.Read(Paths.Root, f)).ToList();
        var made = new Session().Compile(sources, false);
        Assert.True(made.Succeeded, $"src/std failed to compile:\n{made.Diagnostics.FirstOrDefault()}");
        var faces = made.Modules.ToDictionary(m => m.Key, m => m.Value.Interface, StringComparer.Ordinal);
        var (asked, refused, kept) = (0, 0, 0);
        Parallel.ForEach(sources.SelectMany(s => Functions(s).Select((f, nth) => (Source: s, Function: f, Nth: nth))), x => {
            var (text, parameters) = (x.Source.Text, x.Function.Child(SyntaxKind.Parameters)!.Value);
            var open = x.Function.Child(SyntaxKind.Block)!.Value.Span.Start + 1;
            foreach (var planted in new[] { Settled, Alone[x.Nth % Alone.Length] }) {
                var body = planted + text[open..] + Either;
                var end = text.LastIndexOf(')', parameters.Span.End - 1);
                var comma = parameters.All(SyntaxKind.Parameter).Any() && !text[..end].TrimEnd().EndsWith(',') ? ", " : "";
                var type = parameters.Text.Contains("float32", StringComparison.Ordinal) ? "fixed64" : "float32";
                Ask(text[..open] + body, text[..end] + $"{comma}extra: {type}" + text[end..open] + body, "extra", $"a parameter 'extra: {type}' more");
            }
            foreach (var p in parameters.All(SyntaxKind.Parameter)) {
                var (at, type) = (p.Nodes[^1].Span.Start, p.Nodes[^1].Text);
                var other = type.StartsWith("fixed64", StringComparison.Ordinal) ? "float32" : type.StartsWith("float32", StringComparison.Ordinal) ? "fixed64" : null;
                if (other is not null) {
                    Ask(text, text[..at] + other + text[(at + other.Length)..], p.TextOf(p.Token(TokenKind.Name)!.Value), $"'{p.Text}' as a {other}");
                }
            }

            void Ask(string before, string after, string parameter, string how) {
                Interlocked.Increment(ref asked);
                var now = Functions(new(x.Source.Path, after))[x.Nth];
                var others = Types(now, faces, out var isRefused);
                if (isRefused) {
                    Interlocked.Increment(ref refused);
                    return;
                }
                var was = Functions(new(x.Source.Path, before))[x.Nth];
                var types = Types(was, faces, out _);
                foreach (var (first, second) in Apart(was, parameter).Zip(Apart(now, parameter))) {
                    var (line, column) = was.Tree.Source.Position(first.Span.Start);
                    var (one, two) = (types.GetValueOrDefault(first.Span), others.GetValueOrDefault(second.Span));
                    Assert.True(one == two, $"{x.Source.Path}:{line}:{column}: decimal {first.Text} inferred as {one}, but as {two} after adding unrelated {how}:\n{was.Text}");
                    Interlocked.Increment(ref kept);
                }
            }
        });
        Console.WriteLine($"front/decimals: {asked} signatures perturbed, {refused} rejected, {kept} unreferenced decimals kept their type");
        Assert.True(kept > 0 && refused > 0, "expected both preserved decimals and rejected perturbations");
    }

    static List<Syntax> Functions(Source source) => [.. Parser.Parse(source, new Diagnostics()).Root.All(SyntaxKind.Module).SelectMany(m => m.All(SyntaxKind.Function)).Where(f => f.Child(SyntaxKind.Block) is not null)];

    /// <summary>Returns the inferred type of each decimal literal in the function's module and sets <paramref name="refused"/> if checking reports an error in the function.</summary>
    static IReadOnlyDictionary<Span, Ty> Types(Syntax f, IReadOnlyDictionary<string, ModuleInterface> faces, out bool refused) {
        var module = f.Tree.Root.All(SyntaxKind.Module).First(m => m.Span.Start <= f.Span.Start && f.Span.End <= m.Span.End);
        var d = new Diagnostics();
        var symbol = Checker.Check(module, d, faces);
        refused = d.All.Any(x => f.Span.Start <= x.Span.Start && x.Span.End <= f.Span.End);
        return symbol.Decimals;
    }

    /// <summary>Returns decimal literals in statements that do not reference <paramref name="parameter"/> or any variable derived from it.</summary>
    static List<Syntax> Apart(Syntax f, string parameter) {
        var (touched, apart) = (new HashSet<string>(StringComparer.Ordinal) { parameter }, new List<Syntax>());
        static IEnumerable<Syntax> All(Syntax s) => s.Nodes.SelectMany(All).Prepend(s);
        void Statement(Syntax s) {
            if (s.Nodes.Any(n => All(n).Any(x => x.Kind == SyntaxKind.Block))) {
                s.Nodes.ForEach(Statement);
            } else if (s.Kind != SyntaxKind.Block || s.Nodes.Count == 0) {
                if (!All(s).Any(x => x.Kind == SyntaxKind.Name && touched.Contains(x.Text))) {
                    apart.AddRange(All(s).Where(x => x.Kind == SyntaxKind.Number && x.Text.Contains('.')));
                    return;
                }
                // Unannotated bindings inherit the type of their initializer, and assignments constrain the target.
                for (var i = 0; s.Token(TokenKind.Name, i) is { } name; i++) { touched.Add(s.TextOf(name)); }
                if (s.Kind == SyntaxKind.Assign) { touched.UnionWith(All(s.Nodes[0]).Where(x => x.Kind == SyntaxKind.Name).Select(x => x.Text)); }
            } else {
                s.Nodes.ForEach(Statement);
            }
        }
        Statement(f.Child(SyntaxKind.Block)!.Value);
        return apart;
    }
}
