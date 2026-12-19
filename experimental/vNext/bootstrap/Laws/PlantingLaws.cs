using System.Diagnostics;

namespace Puck.Laws;

/// <summary>What the planting tool rests on (Planting.cs): its lists stand, and no bug outlives its turn.</summary>
public static class PlantingLaws {
    /// <summary>Each bug's text stands once in its file, and is changed, so a list does not rot unseen between two plantings.</summary>
    [Law("runner/planted-stand")]
    public static void Stand() {
        var bugs = Planting.Read(Paths.Root);
        var fallen = bugs.Select(b => (Bug: b, b.Before == b.After ? "it changes nothing" : Planting.Place(Paths.Root, b).Why)).Where(b => b.Item2.Length > 0).ToList();
        Assert.True(fallen.Count == 0, $"{fallen.Count} planted bugs no longer stand; write their '-' lines as the files have them now, or remove them: {string.Join("; ", fallen.Select(f => $"{f.Bug.List}: {f.Bug.Name}: {f.Item2}"))}");
        Console.WriteLine($"runner/planted-stand: {bugs.Count} bugs to plant, {bugs.Count(b => b.Harmless is not null)} of them known to change nothing that matters");
    }

    const string Lists = """
        bug: the answer is another
        in: bootstrap/Laws/Answer.cs
        - Value => 42;
        + Value => 43;
        laws: mini/

        bug: the word is another
        in: bootstrap/Laws/word.puck
        - forty-two
        + forty-three
        laws: mini/

        bug: a file nothing compiles
        in: bootstrap/Laws/Spare.cs
        - // spare
        + // another
        laws: mini/
        """;

