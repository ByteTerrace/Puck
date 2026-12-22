using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The lexer, parser, formatter and the other parts of the compiler that are written in Puck (<c>src/compiler</c>). They run as machine code in this process,
/// made at the first use from the seed: the PIR of those modules as the compiler before this one made it, kept in
/// <c>src/compiler/seed/front.pir</c> and renewed by <c>puckc seed</c>.
/// </summary>
public static unsafe partial class Front {
    /// <summary>The functions of <c>src/compiler/front.puck</c> that this class calls.</summary>
    static readonly string[] Called = ["read", "keyword", "numbers", "tally", "cycles", "layout", "decode", "listed", "held", "measure", "layout_check", "make_program", "stamp_program", "close_program", "pieces"];
    /// <summary>The codes of <c>Words.DiagCode</c>, by their number.</summary>
    static readonly string[] Codes = ["L001", "L002", "L003", "L004", "L005", "L006", "L007", "L008", "L009", "L010", "L011", "S001", "S002", "S003", "S004", "S005", "S006", "S007", "S008", "S010"];
    /// <summary>What <c>Front.read</c> holds of each list of mistakes and of misspelt keywords.</summary>
    const int MostTold = 200, MostMeant = 64;
    /// <summary>The most elements that <c>Front.read</c> takes for a buffer.</summary>
    const int MostRoom = 3_000_000;
    /// <summary>The bytes of the table that goes in.</summary>
    const int Table = 352;
    /// <summary>The room for what the mistakes of one source say: bytes of words, edits, and the bytes of a <c>Said.Message</c> and a <c>Said.Edit</c>.</summary>
    const int SaidRoom = 1 << 18, EditRoom = 2048, SaidMessage = 40, SaidEdit = 20;
    /// <summary>The bytes of one element of each buffer whose length is the room, by its place in the table from byte 16 on; 0 for the three that have a fixed length.</summary>
    static readonly int[] Strides = [28, 1, 0, 20, 4, 0, 4, 8, 4, 8, 1, 48, 4, 48, 48, 48, 4, 48, 0, 0, 8];
    /// <summary>How many of them only the formatter writes, and the first of those.</summary>
    const int FirstFormats = 10, Formats = 8;
    /// <summary>The bytes of a <c>Words.Diag</c>.</summary>
    const int Diag = 20;

    /// <summary>The seed that this compiler was built with.</summary>
    public static string Seed { get; } = Seeded();

    sealed record Made(Mapped Code, nint Read, string[] Keywords, uint[] Roles, nint Numbers, nint Tally, nint Cycles, nint Layout, nint Decode, nint Listed, nint Held, nint Measure, nint LayoutCheck, nint Make, nint Stamp, nint Close, nint Pieces);

    /// <summary>Whether this code is being run to make the code of the seed, on the thread that asked for it or on one that it started.</summary>
    static readonly AsyncLocal<bool> within = new();

    static readonly Lazy<Made> made = new(() => {
        if (!(Avx2.IsSupported && Bmi2.X64.IsSupported && Fma.IsSupported && Lzcnt.X64.IsSupported)) {
            throw new PlatformNotSupportedException("puckc reads sources with code that needs a 64-bit x86 processor with AVX2, BMI2, FMA and LZCNT (spec/abi.md §1)");
        }
        Mapped code;
        int[] at;
        // Making the code of the seed asks for the cycles of calls among the seed's own functions, which is a question for
        // the code that is being made. This thread is answered from what `puckc seed` kept beside the seed until it stands.
        seeding = true;
        within.Value = true;
        try {
            (code, at) = Kept(Place) ?? (Only is null ? Kept(Path.Combine(Shelf.Ahead, Name)) : null) ?? Compiled();
        } finally {
            seeding = false;
            within.Value = false;
        }
        var keyword = (delegate* unmanaged<long, nint, long>)(code.Base + at[1]);
        var (words, roles) = (new List<string> { "" }, new List<uint> { 0 });
        var room = stackalloc byte[20];
        for (var id = 1; keyword(id, (nint)room) is > 0 and var length; id++) {
            words.Add(Encoding.ASCII.GetString(room, (int)length));
            roles.Add(*(uint*)(room + 16));
        }
        // Where the function of that place in `Called` is entered, or 0 for a seed from before it.
        nint Entered(int k) => at[k] < 0 ? 0 : code.Base + at[k];
        return new Made(code, Entered(0), [.. words], [.. roles], Entered(2), Entered(3), Entered(4), Entered(5), Entered(6), Entered(7), Entered(8), Entered(9), Entered(10), Entered(11), Entered(12), Entered(13), Entered(14));
    });

    /// <summary>What begins the file of kept machine code, and changes with its form.</summary>
    static ReadOnlySpan<byte> Mark => "puck front 9\n"u8;

