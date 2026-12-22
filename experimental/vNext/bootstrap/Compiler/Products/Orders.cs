using Puck.Compiler.X64;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>What the composer in Puck takes beside the source of a world: what was made of the modules, and which instance has which of it (<c>src/compiler/composer.puck</c>).</summary>
static class Orders {
    public static byte[] Of(Instance[] instances, IReadOnlyDictionary<string, ModuleProduct> modules, IReadOnlyDictionary<string, ModuleProduct> made, WorldProduct? before, bool cuts) {
        var all = ModuleProduct.Reach(instances.Select(i => i.Module), modules.GetValueOrDefault);
        var w = new ByteWriter().U32(all.Count);
        var chosen = new List<int>();
        foreach (var i in instances) {
            // One that gives its module numbers has code of its own.
            var at = all.FindIndex(m => ReferenceEquals(m, made[i.Key]));
            if (at < 0) all.Add(made[i.Key]);
            chosen.Add(at < 0 ? all.Count - 1 : at);
        }
        Each(w, all, m => Sheet(w, m));
        Each(w, chosen, at => w.U32(at));
        Text(w.U32(cuts ? 1 : 0), before is null ? [] : before.Plan.Bytes.AsSpan());
        Each(w, before?.Layouts.Values.ToArray() ?? [], l => Text(w, l.Encode()));
        Names(w, before?.Plan.Blocks.Select(b => before.Modules.GetValueOrDefault(b.Key) ?? "").ToArray() ?? []);
        return w.ToArray();
    }

    static void Each<T>(ByteWriter w, IReadOnlyCollection<T> all, Action<T> one) {
        w.U32(all.Count);
        foreach (var it in all) one(it);
    }

    static void Sheet(ByteWriter w, ModuleProduct m) {
        w.Str(m.Name).Str(m.Implements ?? "").D(m.Interface.BindingHash).U8(m.Interface.Raw ? 1 : 0);
        Names(w, m.Imports);
        Names(w, m.Takes);
        Text(w, m.State.Encode());
        w.D(m.Image).D(m.UpperImage).U32(m.Tick).U32(m.Begin).U32(m.Migrate);
        Text(w, System.Text.Encoding.UTF8.GetBytes(m.Migrated ?? ""));
        Each(w, m.Code?.Imports.ToArray() ?? [], i => w.U32((uint)i.Kind).D(i.Interface).U32(i.Ordinal));
        Each(w, m.Passes.ToArray(), p => {
            w.D(p.Vertex).D(p.Fragment).U32(p.Vertices).U32(p.Instances).U32(p.Fragment.IsZero ? 2 : p.Depth ? 1 : 0).U32((uint)p.Blend);
            Each(w, p.Clear ?? [], c => w.F32(c));
            w.U32(p.Size);
            Each(w, p.Fields.ToArray(), f => w.U32(unchecked((uint)f.Input)).U32(f.Field).U32(f.Offset).U32(f.Size));
        });
        Functions(w, m.Machines?.Low);
        Functions(w, m.Machines is { Alike: false } both ? both.Upper : null);
    }

    static void Functions(ByteWriter w, MachineCode? code) => Each(w, code?.Functions ?? [], f => {
        w.Str(f.Name).U64(f.Stack);
        Each(w, f.Outside, o => w.Str(o.Key.Library).Str(o.Key.Symbol).U64(o.Value));
    });

    static void Names(ByteWriter w, IReadOnlyCollection<string> names) {
        w.U16(names.Count);
        foreach (var name in names) w.Str(name);
    }

    static void Text(ByteWriter w, ReadOnlySpan<byte> text) => w.U32(text.Length).Bytes(text);
}
