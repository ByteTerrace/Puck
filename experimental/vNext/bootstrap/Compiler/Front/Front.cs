using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The lexer, parser, formatter and the other parts of the compiler that are written in Puck (<c>src/compiler</c>). They run in this process as the machine code
/// that the compiler before this one made of them: the seed, <c>bootstrap/seed/front.code</c>, which <c>puckc seed</c> renews.
/// </summary>
public static unsafe partial class Front {
    static readonly Lock choice = new();
    static bool isRead;

    /// <summary>The seed that this compiler was built with, or the one in <see cref="From"/>.</summary>
    public static byte[] Seed => seed.Value;
    static readonly Lazy<byte[]> seed = new(() => {
        lock (choice) isRead = true;
        return From is { } file ? File.ReadAllBytes(file) : Built();
    });

    /// <summary>The seed that this compiler was built with.</summary>
    internal static byte[] Built() {
        using var from = typeof(Front).Assembly.GetManifestResourceStream("front.code") ?? throw new InvalidOperationException("puckc was built without bootstrap/seed/front.code");
        var all = new byte[from.Length];
        from.ReadExactly(all);
        return all;
    }

    /// <summary>The file with the seed that this process reads sources with in place of its own. Nobody can choose one once any thread has begun to read with another.</summary>
    public static string? From {
        get;
        set {
            lock (choice) field = isRead ? throw new InvalidOperationException("this process already reads sources with another seed") : value;
        }
    }

    /// <summary>
    /// What the tables of the front end hash from (<c>Pages.System.secret</c>): 0, so that every run of this tool can be repeated, or the number in <see cref="HashedBy"/>.
    /// It decides nothing but where a table looks first, which <c>puckc hashes</c> tries.
    /// </summary>
    static ulong Hashed => Environment.GetEnvironmentVariable(HashedBy) is { Length: > 0 } said ? ulong.Parse(said, System.Globalization.CultureInfo.InvariantCulture) : 0;
    /// <summary>The variable that gives <see cref="Hashed"/> another number, for the processes of <c>puckc hashes</c>.</summary>
    public const string HashedBy = "PUCK_HASHES";
    /// <summary>The variable that, set to 1, has the arenas of the front end keep no page behind their marks (<c>Pages.System.strict</c>), so that a view which is used too long faults.</summary>
    const string StrictBy = "PUCK_STRICT_MEMORY";

    /// <summary>The code, where each function that <c>src/compiler/front.puck</c> exports is entered in it, and the <c>Pages.System</c> that all memory comes from, which stays for as long as the process.</summary>
    sealed record Made(Mapped Code, Dictionary<string, nint> Entries, nint System);

    /// <summary>The functions of <c>src/compiler/shader_math.puck</c> as the text of PIR, once <see cref="made"/> has read the seed, or null for a seed from before them.</summary>
    static string? lacking;

