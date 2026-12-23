using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>On-disk content-addressed cache of compiled artifacts and passing example results.</summary>
/// <remarks>Missing, unreadable, or corrupted entries are silently recomputed from source.</remarks>
/// <param name="directory">Where entries are kept.</param>
/// <param name="ahead">A second directory to take entries from, which is not written, or null.</param>
public sealed class Shelf(string directory, string? ahead = null) {
    /// <summary>Trim threshold in bytes. Above 256 MiB, try to evict by oldest write time down to 128 MiB.</summary>
    const long Most = 256L << 20;

    readonly List<(string File, Func<byte[]> Bytes)> waiting = [];

    /// <summary>Where <c>puckc ahead</c> keeps what every first run needs: beside the compiler's binaries, in a directory for this build of the compiler.</summary>
    internal static string Ahead => Path.Combine(AppContext.BaseDirectory, "ahead", CompilerIdentity.Running.ToString());

    /// <summary>Returns a cache under <c>out/kept</c> in the working or compiler checkout, otherwise under <c>kept</c> in <paramref name="output"/>. It also takes what is in <see cref="Ahead"/>.</summary>
    /// <remarks>What a seed makes that this compiler was not built with, and what the checker in C# makes, lie in caches of their own.</remarks>
    public static Shelf Of(string output) {
        var folder = (Programs.Home() ?? Programs.Home(AppContext.BaseDirectory)) is { } home ? Path.Combine(home, "out") : output;
        if (Both.Mixes || Front.From is not null) return new(Path.Combine(folder, Session.ByPuck ? "trial" : "both", Digest.Of(Front.Seed).ToString() + (Both.Idles is { } idle ? $"-{idle}" : "")));
        return Session.ByPuck ? new(Path.Combine(folder, "kept"), Ahead) : new(Path.Combine(folder, "csharp"));
    }

    // Include the running compiler and runtime identity in filenames so cache keys need not include them.
    static string NameOf(string kind, Digest key) => Hash.Tagged("puck.kept.v1", new ByteWriter().D(CompilerIdentity.Running).D(key).Str(kind).ToArray()).ToString();

    // Bind the filename into the checksum so swapped cache files fail verification.
    static Digest Seal(string file, ReadOnlySpan<byte> bytes) => Digest.Of(new ByteWriter().Str(Path.GetFileName(file)).Bytes(bytes).ToArray());

    /// <summary>Returns cached bytes for <paramref name="kind"/> and <paramref name="key"/>, or null on miss or error.</summary>
    public byte[]? Take(string kind, Digest key) {
        var name = NameOf(kind, key);
        return Read(Path.Combine(directory, name), true) ?? (ahead is null ? null : Read(Path.Combine(ahead, name), false));
    }

