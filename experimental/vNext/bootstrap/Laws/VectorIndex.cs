using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>
/// spec/vectors/README.md's index: every vector file with what its own header or <c>.expect</c> says it shows, and the laws that check a
/// spec beyond its files. It is written from the directory and the laws, so it cannot miss one; each spec links to its part and lists none.
/// </summary>
public static partial class VectorIndex {
    public static string Path => System.IO.Path.Combine(Paths.Vectors, "README.md");
    const string Begins = "<!-- From here the runner writes this file: --write-vectors. Law vectors/index checks it. -->\n";

    /// <summary>A part of the index: its directory under spec/vectors (or elsewhere, or none), the spec it belongs to, and the prefix of its laws.</summary>
    sealed record Part(string Name, string Spec, string What, string? Laws = null, string? Directory = null);

    static readonly Part[] Parts = [
        new("fixed", "arithmetic.md", "tables"), new("abi", "abi.md", "tables"), new("boot", "abi.md", "bytes"),
        new("layout", "layout.md", "bytes"), new("restore", "layout.md", "bytes"), new("present", "layout.md", "bytes"), new("state", "layout.md", "bytes"),
        new("image", "image.md", "bytes"), new("plan", "plan.md", "bytes"), new("source", "plan.md", "a table"), new("products", "plan.md", "a table, and the laws of what the compiler makes"),
        new("frame", "frame.md", "bytes"),
        new("scanout", "frame.md", "a recorded table: one device's present timing reports, and the first each swapchain's check must refuse", "gpu/scanout"),
        new("calls", "frame.md", "a recording: what the engine asks of Vulkan over a stand-in for the driver", "gpu/calls"),
        new("budget", "budget.md", "laws alone: the budget section's bytes are in every plan vector"),
        new("input", "input.md", "bytes"), new("recording", "input.md", "bytes"), new("chain", "input.md", "bytes, and the golden trace"), new("lease", "input.md", "bytes"),
        new("checkpoint", "input.md", "bytes"), new("prepare", "input.md", "bytes"), new("report", "input.md", "text"),
        new("release", "release.md", "text"), new("ecdsa-p384-sha384", "release.md", "a table of changes to signed vectors, and outside references", "p384"),
        new("xxh3-128", "layout.md", "outside references: the values xxHash publishes", "xxh3"),
        new("channel", "channel.md", "bytes, since HTTP's lines end in CRLF"), new("pir", "pir.md", "PIR text, in `bootstrap/Pir/fixtures`", null, Paths.PirFixtures),
        new("std", "release.md", "laws alone: std's hashes and signatures against .NET's and the outside references above"),
    ];

    /// <summary>One file's row: its name, what a reader does with it, and what it shows.</summary>
    static IEnumerable<(string Name, string Expect, string Shows)> Files(Part part) {
        var at = part.Directory ?? System.IO.Path.Combine(Paths.Vectors, part.Name);
        if (!System.IO.Directory.Exists(at)) {
            yield break;
        }
        foreach (var file in System.IO.Directory.GetFiles(at, "*", SearchOption.AllDirectories).Select(f => System.IO.Path.GetRelativePath(at, f).Replace('\\', '/')).Order(StringComparer.Ordinal)) {
            var (stem, full) = (System.IO.Path.ChangeExtension(file, null), System.IO.Path.Combine(at, file));
            if (file.EndsWith(".expect", StringComparison.Ordinal)) {
                var said = File.ReadAllLines(full).Select(l => l.Split(": ", 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1], StringComparer.Ordinal);
                yield return (stem, said["expect"].First(), said["meaning"].First());
            } else if (!File.Exists(System.IO.Path.Combine(at, stem + ".expect"))) {
                var shows = Header(full);
                yield return file.EndsWith(".pir", StringComparison.Ordinal) ? (stem, file.StartsWith("refuse/", StringComparison.Ordinal) ? $"refuse {Code().Match(File.ReadLines(full).First())}" : "accept", shows)
                    : file.EndsWith(".txt", StringComparison.Ordinal) ? (file, shows == "" ? "" : "every line", shows == "" ? File.ReadLines(full).First() : shows) : (file, "", "an outside reference, as published");
            }
        }
    }

