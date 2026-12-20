using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Files: the sources under what the command line names, and products written by their hash.</summary>
public static class Files {
    /// <summary>Every <c>.puck</c> file under the given files and directories.</summary>
    public static List<string> Given(IEnumerable<string> paths) => [.. paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.puck", SearchOption.AllDirectories) : [p]).Select(Path.GetFullPath).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>
    /// The given files, and those of the standard modules that they import and do not have. A standard module is the language's own, so what it imports is
    /// standard too: where the author has a module of that name, both are found, and the session says so.
    /// </summary>
    public static List<string> Find(IEnumerable<string> paths) {
        var files = Given(paths);
        if (Programs.Standard is not { } standard) return files;
        var (found, own, wanted) = (files.ToHashSet(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), new Queue<string>());
        void Scan(string file) {
            var source = Read(standard, file);
            var tokens = Lexer.Scan(source, new Diagnostics());
            foreach (var (word, name) in tokens.Zip(tokens.Skip(1)).Where(t => t.First.Kind == TokenKind.Name && t.Second.Kind == TokenKind.Name)) {
                if (source.Slice(word.Span) is "import") wanted.Enqueue(source.Slice(name.Span));
                else if (source.Slice(word.Span) is "module" or "interface" && !source.Standard) own.Add(source.Slice(name.Span));
            }
        }
        files.ForEach(Scan);
        wanted = new(wanted.Where(name => !own.Contains(name)));
        while (wanted.TryDequeue(out var name)) {
            if (Path.Combine(standard, $"{name.ToLowerInvariant()}.puck") is var file && File.Exists(file) && found.Add(file)) {
                files.Add(file);
                Scan(file);
            }
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>The directory every file is named from: the deepest that holds them all.</summary>
    public static string Root(IReadOnlyList<string> files) {
        var root = files.Count == 0 ? Environment.CurrentDirectory : Path.GetDirectoryName(files[0])!;
        while (files.Any(f => !f.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) && Path.GetDirectoryName(root) is { } up) {
            root = up;
        }
        return root;
    }

    /// <summary>Reads a source without holding it: an editor may write, replace or delete it meanwhile, so no save ever fails for us.</summary>
    public static Source Read(string root, string file) {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var path = Path.GetRelativePath(root, file).Replace('\\', '/');
        var text = new StringBuilder();
        Span<byte> bytes = stackalloc byte[4096];
        Span<char> chunk = stackalloc char[4096];
        var left = 0;
        while (true) {
            var read = stream.Read(bytes[left..]);
            var input = bytes[..(left + read)];
            var status = System.Text.Unicode.Utf8.ToUtf16(input, chunk, out var used, out var count, replaceInvalidSequences: false, isFinalBlock: read == 0);
            var start = stream.Position == input.Length && count > 0 && chunk[0] == '\uFEFF' ? 1 : 0;
            Source.CheckLength(path, text.Length + count - start);
            text.Append(chunk[start..count]);
            if (status == System.Buffers.OperationStatus.InvalidData) {
                var (line, column) = new Source(path, text.ToString()).Position(text.Length);
                throw new Refusal("L007", $"{path}:{line}:{column}: invalid UTF-8 at byte {stream.Position - input.Length + used + 1}");
            }
            if (read == 0) { return new Source(path, text.ToString()) { Standard = Path.GetDirectoryName(file) == Programs.Standard }; }
            input[used..].CopyTo(bytes);
            left = input.Length - used;
        }
    }

    /// <summary>
    /// Writes products to <c>o/&lt;hash&gt;</c> and each world's plan hash to <c>w/&lt;world&gt;</c>, the channel's own paths
    /// (spec/channel.md §3). A product present is never written again, and one that appears is whole: it is renamed in.
    /// </summary>
    public static void Write(string directory, Compiled c, string folder = "o", bool publish = true) {
        foreach (var (hash, bytes) in c.Products) Put(Path.Combine(directory, folder), bytes, hash);
        if (publish && c.Worlds.Count > 0) {
            var worlds = Directory.CreateDirectory(Path.Combine(directory, "w")).FullName;
            foreach (var w in c.Worlds) {
                Whole(Path.Combine(worlds, w.World), Encoding.ASCII.GetBytes(w.Plan.Hash + "\n"));
            }
        }
    }

    /// <summary>Writes a product under its hash, where it does not lie already.</summary>
    internal static void Put(string objects, byte[] bytes, Digest? hash = null) {
        var path = Path.Combine(Directory.CreateDirectory(objects).FullName, (hash ?? Digest.Of(bytes)).ToString());
        if (!File.Exists(path)) Whole(path, bytes);
    }

    internal static void Whole(string path, byte[] bytes) {
        var part = $"{path}.{Environment.ProcessId}.part";  // another puckc may write the same file
        try {
            File.WriteAllBytes(part, bytes);
            File.Move(part, path, true);
        } catch (UnauthorizedAccessException e) {
            File.Delete(part);
            throw new IOException($"cannot write {path}, which another program may hold: {e.Message}", e);
        } catch {
            File.Delete(part);
            throw;
        }
    }

    internal static void Program(string path, byte[] bytes, bool unix) {
        // Windows may still look through one that ran a moment ago, and then nobody can replace it.
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) Whole(path, bytes);
        if (unix && !OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    /// <summary>Every process starts from the same accepted plans, including the watcher's first rebuild.</summary>
    internal static Session Resume(string directory, Shelf? shelf = null) {
        var session = new Session(shelf);
        var heads = Path.Combine(directory, "w");
        if (Directory.Exists(heads)) {
            foreach (var path in Directory.EnumerateFiles(heads)) {
                if (!path.EndsWith(".part", StringComparison.Ordinal) && Load(directory, Path.GetFileName(path)) is { } running) {
                    session.Accept(running);
                }
            }
        }
        return session;
    }

    /// <summary>The plan a world last wrote to a directory, with the layouts it names: what the next one migrates from.</summary>
    public static WorldProduct? Load(string directory, string world) {
        var head = Path.Combine(directory, "w", world);
        if (!File.Exists(head)) {
            return null;
        }
        return LoadPlan(Path.Combine(directory, "o"), world, File.ReadAllText(head).Trim());
    }

    internal static WorldProduct LoadPlan(string objects, string world, string name) {
        byte[] Object(string hash) {
            var bytes = File.ReadAllBytes(Path.Combine(objects, hash));
            return Digest.Of(bytes).ToString() == hash ? bytes : throw new Refusal("PKM20", $"the bytes of {hash} hash to {Digest.Of(bytes)}; they were not verified against the name the plan gives, so fetch them again");
        }
        var plan = Plan.Decode(Object(name));
        var layouts = plan.Blocks.Select(b => b.Layout).Concat(plan.Seats.Select(s => s.Layout)).Concat(plan.Ports.Select(p => p.Layout)).Concat(plan.Exports.Select(e => e.Layout)).Distinct()
            .ToDictionary(d => d, d => LayoutDescriptor.Decode(Object(d.ToString())));
        // An image names its interface, which begins with its module's name.
        string? Module(Block b) {
            try {
                return ModuleInterface.NameIn(Object(Pkm.Decode(Object(plan.Code[(int)b.Code].Image.ToString())).Interface.ToString()));
            } catch (Exception e) when (e is IOException or Refusal) {
                return null;
            }
        }
        var modules = plan.Blocks.Skip(1).Where(b => b.Code != Block.None).Select(b => (b.Key, Name: Module(b))).Where(x => x.Name is not null).ToDictionary(x => x.Key, x => x.Name!, StringComparer.Ordinal);
        return new WorldProduct(world, plan, null, new Dictionary<Digest, byte[]>(), layouts) { Modules = modules };
    }
}

/// <summary>
/// The resident compiler (choice 19): it watches the sources, and each save goes through one session to new products and
/// plans, with every stage's time in the log. A save that does not compile leaves what ran running.
/// </summary>
public sealed class Serve(IReadOnlyList<string> paths, string output, Action<string> log, Shelf? shelf = null, Session? active = null, Func<Compiled, bool>? publish = null) {
    readonly Session session = active ?? Files.Resume(output, shelf);
    readonly Trials trials = new();
    // A wake-up always scans all inputs. Only one more scan can be pending.
    readonly BlockingCollection<long> changes = new(1);
    readonly CancellationTokenSource warming = new();
    Dictionary<string, Source> sources = new(StringComparer.Ordinal);
    string root = "";

    static string Ms(double ms) => ms.ToString("0.00", CultureInfo.InvariantCulture);

    public void Run(CancellationToken stop, Dictionary<string, Source>? initial = null) {
        if (initial != null) sources = initial;
        root = Files.Root(initial != null ? [.. initial.Keys] : Files.Given(paths));
        var watchers = paths.Concat(Programs.Standard is { } standard ? [standard] : []).Select(p => Directory.Exists(p) ? Path.GetFullPath(p) : Path.GetDirectoryName(Path.GetFullPath(p))!).Distinct().Select(Watch).ToList();
        try {
            Rebuild(0);
            var count = Math.Max(sources.Count, Files.Given(paths).Count);
            log($"watching {count} file{(count == 1 ? "" : "s")} under {root}");
            if (publish is not null) new Thread(Warm) { IsBackground = true }.Start(sources.Values.ToList());
            // A mounted source tree can miss change notifications (notably WSL's Windows drives).
            // Still watch for immediate edits, but reconcile the snapshot even after a lost wake-up.
            while (!stop.IsCancellationRequested) {
                var notified = changes.TryTake(out var seen, OperatingSystem.IsLinux() ? 500 : Timeout.Infinite, stop);
                Rebuild(notified ? seen : Stopwatch.GetTimestamp());
            }
        } catch (OperationCanceledException) {
        } finally {
            warming.Cancel();
            foreach (var w in watchers) {
                w.Dispose();
            }
        }
    }

    /// <summary>
    /// A run that found all it needs on the shelf has compiled nothing, and .NET would make the compiler's own code while the first save waits for it. So that is
    /// done beside the playing world: without the shelf, for nobody, after the world's own threads, and no longer than until somebody saves.
    /// </summary>
    void Warm(object? inputs) {
        if (OperatingSystem.IsLinux()) _ = setpriority(0, 0, 10);   // of this thread alone; .NET does not pass its own priorities on there
        else Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try {
            for (var i = 0; i < 3; i++) new Session().Compile((List<Source>)inputs!, true, new Stages(warming.Token));
        } catch (OperationCanceledException) {
        }
    }

    [DllImport("libc")]
    static extern int setpriority(int which, uint who, int priority);

    FileSystemWatcher Watch(string directory) {
        var w = new FileSystemWatcher(directory, "*.puck") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        void Seen(object s, FileSystemEventArgs e) => changes.TryAdd(Stopwatch.GetTimestamp());
        w.Changed += Seen;
        w.Created += Seen;
        w.Renamed += Seen;
        w.Deleted += Seen;
        w.EnableRaisingEvents = true;
        return w;
    }

    void Rebuild(long seen) {
        var start = Stopwatch.GetTimestamp();
        var stages = new Stages();
        if (seen != 0) {
            stages.Add("wake", Stopwatch.GetElapsedTime(seen, start));
        }
        var saved = DateTime.MinValue;
        var changed = new List<string>();
        try {
            stages.Run("read", () => {
                // Read the whole snapshot before recording any changes. A failed read must leave
                // edits in the earlier files visible to the next scan.
                var files = Files.Find(paths);
                if (sources.Count == 0) root = Files.Root(files);
                var snapshot = files.ToDictionary(f => f, f => Files.Read(root, f), StringComparer.Ordinal);
                changed.AddRange(sources.Keys.Except(snapshot.Keys));
                foreach (var (f, now) in snapshot) {
                    if (!sources.TryGetValue(f, out var was) || was.Text != now.Text) {
                        changed.Add(f);
                        var written = File.GetLastWriteTimeUtc(f);
                        saved = written > saved ? written : saved;
                    }
                }
                sources = snapshot;
                return 0;
            });
        } catch (FileNotFoundException) {
            return;  // a replacement or recreation will wake the watcher
        } catch (IOException) {
            Thread.Sleep(5);
            changes.TryAdd(Stopwatch.GetTimestamp());  // still being written: look again
            return;
        } catch (Refusal r) {
            log($"error {r.Message}; {(session.Running.Count == 0 ? "nothing runs yet" : "the running version is unchanged")}");
            return;
        }
        // An in-place save can be observed between truncation and the first write. With no
        // source text there is nothing to publish. The write will wake the watcher again.
        if (changed.Count == 0 || sources.Values.All(s => s.Text.Length == 0)) {
            return;
        }
        if (seen != 0) warming.Cancel();
        var names = string.Join(", ", changed.Select(c => Path.GetRelativePath(root, c).Replace('\\', '/')));
        var inputs = sources.Values.ToList();
        if (seen == 0 && publish is null) {
            log("warming up for some seconds, so that the saves after it are quick");
            stages.Run("warm", () => {
                for (var i = 0; i < 30; i++) new Session().Compile(inputs, true);
                return new Trials().Try(new Session().Compile(inputs, true)).Count;
            });
        }
        var result = session.Compile(inputs, true, stages);
        foreach (var d in result.Remarks.Concat(result.Words).Concat(result.Diagnostics)) log(d.ToString());
        if (!result.Succeeded) {
            log($"{names}: {result.Diagnostics.Count} error{(result.Diagnostics.Count == 1 ? "" : "s")}, {stages}; {(session.Running.Count == 0 ? "nothing runs yet" : "the running version is unchanged")}");
            return;
        }
        if (publish != null) {
            if (!publish(result)) return;
        } else {
            stages.Run("write", () => {
                Files.Write(output, result);
                return 0;
            });
        }
        foreach (var w in result.Worlds) {
            session.Accept(w);
        }
        var total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var elapsed = DateTime.UtcNow - saved;
        var sinceSave = seen == 0 || saved == DateTime.MinValue || elapsed < TimeSpan.Zero ? "" : $", {Ms(elapsed.TotalMilliseconds)} ms from the save";
        log($"{names}: rebuilt {(result.Rebuilt.Count == 0 ? "nothing" : string.Join(", ", result.Rebuilt))} in {Ms(total)} ms{sinceSave} ({stages})");
        foreach (var w in result.Worlds) {
            log($"  {w.Plan.Kind.ToString().ToLowerInvariant()} {w.World} plan {w.Plan.Hash}{(w.Dropped.Count == 0 ? "" : $", dropping {string.Join(", ", w.Dropped)}")}");
        }
        // The worlds have the save already: what is said of it here holds nobody up.
        var tried = Stopwatch.GetTimestamp();
        var wrong = result.Words.Count == 0 ? trials.Try(result) : [];
        foreach (var d in wrong) log(d.ToString());
        if (result.Words.Count == 0 && trials.Tried > 0) log($"  tried {trials.Tried} example{(trials.Tried == 1 ? "" : "s")} in {Ms(Stopwatch.GetElapsedTime(tried).TotalMilliseconds)} ms");
        shelf?.Write();
    }
}
