using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Discovers, reads, and writes source files and content-addressed build artifacts.</summary>
public static class Files {
    /// <summary>Returns explicit files and recursive <c>.puck</c> matches from directories, sorted and deduplicated by full path.</summary>
    public static List<string> Given(IEnumerable<string> paths) => [.. paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.puck", SearchOption.AllDirectories) : [p]).Select(Path.GetFullPath).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Adds missing standard imports. Imports of newly loaded standard modules still resolve to standard files so the session can detect local name conflicts.</summary>
    public static List<string> Find(IEnumerable<string> paths) => Find(paths, file => Read(Programs.Standard!, file));

    /// <summary>What each source imports, and the modules and interfaces it declares. A source never changes.</summary>
    static readonly ConditionalWeakTable<Source, List<(bool Import, string Name)>> Named = [];
    static List<(bool Import, string Name)> Names(Source source) {
        using var scanned = Front.Scan(source, new Diagnostics());
        var tokens = scanned.Tokens.ToArray();
        return [.. tokens.Zip(tokens.Skip(1)).Where(t => t.First.Kind == TokenKind.Name && t.Second.Kind == TokenKind.Name)
            .Select(t => (Word: source.Slice(t.First.Span), Name: source.Slice(t.Second.Span))).Where(t => t.Word is "import" or "module" or "interface").Select(t => (t.Word is "import", t.Name))
            // `[T; ..=N]` needs the module that keeps the places of a population.
            .Concat(tokens.Zip(tokens.Skip(1)).Any(t => t is { First.Kind: TokenKind.Semicolon, Second.Kind: TokenKind.Inclusive or TokenKind.Range }) ? [(true, Checker.PlacesIn)] : [])
            // `==` may compare two views.
            .Concat(tokens.Any(t => t.Kind is TokenKind.Equal or TokenKind.NotEqual) ? [(true, Checker.ViewsIn)] : [])
            // `hash(` has std mix what the value holds.
            .Concat(tokens.Zip(tokens.Skip(1)).Any(t => t is { First.Kind: TokenKind.Name, Second.Kind: TokenKind.OpenParen } && source.Slice(t.First.Span) == "hash") ? [(true, Hashing.In)] : [])];
    }

    /// <summary>The modules that <paramref name="source"/> imports, and those of std that it needs without an import.</summary>
    internal static IEnumerable<string> Imported(Source source) => Named.GetValue(source, Names).Where(n => n.Import).Select(n => n.Name);

    internal static List<string> Find(IEnumerable<string> paths, Func<string, Source> read) {
        var files = Given(paths);
        files.AddRange(Missing([.. files.Select(read)], read).Except(files).ToList());
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    /// <summary>Returns the files of the standard modules that <paramref name="sources"/> need and do not declare themselves.</summary>
    static List<string> Missing(List<Source> sources, Func<string, Source> read) {
        var modules = Programs.StandardModules();
        if (modules.Count == 0) return [];
        var (found, own, wanted) = (new List<string>(), new HashSet<string>(StringComparer.Ordinal), new Queue<string>());
        void Scan(Source source) {
            foreach (var (import, name) in Named.GetValue(source, Names)) {
                if (import) wanted.Enqueue(name);
                else if (!source.Standard) own.Add(name);
            }
        }
        sources.ForEach(Scan);
        wanted = new(wanted.Where(name => !own.Contains(name)));
        while (wanted.TryDequeue(out var name)) {
            if (modules.Remove(name.ToLowerInvariant(), out var file)) {
                found.Add(file);
                Scan(read(file));
            }
        }
        return found;
    }

    /// <summary>Returns those of <paramref name="sources"/> that <paramref name="module"/> needs with its own: what declares a module that they name in their code, and what implements it.</summary>
    internal static List<Source> Needed(List<Source> sources, string module) {
        var implements = sources.ToDictionary(s => s, s => Regex.Matches(s.Text, @"(?m)^(?:raw )?module \w+ implements (\w+)").Select(m => m.Groups[1].Value).ToList());
        var declaring = sources.SelectMany(s => Named.GetValue(s, Names).Where(n => !n.Import).Select(n => n.Name).Concat(implements[s]).Select(n => (Name: n, s))).ToLookup(n => n.Name, n => n.s, StringComparer.Ordinal);
        var (found, wanted) = (new HashSet<Source>(), new Queue<string>([module]));
        while (wanted.TryDequeue(out var name)) {
            foreach (var s in declaring[name].Where(found.Add)) {
                // An input can name a module without an import, and some are needed without a name in the text.
                using var scanned = Front.Scan(s, new Diagnostics());
                foreach (var t in scanned.Tokens) if (t.Kind == TokenKind.Name && s.Slice(t.Span) is var word && declaring.Contains(word)) wanted.Enqueue(word);
                foreach (var next in Named.GetValue(s, Names).Where(n => n.Import)) wanted.Enqueue(next.Name);
            }
        }
        return [.. sources.Where(found.Contains)];
    }

    /// <summary>Returns a source with the standard modules that it needs.</summary>
    internal static List<Source> Complete(Source source) {
        Source Standard(string file) => Read(Programs.Standard!, file);
        return [source, .. Missing([source], Standard).Select(Standard)];
    }

    /// <summary>Returns a common directory for files on one volume, or the working directory for an empty list.</summary>
    public static string Root(IReadOnlyList<string> files) {
        var root = files.Count == 0 ? Environment.CurrentDirectory : Path.GetDirectoryName(files[0])!;
        while (files.Any(f => !f.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) && Path.GetDirectoryName(root) is { } up) {
            root = up;
        }
        return root;
    }

    /// <summary>Reads UTF-8 with shared read, write and delete access. Rejects invalid encoding or an oversized source.</summary>
    public static Source Read(string root, string file) => Decoded(root, file, Bytes(file));

    /// <summary>More bytes than the longest source has: UTF-8 takes at most 3 for a UTF-16 code unit, and 3 for a mark at the beginning.</summary>
    const int MostBytes = 3 * (Source.MostCharacters + 1) + 1;

    /// <summary>Reads a file, or the first <see cref="MostBytes"/> of a longer one.</summary>
    internal static byte[] Bytes(string file) {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var (bytes, count) = (new byte[(int)Math.Min(stream.Length + 1, MostBytes)], 0);
        while (stream.Read(bytes, count, bytes.Length - count) is > 0 and var read) {
            count += read;
            // The file grew since its length was asked.
            if (count == bytes.Length && count < MostBytes) Array.Resize(ref bytes, Math.Min(2 * count, MostBytes));
        }
        Array.Resize(ref bytes, count);
        return bytes;
    }

    internal static Source Decoded(string root, string file, byte[] bytes) {
        var path = Path.GetRelativePath(root, file).Replace('\\', '/');
        var shown = Source.ToOpen(file);
        var units = new char[bytes.Length];
        var status = System.Text.Unicode.Utf8.ToUtf16(bytes, units, out var used, out var count, replaceInvalidSequences: false, isFinalBlock: true);
        var start = count > 0 && units[0] == '\uFEFF' ? 1 : 0;
        Source.CheckLength(shown, count - start);
        var text = new string(units, start, count - start);
        if (status != System.Buffers.OperationStatus.Done) {
            var (line, column) = new Source(path, text).Position(text.Length);
            throw new Refusal("L007", $"{shown}:{line}:{column}: invalid UTF-8 at byte {used + 1}");
        }
        return new Source(path, text) { Standard = Programs.IsStandard(file), File = file };
    }

    /// <summary>Writes missing objects by digest (default <c>o/</c>, <c>spec/channel.md §4</c>), then optionally publishes plan hashes under <c>w/</c>. Each rename is atomic separately.</summary>
    public static void Write(string directory, Compiled c, string folder = "o", bool publish = true) {
        foreach (var (hash, bytes) in c.Products) Put(Path.Combine(directory, folder), bytes, hash);
        if (publish) foreach (var w in c.Worlds) Head(directory, w);
    }

    /// <summary>Writes the plan hash of a world under <c>w/</c>, where <see cref="Load"/> finds it.</summary>
    internal static void Head(string directory, WorldProduct world) =>
        Whole(Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "w")).FullName, world.World), Encoding.ASCII.GetBytes(world.Plan.Hash + "\n"));

    /// <summary>Writes <paramref name="bytes"/> under its content digest if not already present.</summary>
    internal static void Put(string objects, byte[] bytes, Digest? hash = null) {
        var path = Path.Combine(Directory.CreateDirectory(objects).FullName, (hash ?? Digest.Of(bytes)).ToString());
        if (!File.Exists(path)) Whole(path, bytes);
    }

    /// <summary>How long <see cref="Whole"/> waits for another process to close the file it replaces.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>Writes a file beside <paramref name="path"/> and renames it there, so that a reader finds the old bytes or the new.</summary>
    /// <remarks>Windows refuses to replace a file while another process has it open. A playing node opens `edit` 200 times a second, each time for well under a millisecond.</remarks>
    internal static void Whole(string path, byte[] bytes) {
        var part = $"{path}.{Environment.ProcessId}.part";  // Avoid collisions when multiple puckc processes write the same file.
        try {
            File.WriteAllBytes(part, bytes);
            for (var start = Stopwatch.GetTimestamp(); ; Thread.Sleep(1)) {
                try {
                    File.Move(part, path, true);
                    return;
                } catch (Exception e) when (e is UnauthorizedAccessException or IOException && Stopwatch.GetElapsedTime(start) < Patience) {
                }
            }
        } catch (UnauthorizedAccessException e) {
            File.Delete(part);
            throw new IOException($"Cannot write `{path}` (another process may hold it): {e.Message}", e);
        } catch {
            File.Delete(part);
            throw;
        }
    }

    internal static void Program(string path, byte[] bytes, bool unix) {
        // On Windows, avoid overwriting an identical executable that may still be mapped after running.
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) Whole(path, bytes);
        if (unix && !OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    /// <summary>Creates a session preloaded with the last written plans in <paramref name="directory"/>.</summary>
    internal static Session Resume(string directory, Shelf? shelf = null, Pieces? pieces = null) {
        var session = new Session(shelf, pieces);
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

    /// <summary>Loads the plan and layouts for <paramref name="world"/>, returning null only for a missing head. Object reads and decoding can fail.</summary>
    public static WorldProduct? Load(string directory, string world, string folder = "o") {
        var head = Path.Combine(directory, "w", world);
        if (!File.Exists(head)) {
            return null;
        }
        return LoadPlan(Path.Combine(directory, folder), world, File.ReadAllText(head).Trim());
    }

    internal static WorldProduct LoadPlan(string objects, string world, string name) {
        byte[] Object(string hash) {
            var bytes = File.ReadAllBytes(Path.Combine(objects, hash));
            return Digest.Of(bytes).ToString() == hash ? bytes : throw new Refusal("PKM20", $"Content digest mismatch for `{hash}`: actual digest is `{Digest.Of(bytes)}`; fetch the object again");
        }
        var plan = Plan.Decode(Object(name));
        var layouts = plan.Blocks.Select(b => b.Layout).Concat(plan.Seats.Select(s => s.Layout)).Concat(plan.Ports.Select(p => p.Layout)).Concat(plan.Exports.Select(e => e.Layout)).Concat(plan.Asks.SelectMany(a => new[] { a.Question, a.Answer })).Concat(plan.Answers.SelectMany(a => new[] { a.Question, a.Reply })).Distinct()
            .ToDictionary(d => d, d => LayoutDescriptor.Decode(Object(d.ToString())));
        // Try to recover a name from the binding interface. An implementation can bind by its contract name.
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

/// <summary>Coalesces file changes and recomposes in one session. Compile errors prevent publication, but documentation and example diagnostics do not.</summary>
sealed class Serve(IReadOnlyList<string> paths, string output, Action<string> log, Shelf? shelf = null, Session? active = null, Runs? runs = null, Func<Compiled, bool>? publish = null, int patience = Serve.Emptied) {
    readonly Session session = active ?? Files.Resume(output, shelf);
    readonly Trials trials = new();
    // A wake-up always scans all inputs. Only one more scan can be pending.
    readonly BlockingCollection<long> changes = new(1);
    readonly CancellationTokenSource warming = new();
    Dictionary<string, Source> sources = new(StringComparer.Ordinal);
    /// <summary>Each file as it was read last.</summary>
    Dictionary<string, (byte[] Bytes, Source Source)> read = new(StringComparer.Ordinal);
    string root = "";
    /// <summary>Scans in a row that found a source emptied, and how many of them wait for its text, 2 ms each, before it is taken as empty.</summary>
    int emptied;
    const int Emptied = 50;

    static string Ms(double ms) => ms.ToString("0.00", CultureInfo.InvariantCulture);

    public void Run(CancellationToken stop, Dictionary<string, Source>? initial = null) {
        if (initial != null) sources = initial;
        root = Files.Root(initial != null ? [.. initial.Keys] : Files.Given(paths));
        var watchers = paths.Concat(Programs.Standard is { } standard ? [standard] : []).Select(p => Directory.Exists(p) ? Path.GetFullPath(p) : Path.GetDirectoryName(Path.GetFullPath(p))!).Distinct().Select(Watch).ToList();
        try {
            Rebuild(0);
            var count = Math.Max(sources.Count, Files.Given(paths).Count);
            log($"Watching source changes ({count} {(count == 1 ? "file" : "files")}, paths relative to {root})");
            new Thread(Warm) { IsBackground = true }.Start(sources.Values.ToList());
            new Thread(() => TryBlocks(stop)) { IsBackground = true }.Start();
            // Mounted trees (notably WSL Windows drives) can drop change notifications; poll every 500 ms on Linux.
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

    /// <summary>A session that has built the first sources from nothing, until <see cref="session"/> takes over what it holds.</summary>
    Session? warmed;

    /// <summary>
    /// Builds the first sources from nothing at low priority, after they are published. That gives each function's pieces, which the build
    /// cache does not hold, and compiles the compiler's own methods that an edit runs.
    /// </summary>
    void Warm(object? inputs) {
        if (OperatingSystem.IsLinux()) _ = setpriority(0, 0, 10);   // Request lower priority for this Linux thread only.
        else Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try {
            var fresh = new Session();
            fresh.Compile((List<Source>)inputs!, true, new Stages(warming.Token));
            Volatile.Write(ref warmed, fresh);
        } catch (OperationCanceledException) {
        }
    }

    [DllImport("libc")]
    static extern int setpriority(int which, uint who, int priority);

    /// <summary>How often the sources changed.</summary>
    int edition;
    /// <summary>A published build and the <see cref="edition"/> it was made from.</summary>
    sealed record Published(Compiled Of, int Edition);
    /// <summary>The last published build whose blocks nobody has begun to try, and a signal for each build.</summary>
    Published? untried;
    readonly SemaphoreSlim tries = new(0);

    /// <summary>
    /// Tries the examples and <c>property</c> blocks of each published build beside the next save, which waits for none of them. A build that a
    /// later one replaces before its turn is passed over. Failures in a text that has changed since are not told: the next build tells those that stay.
    /// </summary>
    void TryBlocks(CancellationToken stop) {
        while (!stop.IsCancellationRequested) {
            try {
                tries.Wait(stop);
            } catch (OperationCanceledException) {
                return;
            }
            var start = Stopwatch.GetTimestamp();
            if (Interlocked.Exchange(ref untried, null) is { } last && trials.Try(last.Of) is var wrong && Volatile.Read(ref edition) == last.Edition) {
                foreach (var d in wrong) log(d.ToString());
                if (trials.Tried > 0) log($"  ran {trials.Tried} {(trials.Tried == 1 ? "test" : "tests")} in {Ms(Stopwatch.GetElapsedTime(start).TotalMilliseconds)} ms{(trials.Said() is { } said ? $", {said}" : "")}");
            }
            shelf?.Write();
        }
    }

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
                var now = new Dictionary<string, (byte[] Bytes, Source Source)>(StringComparer.Ordinal);
                // A file with the bytes it had keeps its source, and with it all that is known of that source.
                Source Read(string file) {
                    if (now.TryGetValue(file, out var it)) return it.Source;
                    var bytes = Files.Bytes(file);
                    now.Add(file, it = read.TryGetValue(file, out var was) && was.Bytes.AsSpan().SequenceEqual(bytes) ? was : (bytes, Files.Decoded(root, file, bytes)));
                    return it.Source;
                }
                var files = Files.Find(paths, Read);
                if (sources.Count == 0 && Files.Root(files) is var whole && whole != root) {
                    root = whole;
                    now.Clear();
                }
                var snapshot = files.ToDictionary(f => f, Read, StringComparer.Ordinal);
                // An editor that saves in place empties the file first, and its text follows within moments.
                if (snapshot.Any(s => s.Value.Text.Length == 0 && sources.TryGetValue(s.Key, out var was) && was.Text.Length > 0) && emptied++ < patience) {
                    Thread.Sleep(2);
                    changes.TryAdd(seen);
                    return 0;
                }
                (emptied, read) = (0, now);
                changed.AddRange(sources.Keys.Except(snapshot.Keys));
                foreach (var (f, text) in snapshot) {
                    if (!sources.TryGetValue(f, out var was) || was.Text != text.Text) {
                        changed.Add(f);
                        // By its path, Windows can still give the time of the save before.
                        using var file = File.OpenHandle(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var written = File.GetLastWriteTimeUtc(file);
                        saved = written > saved ? written : saved;
                    }
                }
                sources = snapshot;
                return 0;
            });
        } catch (FileNotFoundException) {
            return;  // A missing file may reappear on a later scan.
        } catch (IOException) {
            Thread.Sleep(5);
            changes.TryAdd(Stopwatch.GetTimestamp());  // Retry a possibly transient I/O error.
            return;
        } catch (Refusal r) {
            log($"Error: {r.Message}; {(session.Running.Count == 0 ? "no plans accepted yet" : "previous plans unchanged")}");
            return;
        }
        if (changed.Count == 0) {
            return;
        }
        Interlocked.Increment(ref edition);
        if (Interlocked.Exchange(ref warmed, null) is { } whole) session.Adopt(whole);
        var names = string.Join(", ", changed.Select(c => Path.GetRelativePath(root, c).Replace('\\', '/')));
        var inputs = sources.Values.ToList();
        if (runs?.Settle(session) == false) log("The node has not answered whether it runs your last edit, so this one is composed for the plans that it ran before.");
        var result = session.Compile(inputs, true, stages);
        foreach (var d in session.Unsaid(result).Concat(result.Words).Concat(result.Diagnostics)) log(d.ToString());
        if (!result.Succeeded) {
            log($"{names}: {result.Diagnostics.Count} {(result.Diagnostics.Count == 1 ? "error" : "errors")} ({stages}); {(session.Running.Count == 0 ? "no plans accepted yet" : "previous plans unchanged")}");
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
        if (runs is null) {
            foreach (var w in result.Worlds) session.Accept(w);
        }
        var total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var elapsed = DateTime.UtcNow - saved;
        var sinceSave = seen == 0 || saved == DateTime.MinValue || elapsed < TimeSpan.Zero ? "" : $", {Ms(elapsed.TotalMilliseconds)} ms since save";
        log($"{names}: output {output}, module changes: {(result.Rebuilt.Count == 0 ? "none" : string.Join(", ", result.Rebuilt))}, {Ms(total)} ms{sinceSave} ({stages})");
        foreach (var w in result.Worlds) {
            log($"  {w.Plan.Kind.ToString().ToLowerInvariant()} {w.World} plan {w.Plan.Hash}{(w.Dropped.Count == 0 ? "" : $" (switch may drop {string.Join(", ", w.Dropped)})")}");
        }
        if (result.Words.Count == 0) Volatile.Write(ref untried, new(result, edition));
        tries.Release();
    }
}
