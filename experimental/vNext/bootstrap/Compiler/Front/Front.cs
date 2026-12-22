using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The lexer, parser and formatter, which are written in Puck (<c>src/compiler</c>). They run as machine code in this process,
/// made at the first use from the seed: the PIR of those modules as the compiler before this one made it, kept in
/// <c>src/compiler/seed/front.pir</c> and renewed by <c>puckc seed</c>.
/// </summary>
public static unsafe class Front {
    /// <summary>The functions of <c>src/compiler/front.puck</c> that this class calls.</summary>
    static readonly string[] Called = ["system", "read", "close", "keyword", "count", "tally", "cycles"];
    /// <summary>The seed that this compiler was built with.</summary>
    public static string Seed { get; } = Seeded();

    /// <summary>The code, where <c>read</c> and the functions after it in <see cref="Called"/> are entered in it, the keywords with their roles, and the <c>Pages.System</c> that all memory comes from, which stays for as long as the process.</summary>
    sealed record Made(Mapped Code, nint Read, nint Close, nint Count, nint Tally, nint Cycles, string[] Keywords, uint[] Roles, nint System);

    static readonly Lazy<Made> made = new(() => {
        if (!(Avx2.IsSupported && Bmi2.X64.IsSupported && Fma.IsSupported && Lzcnt.X64.IsSupported)) {
            throw new PlatformNotSupportedException("puckc reads sources with code that needs a 64-bit x86 processor with AVX2, BMI2, FMA and LZCNT (spec/abi.md §1)");
        }
        Mapped code;
        int[] at;
        // Making the code of the seed asks for the cycles of calls among the seed's own functions, which is a question for
        // the code that is being made. This thread is answered from what `puckc seed` kept beside the seed until it stands.
        seeding = true;
        try {
            (code, at) = Kept(Place) ?? (Only is null ? Kept(Path.Combine(Shelf.Ahead, Name)) : null) ?? Compiled();
        } finally {
            seeding = false;
        }
        var keyword = (delegate* unmanaged<long, nint, long>)(code.Base + at[3]);
        var (words, roles) = (new List<string> { "" }, new List<uint> { 0 });
        var room = stackalloc byte[20];
        for (var id = 1; keyword(id, (nint)room) is > 0 and var length; id++) {
            words.Add(Encoding.ASCII.GetString(room, (int)length));
            roles.Add(*(uint*)(room + 16));
        }
        // The functions of the system that give and take memory, in the order in which `Front.system` takes them.
        var (library, names) = OperatingSystem.IsWindows() ? ("kernel32.dll", new[] { "VirtualAlloc", "VirtualFree" }) : ("libc.so.6", ["mmap", "mprotect", "madvise", "munmap"]);
        var from = NativeLibrary.Load(library);
        nint[] gives = [.. names.Select(n => NativeLibrary.GetExport(from, n)), 0, 0];
        var system = (nint)NativeMemory.AllocZeroed(64);
        ((delegate* unmanaged<nint, uint, nint, nint, nint, nint, void>)(code.Base + at[0]))(system, OperatingSystem.IsWindows() ? 1u : 2u, gives[0], gives[1], gives[2], gives[3]);
        return new Made(code, code.Base + at[1], code.Base + at[2], code.Base + at[4], code.Base + at[5], code.Base + at[6], [.. words], [.. roles], system);
    });

