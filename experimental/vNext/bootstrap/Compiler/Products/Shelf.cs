using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What was made and what was found right lies on disk too, each thing under the key of all that it comes from, so a new process begins where another
/// ended. Nobody needs it: what is not there, cannot be read or is damaged is made from the source again, and the author hears nothing of it.
/// </summary>
public sealed class Shelf(string directory) {
    /// <summary>Where it holds more than this, what was used longest ago goes until half of it is left. Each build of the compiler begins anew, so most of it is never asked for again.</summary>
    const long Most = 256L << 20;

    readonly List<(string File, Func<byte[]> Bytes)> waiting = [];

    /// <summary>The one of the checkout that this compiler, or who runs it, stands in, or else of the output's directory.</summary>
    public static Shelf Of(string output) => new(Path.Combine((Programs.Home() ?? Programs.Home(AppContext.BaseDirectory)) is { } home ? Path.Combine(home, "out") : output, "kept"));

    // The compiler is in the name, so another finds nothing of this one's, and no key says which it is.
    string FileOf(string kind, Digest key) => Path.Combine(directory, Hash.Tagged("puck.kept.v1", new ByteWriter().D(CompilerIdentity.Running).D(key).Str(kind).ToArray()).ToString());

    // The name is in it too: the bytes of another file are as wrong here as broken ones.
    static Digest Seal(string file, ReadOnlySpan<byte> bytes) => Digest.Of(new ByteWriter().Str(Path.GetFileName(file)).Bytes(bytes).ToArray());