    /// <param name="touch">Whether to mark the entry as used, for <see cref="Trim"/>.</param>
    static byte[]? Read(string file, bool touch) {
        try {
            if (!File.Exists(file) || File.ReadAllBytes(file) is not { Length: >= Digest.Size } bytes || Seal(file, bytes.AsSpan(Digest.Size)) != new Digest(bytes.AsSpan(0, Digest.Size))) {
                return null;
            }
            // Update last-write timestamp at most once per day for LRU eviction.
            if (touch && File.GetLastWriteTimeUtc(file) is var used && used < DateTime.UtcNow.AddDays(-1)) {
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            }
            return bytes[Digest.Size..];
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    /// <summary>Queues a byte producer for deferred execution by <see cref="Write"/>.</summary>
    public void Keep(string kind, Digest key, Func<byte[]> bytes) {
        var file = Path.Combine(directory, NameOf(kind, key));
        lock (waiting) waiting.Add((file, bytes));
    }

    /// <summary>Materializes queued entries, attempts to write them and trims after a nonempty batch. Producer failures propagate.</summary>
    /// <remarks>Entries queued by other threads during the write remain queued for the next call.</remarks>
    public void Write() {
        (string File, Func<byte[]> Bytes)[] ready;
        lock (waiting) {
            ready = [.. waiting];
            waiting.Clear();
        }
        foreach (var (file, make) in ready) {
            var bytes = make();
            try {
                Directory.CreateDirectory(directory);
                Files.Whole(file, new ByteWriter().D(Seal(file, bytes)).Bytes(bytes).ToArray());
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Best-effort write: ignore full disk, denied access, or concurrent readers.
            }
        }
        if (ready.Length > 0) {
            Trim();
        }
    }

    void Trim() {
        try {
            var files = new DirectoryInfo(directory).GetFiles();
            var size = files.Sum(f => f.Length);
            if (size <= Most) {
                return;
            }
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc).TakeWhile(_ => size > Most / 2)) {
                size -= f.Length;
                f.Delete();
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Ignore concurrent trimming or locked files.
        }
    }

    /// <summary>Gets the cached deterministic compiler identity digest.</summary>
    public Digest Compiler => compiler ??= Take("identity", default) is { } kept ? new Digest(kept) : Found();
    Digest? compiler;
    Digest Found() {
        Keep("identity", default, () => CompilerIdentity.Own.Bytes.ToArray());
        return CompilerIdentity.Own;
    }

    /// <summary>Keys sources by path, standard flag and text, plus the standard module names visible without explicit imports.</summary>
    public static Digest Of(IReadOnlyList<Source> sources) {
        var all = new ByteWriter().Each(Programs.StandardNames, static (w, name) => w.Str(name));
        foreach (var s in sources) all.Str(s.Path).U8(s.Standard ? 1 : 0).D(Digest.Of(MemoryMarshal.AsBytes(s.Text.AsSpan())));
        return Digest.Of(all.ToArray());
    }

    /// <summary>Returns cached multi-part output for <paramref name="sources"/>, or invokes <paramref name="make"/> and queues it for caching.</summary>
    public byte[][] Whole(string name, IReadOnlyList<Source> sources, Func<IEnumerable<byte[]>> make) {
        var key = Of(sources);
        if (Take(name, key) is { } kept) {
            var r = Records.Reader(kept);
            return r.Each(static (ref ByteReader r) => r.Part().ToArray());
        }
        byte[][] made = [.. make()];
        Keep(name, key, () => new ByteWriter().Each(made, (w, part) => w.Part(part)).ToArray());
        return made;
    }
}

/// <summary>Binary serialization helpers for cached build records (internal to one compiler build).</summary>
static class Records {
    public delegate T Read<T>(ref ByteReader r);

    public static ByteReader Reader(byte[] bytes) => new(bytes, "PLN99", "cached record");

    public static ByteWriter Part(this ByteWriter w, ReadOnlySpan<byte> bytes) => w.U32(bytes.Length).Bytes(bytes);
    public static ReadOnlySpan<byte> Part(this ref ByteReader r) => r.Bytes(r.I32("length"), "part");
    public static ByteWriter Text(this ByteWriter w, string text) => w.Part(Encoding.UTF8.GetBytes(text));
    public static string Text(this ref ByteReader r) => Encoding.UTF8.GetString(r.Part());
    static ByteWriter Maybe(this ByteWriter w, string? text) => text is null ? w.U8(0) : w.U8(1).Text(text);
    static string? Maybe(this ref ByteReader r) => r.U8("whether") == 0 ? null : r.Text();

    public static ByteWriter Each<T>(this ByteWriter w, IEnumerable<T> items, Action<ByteWriter, T> write) {
        var all = items.ToList();
        w.U32(all.Count);
        all.ForEach(x => write(w, x));
        return w;
    }
    public static T[] Each<T>(this ref ByteReader r, Read<T> read) {
        var all = new T[r.I32("count")];
        for (var i = 0; i < all.Length; i++) all[i] = read(ref r);
        return all;
    }

    public static ByteWriter Questions(this ByteWriter w, IEnumerable<(string Question, Digest Answer)> asked) => w.Each(asked, static (w, q) => w.Text(q.Question).D(q.Answer));
    public static (string Question, Digest Answer)[] Questions(this ref ByteReader r) => r.Each(static (ref ByteReader r) => (r.Text(), r.D("answer")));

