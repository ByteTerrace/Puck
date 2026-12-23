using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary><c>Front.Checked</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Answer { public Tree.View Text, Interface, Why; public uint At; public Tree.View Stops, Asks, Layout, Mistakes, Edits, Words, Marks, Signatures, Waits, Starts; }
    /// <summary><c>Checking.Shown</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Shown { public Tree.View Module, Interface; }

    /// <summary>A script's declaration offset and the source offsets of its <c>wait</c>/<c>until</c> stands.</summary>
    internal sealed record ScriptWait(string Name, int NodeAt, int[] Waits);

    /// <summary>Full result returned by <see cref="CheckedAll"/>.</summary>
    internal sealed record CheckedResult(string Pir, byte[] Interface, string? Why, int At, string Stops, byte[] Layout, int[] Marks, byte[] Signatures, ScriptWait[] Waits, (string From, string[] To)[] Starts);

    static readonly Lazy<nint> types = new(() => ((delegate* unmanaged<nint, nint>)Entered("types"))(made!.Value.System) is not 0 and var all ? all : throw new OutOfMemoryException("the system gives no memory for types"));

    /// <summary>
    /// What the checker written in Puck (<c>src/compiler/checker.puck</c>) says of <paramref name="tree"/>, which has no mistakes: the module as the text of PIR before any
    /// pass with the bytes of its interface. What stopped it first and the byte where that was, and a line for each item that stopped it: then the text has the other functions. <paramref name="shown"/> has the interface of every module that it imports, and
    /// of those that declare a type in these, and <paramref name="lend"/> gives the text of a module with the functions of others that the constants take, and with all that these call.
    /// `Marks` has for each step, in the order of the text, where in the source the statement begins that it was written for.
    /// <paramref name="interfaces"/> are those that the module can implement.
    /// With <paramref name="tests"/> the text has a function for each `example`, `property` and `workload` too.
    /// With <paramref name="signatures"/> it also writes the signatures of private functions and tests in interface form.
    /// </summary>
    internal static (string Pir, byte[] Interface, string? Why, int At, string Stops, byte[] Layout, int[] Marks, byte[] Signatures) Checked(Tree tree, IReadOnlyCollection<ModuleInterface> shown, Func<string[], string>? lend = null, byte[]? lent = null, bool tests = false, Diagnostics? said = null, IEnumerable<DeclaredInterface>? interfaces = null, bool signatures = false) {
        var r = CheckedAll(tree, shown, lend, lent, tests, said, interfaces, signatures);
        return (r.Pir, r.Interface, r.Why, r.At, r.Stops, r.Layout, r.Marks, r.Signatures);
    }

    /// <summary>Checks <paramref name="tree"/> in Puck, optionally enabling <paramref name="explained"/> PIR marks, script <paramref name="waits"/>, and script <paramref name="starts"/>.</summary>
    internal static CheckedResult CheckedAll(Tree tree, IReadOnlyCollection<ModuleInterface> shown, Func<string[], string>? lend = null, byte[]? lent = null, bool tests = false, Diagnostics? said = null, IEnumerable<DeclaredInterface>? interfaces = null, bool signatures = false, bool explained = false, bool waits = false, bool starts = false) {
        if (Entered("check") == 0) throw Older("checker.puck");
        var pins = new List<GCHandle>();
        Tree.View Pinned(byte[] bytes) {
            pins.Add(GCHandle.Alloc(bytes, GCHandleType.Pinned));
            return new((void*)pins[^1].AddrOfPinnedObject(), bytes.Length);
        }
        Shown Seen(string name, ModuleInterface of) => new() { Module = Pinned(Encoding.UTF8.GetBytes(name)), Interface = Pinned(of.Encoded) };
        // `Conforms.mark` tells a declared interface from a module.
        Shown[] others = [.. shown.Select(m => Seen(m.Module, m)), .. (interfaces ?? []).Select(i => Seen($"interface {i.Name}", i.Face))];
        var answers = new Answer[1];
        nint all = 0;
        Exception? wrong = null;
        // Its walk may go 100 expressions deep, for a constant within a constant again, which needs more than the 1 MiB that Windows gives a thread. An
        // executable gets what the linker says; here the walk has a thread of its own with what the linker allows for foreign code (Linker.ForeignStack).
        var walk = new Thread(() => {
            try {
                fixed (byte* code = lent)
                fixed (Shown* first = others)
                fixed (Answer* into = &answers[0]) all = ((delegate* unmanaged<nint, nint, long, Shown*, long, Answer*, nint, byte*, long, byte, byte, byte, byte, byte, nint>)Entered("check"))(tree.File, types.Value, 1, first, others.Length, into, made.Value.System, code, lent?.Length ?? 0, (byte)(tests ? 1 : 0), (byte)(signatures ? 1 : 0), (byte)(explained ? 1 : 0), (byte)(waits ? 1 : 0), (byte)(starts ? 1 : 0));
            } catch (Exception e) { wrong = e; }
        }, (int)X64.Linker.ForeignStack);
        walk.Start();
        walk.Join();
        if (wrong is not null) throw new InvalidOperationException("The checker in Puck failed.", wrong);
        var to = answers[0];
        pins.ForEach(p => p.Free());
        if (all == 0) throw new OutOfMemoryException("the system gives no memory to check a module");
        var why = Encoding.UTF8.GetString(to.Why.Of<byte>());
        var scriptWaits = to.Waits.Length > 0 ? ParseWaits(tree, Encoding.UTF8.GetString(to.Waits.Of<byte>())) : [];
        var scriptStarts = to.Starts.Length > 0 ? ParseStarts(Encoding.UTF8.GetString(to.Starts.Of<byte>())) : [];
        var answer = new CheckedResult(Encoding.UTF8.GetString(to.Text.Of<byte>()), to.Interface.Of<byte>().ToArray(), why.Length > 0 ? why : null, (int)to.At, Encoding.UTF8.GetString(to.Stops.Of<byte>()), to.Layout.Of<byte>().ToArray(), to.Marks.Of<int>().ToArray().Select(tree.At).ToArray(), to.Signatures.Length > 0 ? to.Signatures.Of<byte>().ToArray() : [], scriptWaits, scriptStarts);
        var asks = Encoding.UTF8.GetString(to.Asks.Of<byte>());
        var again = asks.Length > 0 && lent is null;
        try {
            if (!again && said is not null) tree.Tell(said, to.Mistakes, to.Edits, to.Words);
        } finally {
            Close(all);
        }
        if (again) return CheckedAll(tree, shown, null, Encoding.UTF8.GetBytes(lend?.Invoke(asks.Split('\n', StringSplitOptions.RemoveEmptyEntries)) ?? "module lent\n"), tests, said, interfaces, signatures, explained, waits, starts);
        return answer;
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
}