    /// <summary>
    /// Where this compiler keeps the machine code of its front end between processes, in the user's own data beside the copy of puckc that
    /// stands ready: making it from the seed takes over a second, and a command that formats one file should not wait for that. Null for a user without such a place.
    /// </summary>
    static string? Users => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create) is { Length: > 0 } data
        ? Path.Combine(data, "puckc", CompilerIdentity.Running.ToString(), Name) : null;

    const string Name = "front.code";

    /// <summary>The only directory in which this process looks for the code and keeps it, or null for <see cref="Users"/> and then <see cref="Shelf.Ahead"/>. Set it before the first source is read.</summary>
    internal static string? Only { get; set; }

    static string? Place => Only is { } only ? Path.Combine(only, Name) : Users;

    /// <summary>Makes the code, or takes what is kept.</summary>
    internal static void Ready() => _ = made.Value;

    /// <summary>The code, and where each function of <see cref="Called"/> is entered in it.</summary>
    static (Mapped Code, int[] At) Compiled() {
        // A seed from before a function was added has none of it: puckc still reads with such a seed, so that `puckc seed` can make the next one.
        var seed = Pir.Parser.Parse(Seed);
        string[] there = [.. Called.Where(c => seed.Functions.Any(f => f.Name == c))];
        // The routines of the back end are verified at their first use, which asks for cycles too: here, on this thread, and not on
        // one of the threads that make the seed's functions side by side, which would wait for this one for ever.
        _ = Routines.Written.Value;
        var code = Mapped.Of(seed, there);
        int[] entries = [.. Called.Select(c => there.Contains(c) ? (int)(code.Entry(c) - code.Base) : -1)];
        try {
            if (Place is { } place && code.Code is { Imports.Count: 0, Cells.Count: 0 } linked) {
                var file = new MemoryStream();
                using (var to = new BinaryWriter(file, Encoding.UTF8, true)) {
                    to.Write(Mark);
                    to.Write(code.Text.Length);
                    to.Write(linked.Tables.Length);
                    foreach (var entry in entries) to.Write(entry);
                    to.Write(code.Text);
                    to.Write(linked.Tables);
                }
                file.Write(System.Security.Cryptography.SHA256.HashData(file.GetBuffer().AsSpan(0, (int)file.Length)));
                Directory.CreateDirectory(Path.GetDirectoryName(place)!);
                Files.Whole(place, file.ToArray());
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // The next process makes the code again.
        }
        return (code, entries);
    }

    /// <summary>The code that an earlier process of this same compiler kept in the file <paramref name="place"/>, if it is whole.</summary>
    static (Mapped Code, int[] At)? Kept(string? place) {
        try {
            if (!File.Exists(place)) return null;
            var all = File.ReadAllBytes(place);
            var body = all.Length - 32;
            if (body < Mark.Length + 8 + 4 * Called.Length || !all.AsSpan(0, Mark.Length).SequenceEqual(Mark) || !System.Security.Cryptography.SHA256.HashData(all.AsSpan(0, body)).AsSpan().SequenceEqual(all.AsSpan(body))) return null;
            var at = Mark.Length;
            int Next() => BitConverter.ToInt32(all, (at += 4) - 4);
            var (text, tables) = (Next(), Next());
            int[] entries = [.. Called.Select(_ => Next())];
            if (text < 0 || tables < 0 || (long)at + text + tables != body || entries.Any(e => e < -1 || e >= text) || entries[0] < 0 || entries[1] < 0) return null;
            return (Mapped.Settled(all.AsSpan(at, text), all.AsSpan(at + text, tables)), entries);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

    // ---- the instructions

    /// <summary>
    /// Reads the instructions of <paramref name="code"/> from <paramref name="at"/> until <paramref name="end"/> into <paramref name="to"/>, as many as it holds,
    /// by <c>src/compiler/instructions.puck</c>. Returns how many it read: fewer where the next one is none that it knows. Null while there is no such code to ask:
    /// where the code of the seed is being made, and in a compiler whose seed is from before the reader was in it.
    /// </summary>
    internal static int? Decode(ReadOnlySpan<byte> code, int at, int end, Span<Instruction.Step> to) {
        if (!made.IsValueCreated && within.Value) return null;
        if (made.Value.Decode is not (not 0 and var decode)) return null;
        fixed (byte* bytes = code)
        fixed (Instruction.Step* steps = to) {
            var table = stackalloc long[4];
            (table[0], table[3]) = ((long)bytes, (long)steps);
            ((int*)table)[2] = code.Length;
            ((int*)table)[3] = at;
            ((int*)table)[4] = end;
            ((int*)table)[5] = to.Length;
            var read = ((delegate* unmanaged<nint, long>)decode)((nint)table);
            return read < 0 ? throw new InvalidOperationException($"{code.Length:N0} bytes of code with room for {to.Length:N0} instructions are more than the reader of instructions takes") : (int)read;
        }
    }

    /// <summary>What <c>Listing.write</c> in <c>src/compiler/listing.puck</c> prints of <paramref name="i"/>, the bytes of the number that it holds, and whether it has a name there.</summary>
    internal static (string Text, int Bytes, bool Known) Listed(Instruction i, ReadOnlySpan<byte> code, int origin, string named) {
        if (made.Value.Listed == 0) throw Older("listing.puck");
        // The longest text beside a name is a mnemonic with four operands, one of them memory.
        const int Words = 256;
        var name = Encoding.UTF8.GetBytes(named);
        var text = new byte[name.Length + Words];
        var step = i.Laid();
        fixed (byte* bytes = code, to = text, called = name) {
            var table = stackalloc long[7];
            (table[0], table[2], table[3], table[5]) = ((long)bytes, (long)&step, (long)called, (long)to);
            (((int*)table)[2], ((int*)table)[3], ((int*)table)[8], ((int*)table)[9]) = (code.Length, origin, name.Length, text.Length);
            var length = ((delegate* unmanaged<nint, long>)made.Value.Listed)((nint)table);
            if (length < 0) throw new InvalidOperationException($"the instruction at {i.At} could not be printed (the front end answered {length})");
            return (Encoding.UTF8.GetString(text, 0, (int)length), ((int*)table)[12], ((int*)table)[13] != 0);
        }
    }

    /// <summary>What <c>Held.count</c> in <c>src/compiler/held.puck</c> finds in the functions of a module.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Found {
        /// <summary>The counts of <c>Held.Found</c>, in its order.</summary>
        public uint Zeroed, Tested, Sets, Scaled, Extended, Low, Tables, VectorTables, Addresses, Unread, Whole;
        /// <summary>The held numbers: for each shape those that 1, 4 and 8 bytes hold.</summary>
        public fixed uint Held[15];
    }

    /// <summary>The cases of <c>Held.Case</c>.</summary>
    internal const int Cases = 11;

    /// <summary>
    /// Adds the numbers that <paramref name="functions"/> of <paramref name="code"/> hold to <paramref name="found"/>, by <c>src/compiler/held.puck</c>. Returns for each function
    /// how often it has each <c>Held.Case</c>, one function after the other, and for each mnemonic and shape how many numbers those instructions hold.
    /// </summary>
    internal static (uint[] Longer, List<(string Mnemonic, int Shape, int Count)> Holders) Holding(byte[] code, IReadOnlyList<PlacedFunction> functions, ref Found found) {
        if (made.Value.Held == 0) throw Older("held.puck");
        // More rows than there are mnemonics that hold a number, for each of the five shapes.
        const int Rows = 512;
        var spans = new uint[2 * functions.Count];
        for (var k = 0; k < functions.Count; k++) (spans[2 * k], spans[2 * k + 1]) = ((uint)functions[k].Offset, (uint)(functions[k].Offset + functions[k].Size));
        var (longer, rows) = (new uint[Cases * functions.Count], new ulong[2 * Rows]);
        fixed (byte* bytes = code)
        fixed (uint* spanned = spans, cases = longer)
        fixed (ulong* holders = rows)
        fixed (Found* counts = &found) {
            var table = stackalloc long[11];
            (table[0], table[3], table[4], table[5], table[6]) = ((long)bytes, (long)spanned, (long)counts, (long)cases, (long)holders);
            (((int*)table)[2], ((int*)table)[3], ((int*)table)[4], ((int*)table)[5]) = (code.Length, OperatingSystem.IsWindows() ? 1 : 2, functions.Count, Rows);
            for (var k = 0; k < pages.Value.Length; k++) table[7 + k] = pages.Value[k];
            var used = ((delegate* unmanaged<nint, long>)made.Value.Held)((nint)table);
            if (used < 0) throw new InvalidOperationException($"the numbers that the code holds could not be counted (the front end answered {used})");
            var all = new List<(string, int, int)>();
            for (var k = 0; k < used; k++) {
                all.Add((Encoding.ASCII.GetString((byte*)(holders + 2 * k), 8).TrimEnd('\0'), (int)(byte)rows[2 * k + 1], (int)(rows[2 * k + 1] >> 32)));
            }
            return (longer, all);
        }
    }

    /// <summary>Says that the seed lacks <paramref name="module"/>.</summary>
    internal static InvalidOperationException Older(string module) => new($"this puckc was built with a seed from before src/compiler/{module}: run `puckc seed` and build again");

    static string Seeded() => Resource("front.pir");

    static string Resource(string name) {
        using var from = typeof(Front).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"puckc was built without src/compiler/seed/{name}");
        using var reader = new StreamReader(from, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ---- the cycles of calls

    /// <summary>The most names and calls that <c>Cycles.number</c> takes.</summary>
    const int MostNames = 65536, MostCalls = 131072;

    /// <summary>Whether this thread is making the code of the seed, and is answered from <see cref="Answers"/>.</summary>
    [ThreadStatic] static bool seeding;
    /// <summary>What hears each answer that this thread is given, while <c>puckc seed</c> gathers the answers to keep.</summary>
    [ThreadStatic] static Action<IReadOnlyList<string>, int[], int[]>? heard;

    /// <summary>
    /// Has the search in Puck answer whoever asks for the cycles of calls (<see cref="Recursion.Search"/>), and the writer and the rules in Puck write and measure
    /// layouts (<see cref="LayoutDescriptor.Writer"/>, <see cref="LayoutDescriptor.Checker"/>, <see cref="Measure.Rules"/>). The compiler does this when it is loaded.
    /// </summary>
    public static void Serve() {
        Recursion.Search = Cycles;
        LayoutDescriptor.Writer = Layout;
        LayoutDescriptor.Checker = LayoutImage;
        Measure.Rules = table => {
            if (made.Value.Measure == 0) {
                throw new InvalidOperationException("this puckc was built with a seed from before src/std/measures.puck was in it: build it from a tree whose src/compiler/seed is whole");
            }
            fixed (uint* t = table) return ((delegate* unmanaged<nint, long>)made.Value.Measure)((nint)t) == 0;
        };
    }

    /// <summary>
    /// What the search answered while the code of the seed was made, as <c>puckc seed</c> wrote it beside the seed: each name that lies on a cycle of calls, with the
    /// cycle and with the cycle that is left without the calls of counted names. The seed's own code cannot be asked before it stands, so making it is answered from here,
    /// by what the compiler before this one found.
    /// </summary>
    public static string Answers { get; } = Resource("front.cycles");

    static readonly Lazy<Dictionary<string, (int Cycle, int Proved)>> kept = new(() => {
        var all = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        foreach (var line in Answers.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            var parts = line.Split('\t');
            all[parts[0]] = (int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));
        }
        return all;
    });

    /// <summary>The cycles of calls among <paramref name="names"/>, as <see cref="Recursion.Search"/> asks for them, by <c>src/compiler/cycles.puck</c>.</summary>
    public static (int[] Cycle, int[] Proved) Cycles(IReadOnlyList<string> names, IReadOnlyList<(int From, int To)> calls, IReadOnlyList<bool> counted) {
        var (cycle, proved) = (new int[names.Count], new int[names.Count]);
        if (seeding) {
            // The kept numbers name cycles; here they count from 1 in the order in which the names bring them up.
            var (first, second) = (new Dictionary<int, int>(), new Dictionary<int, int>());
            for (var i = 0; i < names.Count; i++) {
                if (!kept.Value.TryGetValue(names[i], out var of)) continue;
                if (of.Cycle != 0) cycle[i] = first.TryGetValue(of.Cycle, out var a) ? a : first[of.Cycle] = first.Count + 1;
                if (of.Proved != 0) proved[i] = second.TryGetValue(of.Proved, out var b) ? b : second[of.Proved] = second.Count + 1;
            }
            return (cycle, proved);
        }
        cycle = Numbered(names, calls);
        // Again among the names on cycles, without the calls of those that count their open calls.
        var on = Enumerable.Range(0, names.Count).Where(i => cycle[i] != 0).ToArray();
        if (on.Length > 0) {
            var place = new int[names.Count];
            Array.Fill(place, -1);
            for (var k = 0; k < on.Length; k++) place[on[k]] = k;
            var left = Numbered([.. on.Select(i => names[i])], [.. calls.Where(c => place[c.From] >= 0 && place[c.To] >= 0 && !counted[c.To]).Select(c => (place[c.From], place[c.To]))]);
            for (var k = 0; k < on.Length; k++) proved[on[k]] = left[k];
        }
        heard?.Invoke(names, cycle, proved);
        return (cycle, proved);
    }

    /// <summary>The functions of the system that give and take memory, in the order in which <c>Pages.windows</c> and <c>Pages.linux</c> of <c>src/std/pages.puck</c> take them.</summary>
    static readonly Lazy<nint[]> pages = new(() => {
        var (library, names) = OperatingSystem.IsWindows() ? ("kernel32.dll", new[] { "VirtualAlloc", "VirtualFree" }) : ("libc.so.6", ["mmap", "mprotect", "madvise", "munmap"]);
        var from = NativeLibrary.Load(library);
        return [.. names.Select(n => NativeLibrary.GetExport(from, n))];
    });

    /// <summary>The number of each name's cycle, from 1, or 0, by one call of <c>Front.cycles</c>, which asks the system itself for the memory that it works in.</summary>
    static int[] Numbered(IReadOnlyList<string> names, IReadOnlyList<(int From, int To)> calls) {
        var numbers = new int[names.Count];
        if (names.Count == 0) return numbers;
        if (made.Value.Cycles == 0) {
            throw new InvalidOperationException("this puckc was built with a seed from before the search for cycles of calls was in it: build it from a tree whose src/compiler/seed is whole");
        }
        if (names.Count > MostNames || calls.Count > MostCalls) {
            throw new InvalidOperationException($"{names.Count:N0} functions with {calls.Count:N0} calls between them are more than the search for cycles of calls takes ({MostNames:N0} and {MostCalls:N0}, src/compiler/cycles.puck)");
        }
        // One block: the table, the text of all names, where each name lies in it, the calls by those places, and the numbers.
        var starts = new int[names.Count + 1];
        for (var i = 0; i < names.Count; i++) starts[i + 1] = starts[i] + Encoding.UTF8.GetByteCount(names[i]);
        long text = 128, named = text + (starts[^1] + 8 & ~7), called = named + 8L * names.Count, numbered = called + 16L * calls.Count, total = numbered + 4L * names.Count;
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)total);
        try {
            for (var i = 0; i < names.Count; i++) {
                Encoding.UTF8.GetBytes(names[i], new Span<byte>(memory + text + starts[i], starts[i + 1] - starts[i]));
                (*(uint*)(memory + named + 8 * i), *(uint*)(memory + named + 8 * i + 4)) = ((uint)starts[i], (uint)starts[i + 1]);
            }
            for (var k = 0; k < calls.Count; k++) {
                var call = (uint*)(memory + called + 16 * k);
                (call[0], call[1], call[2], call[3]) = ((uint)starts[calls[k].From], (uint)starts[calls[k].From + 1], (uint)starts[calls[k].To], (uint)starts[calls[k].To + 1]);
            }
            (*(uint*)memory, *(uint*)(memory + 4), *(uint*)(memory + 8), *(uint*)(memory + 12)) = ((uint)starts[^1], (uint)names.Count, (uint)calls.Count, OperatingSystem.IsWindows() ? 1u : 2u);
            (*(nint*)(memory + 16), *(nint*)(memory + 24), *(nint*)(memory + 32)) = ((nint)(memory + text), (nint)(memory + named), (nint)(memory + called));
            *(nint*)(memory + 40) = (nint)(memory + numbered);
            pages.Value.CopyTo(new Span<nint>(memory + 48, pages.Value.Length));
            var answer = ((delegate* unmanaged<nint, long>)made.Value.Cycles)((nint)memory);
            if (answer < 0) {
                throw new InvalidOperationException($"the search for cycles of calls refused {names.Count:N0} names and {calls.Count:N0} calls (it answered {answer}): a name stands twice among them, or the system gave no memory");
            }
            for (var i = 0; i < names.Count; i++) numbers[i] = (int)*(uint*)(memory + numbered + 4 * i);
            return numbers;
        } finally {
            NativeMemory.Free(memory);
        }
    }

    // ---- layouts

    /// <summary>The bytes of a <c>LayoutWriter.Known</c> and of a <c>LayoutWriter.Level</c>, those of the table that goes in, and those before the first record of a descriptor.</summary>
    const int LayoutKnown = 44, LayoutLevel = 12, LayoutTable = 104, LayoutHead = 32;

    /// <summary>What each <c>LayoutWriter.Fault</c> says. Its number is that of the code.</summary>
    static readonly Dictionary<long, string> LayoutFaults = new() {
        [1] = "It ends within a record",
        [2] = "It does not begin as a `PUCKLAY` of version 2 does",
        [3] = "A type names one that does not stand before it, or a vector one that is no number",
        [4] = "Its rule does not allow the type, or the type has a range that it cannot have",
        [5] = "A count, a size, a start value or a fact does not fit the type",
        [6] = "A key stands twice, with the earlier and the retired ones, or a bare key is none of the earlier ones",
        [11] = "A key is not 1 to 64 ASCII letters, digits or underscores",
        [12] = "A default run lies outside the block",
        [15] = "The number of a variant is out of range, out of order or stands twice",
        [99] = "It is not in canonical form",
    };

    /// <summary>
    /// Asks <paramref name="which"/> of <c>Front.layout</c> and <c>Front.layout_check</c> about <paramref name="given"/>, with work for <paramref name="types"/>
    /// types and <paramref name="room"/> bytes for the descriptor, and gives what they left in memory to <paramref name="then"/>.
    /// </summary>
    static T Laid<T>(nint which, ReadOnlySpan<byte> given, int types, uint rule, ReadOnlySpan<byte> image, int imageSize, int room, Func<long, nint, nint, T> then) {
        if (which == 0) throw Older("layout_writer.puck");
        // A map is full at three quarters. A key takes 3 bytes or more.
        static int Slots(long count) => (int)System.Numerics.BitOperations.RoundUpToPowerOf2((ulong)(count * 4 / 3) + 1);
        var (slots, keys) = (Slots(types), Slots(given.Length / 3));
        long drafted = LayoutTable, imaged = drafted + given.Length + 7 & ~7, written = imaged + imageSize + 7 & ~7, known = written + room + 7 & ~7;
        long indexed = known + (long)LayoutKnown * types, levels = indexed + 4L * types, slotted = levels + (long)LayoutLevel * types + 7 & ~7, keyed = slotted + 8L * slots, used = keyed + 8L * keys;
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)(used + given.Length));
        try {
            given.CopyTo(new Span<byte>(memory + drafted, given.Length));
            image.CopyTo(new Span<byte>(memory + imaged, imageSize));
            var numbers = (uint*)memory;
            (numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5], numbers[22]) = ((uint)given.Length, (uint)types, (uint)imageSize, (uint)room, (uint)slots, rule, (uint)keys);
            var places = (nint*)(memory + 24);
            (places[0], places[1], places[2], places[3]) = ((nint)(memory + drafted), (nint)(memory + imaged), (nint)(memory + written), (nint)(memory + known));
            (places[4], places[5], places[6], places[7]) = ((nint)(memory + indexed), (nint)(memory + levels), (nint)(memory + slotted), (nint)(memory + keyed));
            places[9] = (nint)(memory + used);
            var answer = ((delegate* unmanaged<nint, long>)which)((nint)memory);
            if (LayoutFaults.TryGetValue(-answer, out var what)) throw new Refusal($"LAY{-answer:00}", $"Layout descriptor refused at type record {numbers[23]}. {what}. Build the layout again.");
            if (answer < 0) throw new InvalidOperationException($"the layout writer has no room for {types:N0} types in {given.Length:N0} bytes (it answered {answer})");
            return then(answer, (nint)(memory + written), (nint)(memory + imaged));
        } finally {
            NativeMemory.Free(memory);
        }
    }

    /// <summary>The descriptor of <paramref name="root"/> with the default image <paramref name="image"/>, or with zeros for an empty one, by <c>src/compiler/layout_writer.puck</c>.</summary>
    static byte[] Layout(LayoutRule rule, StructType root, byte[] image) {
        var (draft, types) = LayoutDraft.Of(root);
        // Most default images are short in runs. The writer says how much a longer one takes.
        for (var room = draft.Length + 1024; ;) {
            var (bytes, size) = Laid(made.Value.Layout, draft, types, (uint)rule, image, image.Length, room, (size, at, _) => (size <= room ? new ReadOnlySpan<byte>((void*)at, (int)size).ToArray() : null, (int)size));
            if (bytes is not null) return bytes;
            room = size;
        }
    }

    /// <summary>Checks the descriptor <paramref name="text"/> and returns its default image.</summary>
    static byte[] LayoutImage(byte[] text) {
        uint Said(int at) => text.Length < LayoutHead ? 0 : BitConverter.ToUInt32(text, at);
        // A record takes 4 bytes or more. What the head says is only how much room to give: the check finds out whether it is so.
        var (types, size) = ((int)Math.Min(Said(20), (uint)text.Length / 4), (int)Math.Min(Said(12), int.MaxValue));
        return Laid(made.Value.LayoutCheck, text, types, 0, [], size, text.Length, (_, _, image) => new ReadOnlySpan<byte>((void*)image, size).ToArray());
    }

    /// <summary>
    /// The answers that making the code of <paramref name="seed"/> asks of the search, for both conventions by which a caller enters it, as the text that
    /// <c>src/compiler/seed/front.cycles</c> holds: a line for each name on a cycle, with the number of its cycle and of the one that is left without the calls of
    /// counted names, a tab between them, in the order of the names. A name gets the same line whichever question brings it up; if two questions disagree
    /// about one, the answers cannot be kept by name, and this says so.
    /// </summary>
    public static string Asked(string seed) {
        var module = Pir.Parser.Parse(seed);
        string[] there = [.. Called.Where(c => module.Functions.Any(f => f.Name == c))];
        // A cycle is known by the least of its names.
        var (cycles, without) = (new SortedDictionary<string, string>(StringComparer.Ordinal), new SortedDictionary<string, string>(StringComparer.Ordinal));
        void Keep(SortedDictionary<string, string> into, IReadOnlyList<string> names, int[] numbers) {
            var least = Enumerable.Range(0, names.Count).Where(i => numbers[i] != 0).GroupBy(i => numbers[i]).ToDictionary(g => g.Key, g => g.Select(i => names[i]).Min(StringComparer.Ordinal)!);
            for (var i = 0; i < names.Count; i++) {
                // No cycle is an answer too: a name that one question finds on a cycle and another does not cannot be kept by name either.
                var of = numbers[i] == 0 ? "" : least[numbers[i]];
                if (into.TryGetValue(names[i], out var before) && before != of) {
                    static string Said(string cycle) => cycle.Length == 0 ? "on no cycle" : $"on the cycle of `{cycle}`";
                    throw new InvalidOperationException($"`{names[i]}` lies {Said(before)} for one question and {Said(of)} for another: the answers for the seed cannot be kept by name");
                }
                into[names[i]] = of;
            }
        }
        heard = (names, cycle, proved) => {
            Keep(cycles, names, cycle);
            Keep(without, names, proved);
        };
        try {
            foreach (var convention in new[] { Convention.Win64, Convention.SysV }) {
                var entered = module with { Functions = module.Functions.Select(f => there.Contains(f.Name) ? f with { Inbound = convention } : f).ToArray() };
                Linker.Compile(entered, there.Select(c => Thunks.Inbound(c).Name), true);
            }
        } finally {
            heard = null;
        }
        // A routine that called itself would be asked about at the start without an answer here.
        if (!Recursion.Of(Routines.Written.Value).IsEmpty) {
            throw new InvalidOperationException("a routine of the back end lies on a cycle of calls, and the answers that are kept for the start hold only the seed's own functions");
        }
        var leasts = cycles.Values.Concat(without.Values).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select((name, k) => (name, k)).ToDictionary(x => x.name, x => x.k + 1, StringComparer.Ordinal);
        var text = new StringBuilder();
        foreach (var name in cycles.Keys.Where(n => cycles[n].Length > 0 || without[n].Length > 0)) {
            text.Append(name).Append('\t').Append(cycles[name].Length > 0 ? leasts[cycles[name]] : 0).Append('\t').Append(without[name].Length > 0 ? leasts[without[name]] : 0).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>The seed that this compiler makes of the sources under <paramref name="home"/>: the modules of <c>src/compiler</c> with what they use of <c>src/std</c>, linked, as PIR text.</summary>
    public static string Grown(string home) {
        var made = new Session().Compile([.. Files.Find([Path.Combine(home, "src", "std"), Path.Combine(home, "src", "compiler")]).Select(f => Files.Read(home, f))], false);
        if (!made.Succeeded) {
            throw new InvalidOperationException($"src/compiler does not compile:\n{string.Join("\n", made.Diagnostics.Take(5))}");
        }
        var first = made.Modules["Front"].Pir!;
        // All that front.puck exports, and not what this compiler calls of it: so a compiler from before a function was added there makes a seed that has it.
        string[] entries = [.. made.Modules["Front"].Symbol!.Syntax.All(SyntaxKind.Function).Where(f => f.Exported && f.Declared is not null).Select(f => f.TextOf(f.Declared!.Value))];
        var whole = Inliner.Run(Linker.Merge([first, .. made.Modules.Values.Where(m => m.Name != "Front" && m.Pir is not null).OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => m.Pir!)]), entries);
        return Printer.Print(whole);
    }

    /// <summary>The keywords of <c>src/compiler/grammar.puck</c> that have one of the roles in <paramref name="role"/> (the bits of its <c>Role</c>), in the table's order.</summary>
    public static string[] Keywords(uint role) => [.. made.Value.Keywords.Where((_, id) => (made.Value.Roles[id] & role) != 0)];

    /// <summary>Several uses together: how often those run that were counted, how many uses they are, and of how many nobody counted the runs.</summary>
    public readonly record struct Sum(ulong Runs, int Count, int Unknown);

    /// <summary>One thing that is used, and the ways to use it, from the one that runs most on: the spellings of a number, or the places of a name.</summary>
    /// <param name="Worth">The number that it is, or that the caller gave it.</param>
    /// <param name="Shape">The shape of that number as <c>Uses.shape</c> gives it: 0 for 0, 1 for 1, 2 for another single bit, 3 for every bit below one, 4 for none of these.</param>
    public sealed record Thing(ulong Worth, Sum All, IReadOnlyList<(string Text, Sum All)> Ways, int Shape = 4);

    /// <summary>The things of a list of uses, from the one that runs most on. Of the numbers in sources it also says how many have a fraction and how many whole ones 64 bits do not hold; neither is among the rows.</summary>
    /// <param name="Shapes">How many of the uses are of 0, of 1, of another single bit, of every bit below one, and of none of these, in that order.</param>
    public sealed record Ranked(IReadOnlyList<Thing> Rows, int Uses, int Fractions, int Wide, IReadOnlyList<int> Shapes);

    /// <summary>The bytes of a <c>Uses.Use</c>, and the runs that nobody counted.</summary>
    const int OneUse = 40;
    const ulong Uncounted = ulong.MaxValue;

    /// <summary>
    /// Ranks the numbers that <paramref name="sources"/> write by what they are worth, so that <c>64</c>, <c>0x40</c> and <c>1 &lt;&lt; 6</c> are one number written
    /// three ways. The gathering and the ranking are <c>src/compiler/uses.puck</c>; this gives it memory and reads the rows. Sources with a mistake are left out and counted.
    /// </summary>
    /// <param name="often">How often what stands at a place of a source runs, or null where nobody counted.</param>
    public static Ranked Count(IReadOnlyList<Source> sources, Func<Source, int, ulong?> often, out int unread) {
        if (made.Value.Numbers == 0 || made.Value.Tally == 0) {
            throw Older("uses.puck");
        }
        long bytes = sources.Sum(s => (long)Encoding.UTF8.GetByteCount(s.Text));
        var (listRoom, poolRoom) = ((uint)Math.Min(bytes / 2 + 1024, 50_000_000), (uint)Math.Min(bytes * 2 + 1024, uint.MaxValue));
        var list = (byte*)NativeMemory.AllocZeroed(listRoom, OneUse);
        var pool = (byte*)NativeMemory.AllocZeroed(poolRoom);
        uint used = 0, filled = 0, fractions = 0, wide = 0;
        var skipped = 0;
        try {
            foreach (var source in sources) {
                var (told, before) = (new Diagnostics(), used);
                Read(source, told, false, then: table => {
                    var t = (byte*)table;
                    if (*(uint*)(t + 200) + *(uint*)(t + 204) != 0) return;
                    *(nint*)(t + 256) = (nint)list;
                    *(nint*)(t + 264) = (nint)pool;
                    (*(uint*)(t + 272), *(uint*)(t + 276), *(uint*)(t + 280), *(uint*)(t + 284), *(uint*)(t + 288), *(uint*)(t + 292)) = (listRoom, poolRoom, used, filled, fractions, wide);
                    var answer = ((delegate* unmanaged<nint, long>)made.Value.Numbers)(table);
                    if (answer < 0) throw new InvalidOperationException($"the list of numbers is full at `{source.Path}` (the front end answered {answer})");
                    (used, filled, fractions, wide) = (*(uint*)(t + 280), *(uint*)(t + 284), *(uint*)(t + 288), *(uint*)(t + 292));
                });
                if (told.Any) skipped++;
                // Puck counts the bytes of UTF-8 and the places here are characters. The numbers of a sum stand behind it, so the places do not only rise.
                var text = Encoding.UTF8.GetBytes(source.Text);
                var plain = text.Length == source.Text.Length;
                for (var k = before; k < used; k++) {
                    var at = (int)*(uint*)(list + OneUse * k + 32);
                    *(ulong*)(list + OneUse * k + 16) = often(source, plain ? at : Encoding.UTF8.GetCharCount(text, 0, at)) ?? Uncounted;
                }
            }
            unread = skipped;
            return Tallied(list, used, pool, fractions, wide);
        } finally {
            NativeMemory.Free(list);
            NativeMemory.Free(pool);
        }
    }

    /// <summary>Ranks uses of things that have numbers, each with the text of its way, how often it runs or null, and how many uses it stands for.</summary>
    public static Ranked Tally(IReadOnlyList<(ulong Thing, string Way, ulong? Runs, int Count)> uses) {
        var texts = new Dictionary<string, (int Number, int At, int Length)>(StringComparer.Ordinal);
        var all = new ByteWriter();
        var length = 0;
        foreach (var way in uses.Select(u => u.Way)) {
            if (texts.ContainsKey(way)) continue;
            var text = Encoding.UTF8.GetBytes(way);
            texts.Add(way, (texts.Count, length, text.Length));
            all.Bytes(text);
            length += text.Length;
        }
        var list = (byte*)NativeMemory.AllocZeroed((nuint)Math.Max(uses.Count, 1), OneUse);
        try {
            for (var i = 0; i < uses.Count; i++) {
                var one = list + OneUse * i;
                var u = uses[i];
                var (number, at, size) = texts[u.Way];
                (*(ulong*)one, *(ulong*)(one + 8), *(ulong*)(one + 16)) = (u.Thing, (ulong)number, u.Runs ?? Uncounted);
                (*(uint*)(one + 24), *(uint*)(one + 28), *(uint*)(one + 36)) = ((uint)at, (uint)size, (uint)u.Count);
            }
            fixed (byte* pool = all.ToArray().Append((byte)0).ToArray()) return Tallied(list, (uint)uses.Count, pool, 0, 0);
        } finally {
            NativeMemory.Free(list);
        }
    }

    /// <summary>Ranks a list of <c>Uses.Use</c> and reads the rows.</summary>
    static Ranked Tallied(byte* list, uint used, byte* pool, uint fractions, uint wide) {
        const int Row = 40, Way = 24;
        if (made.Value.Tally == 0) {
            throw Older("uses.puck");
        }
        // One block: the table, then the four buffers to sort in, the rows and the ways, each as long as the list.
        long n = used;
        var scratch = (byte*)NativeMemory.AllocZeroed((nuint)(128 + n * (8 + 4 + 8 + 4 + Row + Way) + 64));
        try {
            byte* keys = scratch + 128, room = keys + n * 8, rows = room + n * 8, ways = rows + n * Row, ids = ways + n * Way, roomIds = ids + n * 4;
            *(nint*)scratch = (nint)list;
            (*(nint*)(scratch + 8), *(nint*)(scratch + 16), *(nint*)(scratch + 24), *(nint*)(scratch + 32), *(nint*)(scratch + 40), *(nint*)(scratch + 48)) = ((nint)keys, (nint)ids, (nint)room, (nint)roomIds, (nint)rows, (nint)ways);
            (*(uint*)(scratch + 56), *(uint*)(scratch + 60), *(uint*)(scratch + 64)) = (used, used, used);
            if (((delegate* unmanaged<nint, long>)made.Value.Tally)((nint)scratch) is < 0 and var refused) throw new InvalidOperationException($"the uses could not be ranked (the front end answered {refused})");
            static Sum Read(byte* at) => new(*(ulong*)at, (int)*(uint*)(at + 8), (int)*(uint*)(at + 12));
            var found = new List<Thing>();
            for (var k = 0; k < *(uint*)(scratch + 68); k++) {
                var row = rows + Row * *(uint*)(ids + 4 * k);
                var (first, count) = (*(uint*)(row + 24), *(uint*)(row + 28));
                var by = new List<(string Text, Sum All)>();
                for (var w = first; w < first + count; w++) {
                    var way = ways + Way * w;
                    by.Add((Encoding.UTF8.GetString(pool + *(uint*)(way + 16), (int)*(uint*)(way + 20)), Read(way)));
                }
                found.Add(new(*(ulong*)row, Read(row + 8), [.. by.OrderByDescending(s => s.All.Runs).ThenByDescending(s => s.All.Count).ThenBy(s => s.Text, StringComparer.Ordinal)], row[32]));
            }
            var shapes = Enumerable.Range(0, 5).Select(k => (int)*(uint*)(scratch + 76 + 4 * k)).ToArray();
            return new(found, shapes.Sum(), (int)fractions, (int)wide, shapes);
        } finally {
            NativeMemory.Free(scratch);
        }
    }

    /// <summary>What an operation can be in a piece: <c>Pieces.Role</c>.</summary>
    public enum Role : byte { Apart, Constant, Plain, Commutes }

    /// <summary>Intermediate code as a flat list: the <c>Pieces.Node</c> and the operands that <c>src/compiler/pieces.puck</c> reads.</summary>
    public sealed class Flat {
        /// <summary>From here on an operand is a value that no operation of the list makes.</summary>
        public const uint Outside = 1u << 31;
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 40)]
        internal struct Node {
            public ulong Kind, Runs;
            public uint First, Count, Region, Place, Uses;
            public Role Role;
        }
        internal readonly List<Node> Nodes = [];
        internal readonly List<uint> Operands = [];
        readonly Dictionary<string, ulong> kinds = new(StringComparer.Ordinal);
        public int Count => Nodes.Count;
        /// <summary>The operations that can stand in a piece.</summary>
        public int Operations => Nodes.Count(n => n.Role > Role.Constant);
        /// <summary>The values so far that no operation makes, and the stretches of code.</summary>
        public int Outsiders { get; set; }
        public int Regions { get; private set; }

        /// <summary>Adds one operation. <paramref name="what"/> says all that it does but its operands.</summary>
        public void Add(string what, ulong runs, IReadOnlyList<uint> operands, int region, int place, Role role) {
            if (!kinds.TryGetValue(what, out var kind)) kinds.Add(what, kind = BitConverter.ToUInt64(Digest.Of(Encoding.UTF8.GetBytes(what)).Bytes[..8]));
            Nodes.Add(new() { Kind = kind, Runs = runs, First = (uint)Operands.Count, Count = (uint)operands.Count, Region = (uint)region, Place = (uint)place, Role = role });
            Operands.AddRange(operands);
            Regions = Math.Max(Regions, region + 1);
        }

        /// <summary>Counts for each operation from <paramref name="first"/> on how many operands are results of it.</summary>
        public void Used(int first) {
            var nodes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Nodes);
            for (var k = first < nodes.Length ? (int)nodes[first].First : Operands.Count; k < Operands.Count; k++) {
                if (Operands[k] < Outside) nodes[(int)(Operands[k] / 4)].Uses++;
            }
        }
    }

    /// <summary>Lists the pieces of <paramref name="code"/> and ranks them by their runs, with the operations of the place that runs most of each.</summary>
    /// <param name="places">The names of the functions, by the number that an operation has.</param>
    /// <param name="repeated">Which of them stand in the list for a second time: they run, and are no other place.</param>
    /// <param name="cut">The operations around which pieces were left out, for they had too many operands.</param>
    public static (IReadOnlyList<(Thing Row, int[] Members)> Rows, int Uses) Pieces(Flat code, IReadOnlyList<string> places, IReadOnlyList<bool> repeated, out int cut) {
        if (made.Value.Pieces == 0) throw Older("pieces.puck");
        const uint Room = 4_000_000;
        var list = (byte*)NativeMemory.AllocZeroed(Room, OneUse);
        var members = (uint*)NativeMemory.AllocZeroed(Room * 4, 4);
        try {
            uint used, left;
            fixed (Flat.Node* nodes = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(code.Nodes))
            fixed (uint* operands = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(code.Operands)) {
                var table = stackalloc byte[64];
                (*(nint*)table, *(nint*)(table + 8), *(nint*)(table + 16), *(nint*)(table + 24)) = ((nint)nodes, (nint)operands, (nint)list, (nint)members);
                (*(uint*)(table + 32), *(uint*)(table + 36), *(uint*)(table + 40), *(uint*)(table + 44)) = ((uint)code.Count, (uint)code.Operands.Count, Room, Room * 4);
                var answer = ((delegate* unmanaged<nint, long>)made.Value.Pieces)((nint)table);
                if (answer < 0) throw new InvalidOperationException($"the pieces could not be listed (the front end answered {answer})");
                (used, left) = (*(uint*)(table + 48), *(uint*)(table + 56));
            }
            cut = (int)left;
            // The place of each piece that runs most, by its members, before the text of the way takes their room.
            var most = new Dictionary<ulong, (ulong Runs, uint First, uint Count)>();
            var names = new ByteWriter();
            var at = new List<(uint At, uint Length)>();
            foreach (var place in places) {
                var text = Encoding.UTF8.GetBytes(place);
                at.Add((at.Count == 0 ? 0 : at[^1].At + at[^1].Length, (uint)text.Length));
                names.Bytes(text);
            }
            var first = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var k = 0; k < places.Count; k++) first.TryAdd(places[k], k);
            for (var k = 0u; k < used; k++) {
                var one = list + OneUse * k;
                var (thing, runs, place) = (*(ulong*)one, *(ulong*)(one + 16), (int)*(ulong*)(one + 8));
                if (!most.TryGetValue(thing, out var had) || runs > had.Runs) most[thing] = (runs, *(uint*)(one + 24), *(uint*)(one + 28));
                *(ulong*)(one + 8) = (ulong)first[places[place]];
                (*(uint*)(one + 24), *(uint*)(one + 28)) = at[place];
                if (repeated[place]) *(uint*)(one + 36) = 0;
            }
            fixed (byte* pool = names.ToArray().Append((byte)0).ToArray()) {
                var ranked = Tallied(list, used, pool, 0, 0);
                return ([.. ranked.Rows.Select(r => (r, most[r.Worth] is var m ? new ReadOnlySpan<uint>(members + m.First, (int)m.Count).ToArray().Select(x => (int)x).ToArray() : []))], (int)used);
            }
        } finally {
            NativeMemory.Free(list);
            NativeMemory.Free(members);
        }
    }

    /// <summary>Reads <paramref name="source"/> into tokens and a tree, and tells its mistakes to <paramref name="diagnostics"/>.</summary>
    public static Tree Parse(Source source, Diagnostics diagnostics) => Read(source, diagnostics, false).Tree;

    /// <summary>The tokens of <paramref name="source"/>, for a text that is no whole file. Only the mistakes in single tokens are told.</summary>
    public static Token[] Scan(Source source, Diagnostics diagnostics) => [.. Read(source, diagnostics, false, tokensOnly: true).Tree.Tokens];

    /// <summary>The text of <paramref name="source"/> as it should be written, or <see langword="null"/> where it has a mistake, which <paramref name="diagnostics"/> then holds.</summary>
    public static string? Format(Source source, Diagnostics diagnostics) => Read(source, diagnostics, true).Formatted;

    /// <summary>Where the buffers of one reading stand in the block that begins with its table, and how long the block is.</summary>
    static (long[] Places, long Words, long Messages, long Edits, long Total) Room(int length, int room, bool format, bool tokensOnly) {
        long total = Table + length + 64;
        var places = new long[Strides.Length];
        for (var k = 0; k < Strides.Length; k++) {
            places[k] = total;
            var formats = k >= FirstFormats && k < FirstFormats + Formats;
            var count = k is 2 or 5 ? MostTold * Diag : k == 18 ? MostMeant * 4 : k == 19 ? MostMeant : formats && !format || tokensOnly && k > 2 ? 0 : (long)Strides[k] * room;
            total += count + 64 & ~63L;
        }
        var (words, messages, edits) = (total, total + SaidRoom, total + SaidRoom + 2L * MostTold * SaidMessage);
        return (places, words, messages, edits, edits + (long)EditRoom * SaidEdit + 64);
    }

    /// <summary>Writes the table of one reading, and the source, into the cleared block at <paramref name="memory"/>, which Puck finds at <paramref name="there"/>.</summary>
    static void Fill(byte* memory, nint there, byte[] bytes, int room, bool format, bool tokensOnly) {
        var (places, words, messages, edits, _) = Room(bytes.Length, room, format, tokensOnly);
        *(uint*)memory = (uint)bytes.Length;
        *(uint*)(memory + 4) = (uint)room;
        bytes.CopyTo(new Span<byte>(memory + Table, bytes.Length));
        *(nint*)(memory + 8) = there + Table;
        for (var k = 0; k < Strides.Length; k++) *(nint*)(memory + 16 + 8 * k) = there + (nint)places[k];
        *(uint*)(memory + 208) = tokensOnly ? 2u : format ? 1u : 0u;
        (*(nint*)(memory + 296), *(nint*)(memory + 304), *(nint*)(memory + 312)) = (there + (nint)words, there + (nint)messages, there + (nint)edits);
        (*(uint*)(memory + 320), *(uint*)(memory + 324)) = (SaidRoom, EditRoom);
    }

    /// <summary>The block that `read` in <c>front.puck</c> takes to read and format <paramref name="source"/>, for a run in the interpreter, which has it at the address <paramref name="there"/>.</summary>
    internal static byte[] Block(Source source, int there) {
        var bytes = Encoding.UTF8.GetBytes(source.Text);
        var room = Math.Min(bytes.Length + 4096, MostRoom);
        var block = new byte[Room(bytes.Length, room, true, false).Total];
        fixed (byte* memory = block) Fill(memory, there, bytes, room, true, false);
        return block;
    }

    static (Tree Tree, string? Formatted) Read(Source source, Diagnostics diagnostics, bool format, bool tokensOnly = false, Action<nint>? then = null) {
        var text = source.Text;
        var bytes = Encoding.UTF8.GetBytes(text);
        // Offsets in Puck count bytes of UTF-8, and a Span counts characters of the text.
        int[]? chars = null;
        if (bytes.Length != text.Length) {
            chars = new int[bytes.Length + 1];
            var b = 0;
            for (var i = 0; i < text.Length; i++) {
                var pair = char.IsSurrogatePair(text, i);
                if (!pair && char.IsSurrogate(text[i])) {
                    // Half of a pair has no bytes in UTF-8, so the lexer in Puck never sees it: it reads the replacement character there.
                    diagnostics.Add("L007", source, new Span(i, i + 1), new("Lone UTF-16 surrogate cannot be encoded in UTF-8") { Help = "Remove the invalid surrogate or replace it with a valid UTF-8 character." });
                }
                var length = pair ? 4 : text[i] < 0x80 ? 1 : text[i] < 0x800 ? 2 : 3;
                for (var k = 0; k < length; k++) chars[b + k] = i;
                b += length;
                if (pair) i++;
            }
            chars[b] = text.Length;
        }
        int At(uint offset) => chars is null ? (int)Math.Min(offset, (uint)text.Length) : chars[Math.Min(offset, (uint)bytes.Length)];

        // A token has at least a byte, and few sources make more nodes than they have bytes: the room starts at the length and is
        // made larger where the front end says that it did not do. All of it is cleared, so less room is less time.
        for (var room = Math.Min(bytes.Length + 4096, MostRoom); ; room = Math.Min(room * 4, MostRoom)) {
            var (places, words, messages, edits, total) = Room(bytes.Length, room, format, tokensOnly);
            var memory = (byte*)NativeMemory.AllocZeroed((nuint)total);
            try {
                var table = memory;
                Fill(memory, (nint)memory, bytes, room, format, tokensOnly);
                var answer = ((delegate* unmanaged<nint, long>)made.Value.Read)((nint)table);
                if (answer is -3 or -4 && room < MostRoom) continue;
                if (answer < 0) {
                    throw new Formats.Refusal("S009", $"Source file `{source.Path}` is too large or too deeply nested to read (the front end answered {answer})");
                }
                then?.Invoke((nint)table);
                uint Count(int at) => *(uint*)(table + at);
                byte* Buffer(int k) => memory + places[k];

                var tokens = new Token[Count(212)];
                for (var i = 0; i < tokens.Length; i++) {
                    var t = Buffer(0) + 28 * i;
                    var (start, length, trivia) = (*(uint*)(t + 4), *(uint*)(t + 8), *(uint*)(t + 12));
                    var from = At(start);
                    var value = t[24] == 0 ? null : Encoding.UTF8.GetString(Buffer(1) + *(uint*)(t + 16), (int)*(uint*)(t + 20));
                    tokens[i] = new Token((TokenKind)t[0], from, At(start + length) - from, from - At(start - trivia), value);
                }
                var tree = new Tree(source, tokens);
                for (var i = 0; i < Count(220); i++) {
                    var n = Buffer(3) + 20 * i;
                    tree.Nodes.Add(new((SyntaxKind)n[0], (int)*(uint*)(n + 4), (int)*(uint*)(n + 8), (int)*(uint*)(n + 12), (int)*(uint*)(n + 16)));
                }
                tree.Children.AddRange(new ReadOnlySpan<int>(Buffer(4), (int)Count(224)));
                for (var i = 0; i < Count(228); i++) tree.Compounds[(int)*(uint*)(Buffer(7) + 8 * i)] = (int)*(uint*)(Buffer(7) + 8 * i + 4);
                for (var i = 0; i < Count(232); i++) tree.Doubled.Add((int)*(uint*)(Buffer(8) + 4 * i));
                for (var i = 0; i < Count(236); i++) tree.Lost.Add(new(At(*(uint*)(Buffer(9) + 8 * i)), At(*(uint*)(Buffer(9) + 8 * i + 4))));
                for (var i = 0; i < Count(240); i++) tree.Meant[At(*(uint*)(Buffer(18) + 4 * i))] = made.Value.Keywords[Buffer(19)[i]];
                for (var i = 0; i < Count(244); i++) tree.Muddled.Add(new(At(*(uint*)(Buffer(20) + 8 * i)), At(*(uint*)(Buffer(20) + 8 * i + 4))));

                string? Words(byte* message, int part) => *(uint*)(message + 8 * part + 4) is > 0 and var length ? Encoding.UTF8.GetString(memory + words + *(uint*)(message + 8 * part), (int)length) : null;
                void Tell(byte* list, uint count, bool lexer) {
                    for (var i = 0; i < count; i++) {
                        var d = list + Diag * i;
                        var (code, span) = (Codes[d[0]], new Span(At(*(uint*)(d + 4)), At(*(uint*)(d + 8))));
                        // What the mistake says is written in Puck (Said.Message): the lexer's messages first, then the parser's.
                        var said = memory + messages + SaidMessage * ((lexer ? 0 : Count(204)) + i);
                        var problem = new Message(Words(said, 0) ?? throw new InvalidOperationException($"the front end has no words for {code}.{d[1]}")) { Note = Words(said, 1), Help = Words(said, 2), Name = Words(said, 3) };
                        var fix = new Edit[*(uint*)(said + 36)];
                        for (var k = 0; k < fix.Length; k++) {
                            var e = memory + edits + SaidEdit * (*(uint*)(said + 32) + k);
                            fix[k] = new(new(At(*(uint*)e), At(*(uint*)(e + 4))), Encoding.UTF8.GetString(memory + words + *(uint*)(e + 8), (int)*(uint*)(e + 12)), (Trust)e[16]);
                        }
                        diagnostics.Add(code, source, span, problem, fix);
                    }
                }
                Tell(Buffer(2), Count(204), true);
                if (!tokensOnly) Tell(Buffer(5), Count(200), false);
                return (tree, answer > 0 ? Encoding.UTF8.GetString(Buffer(10), (int)answer) : format && Count(200) + Count(204) == 0 ? "" : null);
            } finally {
                NativeMemory.Free(memory);
            }
        }
    }
}