    /// <summary>What lies under a key, or null.</summary>
    public byte[]? Take(string kind, Digest key) {
        var file = FileOf(kind, key);
        try {
            if (!File.Exists(file) || File.ReadAllBytes(file) is not { Length: >= Digest.Size } bytes || Seal(file, bytes.AsSpan(Digest.Size)) != new Digest(bytes.AsSpan(0, Digest.Size))) {
                return null;
            }
            // When it was used last is known to a day.
            if (File.GetLastWriteTimeUtc(file) is var used && used < DateTime.UtcNow.AddDays(-1)) {
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            }
            return bytes[Digest.Size..];
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    /// <summary>Puts something under its key, when <see cref="Write"/> comes.</summary>
    public void Keep(string kind, Digest key, Func<byte[]> bytes) => waiting.Add((FileOf(kind, key), bytes));

    /// <summary>Writes what is to be kept. It comes last, so that nobody waits for it.</summary>
    public void Write() {
        foreach (var (file, make) in waiting) {
            var bytes = make();
            try {
                Directory.CreateDirectory(directory);
                Files.Whole(file, new ByteWriter().D(Seal(file, bytes)).Bytes(bytes).ToArray());
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // The disk is full or closed to us, or another process reads the same file now.
            }
        }
        if (waiting.Count > 0) {
            Trim();
        }
        waiting.Clear();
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
            // Another process trims it, or uses it now.
        }
    }

    /// <summary>The compiler's identity, which takes a while to find.</summary>
    public Digest Compiler => compiler ??= Take("identity", default) is { } kept ? new Digest(kept) : Found();
    Digest? compiler;
    Digest Found() {
        Keep("identity", default, () => CompilerIdentity.Own.Bytes.ToArray());
        return CompilerIdentity.Own;
    }

    /// <summary>The key of sources as they stand, for what is said or made of all of them together. The names of the standard modules belong to it: they are known without an import.</summary>
    public static Digest Of(IReadOnlyList<Source> sources) {
        var all = new ByteWriter().Each(Programs.StandardNames, static (w, name) => w.Str(name));
        foreach (var s in sources) all.Str(s.Path).U8(s.Standard ? 1 : 0).D(Digest.Of(MemoryMarshal.AsBytes(s.Text.AsSpan())));
        return Digest.Of(all.ToArray());
    }

    /// <summary>What <paramref name="make"/> makes of these sources, whole: for a program that is run far more often than changed.</summary>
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

/// <summary>The bytes of what is kept. They are the compiler's own, and another compiler never reads them.</summary>
static class Records {
    public delegate T Read<T>(ref ByteReader r);

    public static ByteReader Reader(byte[] bytes) => new(bytes, "PLN99", "what was kept");

    public static ByteWriter Part(this ByteWriter w, ReadOnlySpan<byte> bytes) => w.U32(bytes.Length).Bytes(bytes);
    public static ReadOnlySpan<byte> Part(this ref ByteReader r) => r.Bytes(r.I32("length"), "part");
    static ByteWriter Text(this ByteWriter w, string text) => w.Part(Encoding.UTF8.GetBytes(text));
    static string Text(this ref ByteReader r) => Encoding.UTF8.GetString(r.Part());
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

    /// <summary>
    /// A module's product: what its check asked and what its code calls, which are asked again first, and then all that others read of it. Its machine
    /// code lies under its own key, its PIR is text that is read when somebody wants it, and the checked module is none of it: who wants that checks it.
    /// </summary>
    public static byte[] Of(ModuleProduct p) => new ByteWriter().Questions(p.Asked).Questions(p.Calls)
        .Text(p.Name).Part(p.Interface.Encode()).D(p.Image).Part(p.State.Encode()).U32(p.Tick).U32(p.Migrate).U32(p.Begin)
        .Each(p.Passes, static (w, x) => w.Text(x.Name).U8(x.Clear is null ? 0 : 1).Each(x.Clear ?? [], static (w, c) => w.F32(c)).U8(x.Depth ? 1 : 0).U32((uint)x.Blend)
            .Each(x.Fields, static (w, f) => w.I32(f.Input).I32(f.Field).I32(f.Offset).I32(f.Size)).I32(x.Size).U32(x.Vertices).U32(x.Instances).D(x.Vertex).D(x.Fragment))
        .Each(p.Imports, static (w, x) => w.Text(x)).D(p.BuildKey).D(p.MachineKey).Each(p.Roots, static (w, x) => w.Text(x))
        .Each(p.Shaders, static (w, x) => w.D(x.Key).Part(x.Value)).Each(p.Bodies, static (w, x) => w.Text(x.Key).D(x.Value)).Each(p.Bytes, static (w, x) => w.D(x.Key).Part(x.Value))
        .Maybe(p.Implements).Each(p.Takes, static (w, x) => w.Text(x)).U8(p.Travels ? 1 : 0).Text(Printer.Print(p.Pir!)).ToArray();

    /// <summary>The same read, or null where a question has another answer now.</summary>
    public static ModuleProduct? Product(byte[] bytes, Func<IReadOnlyList<(string, Digest)>, bool> holds) {
        var r = Reader(bytes);
        var (asked, calls) = (r.Questions(), r.Questions());
        if (!holds(asked) || !holds(calls)) {
            return null;
        }
        var p = new ModuleProduct(r.Text(), ModuleInterface.Decode(r.Part()), r.D("image"), LayoutDescriptor.Decode(r.Part()), r.U32("tick"), 0, Seq<PassProduct>.Empty, Seq<string>.Empty) {
            Asked = asked, Calls = calls, Migrate = r.U32("migrate"), Begin = r.U32("begin"),
            Passes = r.Each(static (ref ByteReader r) => {
                var (name, clears, clear) = (r.Text(), r.U8("whether it clears") != 0, r.Each(static (ref ByteReader r) => r.F32("colour")));
                return new PassProduct(name, clears ? clear : null, r.U8("depth") != 0, (Blend)r.U32("blend"),
                    r.Each(static (ref ByteReader r) => (r.I32("input"), r.I32("field"), r.I32("offset"), r.I32("size"))), r.I32("size"), r.U32("vertices"), r.U32("instances"), r.D("vertex"), r.D("fragment"));
            }),
            Imports = r.Each(static (ref ByteReader r) => r.Text()), BuildKey = r.D("build key"), MachineKey = r.D("machine key"), Roots = r.Each(static (ref ByteReader r) => r.Text()),
            Shaders = r.Each(static (ref ByteReader r) => (r.D("stage"), r.Part().ToArray())).ToDictionary(), Bodies = r.Each(static (ref ByteReader r) => (r.Text(), r.D("body"))).ToDictionary(),
            Bytes = r.Each(static (ref ByteReader r) => (r.D("hash"), r.Part().ToArray())).ToDictionary(),
            Implements = r.Maybe(), Takes = r.Each(static (ref ByteReader r) => r.Text()).ToHashSet(StringComparer.Ordinal), Travels = r.U8("travels") != 0,
        };
        var pir = r.Part().ToArray();
        return p with { LatePir = () => Pir.Parser.Parse(Encoding.UTF8.GetString(pir)), LateCode = p.Image.IsZero ? null : () => Pkm.Decode(p.Bytes[p.Image]) };
    }

    /// <summary>Machine code. Which line each part of it came from is not here: only <c>ask</c> says that, which makes it itself.</summary>
    public static byte[] Of(MachineCode c) {
        var externals = c.Imports.Concat(c.Functions.SelectMany(f => f.Outside.Keys)).Distinct().ToList();
        return new ByteWriter().Part(c.Text).Part(c.Tables)
            .Each(externals, static (w, e) => w.Text(e.Name).U8((int)e.Convention).Text(e.Library).Text(e.Symbol).Maybe(e.Version).Each(e.Params, static (w, t) => w.Type(t)).Each(e.Results, static (w, t) => w.Type(t))
                .U8(e.Variadic ? 1 : 0).U8((int)e.Effect))
            .Each(c.Functions, (w, f) => w.Text(f.Name).I32(f.Offset).I32(f.Size).U8(f.Unwind is null ? 0 : 1).Part(f.Unwind ?? []).U64(f.Stack).Each(f.Epilogues, static (w, x) => w.I32(x))
                .Each(f.Outside, (w, o) => w.I32(externals.IndexOf(o.Key)).U64(o.Value)).Each(f.Loops, static (w, l) => w.I32(l.At).U64(l.Turns)).Each(f.Hints.Guessed, static (w, x) => w.I32(x)).Each(f.Hints.Seldom, static (w, x) => w.I32(x)).Each(f.Hints.Quotients, static (w, q) => w.I32(q.At).I32(q.Bits)))
            .Each(c.Fixups, static (w, f) => w.I32(f.At).I32(f.Next).U8((int)f.Target.Kind).Text(f.Target.Name).I32(f.Past)).Each(c.TableOffsets, static (w, t) => w.Text(t.Key).I32(t.Value))
            .Each(c.Imports, (w, e) => w.I32(externals.IndexOf(e))).Each(c.Cells, static (w, x) => w.Text(x)).U8(c.Platforms is null ? 0 : 1).Each(c.Platforms ?? [], static (w, s) => w.Text(s.Text)).ToArray();
    }

    public static MachineCode Machine(byte[] bytes) {
        var r = Reader(bytes);
        var (text, tables) = (r.Part().ToArray(), r.Part().ToArray());
        var externals = r.Each(static (ref ByteReader r) => new External(r.Text(), (Convention)r.U8("convention"), r.Text(), r.Text(), r.Maybe(), r.Each(static (ref ByteReader r) => r.Type()), r.Each(static (ref ByteReader r) => r.Type()),
            r.U8("variadic") != 0, (Effect)r.U8("effect")));
        var functions = r.Each((ref ByteReader r) => {
            var (name, offset, size, unwinds, unwind) = (r.Text(), r.I32("offset"), r.I32("size"), r.U8("whether it unwinds") != 0, r.Part().ToArray());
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
