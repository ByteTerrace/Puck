using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The lexer, parser and formatter, which are written in Puck (<c>src/compiler</c>). They run as machine code in this process,
/// made at the first use from the seed: the PIR of those modules as the compiler before this one made it, kept in
/// <c>src/compiler/seed/front.pir</c> and renewed by <c>puckc seed</c>.
/// </summary>
public static unsafe class Front {
    /// <summary>The functions of <c>src/compiler/front.puck</c> that this class calls.</summary>
    static readonly string[] Called = ["read", "keyword", "numbers", "tally"];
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

    sealed record Made(Mapped Code, nint Read, string[] Keywords, uint[] Roles, nint Numbers, nint Tally);

    static readonly Lazy<Made> made = new(() => {
        if (!(Avx2.IsSupported && Bmi2.X64.IsSupported && Fma.IsSupported && Lzcnt.X64.IsSupported)) {
            throw new PlatformNotSupportedException("puckc reads sources with code that needs a 64-bit x86 processor with AVX2, BMI2, FMA and LZCNT (spec/abi.md §1)");
        }
        var (code, at) = Kept() ?? Compiled();
        var keyword = (delegate* unmanaged<long, nint, long>)(code.Base + at[1]);
        var (words, roles) = (new List<string> { "" }, new List<uint> { 0 });
        var room = stackalloc byte[20];
        for (var id = 1; keyword(id, (nint)room) is > 0 and var length; id++) {
            words.Add(Encoding.ASCII.GetString(room, (int)length));
            roles.Add(*(uint*)(room + 16));
        }
        return new Made(code, code.Base + at[0], [.. words], [.. roles], at[2] < 0 ? 0 : code.Base + at[2], at[3] < 0 ? 0 : code.Base + at[3]);
    });

    /// <summary>What begins the file of kept machine code, and changes with its form.</summary>
    static ReadOnlySpan<byte> Mark => "puck front 2\n"u8;