    static ByteWriter Type(this ByteWriter w, PType t) => w.U8((int)t.Kind).U8(t.Lanes);
    static PType Type(this ref ByteReader r) => new((Kind)r.U8("kind"), r.U8("lanes"));

    /// <summary>Serializes queries, artifacts and PIR text for lazy parsing. Machine code has its own key and checked symbols require a fresh check.</summary>
    public static byte[] Of(ModuleProduct p) => new ByteWriter().Questions(p.Asked).Questions(p.Calls)
        .Text(p.Name).Part(p.Interface.Encode()).D(p.Image).D(p.UpperImage).Part(p.State.Encode()).U32(p.Tick).U32(p.Migrate).U32(p.Begin)
        .Each(p.Passes, static (w, x) => w.Text(x.Name).U8(x.Clear is null ? 0 : 1).Each(x.Clear ?? [], static (w, c) => w.F32(c)).U8(x.Depth ? 1 : 0).U32((uint)x.Blend)
            .Each(x.Fields, static (w, f) => w.I32(f.Input).I32(f.Field).I32(f.Offset).I32(f.Size)).I32(x.Size).U32(x.Vertices).U32(x.Instances).D(x.Vertex).D(x.Fragment))
        .Each(p.Imports, static (w, x) => w.Text(x)).D(p.BuildKey).D(p.MachineKey).Each(p.Roots, static (w, x) => w.Text(x))
        .Each(p.Shaders, static (w, x) => w.D(x.Key).Part(x.Value)).Each(p.Bodies, static (w, x) => w.Text(x.Key).D(x.Value)).Each(p.Bytes, static (w, x) => w.D(x.Key).Part(x.Value))
        .Maybe(p.Implements).Each(p.Takes, static (w, x) => w.Text(x)).U8(p.Travels ? 1 : 0).Each(p.Relied, static (w, x) => w.Text(x.Key).Questions(x.Value)).Text(Printer.Print(p.Pir!)).ToArray();

    /// <summary>Names the places of a module's code in its source as it stands (<see cref="Marks"/>), which another comment moves and nothing else of its product.</summary>
    public static Digest MarksOf(ModuleProduct p) => Digest.Of(new ByteWriter().D(p.BuildKey).Text(p.Source!.Path).Text(p.Source.Text).ToArray());

    /// <summary>The marks of all instructions of <paramref name="pir"/> in their order. Its text does not have them.</summary>
    public static byte[] Marks(Module pir) {
        Mark[] all = [.. pir.Functions.SelectMany(f => Rewrite.All(f.Body)).Select(i => i.Mark)];
        string[] names = [.. all.Select(m => m.In).OfType<string>().Distinct()];
        var number = names.Select((name, k) => (name, k)).ToDictionary(x => x.name, x => x.k, StringComparer.Ordinal);
        return new ByteWriter().Each(names, static (w, name) => w.Text(name)).Each(all, (w, m) => w.I32(m.At).I32(m.In is { } name ? number[name] : -1).I32(m.Of)).ToArray();
    }

    /// <summary><paramref name="pir"/> with what <see cref="Marks"/> wrote, or null if that is of another number of instructions.</summary>
    public static Module? Marked(Module pir, byte[] marks) {
        var r = Reader(marks);
        var names = r.Each(static (ref ByteReader r) => r.Text());
        var all = r.Each((ref ByteReader r) => (At: r.I32("statement"), In: r.I32("function"), Of: r.I32("its statement")));
        if (all.Length != pir.Functions.Sum(f => Rewrite.All(f.Body).Count())) return null;
        var next = 0;
        Instr On(Instr i) => all[next++] is var m ? i with { Mark = new(m.At, m.In < 0 ? null : names[m.In], m.Of) } : i;
        return pir with { Functions = pir.Functions.Select(f => f with { Body = Usuals.Mapped(f.Body, On) }).ToArray() };
    }