    /// <summary>What begins the file of kept machine code, and changes with its form.</summary>
    static ReadOnlySpan<byte> Mark => "puck front 4\n"u8;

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
        var seed = Pir.Parser.Parse(Seed);
        // The routines of the back end are verified at their first use, which asks for cycles too: here, on this thread, and not on
        // one of the threads that make the seed's functions side by side, which would wait for this one for ever.
        _ = Routines.Written.Value;
        var code = Mapped.Of(seed, Called);
        int[] entries = [.. Called.Select(c => (int)(code.Entry(c) - code.Base))];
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
            if (text < 0 || tables < 0 || (long)at + text + tables != body || entries.Any(e => e < 0 || e >= text)) return null;
            return (Mapped.Settled(all.AsSpan(at, text), all.AsSpan(at + text, tables)), entries);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return null;
        }
    }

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

    /// <summary>Has the search in Puck answer whoever asks for the cycles of calls (<see cref="Recursion.Search"/>). The compiler does this when it is loaded.</summary>
    public static void Serve() => Recursion.Search = Cycles;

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

    /// <summary>The number of each name's cycle, from 1, or 0, by one call of <c>Front.cycles</c>, which asks the system itself for the memory that it works in.</summary>
    static int[] Numbered(IReadOnlyList<string> names, IReadOnlyList<(int From, int To)> calls) {
        var numbers = new int[names.Count];
        if (names.Count == 0) return numbers;
        if (names.Count > MostNames || calls.Count > MostCalls) {
            throw new InvalidOperationException($"{names.Count:N0} functions with {calls.Count:N0} calls between them are more than the search for cycles of calls takes ({MostNames:N0} and {MostCalls:N0}, src/compiler/cycles.puck)");
        }
        // One block: the table, the text of all names, where each name lies in it, the calls by those places, and the numbers.
        var starts = new int[names.Count + 1];
        for (var i = 0; i < names.Count; i++) starts[i + 1] = starts[i] + Encoding.UTF8.GetByteCount(names[i]);
        long text = 48, named = text + (starts[^1] + 8 & ~7), called = named + 8L * names.Count, numbered = called + 16L * calls.Count, total = numbered + 4L * names.Count;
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
            (*(uint*)memory, *(uint*)(memory + 4), *(uint*)(memory + 8)) = ((uint)starts[^1], (uint)names.Count, (uint)calls.Count);
            (*(nint*)(memory + 16), *(nint*)(memory + 24), *(nint*)(memory + 32)) = ((nint)(memory + text), (nint)(memory + named), (nint)(memory + called));
            *(nint*)(memory + 40) = (nint)(memory + numbered);
            var answer = ((delegate* unmanaged<nint, nint, long>)made.Value.Cycles)((nint)memory, made.Value.System);
            if (answer < 0) {
                throw new InvalidOperationException($"the search for cycles of calls refused {names.Count:N0} names and {calls.Count:N0} calls (it answered {answer}): a name stands twice among them, or the system gave no memory");
            }
            for (var i = 0; i < names.Count; i++) numbers[i] = (int)*(uint*)(memory + numbered + 4 * i);
            return numbers;
        } finally {
            NativeMemory.Free(memory);
        }
    }

    /// <summary>
    /// The answers that making the code of <paramref name="seed"/> asks of the search, for both conventions by which a caller enters it, as the text that
    /// <c>src/compiler/seed/front.cycles</c> holds: a line for each name on a cycle, with the number of its cycle and of the one that is left without the calls of
    /// counted names, a tab between them, in the order of the names. A name gets the same line whichever question brings it up; if two questions disagree
    /// about one, the answers cannot be kept by name, and this says so.
    /// </summary>
    public static string Asked(string seed) {
        var module = Pir.Parser.Parse(seed);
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
                var entered = module with { Functions = module.Functions.Select(f => Called.Contains(f.Name) ? f with { Inbound = convention } : f).ToArray() };
                Linker.Compile(entered, Called.Select(c => Thunks.Inbound(c).Name), true);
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
        var whole = Inliner.Run(Linker.Merge([first, .. made.Modules.Values.Where(m => m.Name != "Front" && m.Pir is not null).OrderBy(m => m.Name, StringComparer.Ordinal).Select(m => m.Pir!)]), Called);
        return Printer.Print(whole);
    }

    /// <summary>The keywords of <c>src/compiler/grammar.puck</c> that have one of the roles in <paramref name="role"/> (the bits of its <c>Role</c>), in the table's order.</summary>
    public static string[] Keywords(uint role) => [.. made.Value.Keywords.Where((_, id) => (made.Value.Roles[id] & role) != 0)];

    /// <summary>The spelling of the keyword with the number <paramref name="id"/>.</summary>
    internal static string Keyword(int id) => made.Value.Keywords[id];

    // ---- the numbers of a program

    /// <summary>One value that sources write: how often, and each spelling of it with how often that one is written.</summary>
    /// <param name="Shape">The shape of the value as <c>Numbers.shape</c> gives it: 0 for 0, 1 for 1, 2 for another single bit, 3 for every bit below one, 4 for none of these.</param>
    public sealed record Number(ulong Value, int Count, IReadOnlyList<(string Spelling, int Count)> Ways, int Shape = 4);

    /// <summary>The numbers that sources write, from the most written value on, with how many have a fraction and how many whole ones 64 bits do not hold; neither is among the rows.</summary>
    /// <param name="Shapes">How many of the numbers are 0, are 1, are another single bit, are every bit below one, and are none of these, in that order.</param>
    public sealed record Numbers(IReadOnlyList<Number> Rows, int Written, int Fractions, int Wide, IReadOnlyList<int> Shapes);

    /// <summary><c>Front.Tally</c>, and the <c>Numbers.Row</c> and <c>Numbers.Way</c> of its lists.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Tallied { public Tree.Arena Arena; public Tree.View Rows, Ways; public fixed int Shapes[5]; public Tree.View Pool; public int Written, Fractions, Wide; }
    readonly record struct Row(ulong Value, int Count, int First, int Ways, byte Shape);
    readonly record struct Way(int Text, int Length, int Count);

    /// <summary>
    /// Counts the numbers that <paramref name="sources"/> write by what they are worth, so that <c>64</c>, <c>0x40</c> and <c>1 &lt;&lt; 6</c> are one number written
    /// three ways. The gathering and the counting are <c>src/compiler/numbers.puck</c>; this reads the rows. Sources with a mistake are left out and counted.
    /// </summary>
    public static Numbers Count(IReadOnlyList<Source> sources, out int unread) {
        var trees = sources.Select(s => new Diagnostics() is var told && Parse(s, told) is var tree && !told.Any ? tree : null).OfType<Tree>().ToArray();
        unread = sources.Count - trees.Length;
        fixed (nint* files = trees.Select(t => t.File).ToArray()) {
            var counted = Counted(((delegate* unmanaged<nint, uint, nint, nint>)made.Value.Count)((nint)files, (uint)trees.Length, made.Value.System), true);
            foreach (var tree in trees) tree.Dispose();
            return counted;
        }
    }

    /// <summary>
    /// Counts <paramref name="values"/> by value and by shape as <see cref="Count"/> counts what sources write, for numbers that have no
    /// spelling, such as those that the code holds. The counting is the same <c>Numbers.tally</c>.
    /// </summary>
    public static Numbers Tally(IReadOnlyList<ulong> values) {
        fixed (ulong* all = values.ToArray()) return Counted(((delegate* unmanaged<nint, uint, nint, nint>)made.Value.Tally)((nint)all, (uint)values.Count, made.Value.System), false);
    }

    /// <summary>Reads the <c>Front.Tally</c> at <paramref name="at"/> and closes it.</summary>
    static Numbers Counted(nint at, bool spelt) {
        if (at == 0) throw new InvalidOperationException("the system gave no memory to count the numbers in");
        var made = (Tallied*)at;
        var rows = new List<Number>();
        foreach (var row in made->Rows.Of<Row>()) {
            var spellings = new List<(string Text, int Count)>();
            foreach (var way in made->Ways.Of<Way>().Slice(row.First, spelt ? row.Ways : 0)) spellings.Add((Encoding.UTF8.GetString(made->Pool.Of<byte>().Slice(way.Text, way.Length)), way.Count));
            rows.Add(new(row.Value, row.Count, [.. spellings.OrderByDescending(s => s.Count).ThenBy(s => s.Text, StringComparer.Ordinal)], row.Shape));
        }
        var all = new Numbers(rows, made->Written, made->Fractions, made->Wide, [.. new ReadOnlySpan<int>(made->Shapes, 5)]);
        Close(at);
        return all;
    }

    // ---- sources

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
    internal static void Close(nint made) => ((delegate* unmanaged<nint, void>)Front.made.Value.Close)(made);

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
            var file = ((delegate* unmanaged<nint, uint, uint, nint, nint>)made.Value.Read)((nint)at, (uint)bytes.Length, (uint)asked, made.Value.System);
            if (file == 0) throw new Refusal("S009", $"Source file `{source.Path}` is too large or too deeply nested to read");
            var tree = new Tree(source, file, chars);
            tree.Tell(diagnostics);
            return tree;
        }
    }
}
