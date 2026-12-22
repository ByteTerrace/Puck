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
    readonly struct Said { readonly Tree.View to; readonly long used; readonly byte full; public string Text => Encoding.UTF8.GetString(to.Of<byte>()[..(int)used]); }
    [StructLayout(LayoutKind.Sequential)]
    struct Carried { public Tree.Arena Arena; public Gathering Program; public int Steps; public Gathering Dropped, Open; public int Refused; public Said Text, Member, Key; }

    /// <summary>Derives the program that takes the state of the blocks <paramref name="before"/> to the blocks <paramref name="after"/>, by <c>src/compiler/derivation.puck</c>.</summary>
    /// <param name="cuts">Whether it holds or drops what no longer fits, as only an author's own run may.</param>
    internal static Derived Derive(IEnumerable<Carrying> before, IEnumerable<Carrying> after, bool cuts = false) {
        if (made.Value.Derive == 0) throw Older("front.puck");
        var (was, now) = (Told(before), Told(after));
        fixed (byte* a = was, b = now) {
            var all = (Carried*)((delegate* unmanaged<byte*, long, byte*, long, int, nint, nint>)made.Value.Derive)(a, was.Length, b, now.Length, cuts ? 1 : 0, made.Value.System);
            if (all == null) throw new InvalidOperationException("the system gave no memory to derive a migration in");
            try {
                var refused = all->Refused == 0 ? null : new Refusal($"LAY{all->Refused:00}", all->Text.Text) { Path = all->Member.Text, Key = all->Key.Text is { Length: > 0 } key ? key : null };
                return new((byte[])[.. BitConverter.GetBytes(all->Steps), .. all->Program.Bytes], Texts(all->Dropped.Bytes), Texts(all->Open.Bytes), refused);
            } finally {
                Close((nint)all);
            }
        }
        static byte[] Told(IEnumerable<Carrying> blocks) {
            var w = new ByteWriter();
            var all = blocks.ToList();
            w.U32(all.Count);
            foreach (var b in all) {
                w.Str(b.Key).U16(b.Was.Count);
                foreach (var key in b.Was) w.Str(key);
                var layout = b.Layout.Encode();
                w.U32(layout.Length).Bytes(layout).U32(b.At).U32(b.Begins).U8(b.Migrates ? 1 : 0);
            }
            return w.ToArray();
        }
        static Seq<string> Texts(ReadOnlySpan<byte> all) {
            var texts = new List<string>();
            for (var r = new ByteReader(all.ToArray(), "PLN11", "derived names"); r.Remaining > 0;) texts.Add(r.Str("name", "PLN11"));
            return texts.ToArray();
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
        if (made.Value.Program == 0) throw Older("front.puck");
        var places = Places(blocks);
        fixed (byte* program = text)
        fixed (Place* all = places) {
            var asked = new Steps { Text = new(program, text.Length), Places = new(all, places.Length) };
            var length = ((delegate* unmanaged<Steps*, uint, long>)made.Value.Program)(&asked, arena);
            return ((int)length, asked.Cuts != 0);
        }
    }

    /// <summary>What <see cref="MigrationProgram.Runs"/> asks.</summary>
    static (bool? Fits, string Told, Seq<Block> Begun) Carry(ReadOnlySpan<byte> program, ReadOnlySpan<byte> old, Span<byte> arena, Seq<Block> blocks, Func<Digest, LayoutDescriptor> layouts) {
        if (made.Value.Migrate == 0) throw Older("front.puck");
        var (places, texts, said) = (Places(blocks), new ByteWriter(), new byte[256]);
        for (var i = 0; i < places.Length; i++) {
            var layout = layouts(blocks[i].Layout).Encode();
            (places[i].Layout, places[i].LayoutBytes) = (texts.Length, layout.Length);
            texts.Bytes(layout);
        }
        fixed (byte* text = program, before = old, after = arena, descriptors = texts.ToArray(), told = said)
        fixed (Place* all = places) {
            var asked = new Steps { Text = new(text, program.Length), Places = new(all, places.Length), Layouts = new(descriptors, texts.Length), Before = new(before, old.Length), After = new(after, arena.Length), Told = new(told, said.Length) };
            var done = ((delegate* unmanaged<Steps*, nint, long>)made.Value.Migrate)(&asked, made.Value.System);
            return (done < 0 ? null : done == 1, Encoding.UTF8.GetString(said, 0, asked.ToldBytes), blocks.Where((_, i) => places[i].Begun != 0).ToArray());
        }
    }
}