    /// <summary>A tree of vNext's shape and build with one small program for its laws: one answer in C#, one in a file that is read as it runs.</summary>
    static string Small(string name) {
        var root = Scratch.Fresh(name);
        foreach (var f in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", "nuget.config", "global.json", ".editorconfig" }) {
            File.Copy(Path.Combine(Paths.Root, f), Path.Combine(root, f));
        }
        var laws = Directory.CreateDirectory(Path.Combine(root, "bootstrap", "Laws")).FullName;
        Directory.CreateDirectory(Path.Combine(laws, "planted"));
        File.WriteAllText(Path.Combine(laws, "planted", "mini.txt"), Lists.ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(laws, "Laws.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><AssemblyName>Puck.Laws</AssemblyName></PropertyGroup><ItemGroup><Compile Remove=\"Spare.cs\" /></ItemGroup></Project>\n");
        File.WriteAllText(Path.Combine(laws, "Answer.cs"), "namespace Mini;\n\npublic static class Answer {\n    public static int Value => 42;\n}\n");
        File.WriteAllText(Path.Combine(laws, "Spare.cs"), "// spare\n");
        File.WriteAllText(Path.Combine(laws, "word.puck"), "forty-two\n");
        // A wrong answer is slow to find, so that a run can be killed while its bug is in.
        File.WriteAllText(Path.Combine(laws, "Program.cs"), """
            var word = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "word.puck")).Trim();
            if (Mini.Answer.Value != 42) {
                Thread.Sleep(int.Parse(Environment.GetEnvironmentVariable("MINI_WAIT") ?? "0"));
            }
            if (Mini.Answer.Value != 42 || word != "forty-two") {
                Console.WriteLine($"FAIL mini/{(Mini.Answer.Value != 42 ? "answer" : "word")} (0.1 ms): {Mini.Answer.Value} and {word}");
                return 1;
            }
            return 0;

            """);
        Assert.True(Planting.Build(root) is null, $"the small tree builds: {Planting.Build(root)}");
        return root;
    }

    static SortedDictionary<string, string> Files(string root) => new(Directory.EnumerateFiles(Path.Combine(root, "bootstrap"), "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))), StringComparer.Ordinal);

    /// <summary>
    /// A run killed while its bug is in leaves the checkout as it was, sources and build, and the next run begins from a copy without the bug:
    /// it would otherwise call the tree unsound, or the next bug noticed by the last one's law.
    /// </summary>
    [Law("runner/planting-killed", Slow = true)]
    public static void Killed() {
        var root = Small("mini-killed");
        var before = Files(root);
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Puck.Laws.dll"), "--plant", "--in", root, "answer"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.Environment["MINI_WAIT"] = "120000";
        using (var run = Process.Start(start)!) {
            var copy = Path.Combine(root, "out", "plant", "0");
            var library = Path.Combine(copy, "bootstrap", "Laws", "bin", "Release", "net11.0", "Puck.Laws.dll");
            var clean = Path.Combine(root, "bootstrap", "Laws", "bin", "Release", "net11.0", "Puck.Laws.dll");
            bool Planted() {
                try {
                    return File.ReadAllText(Path.Combine(copy, "bootstrap", "Laws", "Answer.cs")).Contains("43", StringComparison.Ordinal) && !File.ReadAllBytes(library).AsSpan().SequenceEqual(File.ReadAllBytes(clean));
                } catch (IOException) {
                    return false;  // being written
                }
            }
            var clock = Stopwatch.StartNew();
            while (!Planted()) {
                Assert.True(clock.Elapsed.TotalSeconds < 120 && !run.HasExited, $"the bug was planted and built: {(run.HasExited ? run.StandardOutput.ReadToEnd() : "")}");
                Thread.Sleep(50);
            }
            run.Kill(true);
            run.WaitForExit();
        }
        Assert.Equal(string.Join('\n', before), string.Join('\n', Files(root)), "every file of the checkout after the kill");
        var (_, output, _) = Planting.Start(root, 300, "dotnet", Path.Combine(AppContext.BaseDirectory, "Puck.Laws.dll"), "--plant", "--in", root);
        Assert.Equal(string.Join('\n', before), string.Join('\n', Files(root)), "every file of the checkout after a whole run");
        foreach (var want in new[] { "noticed   mini: the answer is another | mini/answer", "noticed   mini: the word is another | mini/word", "3 of 3 planted: 2 noticed, 0 harmless, 1 to look at" }) {
            Assert.True(output.Contains(want, StringComparison.Ordinal), $"the run after it says '{want}': {output}");
        }
        Assert.True(output.Contains("NO CHANGE mini: a file nothing compiles", StringComparison.Ordinal), $"a bug that changes no library is none, and it says so: {output}");
        File.AppendAllText(Path.Combine(root, "bootstrap", "Laws", "Answer.cs"), "// not built\n");
        (_, output, _) = Planting.Start(root, 300, "dotnet", Path.Combine(AppContext.BaseDirectory, "Puck.Laws.dll"), "--plant", "--in", root, "word");
        Assert.True(output.Contains("0 of 1 planted", StringComparison.Ordinal) && output.Contains("its build is not the checkout's in Puck.Laws.dll", StringComparison.Ordinal), $"a checkout whose build is older than its sources is refused: {output}");
    }

    /// <summary>
    /// A file restored with its old time is not built again, so the library still holds the bug: the tool sees the difference and stops,
    /// and its own restoring writes a new time, after which the library is the checkout's again.
    /// </summary>
    [Law("runner/planting-old-time", Slow = true)]
    public static void OldTime() {
        var root = Small("mini-time");
        var bug = Planting.Read(root)[0];
        var tree = new Planting.Tree(root, 0);
        tree.Ready();
        tree.Holds(bug.Laws);
        var file = Path.Combine(tree.Root, bug.File);
        var (bytes, time) = (File.ReadAllBytes(file), File.GetLastWriteTimeUtc(file));
        Assert.True(tree.Plant(bug) is null && tree.Different().SequenceEqual(["Puck.Laws.dll"]), "the bug changes the one library");
        File.WriteAllBytes(file, bytes);
        File.SetLastWriteTimeUtc(file, time);
        Assert.True(Planting.Build(tree.Root) is null && tree.Different().Count == 1, "a build after a restore with the old time leaves the bug in the library, or this law shows nothing");
        tree.TakeOut();
        Assert.Equal(0, tree.Different().Count, "libraries that differ once the tool has taken the bug out");
        // The same fault where nobody writes the file again: the tool refuses to go on.
        Assert.True(tree.Plant(bug) is null, "planted again");
        var left = new Planting.Tree(root, 0);
        File.WriteAllBytes(file, bytes);
        File.SetLastWriteTimeUtc(file, time);
        try {
            left.Ready();
        } catch (Planting.Unsound u) {
            Assert.True(u.Message.Contains("a bug is still in this one", StringComparison.Ordinal), u.Message);
            return;
        }
        throw new LawFailure("a copy whose library still held a bug was taken for the checkout");
    }
}