    /// <summary>Deserializes a cached <see cref="ModuleProduct"/>, or returns null if <paramref name="holds"/> rejects its recorded queries, those of code generation only where <paramref name="coded"/> is set.</summary>
    public static ModuleProduct? Product(byte[] bytes, Func<IReadOnlyList<(string, Digest)>, bool> holds, bool coded = true) {
        var r = Reader(bytes);
        var (asked, calls) = (r.Questions(), r.Questions());
        if (!holds(asked) || coded && !holds(calls)) {
            return null;
        }
        var (name, face, image, upper) = (r.Text(), ModuleInterface.Decode(r.Part()), r.D("image"), r.D("upper image"));
        var p = new ModuleProduct(name, face, LayoutDescriptor.Decode(r.Part()), r.U32("tick"), 0, Seq<string>.Empty) {
            Image = image, UpperImage = upper,
            Asked = asked, Calls = calls, Migrate = r.U32("migrate"), Begin = r.U32("begin"),
            Passes = r.Each(static (ref ByteReader r) => {
                var (pass, clears, clear) = (r.Text(), r.U8("clear color flag") != 0, r.Each(static (ref ByteReader r) => r.F32("colour")));
                return new PassProduct(pass, clears ? clear : null, r.U8("depth") != 0, (Blend)r.U32("blend"),
                    r.Each(static (ref ByteReader r) => (r.I32("input"), r.I32("field"), r.I32("offset"), r.I32("size"))), r.I32("size"), r.U32("vertices"), r.U32("instances"), r.D("vertex"), r.D("fragment"));
            }),
            Imports = r.Each(static (ref ByteReader r) => r.Text()), BuildKey = r.D("build key"), MachineKey = r.D("machine key"), Roots = r.Each(static (ref ByteReader r) => r.Text()),
            Shaders = r.Each(static (ref ByteReader r) => (r.D("stage"), r.Part().ToArray())).ToDictionary(), Bodies = r.Each(static (ref ByteReader r) => (r.Text(), r.D("body"))).ToDictionary(),
            Bytes = r.Each(static (ref ByteReader r) => (r.D("hash"), r.Part().ToArray())).ToDictionary(),
            Implements = r.Maybe(), Takes = r.Each(static (ref ByteReader r) => r.Text()).ToHashSet(StringComparer.Ordinal), Travels = r.U8("travels") != 0,
            // Dependency records remain valid as long as module text, queries, and calls do.
            Relied = r.Each(static (ref ByteReader r) => (r.Text(), (IReadOnlyList<(string, Digest)>)r.Questions())).ToDictionary(StringComparer.Ordinal),
        };
        var pir = r.Part().ToArray();
        return p with { LatePir = Builder.Once(() => Pir.Parser.Parse(Encoding.UTF8.GetString(pir))), LateCode = Late(p.Image), LateUpperCode = Late(p.UpperImage) };
        Func<Pkm>? Late(Digest name) => name.IsZero ? null : Builder.Once(() => Pkm.Decode(p.Bytes[name]));
    }

    public static byte[] Of(IReadOnlyCollection<Reference> names) => new ByteWriter().Each(names, static (w, n) => w.Text(n.Owner).Text(n.Module).Text(n.Name).Maybe(n.Member).U8((int)n.Use).I32(n.At.Start).I32(n.At.End)).ToArray();
    public static Reference[] Names(byte[] bytes) {
        var r = Reader(bytes);
        return r.Each(static (ref ByteReader r) => new Reference(r.Text(), r.Text(), r.Text(), r.Maybe(), (Uses)r.U8("use"), new(r.I32("start"), r.I32("end"))));
    }

    /// <summary>Serializes machine code for both targets, or once where they share it, without source-line mappings (used only by <c>ask</c>).</summary>
    public static byte[] Of(Tiered<MachineCode> c) => new ByteWriter().Each<MachineCode>(c.Alike ? [c.Low] : [c.Low, c.Upper], static (w, x) => w.Part(Of(x))).ToArray();

    public static Tiered<MachineCode> Machines(byte[] bytes) {
        var r = Reader(bytes);
        return r.Each(static (ref ByteReader r) => Machine(r.Part().ToArray())) is var all && all.Length == 1 ? new(all[0]) : new(all[0], all[1]);
    }

