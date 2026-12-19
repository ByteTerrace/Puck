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
        Console.WriteLine($"runner/planted-stand: {bugs.Count} bugs to plant, {bugs.Count(b => b.Harmless is not null)} of them known to change nothing that matters, {bugs.Count(b => b.Withheld is not null)} withheld");
    }

    /// <summary>
    /// Each bug in the language's own sources is a program that checks: one the compiler refuses is noticed by every law that compiles it, which
    /// says nothing of them.
    /// </summary>
    [Law("runner/planted-checks", Slow = true, Most = 224, Keeps = 48)]  // a session with the node's and both stubs' modules, and the versions a bug makes of one
    public static void Checks() {
        var session = new Compiler.Session();
        var (bugs, wrong, programs) = (0, new List<string>(), new HashSet<string>());
        foreach (var b in Planting.Read(Paths.Root).Where(b => b.File.StartsWith("src/", StringComparison.Ordinal))) {
            var place = Planting.Place(Paths.Root, b).File!;
            var text = File.ReadAllText(Path.Combine(Paths.Root, place));
            if (programs.Add(place) && Planting.Refused(Paths.Root, place, text, session) is { } own) {
                throw new LawFailure($"{place} checks as it is, or this law shows nothing: {own}");
            }
            if (Planting.Refused(Paths.Root, place, text.Replace(b.Before, b.After, StringComparison.Ordinal), session) is { } problem) {
                wrong.Add($"{b.List}: {b.Name}: {problem}");
            }
            bugs++;
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {bugs} planted bugs are no programs; write '+' lines that check: {string.Join("; ", wrong)}");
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

        bug: one law fails by chance
        in: bootstrap/Laws/word.puck
        - forty-two
        + forty-two, once refused
        laws: mini/

        bug: the answer is never asked
        in: bootstrap/Laws/Answer.cs
        - Value => 42;
        + Value => 44;
        laws: mini/
        withheld: a machine stopped with it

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
            // It fails once, as a law does whose program the system could not start, and never again.
            var refused = Path.Combine(AppContext.BaseDirectory, "refused");
            if (word == "forty-two, once refused") {
                if (File.Exists(refused)) {
                    return 0;
                }
                File.WriteAllText(refused, "");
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
            // Its journal says when its laws run, which is when a machine would stop in it.
            bool Planted() {
                var journals = Directory.Exists(Path.Combine(root, "out", "plant")) ? Directory.GetFiles(Path.Combine(root, "out", "plant"), "journal-*.txt") : [];
                if (journals.Length == 0) {
                    return false;
                }
                using var reader = new StreamReader(new FileStream(journals[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                return reader.ReadToEnd().Contains("\tasks\t", StringComparison.Ordinal);
            }
            var clock = Stopwatch.StartNew();
            while (!Planted()) {
                Assert.True(clock.Elapsed.TotalSeconds < 120 && !run.HasExited, $"the bug was planted and its laws run: {(run.HasExited ? run.StandardOutput.ReadToEnd() : "")}");
                Thread.Sleep(50);
            }
            run.Kill(true);
            run.WaitForExit();
        }
        Assert.Equal(string.Join('\n', before), string.Join('\n', Files(root)), "every file of the checkout after the kill");
        string Plant(params string[] args) => Planting.Start(root, 300, "dotnet", [Path.Combine(AppContext.BaseDirectory, "Puck.Laws.dll"), "--plant", "--in", root, .. args]).Output;
        void Says(string output, params string[] all) {
            foreach (var want in all) {
                Assert.True(output.Contains(want, StringComparison.Ordinal), $"the run after it says '{want}': {output}");
            }
        }
        // The bug the run was killed in is on the disk, with the laws that were running: it is said and left alone, and the rest goes on.
        var journal = File.ReadAllText(Directory.GetFiles(Path.Combine(root, "out", "plant"), "journal-*.txt").Single());
        Says(journal, "\tbegins\tmini: the answer is another\n", "\tasks\tmini: the answer is another\t--first-failure --fast mini/");
        var output = Plant();
        Says(output, "UNFINISHED mini: the answer is another", "noticed   mini: the word is another | mini/word", "withheld  mini: the answer is never asked | a machine stopped with it", "chance    mini: one law fails by chance | failed once and then held: mini/word", "UNSEEN    mini: one law fails by chance | no law noticed", "4 of 4 planted: 1 noticed, 0 harmless, 3 to look at, and 1 withheld");
        output = Plant("--retry");
        Says(output, "noticed   mini: the answer is another | mini/answer", "noticed   mini: the word is another | mini/word (0.1 ms): 42 and forty-three (before)", "4 of 4 planted: 2 noticed, 0 harmless, 2 to look at, and 1 withheld");
        Assert.True(!File.ReadAllText(Directory.GetFiles(Path.Combine(root, "out", "plant"), "journal-*.txt").Single()).Contains("never asked", StringComparison.Ordinal), "a withheld bug never goes in, with --retry or without");
        Assert.Equal(string.Join('\n', before), string.Join('\n', Files(root)), "every file of the checkout after a whole run");
        Assert.True(output.Contains("NO CHANGE mini: a file nothing compiles", StringComparison.Ordinal), $"a bug that changes no library is none, and it says so: {output}");
        File.AppendAllText(Path.Combine(root, "bootstrap", "Laws", "Answer.cs"), "// not built\n");
        File.Delete(Directory.GetFiles(Path.Combine(root, "out", "plant"), "journal-*.txt").Single());
        output = Plant("mini: the word is another");
        Assert.True(output.Contains("0 of 1 planted", StringComparison.Ordinal) && output.Contains("its build is not the checkout's in Puck.Laws.dll", StringComparison.Ordinal), $"a checkout whose build is older than its sources is refused: {output}");
    }

    /// <summary>
    /// No bug goes in while the machine has too little left to commit: the tool says so once and goes on when there is enough, and at once
    /// where the system does not say.
    /// </summary>
    [Law("runner/planting-waits-for-room")]
    public static unsafe void Waits() {
        static (int Pauses, string Said) After(params long?[] left) {
            var (at, pauses, said) = (0, 0, new List<string>());
            Planting.Await(12288, () => left[at++], said.Add, () => pauses++);
            return (pauses, string.Join(" / ", said));
        }
        Assert.Equal((3, "waiting: the machine has 5000 MiB left to commit, and no bug goes in under 12288"), After(5000, 11800, 12287, 12288), "a machine that fills and empties");
        Assert.Equal((0, ""), After(12288), "just enough");
        Assert.Equal((0, ""), After((long?)null), "a system that does not say");
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) {
            return;
        }
        var before = Confined.Room();
        Assert.True(before is > 0 and < 64L << 20, $"what is left to commit, in MiB: {before}");
        if (OperatingSystem.IsWindows()) {
            // The same from the system's other account of it, in pages. Others take and give between the two.
            var pages = stackalloc nuint[14];
            Assert.True(K32GetPerformanceInfo(pages, (uint)(14 * sizeof(nuint))) != 0, "Windows gives its performance information");
            var other = (long)((pages[2] - pages[1]) * pages[10] >> 20);
            Assert.True(before is { } left && Math.Abs(other - left) < 1024, $"what is left to commit is {before} MiB, and the commit limit less the commit total {other}");
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern unsafe int K32GetPerformanceInfo(nuint* information, uint size);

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

    /// <summary>
    /// Whatever a confined program does, the machine keeps its own: memory taken without end is refused at the bound, bytes written without end and a
    /// run without end are stopped, and a program left behind ends with the run instead of holding its output open. Each is done here.
    /// </summary>
    [Law("runner/planting-confined", Slow = true)]
    public static void Confinement() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: the bounds on a whole tree of processes are a Windows job object's");
        }
        var root = Scratch.Fresh("mini-wild");
        foreach (var f in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", "nuget.config", "global.json", ".editorconfig" }) {
            File.Copy(Path.Combine(Paths.Root, f), Path.Combine(root, f));
        }
        var laws = Directory.CreateDirectory(Path.Combine(root, "bootstrap", "Laws")).FullName;
        File.WriteAllText(Path.Combine(laws, "Laws.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><AssemblyName>Puck.Wild</AssemblyName><AllowUnsafeBlocks>true</AllowUnsafeBlocks></PropertyGroup></Project>\n");
        File.WriteAllText(Path.Combine(laws, "Program.cs"), """
            using System.Runtime.InteropServices;
            switch (args[0]) {
                case "eat": {
                    var taken = 0;
                    unsafe {
                        while (VirtualAlloc(0, 16 << 20, 0x3000, 4) != 0) { taken += 16; }
                    }
                    Console.WriteLine($"refused after {taken}");
                    Thread.Sleep(60_000);
                    break;
                }
                case "write": {
                    using var f = File.Create(args[1]);
                    var some = new byte[1 << 20];
                    while (true) { f.Write(some); }
                }
                case "leave":
                    Console.WriteLine(System.Diagnostics.Process.Start(Environment.ProcessPath!, [System.Reflection.Assembly.GetExecutingAssembly().Location, "spin"]).Id);
                    break;
                case "spin":
                    while (true) { }
            }
            [DllImport("kernel32")] static extern nint VirtualAlloc(nint at, nuint size, uint type, uint protect);

            """);
        Assert.True(Planting.Build(root) is null, $"the wild program builds: {Planting.Build(root)}");
        var program = Path.Combine(laws, "bin", "Release", "net11.0", "Puck.Wild.dll");
        Confined.Ran Run(int seconds, params string[] args) => Confined.Run(new(seconds, Memory: 512, Written: 64), root, null, "dotnet", [program, .. args]);

        var ate = Run(30, "eat");
        Assert.True(ate.Stopped?.Contains("MiB of the 512 they may hold together", StringComparison.Ordinal) == true && ate.Peak is >= 480 and < 600 && ate.Output.StartsWith("refused after ", StringComparison.Ordinal), $"memory without end stops at the bound: {ate}");
        var file = Path.Combine(root, "wild.bin");
        var wrote = Run(30, "write", file);
        Assert.True(wrote.Stopped == "it wrote over 64 MiB", $"writing without end is stopped: {wrote}");
        var spun = Run(2, "spin");
        Assert.True(spun.Stopped == "it did not end in 2 s", $"a run without end is stopped: {spun}");
        var clock = Stopwatch.StartNew();
        var left = Run(30, "leave");
        Assert.True(left is { Stopped: null, Exit: 0, Left: 1 } && clock.Elapsed.TotalSeconds < 20, $"a program left behind is counted, and does not hold the run's output open: {left}, after {clock.Elapsed.TotalSeconds:0} s");
        var id = int.Parse(left.Output.Trim());
        Assert.True(!Process.GetProcesses().Any(p => p.Id == id && p.ProcessName == "dotnet" && p.Threads.Count > 0 && !p.HasExited), "and it ends with the run");
        Console.WriteLine($"runner/planting-confined: stopped at {ate.Peak} MiB committed and at {wrote.Written} MiB written");
    }
}
