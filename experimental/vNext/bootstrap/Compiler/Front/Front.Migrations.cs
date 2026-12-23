using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

public static unsafe partial class Front {
    // By the names in `src/compiler/derivation.puck`.
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Gathering { readonly Tree.View items; readonly int count; public ReadOnlySpan<byte> Bytes => items.Of<byte>()[..count]; }
    [StructLayout(LayoutKind.Sequential)]
    struct Opened { public Tree.Arena Arena; public Gathering Open; }

    /// <summary>Finds the fields of a state that a <c>migrate</c> has to give a value, up to the first thing that is refused, which the composer reports when it knows the world.</summary>
    internal static Seq<string> Open(LayoutDescriptor before, LayoutDescriptor after) {
        if (Entered("open_fields") == 0) throw Older("front.puck");
        var (was, now) = (before.Encode(), after.Encode());
        fixed (byte* a = was, b = now) {
            var all = (Opened*)((delegate* unmanaged<byte*, long, byte*, long, nint, nint>)Entered("open_fields"))(a, was.Length, b, now.Length, made.Value.System);
            if (all == null) throw new InvalidOperationException("the system gave no memory to compare two layouts in");
            try {
                return Texts(all->Open.Bytes);
            } finally {
                Close((nint)all);
            }
        }
    }

