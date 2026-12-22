using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary>What <see cref="Derive"/> found: the program, what the new plan drops, and the fields that a <c>migrate</c> has to give a value.</summary>
    internal sealed record Derived(Seq<byte> Program, Seq<string> Dropped, Seq<string> Open, Refusal? Refused);

    /// <summary>One block as <c>Derivation.derive</c> takes it.</summary>
    internal sealed record Carrying(string Key, Seq<string> Was, LayoutDescriptor Layout, uint At = 0, uint Begins = Block.None, bool Migrates = false);

    // By the names in `src/compiler/derivation.puck`.
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Gathering { readonly Tree.View items; readonly int count; public ReadOnlySpan<byte> Bytes => items.Of<byte>()[..count]; }
    [StructLayout(LayoutKind.Sequential)]
    struct Carried { public Tree.Arena Arena; public Gathering Program; public int Steps; public Gathering Dropped, Open; public int Refused; public Tree.View Said, Member, Key; }

    /// <summary>Derives the program that takes the state of the blocks <paramref name="before"/> to the blocks <paramref name="after"/>, by <c>src/compiler/derivation.puck</c>.</summary>
    /// <param name="cuts">Whether it holds or drops what no longer fits, as only an author's own run may.</param>
    internal static Derived Derive(IEnumerable<Carrying> before, IEnumerable<Carrying> after, bool cuts = false) {
        if (Entered("derive") == 0) throw Older("front.puck");
        var (was, now) = (Told(before), Told(after));
        fixed (byte* a = was, b = now) {
            var all = (Carried*)((delegate* unmanaged<byte*, long, byte*, long, int, nint, nint>)Entered("derive"))(a, was.Length, b, now.Length, cuts ? 1 : 0, made.Value.System);
            if (all == null) throw new InvalidOperationException("the system gave no memory to derive a migration in");
            try {
                var refused = all->Refused == 0 ? null : new Refusal($"LAY{all->Refused:00}", Text(all->Said)) { Path = Text(all->Member), Key = Text(all->Key) is { Length: > 0 } key ? key : null };
                return new((byte[])[.. BitConverter.GetBytes(all->Steps), .. all->Program.Bytes], Texts(all->Dropped.Bytes), Texts(all->Open.Bytes), refused);
            } finally {
                Close((nint)all);
            }
        }
        static string Text(Tree.View of) => Encoding.UTF8.GetString(of.Of<byte>());
        static byte[] Told(IEnumerable<Carrying> blocks) {
            var w = new ByteWriter();
            var all = blocks.ToList();
            w.U32(all.Count);
            foreach (var b in all) {
                w.Str(b.Key).U64(b.Begins).U16(b.Was.Count);
                foreach (var key in b.Was) w.Str(key);
                var layout = b.Layout.Encode();
                w.U32(b.At).U8(b.Migrates ? 1 : 0).U32(layout.Length).Bytes(layout);
            }
            return w.ToArray();
        }
    }
    static Seq<string> Texts(ReadOnlySpan<byte> all) {
        var texts = new List<string>();
        for (var r = new ByteReader(all.ToArray(), "PLN11", "derived names"); r.Remaining > 0;) texts.Add(r.Str("name", "PLN11"));
        return texts.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Planned { public Tree.Arena Arena; public int Stop, At; public Tree.View Plan, Frame, Layouts, Dropped; }
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Described { public readonly Tree.View Name, Text; readonly ulong bytes; }
    /// <summary>What <see cref="Composed(Syntax, byte[])"/> makes, or what stopped it and the source there.</summary>
    internal sealed record Composition(int Stop, string At, byte[] Plan, byte[] Frame, IReadOnlyDictionary<Digest, byte[]> Layouts, Seq<string> Dropped);

    /// <summary>What can stop the composer in Puck, as <c>Composer.Stop</c> in <c>src/compiler/composer.puck</c> counts it.</summary>
    internal static readonly string[] Stops = ["nothing", "want of memory", "an order that does not go with the world", "a mistake", "an interface without one implementer"];

    /// <summary>Composes the world that <paramref name="world"/> declares, by <c>src/compiler/composer.puck</c>.</summary>
    internal static Composition Composed(Syntax world, byte[] order) {
        if (Entered("compose") == 0) throw Older("composer.puck");
        fixed (byte* text = order) {
            var all = (Planned*)((delegate* unmanaged<nint, int, byte*, long, nint, nint>)Entered("compose"))(world.Tree.File, world.Id, text, order.Length, made.Value.System);
            GC.KeepAlive(world.Tree);
            if (all == null) throw new InvalidOperationException("the system gave no memory to compose a world in");
            try {
                if (all->Stop != 0) return new(all->Stop, new Syntax(world.Tree, all->At).Text, [], [], new Dictionary<Digest, byte[]>(), Seq<string>.Empty);
                var layouts = new Dictionary<Digest, byte[]>();
                foreach (var one in all->Layouts.Of<Described>()) layouts[Digest.Of(one.Text.Of<byte>())] = one.Text.Of<byte>().ToArray();
                return new(0, "", all->Plan.Of<byte>().ToArray(), all->Frame.Of<byte>().ToArray(), layouts, Texts(all->Dropped.Of<byte>()));
            } finally {
                Close((nint)all);
            }
        }
    }

    /// <summary>Finds the fields of a state that a <c>migrate</c> has to give a value, up to the first thing that is refused, which the composer reports when it knows the world.</summary>
    internal static Seq<string> Open(LayoutDescriptor before, LayoutDescriptor after) =>
        Derive([new("", Seq<string>.Empty, before)], [new("", Seq<string>.Empty, after, Migrates: true)]).Open;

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
