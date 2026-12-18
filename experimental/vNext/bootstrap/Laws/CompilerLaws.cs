using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static class CompilerLaws {
    [Law("front/dump")]
    public static void Dump() {
        var path = Path.Combine(Paths.Root, "bootstrap", "Compiler", "fixtures", "slice", "slice.puck");
        var d = new Diagnostics();
        var tree = Parser.Parse(new Source("slice.puck", File.ReadAllText(path)), d);
        Assert.Equal(tree.Source.Text, tree.ToText(), "lossless");
        foreach (var m in tree.Root.All(SyntaxKind.Module)) {
            var symbol = Checker.Check(m, d, new Dictionary<string, ModuleInterface>());
            foreach (var x in d.All) { Console.WriteLine(x); }
            Console.WriteLine(Pir.Printer.Print(Lowering.Lower(symbol)));
        }
    }
}