    /// <summary>
    /// Where this compiler keeps the machine code of its front end between processes, in the user's own data beside the copy of puckc that
    /// stands ready: making it from the seed takes over a second, and a command that formats one file should not wait for that. Null for a user without such a place.
    /// </summary>
    static string? Place => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create) is { Length: > 0 } data
        ? Path.Combine(data, "puckc", CompilerIdentity.Running.ToString(), "front.code") : null;

    /// <summary>The code, and where each function of <see cref="Called"/> is entered in it.</summary>
    static (Mapped Code, int[] At) Compiled() {
        // A seed from before a function was added has none of it: puckc still reads with such a seed, so that `puckc seed` can make the next one.
        var seed = Pir.Parser.Parse(Seed);
        string[] there = [.. Called.Where(c => seed.Functions.Any(f => f.Name == c))];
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

    /// <summary>The code that an earlier process of this same compiler kept, if the file is whole.</summary>
    static (Mapped Code, int[] At)? Kept() {
        try {
            if (Place is not { } place || !File.Exists(place)) return null;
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

    static string Seeded() {
        using var from = typeof(Front).Assembly.GetManifestResourceStream("front.pir")
            ?? throw new InvalidOperationException("puckc was built without src/compiler/seed/front.pir");
        using var reader = new StreamReader(from, Encoding.UTF8);
        return reader.ReadToEnd();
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

    /// <summary>One value that sources write: how often, and each spelling of it with how often that one is written.</summary>
    /// <param name="Shape">The shape of the value as <c>Numbers.shape</c> gives it: 0 for 0, 1 for 1, 2 for another single bit, 3 for every bit below one, 4 for none of these.</param>
    public sealed record Number(ulong Value, int Count, IReadOnlyList<(string Spelling, int Count)> Ways, int Shape = 4);

    /// <summary>The numbers that sources write, from the most written value on, with how many have a fraction and how many whole ones 64 bits do not hold; neither is among the rows.</summary>
    /// <param name="Shapes">How many of the numbers are 0, are 1, are another single bit, are every bit below one, and are none of these, in that order.</param>
    public sealed record Numbers(IReadOnlyList<Number> Rows, int Written, int Fractions, int Wide, IReadOnlyList<int> Shapes);

    /// <summary>
    /// Counts the numbers that <paramref name="sources"/> write by what they are worth, so that <c>64</c>, <c>0x40</c> and <c>1 &lt;&lt; 6</c> are one number written
    /// three ways. The gathering and the counting are <c>src/compiler/numbers.puck</c>; this gives it memory and reads the rows. Sources with a mistake are left out and counted.
    /// </summary>
    public static Numbers Count(IReadOnlyList<Source> sources, out int unread) {
        const int Written = 24;
        if (made.Value.Numbers == 0 || made.Value.Tally == 0) {
            throw new InvalidOperationException("this puckc was built with a seed from before src/compiler/numbers.puck: run `puckc seed` and build again");
        }
        long bytes = sources.Sum(s => (long)Encoding.UTF8.GetByteCount(s.Text));
        var (listRoom, poolRoom) = ((uint)Math.Min(bytes / 2 + 1024, 50_000_000), (uint)Math.Min(bytes * 2 + 1024, uint.MaxValue));
        var list = (byte*)NativeMemory.AllocZeroed(listRoom, Written);
        var pool = (byte*)NativeMemory.AllocZeroed(poolRoom);
        uint used = 0, filled = 0, fractions = 0, wide = 0;
        var skipped = 0;
        try {
            foreach (var source in sources) {
                var told = new Diagnostics();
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
            }
            unread = skipped;
            return Tallied(list, used, pool, fractions, wide);
        } finally {
            NativeMemory.Free(list);
            NativeMemory.Free(pool);
        }
    }

    /// <summary>
    /// Counts <paramref name="values"/> by value and by shape as <see cref="Count"/> counts what sources write, for numbers that have no
    /// spelling, such as those that the code holds. The counting is the same <c>Numbers.tally</c>.
    /// </summary>
    public static Numbers Tally(IReadOnlyList<ulong> values) {
        const int Written = 24;
        var list = (byte*)NativeMemory.AllocZeroed((nuint)Math.Max(values.Count, 1), Written);
        try {
            for (var i = 0; i < values.Count; i++) {
                // The value stands for its spelling too, so that equal values are one way of writing.
                (*(ulong*)(list + Written * i), *(ulong*)(list + Written * i + 8)) = (values[i], values[i]);
            }
            return Tallied(list, (uint)values.Count, null, 0, 0);
        } finally {
            NativeMemory.Free(list);
        }
    }

    /// <summary>Counts a list of <c>Numbers.Written</c> and reads the rows. Without a <paramref name="pool"/> the numbers have no spellings.</summary>
    static Numbers Tallied(byte* list, uint used, byte* pool, uint fractions, uint wide) {
        const int Row = 24, Way = 12;
        if (made.Value.Tally == 0) {
            throw new InvalidOperationException("this puckc was built with a seed from before src/compiler/numbers.puck: run `puckc seed` and build again");
        }
        // One block: the table, then the four buffers to sort in, the rows and the ways, each as long as the list.
        long n = used;
        var scratch = (byte*)NativeMemory.AllocZeroed((nuint)(128 + n * (8 + 4 + 8 + 4 + Row + Way) + 64));
        try {
            byte* keys = scratch + 128, ids = keys + n * 8, room = ids + n * 4, roomIds = room + n * 8, rows = roomIds + n * 4, ways = rows + n * Row;
            *(nint*)scratch = (nint)list;
            (*(nint*)(scratch + 8), *(nint*)(scratch + 16), *(nint*)(scratch + 24), *(nint*)(scratch + 32), *(nint*)(scratch + 40), *(nint*)(scratch + 48)) = ((nint)keys, (nint)ids, (nint)room, (nint)roomIds, (nint)rows, (nint)ways);
            (*(uint*)(scratch + 56), *(uint*)(scratch + 60), *(uint*)(scratch + 64)) = (used, used, used);
            if (((delegate* unmanaged<nint, long>)made.Value.Tally)((nint)scratch) is < 0 and var refused) throw new InvalidOperationException($"the numbers could not be counted (the front end answered {refused})");
            var found = new List<Number>();
            for (var k = 0; k < *(uint*)(scratch + 68); k++) {
                var row = rows + Row * *(uint*)(ids + 4 * k);
                var (first, count) = (*(uint*)(row + 12), *(uint*)(row + 16));
                var spelt = new List<(string, int)>();
                for (var w = first; pool is not null && w < first + count; w++) {
                    var way = ways + Way * w;
                    spelt.Add((Encoding.UTF8.GetString(pool + *(uint*)way, (int)*(uint*)(way + 4)), (int)*(uint*)(way + 8)));
                }
                found.Add(new(*(ulong*)row, (int)*(uint*)(row + 8), [.. spelt.OrderByDescending(s => s.Item2).ThenBy(s => s.Item1, StringComparer.Ordinal)], row[20]));
            }
            return new(found, (int)used, (int)fractions, (int)wide, [.. Enumerable.Range(0, 5).Select(k => (int)*(uint*)(scratch + 76 + 4 * k))]);
        } finally {
            NativeMemory.Free(scratch);
        }
    }

    /// <summary>Reads <paramref name="source"/> into tokens and a tree, and tells its mistakes to <paramref name="diagnostics"/>.</summary>
    public static Tree Parse(Source source, Diagnostics diagnostics) => Read(source, diagnostics, false).Tree;

    /// <summary>The tokens of <paramref name="source"/>, for a text that is no whole file. Only the mistakes in single tokens are told.</summary>
    public static Token[] Scan(Source source, Diagnostics diagnostics) => [.. Read(source, diagnostics, false, tokensOnly: true).Tree.Tokens];

    /// <summary>The text of <paramref name="source"/> as it should be written, or <see langword="null"/> where it has a mistake, which <paramref name="diagnostics"/> then holds.</summary>
    public static string? Format(Source source, Diagnostics diagnostics) => Read(source, diagnostics, true).Formatted;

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
            long total = Table + bytes.Length + 64;
            var places = new long[Strides.Length];
            for (var k = 0; k < Strides.Length; k++) {
                places[k] = total;
                var formats = k >= FirstFormats && k < FirstFormats + Formats;
                var count = k is 2 or 5 ? MostTold * Diag : k == 18 ? MostMeant * 4 : k == 19 ? MostMeant : formats && !format || tokensOnly && k > 2 ? 0 : (long)Strides[k] * room;
                total += count + 64 & ~63L;
            }
            var (words, messages, edits) = (total, total + SaidRoom, total + SaidRoom + 2L * MostTold * SaidMessage);
            total = edits + (long)EditRoom * SaidEdit + 64;
            var memory = (byte*)NativeMemory.AllocZeroed((nuint)total);
            try {
                var table = memory;
                *(uint*)table = (uint)bytes.Length;
                *(uint*)(table + 4) = (uint)room;
                bytes.CopyTo(new Span<byte>(memory + Table, bytes.Length));
                *(nint*)(table + 8) = (nint)(memory + Table);
                for (var k = 0; k < Strides.Length; k++) *(nint*)(table + 16 + 8 * k) = (nint)(memory + places[k]);
                *(uint*)(table + 208) = tokensOnly ? 2u : format ? 1u : 0u;
                (*(nint*)(table + 296), *(nint*)(table + 304), *(nint*)(table + 312)) = ((nint)(memory + words), (nint)(memory + messages), (nint)(memory + edits));
                (*(uint*)(table + 320), *(uint*)(table + 324)) = (SaidRoom, EditRoom);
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