    static byte[] Of(MachineCode c) {
        var externals = c.Imports.Concat(c.Functions.SelectMany(f => f.Outside.Keys)).Distinct().ToList();
        return new ByteWriter().Part(c.Text).Part(c.Tables)
            .Each(externals, static (w, e) => w.Text(e.Name).U8((int)e.Convention).Text(e.Library).Text(e.Symbol).Maybe(e.Version).Each(e.Params, static (w, t) => w.Type(t)).Each(e.Results, static (w, t) => w.Type(t))
                .U8(e.Variadic ? 1 : 0).U8((int)e.Effect))
            .Each(c.Functions, (w, f) => w.Text(f.Name).I32(f.Offset).I32(f.Size).U8(f.Unwind is null ? 0 : 1).Part(f.Unwind ?? []).U64(f.Stack).Each(f.Epilogues, static (w, x) => w.I32(x))
                .Each(f.Outside, (w, o) => w.I32(externals.IndexOf(o.Key)).U64(o.Value)).Each(f.Loops, static (w, l) => w.I32(l.At).U64(l.Turns)).Each(f.Hints.Guessed, static (w, x) => w.I32(x)).Each(f.Hints.Seldom, static (w, x) => w.I32(x)).Each(f.Hints.Widths, static (w, q) => w.I32(q.At).I32(q.Bits)))
            .Each(c.Fixups, static (w, f) => w.I32(f.At).I32(f.Next).U8((int)f.Target.Kind).Text(f.Target.Name).I32(f.Past)).Each(c.TableOffsets, static (w, t) => w.Text(t.Key).I32(t.Value))
            .Each(c.Imports, (w, e) => w.I32(externals.IndexOf(e))).Each(c.Cells, static (w, x) => w.Text(x)).U8(c.Platforms is null ? 0 : 1).Each(c.Platforms ?? [], static (w, s) => w.Text(s.Text)).ToArray();
    }

    static MachineCode Machine(byte[] bytes) {
        var r = Reader(bytes);
        var (text, tables) = (r.Part().ToArray(), r.Part().ToArray());
        var externals = r.Each(static (ref ByteReader r) => new External(r.Text(), (Convention)r.U8("convention"), r.Text(), r.Text(), r.Maybe(), r.Each(static (ref ByteReader r) => r.Type()), r.Each(static (ref ByteReader r) => r.Type()),
            r.U8("variadic") != 0, (Effect)r.U8("effect")));
        var functions = r.Each((ref ByteReader r) => {
            var (name, offset, size, unwinds, unwind) = (r.Text(), r.I32("offset"), r.I32("size"), r.U8("unwind flag") != 0, r.Part().ToArray());
            return new PlacedFunction(name, offset, size, unwinds ? unwind : null, r.U64("stack"), r.Each(static (ref ByteReader r) => r.I32("epilogue"))) {
                Outside = r.Each((ref ByteReader r) => (externals[r.I32("external")], r.U64("stack"))).ToDictionary(), Loops = r.Each(static (ref ByteReader r) => (r.I32("at"), r.U64("turns"))), 
                Hints = new(r.Each(static (ref ByteReader r) => r.I32("guessed")), r.Each(static (ref ByteReader r) => r.I32("seldom")), r.Each(static (ref ByteReader r) => (r.I32("at"), r.I32("bits")))),
            };
        });
        var fixups = r.Each(static (ref ByteReader r) => new Fixup(r.I32("at"), r.I32("next"), new((SymbolKind)r.U8("kind"), r.Text()), r.I32("past")));
        var offsets = r.Each(static (ref ByteReader r) => (r.Text(), r.I32("offset"))).ToDictionary();
        var (imports, cells) = (r.Each((ref ByteReader r) => externals[r.I32("external")]), r.Each(static (ref ByteReader r) => r.Text()));
        var (has, platforms) = (r.U8("platforms") != 0, r.Each(static (ref ByteReader r) => Signature.Parse(r.Text())));
        return new MachineCode(text, tables, functions, fixups, offsets, imports, cells, has ? platforms : null);
    }
}
