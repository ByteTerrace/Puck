using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary><c>Front.Checked</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Answer { public Tree.View Text, Interface, Why; public uint At; public Tree.View Stops, Asks, Layout, Mistakes, Edits, Words, Marks, Signatures, Names, Waits, Starts, Passes, Evidence, Given; }
    /// <summary><c>Checking.Shown</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Shown { public Tree.View Module, Interface; }

    /// <summary>Optional outputs requested from <see cref="Checked"/> (matches <c>Checker.Asked</c>).</summary>
    [Flags]
    internal enum Asked : uint {
        None = 0,
        Tests = 1,
        Signatures = 2,
        Names = 4,
        Explained = 8,
        Waits = 16,
        Starts = 32,
        Passes = 64,
        Witness = 128,
        Settled = 256,
        Unfolded = 512,
    }

    /// <summary>A script's declaration offset and the source offsets of its <c>wait</c>/<c>until</c> stands.</summary>
    internal sealed record ScriptWait(string Name, int NodeAt, int[] Waits);

    /// <summary>Result returned by <see cref="Checked"/>.</summary>
    internal sealed record CheckResult(
        string Pir,
        byte[] Interface,
        string? Why,
        int At,
        string Stops,
        byte[] Layout,
        int[] Marks,
        byte[] Signatures,
        IReadOnlyList<Reference> Names,
        ScriptWait[] Waits,
        (string From, string[] To)[] Starts,
        PassShape[] Passes,
        ulong[] Evidence);

    static readonly Lazy<nint> types = new(() => ((delegate* unmanaged<nint, nint>)Entered("types"))(made!.Value.System) is not 0 and var all ? all : throw new OutOfMemoryException("the system gives no memory for types"));

    /// <summary>
    /// What the checker written in Puck (<c>src/compiler/checker/checker.puck</c>) says of <paramref name="tree"/>, which has no mistakes: the module as the text of PIR before any
    /// pass with the bytes of its interface. What stopped it first and the byte where that was, and a line for each item that stopped it: then the text has the other functions. <paramref name="shown"/> has the interface of every module that it imports, and
    /// of those that declare a type in these, and <paramref name="lend"/> gives the text of a module with the functions of others that the constants take, and with all that these call.
    /// <c>Marks</c> has for each step, in the order of the text, where in the source the statement begins that it was written for.
    /// <paramref name="interfaces"/> are those that the module can implement.
    /// <paramref name="asked"/> selects optional outputs (<c>Tests</c>, <c>Signatures</c>, <c>Names</c>, <c>Explained</c>, <c>Waits</c>, <c>Starts</c>, <c>Passes</c>, <c>Witness</c>), and with <c>Settled</c> passes over `migrate`.
    /// <paramref name="before"/> is the state that `migrate` reads as `old`: then <c>Pir</c> has the function <c>migrate</c>, unless the state is laid out as it was. Without it that block is only checked.
    /// </summary>
    internal static CheckResult Checked(
        Tree tree,
        IReadOnlyCollection<ModuleInterface> shown,
        Func<string[], string>? lend = null,
        byte[]? lent = null,
        Asked asked = Asked.None,
        Diagnostics? said = null,
        IEnumerable<DeclaredInterface>? interfaces = null,
        Seq<Seq<UInt128>>? given = null,
        LayoutDescriptor? before = null,
        IEnumerable<string>? known = null) {
        if (Entered("check") == 0) throw Older("checker.puck");
        var pins = new List<GCHandle>();
        Tree.View Pinned(byte[] bytes) {
            pins.Add(GCHandle.Alloc(bytes, GCHandleType.Pinned));
            return new((void*)pins[^1].AddrOfPinnedObject(), bytes.Length);
        }
        Shown Seen(string name, ModuleInterface of) => new() { Module = Pinned(Encoding.UTF8.GetBytes(name)), Interface = Pinned(of.Encoded) };
        // `Conforms.mark` tells a declared interface from a module. A module that is only known by its name shows no bytes.
        Shown[] others = [.. shown.Select(m => Seen(m.Module, m)), .. (interfaces ?? []).Select(i => Seen($"interface {i.Name}", i.Face)),
            .. (known ?? []).Except(shown.Select(m => m.Module)).Select(n => new Shown { Module = Pinned(Encoding.UTF8.GetBytes(n)), Interface = Pinned([]) })];
        var answers = new Answer[1];
        if (given is { Count: > 0 }) {
            answers[0].Given = Pinned(EncodeGiven(given));
        }
        nint all = 0;
        Exception? wrong = null;
        // Its walk may go 100 expressions deep, for a constant within a constant again, which needs more than the 1 MiB that Windows gives a thread. An
        // executable gets what the linker says; here the walk has a thread of its own with what the linker allows for foreign code (Linker.ForeignStack).
        var walk = new Thread(() => {
            try {
                fixed (byte* code = lent)
                fixed (byte* earlier = before?.Encode())
                fixed (Shown* first = others)
                fixed (Answer* into = &answers[0]) all = ((delegate* unmanaged<nint, nint, long, Shown*, long, Answer*, nint, byte*, long, uint, byte*, long, nint>)Entered("check"))(tree.File, types.Value, 1, first, others.Length, into, made.Value.System, code, lent?.Length ?? 0, (uint)asked, earlier, before is null ? 0 : before.Encode().Length);
            } catch (Exception e) { wrong = e; }
        }, (int)X64.Linker.ForeignStack);
        walk.Start();
        walk.Join();
        if (wrong is not null) throw new InvalidOperationException("The checker in Puck failed.", wrong);
        var to = answers[0];
        pins.ForEach(p => p.Free());
        if (all == 0) throw new OutOfMemoryException("the system gives no memory to check a module");
        if (given is { Count: > 0 } && to.Given.Length > 0) {
            Close(all);
            throw Older("checker.puck");
        }
        var asks = Encoding.UTF8.GetString(to.Asks.Of<byte>());
        var again = asks.Length > 0 && lent is null;
        CheckResult answer;
        try {
            var why = Encoding.UTF8.GetString(to.Why.Of<byte>());
            IReadOnlyList<Reference> references = !again && (asked & Asked.Names) != 0 ? [.. Named(tree, Encoding.UTF8.GetString(to.Names.Of<byte>()))] : [];
            var scriptWaits = to.Waits.Length > 0 ? ParseWaits(tree, Encoding.UTF8.GetString(to.Waits.Of<byte>())) : [];
            var scriptStarts = to.Starts.Length > 0 ? ParseStarts(Encoding.UTF8.GetString(to.Starts.Of<byte>())) : [];
            var passes = to.Passes.Length > 0 ? ParsePasses(Encoding.UTF8.GetString(to.Passes.Of<byte>())) : [];
            answer = new(
                Encoding.UTF8.GetString(to.Text.Of<byte>()),
                to.Interface.Of<byte>().ToArray(),
                why.Length > 0 ? why : null,
                (int)to.At,
                Encoding.UTF8.GetString(to.Stops.Of<byte>()),
                to.Layout.Of<byte>().ToArray(),
                to.Marks.Of<int>().ToArray().Select(tree.At).ToArray(),
                to.Signatures.Length > 0 ? to.Signatures.Of<byte>().ToArray() : [],
                references,
                scriptWaits,
                scriptStarts,
                passes,
                !again && (asked & Asked.Witness) != 0 ? to.Evidence.Of<ulong>().ToArray() : []);
            if (!again && said is not null) tree.Tell(said, to.Mistakes, to.Edits, to.Words);
        } finally {
            Close(all);
        }
        if (again) return Checked(tree, shown, null, Encoding.UTF8.GetBytes(lend?.Invoke(asks.Split('\n', StringSplitOptions.RemoveEmptyEntries)) ?? "module lent\n"), asked, said, interfaces, given, before, known);
        return answer;
    }

    static byte[] EncodeGiven(Seq<Seq<UInt128>> given) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((uint)given.Count);
        foreach (var entry in given) {
            writer.Write((uint)entry.Count);
            foreach (var lane in entry) {
                writer.Write((ulong)(lane & ulong.MaxValue));
                writer.Write((ulong)(lane >> 64));
            }
        }
        return stream.ToArray();
    }

    static ScriptWait[] ParseWaits(Tree tree, string text) {
        var list = new List<ScriptWait>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = line.Split('\t');
            if (parts.Length < 3) continue;
            var nodeAt = tree.At(int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
            int[] waits = parts[2].Length == 0 ? [] : [.. parts[2].Split(',').Select(s => tree.At(int.Parse(s, System.Globalization.CultureInfo.InvariantCulture)))];
            list.Add(new(parts[0], nodeAt, waits));
        }
        return [.. list];
    }

    static (string From, string[] To)[] ParseStarts(string text) =>
        [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .Where(parts => parts.Length == 2)
            .GroupBy(parts => parts[0], StringComparer.Ordinal)
            .Select(g => (g.Key, To: g.Select(p => p[1]).Distinct(StringComparer.Ordinal).ToArray()))];

    static PassShape[] ParsePasses(string text) {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var list = new List<PassShape>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = line.Split('\t');
            if (parts.Length < 10) continue;
            float[]? clear = parts[3].Length == 0 ? null : [.. parts[3].Split(',').Select(s => BitConverter.UInt32BitsToSingle(uint.Parse(s, invariant)))];
            (int Input, int Field, int Offset, int Size)[] fields = parts[9].Length == 0 ? [] : [.. parts[9].Split(',').Select(entry => {
                var cols = entry.Split(':');
                return (int.Parse(cols[0], invariant), int.Parse(cols[1], invariant), int.Parse(cols[2], invariant), int.Parse(cols[3], invariant));
            })];
            list.Add(new PassShape(new PassProduct(
                parts[0],
                clear,
                parts[4] == "1",
                (Formats.Blend)uint.Parse(parts[5], invariant),
                fields,
                int.Parse(parts[8], invariant),
                uint.Parse(parts[6], invariant),
                uint.Parse(parts[7], invariant),
                Formats.Digest.Zero,
                Formats.Digest.Zero),
                parts[1],
                parts[2].Length > 0 ? parts[2] : null));
        }
        return [.. list];
    }

    /// <summary>Reads the lines of <c>References.write</c>.</summary>
    static IEnumerable<Reference> Named(Tree tree, string lines) => References.Owned(tree.Root.All(SyntaxKind.Module).First(), lines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Select(f => {
        int At(string at) => tree.At(int.Parse(at));
        return new Reference("", f[3], f[3] == "local" ? $"{At(f[4])}" : f[4], f[5].Length > 0 ? f[5] : null, (Uses)(byte.Parse(f[2]) - 1), new(At(f[0]), At(f[1])));
    }));
}
