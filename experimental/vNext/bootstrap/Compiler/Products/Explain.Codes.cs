using System.Text;

namespace Puck.Compiler;

public static partial class Explain {
    // First, as static fields begin in the order of the text, and All needs this one.
    /// <summary>A UTF-8 file cannot hold a lone UTF-16 surrogate, so the programs of L007, which refuses one, are written here.</summary>
    static readonly (string Refused, string Accepted) Surrogate = ("module Odd\n// a \uD800 alone\n", "module Odd\n// a \U0001F41F whole\n");

    /// <summary>
    /// All language diagnostic explanations, in the order of <c>explain/says.txt</c>: each line a code (with its case after a dot)
    /// and what it means. The program refused with the code is <c>explain/CODE.puck</c>, its correction <c>CODE.fixed.puck</c>, and
    /// programs composed and accepted before them <c>CODE.before.puck</c>, <c>CODE.before-2.puck</c> and on. They are built into
    /// puckc. The <c>front/explained</c> test verifies each entry and each code referenced by the compiler.
    /// </summary>
    public static readonly IReadOnlyList<Entry> All = Load();

    static List<Entry> Load() {
        var assembly = typeof(Explain).Assembly;
        bool Has(string name) => assembly.GetManifestResourceInfo($"explain/{name}") is not null;
        string Read(string name) {
            using var stream = assembly.GetManifestResourceStream($"explain/{name}") ?? throw new InvalidOperationException($"puckc was built without explain/{name}");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        var all = new List<Entry>();
        foreach (var line in Read("says.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var space = line.IndexOf(' ');
            var (key, says) = (line[..space], line[(space + 1)..].TrimEnd('\r'));
            var dot = key.IndexOf('.');
            var (code, named) = dot < 0 ? (key, (string?)null) : (key[..dot], key[(dot + 1)..]);
            if (code == "L007" && named is null) {
                all.Add(new(code, says, Surrogate.Refused, Surrogate.Accepted));
                continue;
            }
            var earlier = new List<string>();
            for (var i = 1; Has($"{key}.before{(i == 1 ? "" : $"-{i}")}.puck"); i++) earlier.Add(Read($"{key}.before{(i == 1 ? "" : $"-{i}")}.puck"));
            all.Add(new(code, says, Read($"{key}.puck"), Read($"{key}.fixed.puck"), named) { Earlier = earlier });
        }
        return all;
    }
}
