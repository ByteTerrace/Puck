using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>
/// Do the laws notice? <c>--plant [word ...]</c> takes each small bug that <c>planted/*.txt</c> lists (those whose name, file or list holds a
/// word given), puts it into a copy of the tree, builds that, runs the laws there and says which law saw it: mutation analysis (DeMillo,
/// Lipton and Sayward, "Hints on Test Data Selection", 1978), with a list a person chose instead of every possible change, so that each
/// survivor means something. It takes two builds and some laws for each bug, so it is for now and then, not for every landing.
/// </summary>
/// <remarks>
/// A harness of this kind lies when a bug outlives its turn, so:
/// <list type="bullet">
/// <item>it starts only from a tree git calls clean, whose laws are built;</item>
/// <item>it plants in a copy under <c>out/plant</c> and never writes in the checkout, so a run that is killed leaves nothing there, and the next
/// run brings the copy back to the checkout;</item>
/// <item>the copy's build has to give each library that the checkout's has, byte for byte (a build here is the same in every directory),
/// before the first bug and again after each one is taken out; where one differs the run ends;</item>
/// <item>a bug in C# has to change some library, or nothing was planted; one in the language has to check (<see cref="Refused"/>), or every law
/// that compiles it would notice a program there is not;</item>
/// <item>a law that fails is asked again, and has noticed only when it fails again: a program the system could not start is no one's bug.</item>
/// </list>
/// And it runs wrong machine code, so:
/// <list type="bullet">
/// <item>the laws of a planted tree run confined (<see cref="Confined"/>): what they and all they start may commit, write and number is bounded by
/// the system, and all of it ends with the run;</item>
/// <item>no bug goes in while the machine has less than 12 GB left to commit (<see cref="Await"/>): what else runs there needs it too;</item>
/// <item>what is about to be tried is on the disk before it is (<see cref="Journal"/>), so a machine that stops says which bug it stopped in, and the
/// next run goes on after it.</item>
/// </list>
/// A list is blocks of lines, with blank ones between and <c>#</c> before a remark:
/// <code>
/// bug: signed &lt; becomes &lt;=
/// in: bootstrap/SpirV/Lower.cs
/// - Cmp.Lt => Ops.SLessThan,
/// + Cmp.Lt => Ops.SLessThanEqual,
/// laws: spirv/
/// </code>
/// The text after <c>-</c> stands once in the file, or in one file of a directory named with its <c>/</c> (more lines, more <c>-</c>), and
/// <c>+</c> takes its place. <c>laws:</c> names the laws that
/// run first, slow ones too. A bug those miss is put to every quick law (<see cref="Everywhere"/>). <c>harmless: why</c> is for a change that
/// alters nothing that matters: it is expected to go unseen, and reported when it does not. <c>withheld: why</c> is for one that is never planted.
/// A bug whose text is gone is stale, and fails the run.
/// </remarks>
public static class Planting {
    internal sealed record Bug(string List, string Name, string File, string Before, string After, string[] Laws, string? Harmless, string? Withheld = null);

    /// <summary>What is said of one bug: whether it needs somebody's attention, and the line.</summary>
    /// <param name="Peak">The most that the laws held committed with the bug in, in MiB.</param>
    internal sealed record Verdict(Bug Bug, bool Wrong, string Word, string Why, double Seconds, long Peak = 0);

    /// <summary>Nothing more can be learned in this run.</summary>
    internal sealed class Unsound(string why) : Exception(why);

    /// <summary>Every quick law but those about the runner itself, the desktop, tools outside the tree and the machine.</summary>
    static readonly string[] Everywhere = ["front/", "pir/", "spirv/", "x86/", "inline/", "products/", "interfaces/", "fixed/", "atomic/", "foreign-c/", "image/", "layout/", "plan/", "vectors/", "elf/", "pe/", "std/", "node/", "stub/", "gpu/", "serve/", "abi/", "frame/", "input/", "boot/", "channel/", "release/", "checkpoint/", "restore/", "chain/"];

