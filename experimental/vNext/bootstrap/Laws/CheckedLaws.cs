using System.Collections.Concurrent;
using Puck.Compiler;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/checked: the checker written in Puck (<c>src/compiler/checker.puck</c>) gives the PIR and the interface that the one in C# gives, byte for byte, for each module
/// that it takes. It is given the interfaces of all modules that this one hangs on, as the one in C# makes them. It takes none that the other refuses. What stopped it for
/// all others is counted by reason.
/// </summary>
static class CheckedLaws {
    static readonly string[] Folders = ["src", "worlds", "cases"];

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
            if (!All().Succeeded || All().Modules.GetValueOrDefault(name!) is not { } other) {
                wrong.Add($"{source.Path}: the checker in Puck takes a module that is refused:\n{string.Join('\n', all!.Diagnostics)}\n{pir}");
                return;
            }
            var unpassed = Lowering.Unpassed(other.Symbol!);
            Interlocked.Add(ref functions, unpassed.Functions.Count);
            if (Differs(Printer.Print(unpassed), pir) is { } line) wrong.Add($"{source.Path}: {line}");
            var bytes = other.Interface.Encode();
            if (!bytes.AsSpan().SequenceEqual(face)) wrong.Add($"{source.Path}: the interfaces differ from byte {bytes.AsSpan().CommonPrefixLength(face)} on:\n{Convert.ToHexString(bytes)}\n{Convert.ToHexString(face)}");
        });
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