    [GeneratedRegex("[A-Z]{3}[0-9]{2}")] private static partial Regex Code();
    [GeneratedRegex(@"^.*?\.(?=\s|$)")] private static partial Regex Sentence();

    /// <summary>The first sentence of the comment a file opens with, past the line that names a refusal.</summary>
    static string Header(string file) {
        var said = string.Join(' ', File.ReadLines(file).TakeWhile(l => l.StartsWith('#')).Where(l => !l.StartsWith("# expect:", StringComparison.Ordinal)).Select(l => l.TrimStart('#').Trim()));
        return Sentence().Match(said) is { Success: true } m ? m.Value : said;
    }

    /// <summary>Text for a table's cell: a bar would end it, and a name in angle brackets outside code would be taken for HTML.</summary>
    static string Cell(string text) => string.Join('`', text.Split('`').Select((t, i) => i % 2 == 0 ? t.Replace("<", "&lt;", StringComparison.Ordinal) : t)).Replace("|", "\\|", StringComparison.Ordinal);

    public static string Written() {
        var laws = Runner.Discover().Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
        var s = new StringBuilder(Begins);
        foreach (var part in Parts) {
            s.Append($"\n### {part.Name}\n\nOf [{part.Spec}](../{part.Spec}): {part.What}.\n");
            var files = Files(part).ToList();
            if (files.Count > 0) {
                s.Append("\n| Vector | Expect | Shows |\n|---|---|---|\n");
                foreach (var (name, expect, shows) in files) {
                    s.Append($"| `{name}` | {expect} | {Cell(shows)} |\n");
                }
            }
            var prefix = (part.Laws ?? part.Name) + "/";
            var made = files.Select(f => prefix + (f.Name.EndsWith(".txt", StringComparison.Ordinal) ? f.Name[..^4] : f.Name).Replace('/', '-')).ToHashSet(StringComparer.Ordinal);
            var more = laws.Where(l => l.StartsWith(prefix, StringComparison.Ordinal) && !made.Contains(l) && !l.StartsWith(prefix + "result-", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
            if (more.Count > 0) {
                s.Append($"\n{(files.Count > 0 ? "Laws beside one for each file" : "Laws")}: {string.Join(", ", more.Select(l => $"`{l}`"))}.\n");
            }
        }
        return s.ToString();
    }

    /// <summary>Rewrites the index and leaves what stands above it.</summary>
    public static void Write() => File.WriteAllText(Path, Above() + Written(), new UTF8Encoding(false));

    static string Above() {
        var text = File.ReadAllText(Path).ReplaceLineEndings("\n");
        var at = text.IndexOf(Begins, StringComparison.Ordinal);
        Assert.True(at > 0, $"{Path} has the line its index begins after");
        return text[..at];
    }

    [Law("vectors/index")]
    public static void Index() {
        Assert.Equal(Above() + Written(), File.ReadAllText(Path).ReplaceLineEndings("\n"), "spec/vectors/README.md lists every vector and law; run the laws with --write-vectors");
        foreach (var dir in System.IO.Directory.GetDirectories(Paths.Vectors).Select(System.IO.Path.GetFileName)) {
            Assert.True(Parts.Any(p => p.Name == dir), $"spec/vectors/{dir} is a part of the index; add it with its spec");
        }
        foreach (var part in Parts) {
            Assert.True(File.ReadAllText(System.IO.Path.Combine(Paths.Spec, part.Spec)).Contains($"(vectors/README.md#{part.Name})", StringComparison.Ordinal), $"spec/{part.Spec} links to vectors/README.md#{part.Name}");
        }
    }
}