    /// <summary>What the journal calls them.</summary>
    const string Quick = "(quick)";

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
        return bugs;
    }

    const string Asked = "PUCK_LAWS_PLANTED";
    /// <summary>Whether planting asks these laws: their answer has to be the same twice, so no law takes a new seed, and nobody reads more than its first line.</summary>
    public static bool Asks { get; } = Environment.GetEnvironmentVariable(Asked) is not null;

    internal static int Count(string text, string part) {
        var n = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); part.Length > 0 && at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal)) {
            n++;
        }
        return n;
    }

    /// <summary>The file of a tree that holds a bug's text once, from the tree's root; null with why where there is none.</summary>
    internal static (string? File, string Why) Place(string root, Bug b) {
        var at = Path.Combine(root, b.File);
        var files = b.File.EndsWith('/') && Directory.Exists(at) ? Directory.GetFiles(at) : File.Exists(at) ? [at] : [];
        var counts = files.Select(f => (File: f, Times: Count(File.ReadAllText(f), b.Before))).Where(f => f.Times > 0).ToList();
        return files.Length == 0 ? (null, $"{b.File} is gone") : counts is [{ Times: 1 } one] ? (Path.GetRelativePath(root, one.File), "") : (null, $"its text stands {counts.Sum(c => c.Times)} times in {b.File}");
    }

    internal static (int Exit, string Output, bool Late) Start(string directory, int seconds, string program, params string[] args) {
        var start = new ProcessStartInfo(program, args) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var p = Process.Start(start)!;
        var (output, errors) = (p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync());
        var late = !p.WaitForExit(seconds * 1000);
        if (late) {
            p.Kill(true);
            p.WaitForExit();
        }
        return (p.ExitCode, output.Result + errors.Result, late);
    }

    internal static string? Build(string root) => Start(root, 600, "dotnet", "build", Project, "-c", "Release", "--nologo", "-v", "q") is { Exit: not 0 } b
        ? b.Output.Split('\n').FirstOrDefault(l => l.Contains("error", StringComparison.Ordinal))?.Trim() ?? "the build failed" : null;

    /// <summary>What the compiler says against a source of a tree with what it is compiled with, the node or a stub or the selector; null when it checks, or is none of theirs.</summary>
    /// <param name="text">What the source is taken to say, where that is not what the file does.</param>
    /// <param name="session">A compiler that has met the other modules before, so that it checks only what changed.</param>
    internal static string? Refused(string root, string file, string? text = null, Compiler.Session? session = null) {
        IEnumerable<string> In(params string[] directories) => directories.Select(d => Path.Combine(root, "src", Path.Combine(d.Split('/')))).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.puck"));
        var programs = new List<IEnumerable<string>> { In("node", "std", "os", "os/win", "os/linux", "gpu", "gpu/win", "gpu/linux") };
        foreach (var platform in new[] { "win", "linux" }) {
            programs.Add(In("std", "stub", "stub/" + platform, "stub/test-root"));
            // The selector takes what it needs of the stub's.
            programs.Add(In("std", "selector", "stub", "stub/" + platform).Where(f => Path.GetFileName(f) != "stub.puck"));
        }
        var at = Path.GetFullPath(Path.Combine(root, file));
        foreach (var program in programs.Select(p => p.ToList()).Where(p => p.Contains(at, StringComparer.OrdinalIgnoreCase))) {
            var c = (session ?? new Compiler.Session()).Check([.. program.Order(StringComparer.Ordinal).Select(f => new Compiler.Source(Path.GetRelativePath(root, f).Replace('\\', '/'), f.Equals(at, StringComparison.OrdinalIgnoreCase) && text is not null ? text : File.ReadAllText(f)))]);
            if (!c.Succeeded) {
                return $"{c.Diagnostics[0]}".Split('\n')[0].TrimEnd();
            }
        }
        return null;
    }

    /// <summary>
    /// What a run tries and finds, a line each, on the disk before anything goes on: <c>out/plant/journal-&lt;commit&gt;.txt</c>. A bug that has its
    /// verdict at this commit is not tried twice. One that was begun and has none is what the machine, or the run, stopped in: it is left alone and
    /// said, until <c>--retry</c>.
    /// </summary>
    internal sealed class Journal {
        FileStream? file;
        readonly Lock gate = new();
        public string Path { get; }
        public Dictionary<string, (string Word, string Line)> Known { get; } = new(StringComparer.Ordinal);
        public List<string> Open { get; } = [];
        /// <summary>The laws that held at this commit with no bug in.</summary>
        public HashSet<string> Held { get; } = new(StringComparer.Ordinal);

        public Journal(string root, string commit) {
            Path = System.IO.Path.Combine(Directory.CreateDirectory(System.IO.Path.Combine(root, "out", "plant")).FullName, $"journal-{commit[..12]}.txt");
            foreach (var line in File.Exists(Path) ? File.ReadAllLines(Path) : []) {
                var parts = line.Split('\t');
                if (parts is [_, "begins", var begun]) {
                    Open.Add(begun);
                } else if (parts is [_, "ends", var ended, var word, var said, ..]) {
                    Open.Remove(ended);
                    Known[ended] = (word, said);
                } else if (parts is [_, "holds", var held]) {
                    Held.UnionWith(held.Split(' '));
                }
            }
        }

        void Write(params string[] parts) {
            lock (gate) {
                file ??= new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                file.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.f}\t{string.Join('\t', parts.Select(p => p.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')))}\n"));
                file.Flush(true);
            }
        }

        public void Holds(string[] laws) => Write("holds", string.Join(' ', laws));
        public void Begins(Bug b) => Write("begins", Key(b));
        /// <summary>The laws about to run on it, so that a stop says which of them it was in.</summary>
        public void Asks(Bug b, string laws) => Write("asks", Key(b), laws);
        /// <summary>A law failed once and then held, with the same bug in.</summary>
        public void Chance(Bug b, string line) => Write("chance", Key(b), line);
        /// <summary>What notices it when the laws named with --without are not asked.</summary>
        public void Else(Bug b, string line) => Write("else", Key(b), line);
        public void Ends(Bug b, string word, string line, long peak) => Write("ends", Key(b), word, line, $"{peak} MiB");
    }

    static string Key(Bug b) => $"{b.List}: {b.Name}";

    /// <summary>
    /// Waits while the machine has less left to commit than is needed, in MiB, and says so once. A machine that runs out stops everything on
    /// it, and what planted code takes before its bound ends it comes on top of what the others there hold.
    /// </summary>
    internal static void Await(long need, Func<long?> left, Action<string> say, Action pause) {
        for (var waits = false; left() is { } now && now < need; waits = true) {
            if (!waits) {
                say($"waiting: the machine has {now} MiB left to commit, and no bug goes in under {need}");
            }
            pause();
        }
    }

    internal static int Run(string[] args) {
        var (jobs, root, retry, room, without) = (1, Paths.Root, false, 12 * 1024L, Array.Empty<string>());
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++) {
            if (args[i] == "--jobs") {
                if (++i == args.Length || !int.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out jobs) || jobs is < 1 or > 8) {
                    Console.WriteLine("FAIL --jobs takes how many bugs to try at once, 1 to 8; each needs about 1.5 GB");
                    return 1;
                }
            } else if (args[i] == "--retry") {
                retry = true;
            } else if (args[i] == "--without" && i + 1 < args.Length) {
                without = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries);
            } else if (args[i] == "--room") {
                if (++i == args.Length || !long.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out room)) {
                    Console.WriteLine("FAIL --room takes how much the machine must have left to commit before a bug goes in, in MiB; 12288 without it");
                    return 1;
                }
            } else if (args[i] == "--in" && ++i < args.Length) {
                root = Path.GetFullPath(args[i]);  // another tree of this shape: the tool's own law has a small one
            } else {
                words.Add(args[i]);
            }
        }
        var bugs = Read(root).Where(b => words.Count == 0 || words.Any(w => w == Key(b) || $"{b.List} {b.Name} {b.File}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        if (bugs.Count == 0) {
            Console.WriteLine($"FAIL no planted bug matches; the lists are in {Lists(root)}");
            return 1;
        }
        if (Start(root, 60, "git", "status", "--porcelain", "--", ".") is var status && (status.Exit != 0 || status.Output.Trim().Length > 0)) {
            Console.WriteLine($"FAIL planting starts from a clean tree, so that what it learns is about a commit; commit this first, or put it aside:\n{status.Output.TrimEnd()}");
            return 1;
        }
        var withheld = bugs.RemoveAll(b => {
            if (b.Withheld is not null) {
                Console.WriteLine($"withheld  {b.List}: {b.Name} | {b.Withheld}");
            }
            return b.Withheld is not null;
        });
        var commit = Start(root, 60, "git", "rev-parse", "HEAD").Output.Trim();
        var journal = new Journal(root, commit);
        var verdicts = new List<Verdict>();
        var queue = new Queue<Bug>();
        foreach (var b in bugs) {
            var key = Key(b);
            if (journal.Known.TryGetValue(key, out var known)) {
                verdicts.Add(new(b, known.Word is not ("noticed" or "harmless"), known.Word, known.Line, 0));
            } else if (!retry && journal.Open.Contains(key)) {
                verdicts.Add(new(b, true, "UNFINISHED", $"a run at this commit ended while it was in; see {journal.Path}, and try it again with --retry", 0));
            } else {
                queue.Enqueue(b);
            }
        }
        foreach (var v in verdicts) {
            Console.WriteLine($"{v.Word,-9} {v.Bug.List}: {v.Bug.Name} | {v.Why} (before)");
        }
        string? unsound = null;
        var clock = Stopwatch.StartNew();
        void Room() => Await(room, Confined.Room, Console.WriteLine, () => Thread.Sleep(5000));
        var threads = Enumerable.Range(0, Math.Min(jobs, queue.Count)).Select(n => new Thread(() => {
            try {
                var tree = new Tree(root, n) { Journal = journal, Without = without };
                tree.Ready();
                Room();
                if (n == 0) {
                    // Once for a commit: every copy has the same bytes.
                    string[] unasked = [.. bugs.SelectMany(b => b.Laws).Distinct().Where(l => !journal.Held.Contains(l))];
                    var quick = !journal.Held.Contains(Quick);
                    if (quick || unasked.Length > 0) {
                        tree.Holds(unasked, quick);
                        journal.Holds(quick ? [.. unasked, Quick] : unasked);
                    }
                }
                while (true) {
                    Room();
                    Bug b;
                    lock (verdicts) {
                        if (unsound is not null || !queue.TryDequeue(out b!)) {
                            return;
                        }
                    }
                    journal.Begins(b);
                    var v = tree.Try(b);
                    journal.Ends(b, v.Word, v.Why, v.Peak);
                    lock (verdicts) {
                        verdicts.Add(v);
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{v.Word,-9} {b.List}: {b.Name} | {v.Why} ({v.Seconds:0} s, {v.Peak} MiB)"));
                    }
                    tree.TakeOut();
                }
            } catch (Unsound u) {
                lock (verdicts) {
                    unsound ??= u.Message;
                }
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        var wrong = verdicts.Where(v => v.Wrong).ToList();
        Console.WriteLine($"{verdicts.Count} of {bugs.Count} planted: {verdicts.Count(v => v.Word == "noticed")} noticed, {verdicts.Count(v => v.Word == "harmless")} harmless, {wrong.Count} to look at{(withheld > 0 ? $", and {withheld} withheld" : "")} ({clock.Elapsed.TotalMinutes:0.0} min)");
        foreach (var v in wrong) {
            Console.WriteLine($"  {v.Word}: {v.Bug.List}: {v.Bug.Name} ({v.Bug.File})");
        }
        if (unsound is not null) {
            Console.WriteLine($"FAIL the run ended early, for nothing more could be learned: {unsound}");
        }
        return unsound is null && wrong.Count == 0 ? 0 : 1;
    }

    /// <summary>A copy of a tree to plant in, one for each job.</summary>
    internal sealed class Tree {
        readonly string from;
        (string Path, byte[] Was)? planted;
        Bug? trying;

        public Journal? Journal { get; init; }
        /// <summary>The most any run of the laws has held committed, in MiB.</summary>
        public long Peak { get; private set; }

        public string Root { get; }

        public Tree(string from, int number) {
            this.from = from;
            Root = Path.Combine(from, "out", "plant", number.ToString(CultureInfo.InvariantCulture));
        }

        static bool Made(string name) => name is "out" or "bin" or "obj";

        /// <summary>Brings the copy to the checkout's files, whatever a run before left in it.</summary>
        void Copy() {
            var kept = new HashSet<string>(StringComparer.Ordinal);
            void Over(string source, string to) {
                Directory.CreateDirectory(to);
                foreach (var f in Directory.GetFiles(source)) {
                    var target = Path.Combine(to, Path.GetFileName(f));
                    kept.Add(target);
                    var bytes = File.ReadAllBytes(f);
                    if (!File.Exists(target) || !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(target))) {
                        File.WriteAllBytes(target, bytes);  // written now, so the build sees it is newer than what it made of the last one
                    }
                }
                foreach (var d in Directory.GetDirectories(source).Where(d => !Made(Path.GetFileName(d)))) {
                    Over(d, Path.Combine(to, Path.GetFileName(d)));
                }
            }
            Over(from, Root);
            foreach (var old in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Where(f => !kept.Contains(f) && !Path.GetRelativePath(Root, f).Split(Path.DirectorySeparatorChar).Any(Made)).ToList()) {
                File.Delete(old);
            }
        }

        /// <summary>Each library a tree's laws run on, by its name and the digest of its bytes: all are its own, since vNext takes no package.</summary>
        static SortedDictionary<string, string> Libraries(string root) {
            var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (Directory.Exists(Output(root))) {
                foreach (var f in Directory.GetFiles(Output(root), "*.dll")) {
                    found[Path.GetFileName(f)] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)));
                }
            }
            return found;
        }

        /// <summary>The libraries in which the copy's build is not the checkout's.</summary>
        public List<string> Different() {
            var (mine, theirs) = (Libraries(Root), Libraries(from));
            return [.. mine.Keys.Union(theirs.Keys).Where(n => mine.GetValueOrDefault(n) != theirs.GetValueOrDefault(n)).Order(StringComparer.Ordinal)];
        }

        /// <summary>The copy as the checkout is, and built to the same bytes.</summary>
        public void Ready() {
            Copy();
            Same("the copy is not yet changed");
        }

        /// <summary>The laws named, slow ones too, and with <paramref name="quick"/> every quick law there is, pass without a bug.</summary>
        public void Holds(string[] laws, bool quick = true) {
            var failing = (laws.Length == 0 ? null : Laws(1800, ["--first-failure", .. laws])) ?? (quick ? Laws(1800, ["--first-failure", "--fast", .. Everywhere]) : null);
            if (failing is not null) {
                throw new Unsound($"the tree as it is does not pass: {failing}");
            }
            Console.WriteLine($"the laws hold without a bug, in {Peak} MiB at most of the {new Confined.Bounds(0).Memory} a planted run may take");
        }

        void Same(string when) {
            if (Build(Root) is { } why) {
                throw new Unsound($"{when}, and it does not build: {why}");
            }
            if (Libraries(from).Count == 0) {
                throw new Unsound($"the checkout's laws are not built: dotnet build {Project} -c Release");
            }
            if (Different() is { Count: > 0 } which) {
                throw new Unsound($"{when}, and its build is not the checkout's in {string.Join(", ", which)}: either the checkout's is older than its sources (build it), or a bug is still in this one");
            }
        }

        /// <summary>The quick ones of the laws named, then all of them, then every quick law there is, until one fails.</summary>
        string? Noticed(string[] named, int seconds, params string[] more) => (named.Length == 0 ? null : Laws(seconds, ["--first-failure", "--fast", .. more, .. named]) ?? Laws(seconds, ["--first-failure", .. more, .. named]))
            ?? Laws(seconds, ["--first-failure", "--fast", .. more, .. Everywhere]);

        /// <summary>Laws, by the beginnings of their names, without which a bug that one of them noticed is asked about again: what they add.</summary>
        public string[] Without { get; init; } = [];

        /// <summary>The first law that fails twice, with what it says; null when every one that could run held.</summary>
        string? Laws(int seconds, params string[] args) {
            for (var time = 0; time < 3; time++) {
                if (trying is not null) {
                    Journal?.Asks(trying, string.Join(' ', args));
                }
                if (Failing(seconds, args) is not { } seen) {
                    return null;
                }
                // A run that was stopped, or that ended without a law's name, is not asked again: it may be as bad the next time.
                if (seen.Split(' ')[0] is var law && (!law.Contains('/') || Failing(seconds, "--law", law) is not null)) {
                    return seen;
                }
                if (trying is not null) {
                    Journal?.Chance(trying, seen);
                }
                Console.WriteLine($"chance    {(trying is null ? "no bug" : Key(trying))} | failed once and then held: {seen}");
            }
            return null;
        }

        string? Failing(int seconds, params string[] args) {
            var (exit, output, stopped, peak, _, left) = Confined.Run(new(seconds), Root, new Dictionary<string, string> { [Asked] = "1" }, "dotnet", [Path.Combine(Output(Root), "Puck.Laws.dll"), .. args]);
            Peak = Math.Max(Peak, peak);
            if (stopped is not null) {
                return $"the laws were stopped: {stopped}";
            }
            if (exit == 0) {
                return null;
            }
            var failed = output.Split('\n').Where(l => l.StartsWith("FAIL ", StringComparison.Ordinal)).ToList();
            if (failed is [var none] && none.StartsWith("FAIL no law ", StringComparison.Ordinal)) {
                return null;  // the laws asked for are all slow, and --fast passed over them, or all left out
            }
            return failed.Count == 0 ? $"the laws ended with {exit}{(left > 0 ? $", and left {left} programs running" : "")}: {output.Trim().Split('\n')[^1].Trim()}"
                : failed[0].Length > 260 ? failed[0][5..260] + "..." : failed[0][5..].Trim();
        }

        /// <summary>Puts a bug in and, where it is C#, builds it; gives why that is no bug at all, or null.</summary>
        public (string Word, string Why)? Plant(Bug b) {
            var (place, gone) = Place(Root, b);
            if (place is null) {
                return ("STALE", gone);
            }
            var path = Path.Combine(Root, place);
            var bytes = File.ReadAllBytes(path);
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            (planted, trying) = ((path, bytes), b);
            File.WriteAllBytes(path, System.Text.Encoding.UTF8.GetBytes(text.Replace(b.Before, b.After, StringComparison.Ordinal)));
            if (path.EndsWith(".puck", StringComparison.Ordinal)) {
                return Refused(Root, place) is { } problem ? ("NO BUILD", problem) : null;
            }
            return Build(Root) is { } why ? ("NO BUILD", why)
                : Different().Count == 0 ? ("NO CHANGE", "the build is the checkout's, byte for byte, so nothing was planted") : null;
        }

        public Verdict Try(Bug b) {
            var clock = Stopwatch.StartNew();
            Peak = 0;
            Verdict Say(bool wrong, string word, string why) => new(b, wrong, word, why, clock.Elapsed.TotalSeconds, Peak);
            if (Plant(b) is { } none) {
                return Say(true, none.Word, none.Why);
            }
            var seen = Noticed(b.Laws, 600);
            if (seen is not null && Without.Any(w => seen.StartsWith(w, StringComparison.Ordinal))) {
                var others = Noticed(b.Laws, 600, [.. Without.SelectMany(w => new[] { "--without", w })]) ?? "no other law noticed";
                Journal?.Else(b, others);
                seen += $" || else: {others}";
            }
            return b.Harmless is { } reason ? seen is null ? Say(false, "harmless", reason) : Say(true, "NOT SO", $"it is said to change nothing ({reason}), and {seen}")
                : seen is null ? Say(true, "UNSEEN", "no law noticed") : Say(false, "noticed", seen);
        }

        /// <summary>Takes the bug out, builds again, and goes on only when every library is the checkout's once more.</summary>
        public void TakeOut() {
            if (planted is { } p) {
                File.WriteAllBytes(p.Path, p.Was);
                (planted, trying) = (null, null);
                if (!File.ReadAllBytes(p.Path).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(from, Path.GetRelativePath(Root, p.Path))))) {
                    throw new Unsound($"{p.Path} is not the checkout's after its bug was taken out");
                }
            }
            Same("its bug was taken out");
        }
    }
}
