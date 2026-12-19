using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>Try one edit at a time in a private copy. See README.md for the list format and verdicts.</summary>
public static class Planting {
    internal sealed record Bug(string List, string Name, string File, string Before, string After, string[] Laws, string? Harmless, string? Withheld = null);
    const string Project = "bootstrap/Laws";
    static string Output(string root) => Path.Combine(root, "bootstrap", "Laws", "bin", "Release", "net11.0");
    static string Lists(string root) => Path.Combine(root, "bootstrap", "Laws", "planted");

    internal static List<Bug> Read(string root) {
        var bugs = new List<Bug>();
        foreach (var file in Directory.GetFiles(Lists(root), "*.txt").Order(StringComparer.Ordinal)) {
            foreach (var block in Regex.Split(File.ReadAllText(file).ReplaceLineEndings("\n"), "\n[ \t]*\n")) {
                var lines = block.Split('\n').Where(l => l.Length > 0 && l[0] != '#').ToList();
                if (lines.Count == 0) {
                    continue;
                }
                string? Field(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ": ", StringComparison.Ordinal))?[(name.Length + 2)..];
                string Side(char sign) => string.Join('\n', lines.Where(l => l[0] == sign).Select(l => l.Length > 2 ? l[2..] : ""));
                var name = Field("bug") ?? throw new LawFailure($"{Path.GetFileName(file)}: a block has no 'bug:' line: {lines[0]}");
                bugs.Add(new(Path.GetFileNameWithoutExtension(file), name, Field("in") ?? throw new LawFailure($"'{name}' names no file: add an 'in:' line"), Side('-'), Side('+'),
                    Field("laws")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [], Field("harmless"), Field("withheld")));
            }
        }
        if (bugs.GroupBy(b => b.Name).FirstOrDefault(g => g.Count() > 1) is { } twice) {
            throw new LawFailure($"two planted bugs are named '{twice.Key}'");
        }
        Assert.True(bugs.Count > 0, "no planting lists found");
        return bugs;
    }

    const string Asked = "PUCK_LAWS_PLANTED";
    /// <summary>Whether planting asks these laws: their answer has to be the same twice, so no law takes a new seed, and nobody reads more than its first line.</summary>
    public static bool Asks { get; private set; } = Environment.GetEnvironmentVariable(Asked) is not null;

    internal static int Count(string text, string part) {
        var n = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); part.Length > 0 && at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal)) {
            n++;
        }
        return n;
    }

    /// <summary>The file of a tree that holds a bug's text once, from the tree's root; null with why where there is none.</summary>
    internal static (string? File, string Why) Place(string root, Bug b) {
        if (b.Before.Length == 0 || b.Before == b.After || b.File.Contains('\\') || b.File.Contains(':') || b.File.Split('/').Contains("..") || Path.IsPathRooted(b.File))
            return (null, "expected a change inside the tree");
        var at = Path.Combine(root, b.File);
        var files = b.File.EndsWith('/') && Directory.Exists(at) ? Directory.GetFiles(at) : File.Exists(at) ? [at] : [];
        var counts = files.Where(f => Path.GetExtension(f) is ".cs" or ".puck").Select(f => (File: f, Times: Count(File.ReadAllText(f), b.Before))).Where(f => f.Times > 0).ToList();
        return files.Length == 0 ? (null, $"{b.File} is gone") : counts is [{ Times: 1 } one] ? (Path.GetRelativePath(root, one.File), "") : (null, $"its text stands {counts.Sum(c => c.Times)} times in {b.File}");
    }

    internal static string? Refused(string root, string file) {
        IEnumerable<string> In(params string[] directories) => directories.Select(d => Path.Combine(root, "src", Path.Combine(d.Split('/')))).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.puck"));
        var programs = new List<IEnumerable<string>> { In("node", "std", "os", "os/win", "os/linux", "gpu", "gpu/win", "gpu/linux") };
        foreach (var platform in new[] { "win", "linux" }) {
            programs.Add(In("std", "stub", "stub/" + platform, "stub/test-root"));
            // The selector takes what it needs of the stub's.
            programs.Add(In("std", "selector", "stub", "stub/" + platform).Where(f => Path.GetFileName(f) != "stub.puck"));
        }
        var at = Path.GetFullPath(Path.Combine(root, file));
        foreach (var program in programs.Select(p => p.ToList()).Where(p => p.Contains(at, StringComparer.OrdinalIgnoreCase))) {
            var c = new Compiler.Session().Check([.. program.Order(StringComparer.Ordinal).Select(f => new Compiler.Source(Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))]);
            if (!c.Succeeded) {
                return $"{c.Diagnostics[0]}".Split('\n')[0].TrimEnd();
            }
        }
        return null;
    }

    internal static string[] Select(Bug b, string[] names) {
        Assert.True(b.Laws.Length > 0, $"{b.Name} names no laws");
        return [.. b.Laws.SelectMany(f => {
            var matches = names.Where(n => f.EndsWith('/') ? n.StartsWith(f, StringComparison.Ordinal) : n == f).ToArray();
            Assert.True(matches.Length != 0, $"{b.Name} names no such law or group: {f}");
            return matches;
        }).Distinct()];
    }

    // Never reuse a directory from another run or follow a link out of this tree.
    static string Copy() {
        var root = Scratch.Fresh("p");
        void Over(string from, string to) {
            Directory.CreateDirectory(to);
            foreach (var item in new DirectoryInfo(from).EnumerateFileSystemInfos()) {
                if (item.Name is "bin" or "obj" or "out" or ".git" || item.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var path = Path.Combine(to, item.Name);
                if (item is DirectoryInfo) Over(item.FullName, path);
                else File.Copy(item.FullName, path);
            }
        }
        Over(Paths.Root, root);
        Over(Output(Paths.Root), Output(root));
        foreach (var project in Directory.GetDirectories(Path.Combine(Paths.Root, "bootstrap"))) {
            var refs = Path.Combine(project, "obj", "Release", "net11.0", "ref");
            if (Directory.Exists(refs)) Over(refs, Path.Combine(root, Path.GetRelativePath(Paths.Root, refs)));
        }
        return root;
    }

    static void Room() {
        while ((Confined.Room() ?? throw new LawFailure("cannot check free memory")) < 12288) Thread.Sleep(5000);
    }

    static void Build(string root, string project, bool restore) {
        Room();
        var ran = Confined.Run(new(600), root, null, "dotnet", ["build", project, "-c", "Release", "-v:q", "--disable-build-servers",
            "--no-dependencies", "-p:UseAppHost=false", "-o", Output(root), .. restore ? Array.Empty<string>() : ["--no-restore"]]);
        Assert.True(ran.Stopped is null && ran.Exit == 0, ran.Stopped ?? ran.Output.Split('\n').FirstOrDefault(l => l.Contains("error", StringComparison.Ordinal)) ?? $"build exited {ran.Exit}");
    }

    // Only the confined child checks changed Puck code. A refusal is a bad example, not a witness.
    internal static string? Check() => Environment.GetEnvironmentVariable(Asked) is { Length: > 1 } file ? Refused(Paths.Root, file) : null;

    static string? Witness(string root, string source, params string[] args) {
        Room();
        var env = new Dictionary<string, string> { [Asked] = source, ["PUCK_M2_DIR"] = "", ["PUCK_PACER"] = "", ["PUCK_DEFENDER_DIR"] = "" };
        var ran = Confined.Run(new(600), root, env, "dotnet", [Path.Combine(Output(root), "Puck.Laws.dll"), "--first-failure", .. args]);
        var lines = ran.Output.Split('\n');
        if (ran.Stopped is { } stop) throw new LawFailure(stop);
        if (ran.Exit == 0 && lines.Any(l => l.StartsWith("pass ", StringComparison.Ordinal))) return null;
        var failure = lines.FirstOrDefault(l => l.StartsWith("FAIL ", StringComparison.Ordinal));
        if (ran.Exit == 1 && failure?.Split(' ') is [_, var name, ..] && name.Contains('/') && failure.StartsWith($"FAIL {name} (", StringComparison.Ordinal)) return name;
        throw new LawFailure(failure ?? (ran.Exit == 0 ? "no selected law ran" : $"exit {ran.Exit}: {ran.Output.Trim().Split('\n').Last()}"));
    }

    internal static int Run(string[] args) {
        var words = args.Where(a => a != "--quick").ToArray();
        var bugs = Read(Paths.Root).Where(b => words.Length == 0 || words.Any(w => $"{b.List} {b.Name} {b.File}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        Assert.True(bugs.Count > 0 && !words.Any(w => w.StartsWith("--", StringComparison.Ordinal)), "use --plant [--quick] [word ...] matching a bug, list or file");
        Asks = true;
        var names = Runner.Discover().Select(l => l.Name).ToArray();
        var (tree, clean) = (new Lazy<string>(Copy), new Lazy<string>(Copy));
        var built = new HashSet<string>();
        var failed = false;
        var proved = new HashSet<string>();
        foreach (var b in bugs) {
            var key = $"{b.List}: {b.Name}";
            if (b.Withheld is not null) {
                Console.WriteLine($"withheld {key} | {b.Withheld}");
                continue;
            }
            try {
                var laws = Select(b, names);
                var root = tree.Value;
                var (file, why) = Place(root, b);
                var path = Path.Combine(root, file ?? throw new LawFailure(why));
                var puck = path.EndsWith(".puck", StringComparison.Ordinal);
                var project = file!.Split(Path.DirectorySeparatorChar) is ["bootstrap", var name, ..] ? $"bootstrap/{name}" : Project;
                string[] Changed() => Directory.GetFiles(Output(Paths.Root), "*.dll").Where(f =>
                    !File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(Output(root), Path.GetFileName(f))))).ToArray();
                if (!puck && !built.Contains(project)) {
                    Build(root, project, true);
                    if (Changed() is { Length: > 0 } changed) {
                        Console.WriteLine($"FAIL {key} | {project} builds differently in {string.Join(", ", changed.Select(Path.GetFileName))}, rebuild the checkout");
                        return 1;
                    }
                    built.Add(project);
                }
                Room();
                var original = File.ReadAllText(path);
                try {
                    File.WriteAllText(path, original.Replace(b.Before, b.After, StringComparison.Ordinal));
                    if (!puck) {
                        Build(root, project, false);
                        Assert.True(Changed().Length == 1, "expected exactly one changed library");
                    }
                    var law = Witness(root, puck ? file! : "1", ChildRun.Only(laws));
                    Assert.True(law is null || laws.Contains(law), $"unexpected failure in {law}");
                    if (law is null && args.Contains("--quick")) law = Witness(root, "1", "--fast", "--without", "runner/");
                    if (law is null) {
                        Assert.True(b.Harmless is not null, "no law noticed");
                        Console.WriteLine($"harmless {key} | {b.Harmless}");
                    } else {
                        Assert.True(Witness(root, "1", "--law", law) == law, $"{law} failed only once");
                        if (!proved.Contains(law)) {
                            Assert.True(Witness(clean.Value, "1", "--law", law) is null, $"{law} fails without the bug");
                            proved.Add(law);
                        }
                        Assert.True(b.Harmless is null, $"called harmless but noticed by {law}");
                        Console.WriteLine($"noticed {key} | {law}");
                    }
                } finally {
                    File.WriteAllText(path, original);
                    if (!puck) {
                        foreach (var f in Changed()) File.Copy(f, Path.Combine(Output(root), Path.GetFileName(f)), true);
                        var refs = Path.Combine(Paths.Root, project, "obj", "Release", "net11.0", "ref");
                        foreach (var f in Directory.GetFiles(refs, "*.dll")) File.Copy(f, Path.Combine(root, Path.GetRelativePath(Paths.Root, f)), true);
                    }
                }
            } catch (LawFailure e) {
                failed = true;
                Console.WriteLine($"FAIL {key} | {e.Message.ReplaceLineEndings(" ")}");
            }
        }
        return failed ? 1 : 0;
    }
}
