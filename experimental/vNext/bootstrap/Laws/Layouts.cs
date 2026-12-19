using System.Globalization;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Where a module's structs lie in memory, asked of the compiled module by name: a law that looks into a block it shares with the engine's code
/// names the place, as the source does, and never counts its bytes.
/// </summary>
public sealed class Layouts {
    readonly StructType root;

    public Layouts(Compiled compiled, string module, string record) {
        Assert.True(compiled.Modules.TryGetValue(module, out var m) && m.Symbol!.Structs.ContainsKey(record), $"{module} has a struct {record}");
        root = (StructType)m!.Symbol!.Structs[record].InMemory();
        Size = Measure.Struct(root, LayoutRule.State).Size;
    }

    public int Size { get; }

    /// <summary>The offset of a place such as <c>pacer.records[3].began</c>.</summary>
    public int this[string path] => Find(path).At;
    /// <summary>How many bytes it has.</summary>
    public int SizeOf(string path) => Measure.Of(Find(path).Type, LayoutRule.State).Size;

    (int At, LType Type) Find(string path) {
        var (at, type) = (0, (LType)root);
        foreach (var part in path.Split('.', '[').Select(p => p.TrimEnd(']'))) {
            if (type is ArrayType a) {
                var (size, align) = Measure.Of(a.Element, LayoutRule.State);
                var i = int.Parse(part, CultureInfo.InvariantCulture);
                Assert.True(i >= 0 && i < a.Count, $"{path}: {i} is in an array of {a.Count}");
                (at, type) = (at + (i * Measure.Round(size, align)), a.Element);
            } else if (type is StructType s && s.Fields.ToList().FindIndex(f => f.Name == part) is >= 0 and var i) {
                (at, type) = (at + Measure.Struct(s, LayoutRule.State).Offsets[i], s.Fields[i].Type);
            } else {
                throw new LawFailure($"no place is named '{path}': there is no '{part}'{(type is StructType t ? $"; there are {string.Join(", ", t.Fields.Select(f => f.Name))}" : "")}");
            }
        }
        return (at, type);
    }

    /// <summary>An exported constant of a module.</summary>
    public static ulong Constant(Compiled compiled, string module, string name) =>
        (ulong)(compiled.Modules[module].Interface.Constant(name) ?? throw new LawFailure($"{module} exports no constant {name}")).Values[0];
}

/// <summary>A block of the engine's in memory, read and written by the names of its places.</summary>
public sealed unsafe class Places(nint at, Layouts layout) {
    public nint At(string path) => at + layout[path];

    /// <summary>A whole number of whatever size the place has: a bool, an enum's number, a handle.</summary>
    public ulong this[string path] {
        get {
            var p = At(path);
            return layout.SizeOf(path) switch { 1 => *(byte*)p, 2 => Volatile.Read(ref *(ushort*)p), 4 => Volatile.Read(ref *(uint*)p), 8 => Volatile.Read(ref *(ulong*)p), var n => throw new LawFailure($"{path} has {n} bytes, which are no number") };
        }
        set {
            var p = At(path);
            switch (layout.SizeOf(path)) {
                case 1: *(byte*)p = checked((byte)value); break;
                case 4: Volatile.Write(ref *(uint*)p, checked((uint)value)); break;
                case 8: Volatile.Write(ref *(ulong*)p, value); break;
                case var n: throw new LawFailure($"{path} has {n} bytes, which are no number");
            }
        }
    }

    public void Clear(string path) => new Span<byte>((void*)At(path), layout.SizeOf(path)).Clear();
}