    static readonly Lazy<Made> made = new(() => {
        if (!(Avx2.IsSupported && Bmi2.X64.IsSupported && Fma.IsSupported && Lzcnt.X64.IsSupported)) {
            throw new PlatformNotSupportedException("puckc reads sources with code that needs a 64-bit x86 processor with AVX2, BMI2, FMA and LZCNT (spec/abi.md §1)");
        }
        using var file = new BinaryReader(new MemoryStream(Seed));
        if (!file.ReadBytes(Mark.Length).AsSpan().SequenceEqual(Mark)) {
            throw new InvalidOperationException("bootstrap/seed/front.code has another form than this puckc reads: check out the one of the same commit and build again");
        }
        var (text, tables) = (file.ReadInt32(), file.ReadInt32());
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var left = file.ReadInt32(); left > 0; left--) {
            var name = file.ReadString();
            var (linux, windows) = (file.ReadInt32(), file.ReadInt32());
            at.Add(name, OperatingSystem.IsWindows() ? windows : linux);
        }
        var code = Mapped.Settled(file.ReadBytes(text), file.ReadBytes(tables));
        var entries = at.ToDictionary(f => f.Key, f => code.Base + f.Value, StringComparer.Ordinal);
        lacking = file.BaseStream.Position < file.BaseStream.Length ? file.ReadString() : null;
        // The functions of the system that give and take memory, in the order in which `Front.system` takes them.
        var (library, names) = OperatingSystem.IsWindows() ? ("kernel32.dll", new[] { "VirtualAlloc", "VirtualFree" }) : ("libc.so.6", ["mmap", "mprotect", "madvise", "munmap"]);
        var from = NativeLibrary.Load(library);
        nint[] gives = [.. names.Select(n => NativeLibrary.GetExport(from, n)).Select(at => OperatingSystem.IsWindows() ? Bridge(at) : at), 0, 0];
        var system = (nint)NativeMemory.AllocZeroed(64);
        ((delegate* unmanaged<nint, uint, nint, nint, nint, nint, ulong, byte, void>)entries["system"])(system, OperatingSystem.IsWindows() ? 1u : 2u, gives[0], gives[1], gives[2], gives[3], Hashed,
            (byte)(Environment.GetEnvironmentVariable(StrictBy) == "1" ? 1 : 0));
        return new Made(code, entries, system);
    });

    /// <summary>Where that function of <c>src/compiler/front.puck</c> is entered, or 0 for a seed from before it.</summary>
    static nint Entered(string name) => made.Value.Entries.GetValueOrDefault(name);

    /// <summary>
    /// Code that is called by the convention of Linux and calls <paramref name="function"/>, with up to four arguments, by that of Windows. The seed is one code for both
    /// systems, made for Linux, and so are its calls of the functions that give and take memory.
    /// </summary>
    static nint Bridge(nint function) {
        const int Page = 4096;
        // mov r9d, ecx; mov r8d, edx; mov rdx, rsi; mov rcx, rdi; sub rsp, 40; mov rax, function; call rax; add rsp, 40; ret
        ReadOnlySpan<byte> code = [
            0x41, 0x89, 0xC9, 0x41, 0x89, 0xD0, 0x48, 0x89, 0xF2, 0x48, 0x89, 0xF9, 0x48, 0x83, 0xEC, 0x28,
            0x48, 0xB8, .. BitConverter.GetBytes((long)function), 0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x28, 0xC3,
        ];
        var at = X64.CodePages.Allocate(Page);
        code.CopyTo(new Span<byte>((void*)at, Page));
        X64.CodePages.Protect(at, Page, true);
        return at;
    }

    /// <summary>What begins the seed, and changes with its form.</summary>
    static ReadOnlySpan<byte> Mark => "puck front 13\n"u8;

    // ---- the instructions

    /// <summary>What <c>front.puck</c> is asked with, by the names there.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Code { public Tree.View Text, To; public int At, End; }
    [StructLayout(LayoutKind.Sequential)]
    struct Notes { public Tree.View All, Placed, Labels, To; public int Vexed, Length, Line, Wrong; }
    [StructLayout(LayoutKind.Sequential)]
    struct Line { public Tree.View Name, To; public Instruction.Step Step; public int Origin, Bytes; }
    [StructLayout(LayoutKind.Sequential)]
    struct HeldIn { public Tree.View Code, Functions, Longer, Holders; public Found Found; }

    /// <summary>
    /// Reads the instructions of <paramref name="code"/> from <paramref name="at"/> until <paramref name="end"/> into <paramref name="to"/>, as many as it holds,
    /// by <c>src/compiler/instructions.puck</c>. Returns how many it read: fewer where the next one is none that it knows. Null while there is no such code to ask:
    /// where the code of the seed is being made, and in a compiler whose seed is from before the reader was in it.
    /// </summary>
    internal static int? Decode(ReadOnlySpan<byte> code, int at, int end, Span<Instruction.Step> to) {
        if (Entered("decode") is not (not 0 and var decode)) return null;
        fixed (byte* bytes = code)
        fixed (Instruction.Step* steps = to) {
            var asked = new Code { Text = new(bytes, code.Length), To = new(steps, to.Length), At = at, End = end };
            return (int)((delegate* unmanaged<Code*, long>)decode)(&asked);
        }
    }

    /// <summary>The first row of the instruction <paramref name="name"/> in the table of <c>src/compiler/instructions.puck</c>, and which of a family it is there.</summary>
    internal static (byte Row, byte Member) Named(string name) {
        if (Entered("instruction") == 0) throw Older("assembler.puck");
        fixed (byte* text = Encoding.ASCII.GetBytes(name)) {
            var found = ((delegate* unmanaged<byte*, long, long>)Entered("instruction"))(text, name.Length);
            return found < 0 ? throw new InvalidOperationException($"the table of instructions has no `{name}`") : ((byte)found, (byte)(found >> 8));
        }
    }

    /// <summary>The machine code of <paramref name="notes"/> by <c>src/compiler/assembler.puck</c>, with the place of each in <paramref name="placed"/>, and what its first byte has to lie on a multiple of.</summary>
    internal static (byte[] Code, int Line) Assembled(ReadOnlySpan<Assembler.Note> notes, int labels, bool wide, Span<Assembler.Placed> placed) {
        if (Entered("assemble") == 0) throw Older("assembler.puck");
        // An instruction has at most 15 bytes, and the gap before a loop at most 63.
        const int Most = 64;
        var (code, bound) = (new byte[Most * notes.Length], new uint[labels]);
        fixed (Assembler.Note* from = notes)
        fixed (Assembler.Placed* at = placed)
        fixed (byte* to = code)
        fixed (uint* binds = bound) {
            var asked = new Notes { All = new(from, notes.Length), Placed = new(at, notes.Length), Labels = new(binds, labels), To = new(to, code.Length), Vexed = wide ? 1 : 0 };
            ((delegate* unmanaged<Notes*, void>)Entered("assemble"))(&asked);
            if (asked.Wrong != 0) throw new InvalidOperationException($"no instruction is what note {asked.Wrong} asks for: {(asked.Wrong is > 0 and var k && k <= notes.Length ? notes[k - 1].ToString() : "")}");
            return (code[..asked.Length], asked.Line);
        }
    }

    /// <summary><c>Registers.Choice</c>, as it lies in memory.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Choice {
        public Tree.View Homes, Given, Temps; public long TempCount; public Tree.View Reloads; public long ReloadCount; public Tree.View Order;
        public int Slots, Parked; public uint Saved; public int Rounds; public ulong Spilled; public int Fault, Step;
    }

    /// <summary>The arenas that <see cref="Emitted"/> works in, for as many functions at once as there ever were.</summary>
    static readonly ConcurrentBag<nint> workplaces = [];

    /// <summary><c>Emitter.Made</c>, as it lies in memory.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Emission {
        public Tree.View Operations, Operands, Shapes, Calls, Places, Buffers; public int Labels, Outgoing; public byte Framed, Ordered;
        public Tree.View More; public uint Allowed; public Choice Choice; public Tree.View Steps; public EmittedCode Code;
    }
    /// <summary><c>Emitter.Code</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EmittedCode {
        public Tree.View Bytes, Unwind, Fixups; public long FixupCount; public Tree.View Told; public long ToldCount; public long Frame; public int Line, Body; public X64.Assembler.Note Wrong; public int Fault, Step;
    }

    internal delegate T Reading<T>(in Emission made);

    /// <summary>Has <c>src/compiler/emitter.puck</c> make the code of a function, and <paramref name="read"/> read it where it lies, before the next function takes that memory.</summary>
    internal static T Emitted<T>(X64.Handing f, uint[] buffers, ReadOnlySpan<X64.Emitter.More> more, int labels, int outgoing, bool ordered, uint allowed, Reading<T> read) {
        if (Entered("emitted") == 0) throw Older("emitter.puck");
        if (!workplaces.TryTake(out var work)) work = ((delegate* unmanaged<nint, nint>)Entered("workplace"))(made.Value.System);
        if (work == 0) throw new OutOfMemoryException("the system gives no memory to make code in");
        fixed (X64.Handing.Step* o = f.Steps)
        fixed (X64.Handing.Operand* u = CollectionsMarshal.AsSpan(f.Operands))
        fixed (X64.Handing.Shape* v = f.Shapes)
        fixed (X64.Handing.Called* c = CollectionsMarshal.AsSpan(f.Calls))
        fixed (X64.Handing.Place* p = CollectionsMarshal.AsSpan(f.Places))
        fixed (uint* b = buffers)
        fixed (X64.Emitter.More* m = more) {
            var asked = new Emission {
                Operations = new(o, f.Steps.Length), Operands = new(u, f.Operands.Count), Shapes = new(v, f.Shapes.Length), Calls = new(c, f.Calls.Count), Places = new(p, f.Places.Count), Buffers = new(b, buffers.Length),
                Labels = labels, Outgoing = outgoing, Framed = f.Framed ? (byte)1 : (byte)0, Ordered = ordered ? (byte)1 : (byte)0, More = new(m, more.Length), Allowed = allowed,
            };
            ((delegate* unmanaged<Emission*, nint, void>)Entered("emitted"))(&asked, work);
            var answer = read(asked);
            workplaces.Add(work);
            return answer;
        }
    }

    /// <summary>What <c>Listing.write</c> in <c>src/compiler/listing.puck</c> prints of <paramref name="i"/>, and the bytes of the number that it holds.</summary>
    internal static (string Text, int Bytes) Listed(Instruction i, int origin, string named) {
        if (Entered("listed") == 0) throw Older("listing.puck");
        // The longest text beside a name is a mnemonic with four operands, one of them memory.
        const int Words = 256;
        var name = Encoding.UTF8.GetBytes(named);
        var text = new byte[name.Length + Words];
        fixed (byte* to = text, called = name) {
            var asked = new Line { Name = new(called, name.Length), To = new(to, text.Length), Step = i.Laid(), Origin = origin };
            var length = ((delegate* unmanaged<Line*, long>)Entered("listed"))(&asked);
            if (length < 0) throw new InvalidOperationException($"the text of the instruction at {i.At} is too long");
            return (Encoding.UTF8.GetString(text, 0, (int)length), asked.Bytes);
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
        if (Entered("held") == 0) throw Older("held.puck");
        // More rows than there are mnemonics that hold a number, for each of the five shapes.
        const int Rows = 512;
        var spans = new uint[2 * functions.Count];
        for (var k = 0; k < functions.Count; k++) (spans[2 * k], spans[2 * k + 1]) = ((uint)functions[k].Offset, (uint)(functions[k].Offset + functions[k].Size));
        var (longer, rows) = (new uint[Cases * functions.Count], new ulong[2 * Rows]);
        fixed (byte* bytes = code)
        fixed (uint* spanned = spans, cases = longer)
        fixed (ulong* holders = rows) {
            var asked = new HeldIn { Code = new(bytes, code.Length), Functions = new(spanned, functions.Count), Longer = new(cases, longer.Length), Holders = new(holders, Rows), Found = found };
            var used = ((delegate* unmanaged<HeldIn*, nint, long>)Entered("held"))(&asked, made.Value.System);
            if (used < 0) throw new InvalidOperationException("the numbers that the code holds could not be counted: they have too little room, or the system gave no memory");
            found = asked.Found;
            var all = new List<(string, int, int)>();
            for (var k = 0; k < used; k++) {
                all.Add((Encoding.ASCII.GetString((byte*)(holders + 2 * k), 8).TrimEnd('\0'), (int)(byte)rows[2 * k + 1], (int)(rows[2 * k + 1] >> 32)));
            }
            return (longer, all);
        }
    }

    /// <summary>Says that the seed lacks <paramref name="module"/>.</summary>
    internal static InvalidOperationException Older(string module) => new($"this puckc was built with a seed from before src/compiler/{module}: run `puckc seed` and build again");

    // ---- the cycles of calls

    /// <summary>The most names and calls that <c>Cycles.number</c> takes.</summary>
    const int MostNames = 65536, MostCalls = 131072;

    /// <summary>
    /// Has the search in Puck answer whoever asks for the cycles of calls (<see cref="Recursion.Search"/>), and the writer and the rules in Puck write and measure
    /// layouts (<see cref="LayoutDescriptor.Writer"/>, <see cref="LayoutDescriptor.Checker"/>, <see cref="Measure.Rules"/>). The compiler does this when it is loaded.
    /// </summary>
    public static void Serve() {
        Recursion.Search = Cycles;
        LayoutDescriptor.Writer = Layout;
        LayoutDescriptor.Checker = LayoutImage;
        Restore.Finds = Mistake;
        MigrationProgram.Takes = Taken;
        MigrationProgram.Runs = Carry;
        StateHash.Hashes = Fingerprinted;
        Measure.Rules = table => {
            if (Entered("measure") == 0) {
                throw new InvalidOperationException("this puckc was built with a seed from before src/std/contracts/measures.puck was in it: build it from a tree whose bootstrap/seed is whole");
            }
            fixed (uint* t = table) return ((delegate* unmanaged<nint, long>)Entered("measure"))((nint)t) == 0;
        };
    }

    /// <summary>The cycles of calls among <paramref name="names"/>, as <see cref="Recursion.Search"/> asks for them, by <c>src/compiler/cycles.puck</c>.</summary>
    public static (int[] Cycle, int[] Proved) Cycles(IReadOnlyList<string> names, IReadOnlyList<(int From, int To)> calls, IReadOnlyList<bool> counted) {
        var proved = new int[names.Count];
        var cycle = Numbered(names, calls);
        // Again among the names on cycles, without the calls of those that count their open calls.
        var on = Enumerable.Range(0, names.Count).Where(i => cycle[i] != 0).ToArray();
        if (on.Length > 0) {
            var place = new int[names.Count];
            Array.Fill(place, -1);
            for (var k = 0; k < on.Length; k++) place[on[k]] = k;
            var left = Numbered([.. on.Select(i => names[i])], [.. calls.Where(c => place[c.From] >= 0 && place[c.To] >= 0 && !counted[c.To]).Select(c => (place[c.From], place[c.To]))]);
            for (var k = 0; k < on.Length; k++) proved[on[k]] = left[k];
        }
        return (cycle, proved);
    }

    /// <summary>The number of each name's cycle, from 1, or 0, by one call of <c>Front.cycles</c>, which asks the system itself for the memory that it works in.</summary>
    static int[] Numbered(IReadOnlyList<string> names, IReadOnlyList<(int From, int To)> calls) {
        var numbers = new int[names.Count];
        if (names.Count == 0) return numbers;
        if (names.Count > MostNames || calls.Count > MostCalls) {
            throw new InvalidOperationException($"{names.Count:N0} functions with {calls.Count:N0} calls between them are more than the search for cycles of calls takes ({MostNames:N0} and {MostCalls:N0}, src/compiler/cycles.puck)");
        }
        // One block: the text of all names, where each name lies in it, the calls by those places, and the numbers.
        var starts = new int[names.Count + 1];
        for (var i = 0; i < names.Count; i++) starts[i + 1] = starts[i] + Encoding.UTF8.GetByteCount(names[i]);
        long text = 0, named = text + (starts[^1] + 8 & ~7), called = named + 8L * names.Count, numbered = called + 16L * calls.Count, total = numbered + 4L * names.Count;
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
            var asked = stackalloc Tree.View[] { new(memory + text, starts[^1]), new(memory + named, names.Count), new(memory + called, calls.Count), new(memory + numbered, names.Count) };
            var answer = ((delegate* unmanaged<Tree.View*, nint, long>)Entered("cycles"))(asked, made.Value.System);
            if (answer < 0) {
                throw new InvalidOperationException($"the search for cycles of calls refused {names.Count:N0} names and {calls.Count:N0} calls: a name stands twice among them, or the system gave no memory");
            }
            for (var i = 0; i < names.Count; i++) numbers[i] = (int)*(uint*)(memory + numbered + 4 * i);
            return numbers;
        } finally {
            NativeMemory.Free(memory);
        }
    }

    // ---- layouts

    /// <summary>The bytes of a <c>LayoutWriter.Known</c> and of a <c>LayoutWriter.Level</c>, and those before the first record of a descriptor.</summary>
    const int LayoutKnown = 44, LayoutLevel = 12, LayoutHead = 32;

    /// <summary><c>Front.Layout</c>, with the members of its <c>LayoutWriter.Room</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Laying { public Tree.View Text, Image, Out, Known, Index, Levels, Slots, Keys, Uses; public uint Fault, Type, Types, Rule; }

    /// <summary><c>Front.Value</c>, and the bytes of a <c>Layouts.Type</c> and of the longest way to a member.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Value { public Tree.View Text, Block, Types; public fixed byte Way[LongestWay]; public int WayLength, Wrong, At, Levels; }
    const int LayoutType = 56, LongestWay = 1105;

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
        long imaged = given.Length + 7 & ~7, written = imaged + imageSize + 7 & ~7, known = written + room + 7 & ~7;
        long indexed = known + (long)LayoutKnown * types, levels = indexed + 4L * types, slotted = levels + (long)LayoutLevel * types + 7 & ~7, keyed = slotted + 8L * slots, used = keyed + 8L * keys;
        var memory = (byte*)NativeMemory.AllocZeroed((nuint)(used + given.Length));
        try {
            given.CopyTo(new Span<byte>(memory, given.Length));
            image.CopyTo(new Span<byte>(memory + imaged, imageSize));
            Tree.View In(long at, long count) => new(memory + at, count);
            var asked = new Laying {
                Text = In(0, given.Length), Image = In(imaged, imageSize), Out = In(written, room), Known = In(known, types), Index = In(indexed, types), Levels = In(levels, types),
                Slots = In(slotted, slots), Keys = In(keyed, keys), Uses = In(used, given.Length / 4), Types = (uint)types, Rule = rule,
            };
            var answer = ((delegate* unmanaged<Laying*, long>)which)(&asked);
            if (LayoutFaults.TryGetValue(-answer, out var what)) throw new Refusal($"LAY{-answer:00}", $"Layout descriptor refused at type record {asked.Type}. {what}. Build the layout again.");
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
            var (bytes, size) = Laid(Entered("layout"), draft, types, (uint)rule, image, image.Length, room, (size, at, _) => (size <= room ? new ReadOnlySpan<byte>((void*)at, (int)size).ToArray() : null, (int)size));
            if (bytes is not null) return bytes;
            room = size;
        }
    }

    /// <summary>Checks the descriptor <paramref name="text"/> and returns its default image.</summary>
    static byte[] LayoutImage(byte[] text) {
        uint Said(int at) => text.Length < LayoutHead ? 0 : BitConverter.ToUInt32(text, at);
        // A record takes 4 bytes or more. What the head says is only how much room to give: the check finds out whether it is so.
        var (types, size) = ((int)Math.Min(Said(20), (uint)text.Length / 4), (int)Math.Min(Said(12), int.MaxValue));
        return Laid(Entered("layout_check"), text, types, 0, [], size, text.Length, (_, _, image) => new ReadOnlySpan<byte>((void*)image, size).ToArray());
    }

    /// <summary>What is wrong with <paramref name="value"/>, by <c>src/std/contracts/layouts.puck</c>.</summary>
    static (int Wrong, int At, string Path) Mistake(byte[] layout, ReadOnlySpan<byte> value) {
        if (Entered("layout_value") == 0) throw Older("front.puck");
        var types = (int)BitConverter.ToUInt32(layout, 20);
        var room = new byte[LayoutType * types];
        fixed (byte* text = layout, block = value, all = room) {
            var asked = new Value { Text = new(text, layout.Length), Block = new(block, value.Length), Types = new(all, types) };
            var fault = -((delegate* unmanaged<Value*, long>)Entered("layout_value"))(&asked);
            return fault == 0 ? (asked.Wrong, asked.At, Encoding.ASCII.GetString(asked.Way, asked.WayLength))
                : throw new InvalidOperationException($"a layout descriptor that was checked could not be opened: {(LayoutFaults.TryGetValue(fault, out var what) ? what : $"fault {fault}")}");
        }
    }

    /// <summary>The fingerprint of <paramref name="arena"/>, by <c>src/std/contracts/fingerprints.puck</c>.</summary>
    static Fingerprint Fingerprinted(Digest world, ulong tick, Digest simPlan, ReadOnlySpan<byte> arena) {
        if (Entered("fingerprint") == 0) throw Older("front.puck");
        Span<byte> to = stackalloc byte[Fingerprint.Size];
        fixed (byte* name = world.Bytes, sim = simPlan.Bytes, all = arena, at = to) ((delegate* unmanaged<byte*, ulong, byte*, byte*, long, byte*, void>)Entered("fingerprint"))(name, tick, sim, all, arena.Length, at);
        return Fingerprint.Read(to);
    }

    /// <summary>
    /// The seed that this compiler makes of the sources under <paramref name="home"/>: the modules of <c>src/compiler</c> with what they use of <c>src/std</c>, linked,
    /// as machine code for <see cref="Tier.Low"/>, which each function that <c>front.puck</c> exports is entered in by the conventions of Linux and of Windows. Each
    /// system makes the same bytes.
    /// </summary>
    /// <param name="shelf">Where the code of modules that did not change is taken from, or null to make all of it.</param>
    public static byte[] Grown(string home, Shelf? shelf = null) => Grow(home, shelf, false).Low.Code;

    /// <summary>A seed, and a line for each function in it: what its code is, wherever it and those that it calls stand, and its name.</summary>
    internal sealed record Seedling(byte[] Code, string[] Functions) {
        /// <summary>Where another seed begins to differ from this one, or null if it is the same.</summary>
        public string? Apart(Seedling other) {
            var k = Functions.Zip(other.Functions).TakeWhile(p => p.First == p.Second).Count();
            static string? Named(string[] all, int k) => k < all.Length ? all[k][(all[k].IndexOf(' ') + 1)..] : null;
            var (here, there) = (Named(Functions, k), Named(other.Functions, k));
            return here != there ? $"where one has the function `{here ?? "none"}`, the other has `{there ?? "none"}`" : here is not null ? $"the first function that differs is `{here}`"
                : Code.AsSpan().SequenceEqual(other.Code) ? null : "every function is the same, but not the tables or the text of ShaderMath behind them";
        }

        /// <summary>The functions of <paramref name="other"/> with code that this one does not have under their names.</summary>
        public string[] Others(Seedling other) => [.. other.Functions.Except(Functions).Select(f => f[(f.IndexOf(' ') + 1)..])];
    }

    /// <summary><see cref="Grown"/>, and with <paramref name="upper"/> the same functions as machine code for <see cref="Tier.Upper"/> too. Those that come out alike are made once.</summary>
    internal static (Seedling Low, Seedling? Upper) Grow(string home, Shelf? shelf, bool upper) {
        var made = new Session(shelf).Compile([.. Files.Find([Path.Combine(home, "src", "std"), Path.Combine(home, "src", "compiler")]).Select(f => Files.Read(home, f))], false);
        if (!made.Succeeded) {
            throw new InvalidOperationException($"src/compiler does not compile:\n{string.Join("\n", made.Diagnostics.Take(5))}");
        }
        shelf?.Write();
        var first = made.Modules["Front"].Pir!;
        // All that front.puck exports, and not what this compiler calls of it: so a compiler from before a function was added there makes a seed that has it.
        string[] entries = [.. made.Modules["Front"].Symbol!.Syntax.All(SyntaxKind.Function).Where(f => f.Exported && f.Declared is not null).Select(f => f.TextOf(f.Declared!.Value))];
        var whole = Inliner.Run(Both.Marked(Linker.Merge([first, .. made.Modules.Values.Where(m => m.Name != "Front" && m.Pir is not null).OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => m.Pir!)])), entries);
        static Symbol[] Ways(string entry) => [Thunks.Inbound(entry, Convention.SysV), Thunks.Inbound(entry, Convention.Win64)];
        string[] roots = [.. entries.SelectMany(Ways).Select(w => w.Name)];
        // Without its first line, which names a module, the text goes on where that of a shader ends.
        var math = Printer.Print(Linker.Merge([new("", [], []), made.Modules["ShaderMath"].Pir!]));
        math = math[(math.IndexOf('\n') + 1)..];
        if (!upper) return (Written(Linker.Compile(whole, roots, true, Convention.SysV)), null);
        var both = Linker.Both(whole, roots, new Stages(), executable: true, platform: Convention.SysV);
        return (Written(both.Low), Written(both.Upper));

        Seedling Written(MachineCode code) {
            if (code is not { Imports.Count: 0, Cells.Count: 0 }) throw new InvalidOperationException("src/compiler imports a function or has a state, which the seed has no room for");
            using var mapped = new Mapped(code);
            var file = new MemoryStream();
            using var to = new BinaryWriter(file);
            to.Write(Mark);
            to.Write(mapped.Text.Length);
            to.Write(code.Tables.Length);
            to.Write(entries.Length);
            foreach (var entry in entries) {
                to.Write(entry);
                foreach (var way in Ways(entry)) to.Write(code.Function(way.Name).Offset);
            }
            to.Write(mapped.Text);
            to.Write(code.Tables);
            to.Write(math);
            var standing = code.Standing.OrderBy(f => f.Offset).ToArray();
            var fixups = code.Fixups.Concat(code.Inside).OrderBy(x => x.At).ToArray();
            var next = 0;
            return new(file.ToArray(), [.. standing.Select(f => {
                var bytes = code.Text[f.Offset..(f.Offset + f.Size)];
                var calls = new ByteWriter();
                for (; next < fixups.Length && fixups[next].At < f.Offset + f.Size; next++) {
                    bytes.AsSpan(fixups[next].At - f.Offset, 4).Clear();
                    calls.Str($"{fixups[next].At - f.Offset} {fixups[next].Target} {fixups[next].Past}");
                }
                return $"{Digest.Of(calls.Bytes(bytes).ToArray())} {f.Name}";
            })]);
        }
    }

    /// <summary>The words of a list of <c>Front.keyword</c>: 0 for those that no declaration may be named after, 1 for those that begin an item of a module.</summary>
    internal static string[] Keywords(uint list) {
        var words = new List<string>();
        var room = stackalloc byte[16];
        while (((delegate* unmanaged<uint, uint, byte*, long>)Entered("keyword"))(list, (uint)words.Count, room) is > 0 and var length) words.Add(Encoding.ASCII.GetString(room, (int)length));
        return [.. words];
    }

    // ---- what a program uses

    /// <summary>Several uses together: how often those run that were counted, how many uses they are, and of how many nobody counted the runs.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct Sum(ulong Runs, int Count, int Unknown);

    /// <summary>One thing that is used, and the ways to use it, from the one that runs most on: the spellings of a number, or the places of a name.</summary>
    /// <param name="Worth">The number that it is, or that the caller gave it.</param>
    /// <param name="Shape">The shape of that number as <c>Uses.shape</c> gives it: 0 for 0, 1 for 1, 2 for another single bit, 3 for every bit below one, 4 for none of these.</param>
    public sealed record Thing(ulong Worth, Sum All, IReadOnlyList<(string Text, Sum All)> Ways, int Shape = 4);

    /// <summary>The things of a list of uses, from the one that runs most on. Of the numbers in sources it also says how many have a fraction and how many whole ones 64 bits do not hold; neither is among the rows.</summary>
    /// <param name="Shapes">How many of the uses are of 0, of 1, of another single bit, of every bit below one, and of none of these, in that order.</param>
    public sealed record Ranked(IReadOnlyList<Thing> Rows, int Uses, int Fractions, int Wide, IReadOnlyList<int> Shapes);

    /// <summary>The runs of a use of which nobody counted them.</summary>
    const ulong Uncounted = ulong.MaxValue;

    /// <summary><c>Uses.Use</c>, <c>Uses.Row</c> and <c>Uses.Way</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Use { public ulong Thing, Way, Runs; public int Text, Length, At, Count; }
    readonly record struct Row(ulong Thing, Sum All, int First, int Ways, byte Shape);
    readonly record struct Way(Sum All, int Text, int Length);
    /// <summary><c>Front.Numbers</c> and <c>Front.Tally</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Gathered { public Tree.Arena Arena; public Tree.View Uses, Pool, Ends; public int Fractions, Wide; }
    [StructLayout(LayoutKind.Sequential)]
    struct Tallied { public Tree.Arena Arena; public Tree.View Rows, Ways; public fixed int Shapes[5]; }

    /// <summary>
    /// Ranks the numbers that <paramref name="sources"/> write by what they are worth, so that <c>64</c>, <c>0x40</c> and <c>1 &lt;&lt; 6</c> are one number written
    /// three ways. The gathering and the ranking are <c>src/compiler/uses.puck</c>; this counts the runs. Sources with a mistake are left out and counted.
    /// </summary>
    /// <param name="often">How often what stands at a place of a source runs, or null where nobody counted.</param>
    public static Ranked Count(IReadOnlyList<Source> sources, Func<Source, int, ulong?> often, out int unread) {
        var trees = sources.Select(s => new Diagnostics() is var told && Parse(s, told) is var tree && !told.Any ? tree : null).OfType<Tree>().ToArray();
        unread = sources.Count - trees.Length;
        fixed (nint* files = trees.Select(t => t.File).ToArray()) {
            var all = (Gathered*)((delegate* unmanaged<nint*, long, nint, nint>)Entered("numbers"))(files, trees.Length, made.Value.System);
            if (all == null) throw new InvalidOperationException("the system gave no memory to gather the numbers in");
            try {
                var uses = all->Uses.Of<Use>().ToArray();
                for (var (file, k) = (0, 0); k < uses.Length; k++) {
                    while (k == all->Ends.Of<int>()[file]) file++;
                    uses[k].Runs = often(trees[file].Source, trees[file].At(uses[k].At)) ?? Uncounted;
                }
                return Tally(uses, all->Pool.Of<byte>(), all->Fractions, all->Wide);
            } finally {
                Close((nint)all);
                foreach (var tree in trees) tree.Dispose();
            }
        }
    }

    /// <summary>Ranks uses of things that have numbers, each with the text of its way, how often it runs or null, and how many uses it stands for.</summary>
    public static Ranked Tally(IReadOnlyList<(ulong Thing, string Way, ulong? Runs, int Count)> uses) {
        var (texts, pool) = (new Dictionary<string, (int Number, int At, int Length)>(StringComparer.Ordinal), new List<byte>());
        var all = new Use[uses.Count];
        for (var i = 0; i < all.Length; i++) {
            var u = uses[i];
            if (!texts.TryGetValue(u.Way, out var way)) {
                var text = Encoding.UTF8.GetBytes(u.Way);
                texts.Add(u.Way, way = (texts.Count, pool.Count, text.Length));
                pool.AddRange(text);
            }
            all[i] = new() { Thing = u.Thing, Way = (ulong)way.Number, Runs = u.Runs ?? Uncounted, Text = way.At, Length = way.Length, Count = u.Count };
        }
        return Tally(all, pool.ToArray(), 0, 0);
    }

    static Ranked Tally(Use[] uses, ReadOnlySpan<byte> pool, int fractions, int wide) {
        fixed (Use* given = uses) {
            var all = (Tallied*)((delegate* unmanaged<Use*, long, nint, nint>)Entered("tally"))(given, uses.Length, made.Value.System);
            if (all == null) throw new InvalidOperationException("the system gave no memory to rank the uses in");
            var rows = new List<Thing>();
            foreach (var row in all->Rows.Of<Row>()) {
                var by = new List<(string Text, Sum All)>();
                foreach (var way in all->Ways.Of<Way>().Slice(row.First, row.Ways)) by.Add((Encoding.UTF8.GetString(pool.Slice(way.Text, way.Length)), way.All));
                rows.Add(new(row.Thing, row.All, [.. by.OrderByDescending(s => s.All.Runs).ThenByDescending(s => s.All.Count).ThenBy(s => s.Text, StringComparer.Ordinal)], row.Shape));
            }
            var shapes = new ReadOnlySpan<int>(all->Shapes, 5).ToArray();
            Close((nint)all);
            return new(rows, shapes.Sum(), fractions, wide, shapes);
        }
    }

    // ---- sources

    /// <summary>What an operation can be in a piece: <c>Pieces.Role</c>.</summary>
    public enum Role : byte { Apart, Constant, Plain, Commutes }

    /// <summary>Intermediate code as a flat list: the <c>Pieces.Node</c> and the operands that <c>src/compiler/pieces.puck</c> reads.</summary>
    public sealed class Flat {
        /// <summary>From here on an operand is a value that no operation of the list makes.</summary>
        public const uint Outside = 1u << 31;
        [StructLayout(LayoutKind.Sequential, Size = 40)]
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
        /// <summary>How often an operation runs, and whether it is a constant.</summary>
        public ulong Runs(int at) => Nodes[at].Runs;
        public bool IsConstant(int at) => Nodes[at].Role == Role.Constant;
        /// <summary>The values so far that no operation makes, and the stretches of code.</summary>
        public int Outsiders { get; set; }
        public int Regions { get; private set; }

        /// <summary>Adds one operation. <paramref name="what"/> says all that it does but its operands.</summary>
        public void Add(string what, ulong runs, IReadOnlyList<uint> operands, int region, int place, Role role) {
            if (!kinds.TryGetValue(what, out var kind)) kinds.Add(what, kind = (ulong)kinds.Count + 1);
            Nodes.Add(new() { Kind = kind, Runs = runs, First = (uint)Operands.Count, Count = (uint)operands.Count, Region = (uint)region, Place = (uint)place, Role = role });
            Operands.AddRange(operands);
            Regions = Math.Max(Regions, region + 1);
        }

        /// <summary>Counts for each operation from <paramref name="first"/> on how many operands are results of it.</summary>
        public void Used(int first) {
            var nodes = CollectionsMarshal.AsSpan(Nodes);
            for (var k = first < nodes.Length ? (int)nodes[first].First : Operands.Count; k < Operands.Count; k++) {
                if (Operands[k] < Outside) nodes[(int)(Operands[k] / 4)].Uses++;
            }
        }
    }

    /// <summary>One place of a piece: how often it runs, its function, and its operations in the order of the code, from <paramref name="First"/> on in <see cref="AllPieces.Members"/>.</summary>
    public readonly record struct Spot(ulong Runs, int Place, int First, int Count);

    /// <summary>All pieces of a code, by the number that each has.</summary>
    public sealed record AllPieces(IReadOnlyDictionary<ulong, List<Spot>> Pieces, int[] Members, int Uses) {
        public ReadOnlySpan<int> Of(Spot f) => Members.AsSpan(f.First, f.Count);
    }

    /// <summary><c>Front.Flat</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Pieced { public Tree.View Nodes, Operands, Out, Members; public int Uses, UsedMembers, Cut; public bool Overflow; }

    /// <summary>Lists the pieces of <paramref name="code"/>, each with all its places.</summary>
    /// <param name="cut">The operations around which pieces were left out, for they had too many operands.</param>
    public static AllPieces Pieces(Flat code, out int cut) {
        if (Entered("pieces") == 0) throw Older("pieces.puck");
        const int Room = 4_000_000;
        var list = (Use*)NativeMemory.AllocZeroed(Room, (nuint)sizeof(Use));
        var members = (int*)NativeMemory.AllocZeroed(Room * 4, sizeof(int));
        try {
            fixed (Flat.Node* nodes = CollectionsMarshal.AsSpan(code.Nodes))
            fixed (uint* operands = CollectionsMarshal.AsSpan(code.Operands)) {
                var asked = new Pieced { Nodes = new(nodes, code.Count), Operands = new(operands, code.Operands.Count), Out = new(list, Room), Members = new(members, Room * 4) };
                ((delegate* unmanaged<Pieced*, nint, void>)Entered("pieces"))(&asked, made.Value.System);
                if (asked.Overflow) throw new InvalidOperationException($"the code has more than {Room:N0} pieces, or more than {Room * 4:N0} operations in them");
                cut = asked.Cut;
                var pieces = new Dictionary<ulong, List<Spot>>();
                foreach (var one in new ReadOnlySpan<Use>(list, asked.Uses)) {
                    if (!pieces.TryGetValue(one.Thing, out var spots)) pieces.Add(one.Thing, spots = []);
                    spots.Add(new(one.Runs, (int)one.Way, one.Text, one.Length));
                }
                return new(pieces, new ReadOnlySpan<int>(members, asked.UsedMembers).ToArray(), asked.Uses);
            }
        } finally {
            NativeMemory.Free(list);
            NativeMemory.Free(members);
        }
    }

    /// <summary>Reads <paramref name="source"/> into tokens and a tree, and tells its mistakes to <paramref name="diagnostics"/>.</summary>
    public static Tree Parse(Source source, Diagnostics diagnostics) => Read(source, diagnostics, Makes.Tree);

    /// <summary>The tokens of <paramref name="source"/> without a tree, for a text that is no whole file. Only the mistakes in single tokens are told.</summary>
    public static Tree Scan(Source source, Diagnostics diagnostics) => Read(source, diagnostics, Makes.None);

    /// <summary>The text of <paramref name="source"/> as it should be written, or <see langword="null"/> where it has a mistake, which <paramref name="diagnostics"/> then holds.</summary>
    public static string? Format(Source source, Diagnostics diagnostics) {
        using var tree = Read(source, diagnostics, Makes.Tree | Makes.Text);
        return tree.Formatted;
    }

    /// <summary>Gives the memory of what the front end made at <paramref name="made"/> back to the system.</summary>
    internal static void Close(nint made) => ((delegate* unmanaged<nint, void>)Front.Entered("close"))(made);

    /// <summary><c>Files.Asked</c>.</summary>
    [Flags]
    enum Makes : uint { None = 0, Tree = 1, Text = 2 }

    static Tree Read(Source source, Diagnostics diagnostics, Makes asked) {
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
        fixed (byte* at = bytes) {
            var file = ((delegate* unmanaged<byte*, long, Makes, nint, nint>)Entered("read"))(at, bytes.Length, asked, made.Value.System);
            if (file == 0) throw new Refusal("S009", $"Source file `{source.Path}` is too large or too deeply nested to read");
            var tree = new Tree(source, file, chars);
            tree.Tell(diagnostics);
            return tree;
        }
    }
}