    static Seq<string> Texts(ReadOnlySpan<byte> all) {
        var texts = new List<string>();
        for (var r = new ByteReader(all.ToArray(), "PLN11", "derived names"); r.Remaining > 0;) texts.Add(r.Str("name", "PLN11"));
        return texts.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Planned { public Tree.Arena Arena; public int Stop; public Tree.View Plan, Frame, Layouts, Dropped; public int Code; public Tree.View Said, Member, Key; }
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Described { public readonly Tree.View Name, Text; readonly ulong bytes; }
    /// <summary>What <see cref="Declaration.Composed"/> makes, or what stopped it.</summary>
    internal sealed record Composition(int Stop, Refusal? Refused, byte[] Plan, byte[] Frame, IReadOnlyDictionary<Digest, byte[]> Layouts, Seq<string> Dropped);

    [StructLayout(LayoutKind.Sequential)]
    readonly struct Homed(nint file, int node) { readonly nint file = file; readonly int node = node; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mistaken { public Tree.Arena Arena; public Tree.View Mistakes, Edits, Words; public uint Rate; }

    /// <summary>What can stop the composer in Puck, as <c>Composer.Stop</c> in <c>src/compiler/composer.puck</c> counts it.</summary>
    internal static readonly string[] Stops = ["nothing", "want of memory", "an order that does not go with the world", "a mistake", "a state that does not fit"];

    /// <summary>Tells the modules by their names, for a <see cref="Declaration"/>: the interface of each, or nothing for one with mistakes.</summary>
    internal static byte[] Known(IReadOnlyDictionary<string, ModuleInterface?> modules) {
        var known = new ByteWriter().U32(modules.Count);
        foreach (var (name, face) in modules.OrderBy(m => m.Key, StringComparer.Ordinal)) {
            var bytes = face?.Encode() ?? [];
            known.Str(name).U32(bytes.Length).Bytes(bytes).U16(face?.Untold.Count ?? 0);
            foreach (var one in face?.Untold ?? Enumerable.Empty<string>()) known.Str(one);
        }
        return known.ToArray();
    }

    /// <summary>What a source declares of a world or a node, checked by <c>src/compiler/worlds.puck</c>: a <c>Front.Declared</c> of <c>src/compiler/front.puck</c>.</summary>
    internal sealed class Declaration : IDisposable {
        readonly Mistaken* made;
        readonly Syntax[] all;
        public Syntax World { get; }
        /// <summary>How often it ticks in a second.</summary>
        public uint Rate => made->Rate;

        /// <param name="world">The world or the node.</param>
        /// <param name="known">The modules, as <see cref="Known"/> tells them.</param>
        /// <param name="worlds">All worlds and nodes of the program.</param>
        public Declaration(Syntax world, byte[] known, IEnumerable<Syntax> worlds) {
            if (Entered("check_world") == 0) throw Older("worlds.puck");
            (World, all) = (world, worlds.Prepend(world).Distinct().ToArray());
            fixed (Homed* homes = all.Select(w => new Homed(w.Tree.File, w.Id)).ToArray())
            fixed (byte* text = known) {
                made = (Mistaken*)((delegate* unmanaged<Homed*, long, int, byte*, long, nint, nint>)Entered("check_world"))(homes, all.Length, 0, text, known.Length, Front.made.Value.System);
            }
            if (made == null) throw new InvalidOperationException("the system gave no memory to check a world in, or an interface of its modules cannot be read");
        }

        /// <summary>Tells <paramref name="d"/> what is wrong with it.</summary>
        public void Tell(Diagnostics d) => World.Tree.Tell(d, made->Mistakes, made->Edits, made->Words);

        /// <summary>Composes it by <c>src/compiler/composer.puck</c>. What is wrong with it only now is there to <see cref="Tell"/> then.</summary>
        public Composition Composed(byte[] order) {
            fixed (byte* text = order) {
                var plan = (Planned*)((delegate* unmanaged<Mistaken*, byte*, long, nint, nint>)Entered("compose"))(made, text, order.Length, Front.made.Value.System);
                GC.KeepAlive(all);
                if (plan == null) throw new InvalidOperationException("the system gave no memory to compose a world in");
                try {
                    static string Text(Tree.View of) => Encoding.UTF8.GetString(of.Of<byte>());
                    var refused = plan->Code == 0 ? null : new Refusal($"LAY{plan->Code:00}", Text(plan->Said)) { Path = Text(plan->Member), Key = Text(plan->Key) is { Length: > 0 } key ? key : null };
                    var layouts = new Dictionary<Digest, byte[]>();
                    if (plan->Stop != 0) return new(plan->Stop, refused, [], [], layouts, Seq<string>.Empty);
                    foreach (var one in plan->Layouts.Of<Described>()) layouts[Digest.Of(one.Text.Of<byte>())] = one.Text.Of<byte>().ToArray();
                    return new(0, null, plan->Plan.Of<byte>().ToArray(), plan->Frame.Of<byte>().ToArray(), layouts, Texts(plan->Dropped.Of<byte>()));
                } finally {
                    Close((nint)plan);
                }
            }
        }

        ~Declaration() => Dispose();
        public void Dispose() {
            GC.SuppressFinalize(this);
            if (!closed) Close((nint)made);
            closed = true;
        }
        bool closed;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Place { public uint At, Bytes; public int Layout, LayoutBytes; public uint Migrates, Begun; }
    [StructLayout(LayoutKind.Sequential)]
    struct Steps { public Tree.View Text, Places, Layouts, Before, After, Told; public int ToldBytes, Cuts; }

    static Place[] Places(Seq<Block> blocks) => [.. blocks.Select(b => new Place { At = b.Offset, Bytes = b.Size, Migrates = b.Migrate == Block.None ? 0u : 1 })];

    /// <summary>What <see cref="MigrationProgram.Takes"/> asks.</summary>
    static (int Length, bool Cuts) Taken(ReadOnlySpan<byte> text, uint arena, Seq<Block> blocks) {
        if (Entered("program") == 0) throw Older("front.puck");
        var places = Places(blocks);
        fixed (byte* program = text)
        fixed (Place* all = places) {
            var asked = new Steps { Text = new(program, text.Length), Places = new(all, places.Length) };
            var length = ((delegate* unmanaged<Steps*, uint, long>)Entered("program"))(&asked, arena);
            return ((int)length, asked.Cuts != 0);
        }
    }

    /// <summary>What <see cref="MigrationProgram.Runs"/> asks.</summary>
    static (bool? Fits, string Told, Seq<Block> Begun) Carry(ReadOnlySpan<byte> program, ReadOnlySpan<byte> old, Span<byte> arena, Seq<Block> blocks, Func<Digest, LayoutDescriptor> layouts) {
        if (Entered("carry") == 0) throw Older("front.puck");
        var (places, texts, said) = (Places(blocks), new ByteWriter(), new byte[256]);
        for (var i = 0; i < places.Length; i++) {
            var layout = layouts(blocks[i].Layout).Encode();
            (places[i].Layout, places[i].LayoutBytes) = (texts.Length, layout.Length);
            texts.Bytes(layout);
        }
        fixed (byte* text = program, before = old, after = arena, descriptors = texts.ToArray(), told = said)
        fixed (Place* all = places) {
            var asked = new Steps { Text = new(text, program.Length), Places = new(all, places.Length), Layouts = new(descriptors, texts.Length), Before = new(before, old.Length), After = new(after, arena.Length), Told = new(told, said.Length) };
            var done = ((delegate* unmanaged<Steps*, nint, long>)Entered("carry"))(&asked, made.Value.System);
            return (done < 0 ? null : done == 1, Encoding.UTF8.GetString(said, 0, asked.ToldBytes), blocks.Where((_, i) => places[i].Begun != 0).ToArray());
        }
    }
}
