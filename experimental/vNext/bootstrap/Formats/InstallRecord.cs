namespace Puck.Formats;

/// <summary>Represents the launcher's paired install record (<c>install-a</c> and <c>install-b</c>) and the entries of the index of worlds beside it (<c>spec/release.md</c> §4).</summary>
public sealed record InstallRecord {
    /// <summary>The entry of one world, paired as the record is: <c>index-a/&lt;maker&gt;/&lt;WorldId&gt;</c> and the same in <c>index-b</c>, or in <c>asleep-a</c> and <c>asleep-b</c>.</summary>
    public sealed record World(Identity Of, Digest Newer = default, Digest Older = default, Digest Aside = default) {
        public const int Size = 16 + 8 + 8 + Identity.Size + (4 * 32);
        public ulong Number { get; init; } = 1;
        /// <summary>No launch runs this world until a question wakes it.</summary>
        public bool Asleep { get; init; }
        /// <summary>The save that wrote this entry sent the world to sleep or woke it.</summary>
        public bool Moved { get; init; }

        public byte[] Encode() => Sealed(new ByteWriter().Bytes(Hash.Tag("puck.indexed.v2")).U64(Number).U32(Asleep ? 1u : 0).U32(Moved ? 1u : 0).Bytes(Of.Encode()).D(Newer).D(Older).D(Aside));

        /// <summary>Decodes an entry as <see cref="InstallRecord.Read"/> does a record.</summary>
        public static World? Read(byte[]? bytes) {
            if (!Whole(bytes, Size)) return null;
            var r = new ByteReader(bytes, "REL17", "index entry");
            Require.That(r.Bytes(16, "tag").SequenceEqual(Hash.Tag("puck.indexed.v2")), "REL17", "Invalid index entry tag, expected `puck.indexed.v2`");
            var (number, asleep, moved) = (r.U64("number"), r.U32("asleep") != 0, r.U32("moved") != 0);
            return new(Identity.Read(ref r), r.D("newer"), r.D("older"), r.D("aside")) { Number = number, Asleep = asleep, Moved = moved };
        }

        public static World? Newest(byte[]? a, byte[]? b) => InstallRecord.Newest(a, b, Read, w => w.Number);

        /// <summary>Both files below the store, with <c>?</c> for <c>a</c> and <c>b</c>.</summary>
        internal string Name => Path.Combine(Asleep ? "asleep-?" : "index-?", Of.Maker.ToString(), Of.World.ToString());

        public string[] Files(string store) => [.. "ab".Select(c => Path.Combine(store, Name.Replace('?', c)))];
    }

    public const int Size = 344;
    static readonly string[] Copies = ["install-a", "install-b"];

    public ulong Number { get; init; } = 1;
    public ulong Sequence { get; init; }
    public ulong TriedSequence { get; init; }
    public uint Attempts { get; init; }
    public string Channel { get; init; } = "test";
    public string Server { get; init; } = "";
    public Digest Active { get; init; }
    public Digest Previous { get; init; }
    public Digest Trial { get; init; }
    public Digest Manifest { get; init; }
    public Digest Tried { get; init; }
    /// <summary>The worlds of the index by family and nonce. <see cref="Encode"/> and <see cref="Read"/> leave them out.</summary>
    public Seq<World> Worlds { get; init; } = Seq<World>.Empty;

    static byte[] Sealed(ByteWriter w) => w.D(Digest.Of(w.ToArray())).ToArray();
    static bool Whole([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] byte[]? bytes, int size) => bytes?.Length == size && Digest.Of(bytes.AsSpan(..^32)) == new Digest(bytes.AsSpan(^32..));

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Hash.Tag("puck.install.v3")).U64(Number).U64(Sequence).U64(TriedSequence).U32(Attempts).U32(0);
        foreach (var (text, room) in new[] { (Channel, 40), (Server, 64) }) w.Ascii(text).Zeros(room - text.Length);
        foreach (var d in new[] { Active, Previous, Trial, Manifest, Tried }) w.D(d);
        return Sealed(w);
    }

    /// <summary>Decodes an install record from <paramref name="bytes"/>, returning <see langword="null"/> for missing bytes, wrong size or digest mismatch. Malformed fields can throw <c>REL17</c>.</summary>
    public static InstallRecord? Read(byte[]? bytes) {
        if (!Whole(bytes, Size)) return null;
        var r = new ByteReader(bytes, "REL17", "install record");
        Require.That(r.Bytes(16, "tag").SequenceEqual(Hash.Tag("puck.install.v3")), "REL17", "Invalid install record tag, expected `puck.install.v3`");
        var (number, sequence, tried, attempts) = (r.U64("number"), r.U64("sequence"), r.U64("tried"), r.U32("attempts"));
        r.Zeros(4, "unused", "REL17");
        string Text(ref ByteReader from, int room) => System.Text.Encoding.ASCII.GetString(from.Bytes(room, "text")).TrimEnd('\0');
        return new() {
            Number = number, Sequence = sequence, TriedSequence = tried, Attempts = attempts, Channel = Text(ref r, 40), Server = Text(ref r, 64),
            Active = r.D("active"), Previous = r.D("previous"), Trial = r.D("trial"), Manifest = r.D("manifest"), Tried = r.D("tried"),
        };
    }

    /// <summary>Returns the copy with the highest record number, or <see langword="null"/> if neither passes size and digest checks. Conflicting ties throw <c>REL17</c>.</summary>
    public static InstallRecord? Newest(byte[]? a, byte[]? b) => Newest(a, b, Read, r => r.Number);

    static T? Newest<T>(byte[]? a, byte[]? b, Func<byte[]?, T?> read, Func<T, ulong> number) where T : class {
        var x = read(a);
        var y = read(b);
        if (x == null) return y;
        if (y == null) return x;
        Require.That(number(x) != number(y) || a.AsSpan().SequenceEqual(b), "REL17", $"Two copies disagree at record number {number(x)}. Check both against a trusted backup.");
        return number(x) >= number(y) ? x : y;
    }

    public static string[] Files(string store) => [.. Copies.Select(c => Path.Combine(store, c))];

    /// <summary>Reads <paramref name="file"/> with shared access so concurrent writers are tolerated, returning <see langword="null"/> if missing.</summary>
    public static byte[]? Bytes(string file) {
        if (!File.Exists(file)) return null;
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[f.Length];
        f.ReadExactly(bytes);
        return bytes;
    }

    // The names of the entries of the index in store.
    static IEnumerable<string> Indexed(string store) => new[] { "index-?", "asleep-?" }.SelectMany(n => "ab".Select(c => (n, i: Path.Combine(store, n.Replace('?', c))))).Where(p => Directory.Exists(p.i))
        .SelectMany(p => Directory.EnumerateFiles(p.i, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f).Length == 64).Select(f => Path.Combine(p.n, Path.GetRelativePath(p.i, f)))).Distinct();

    /// <summary>Returns the file with the entries of the last save, which count even if they are not all in the index yet.</summary>
    public static string RoundOf(string store) => Path.Combine(store, "round");

    /// <summary>Decodes a round, or returns none for one that is missing or damaged. An entry without a newer checkpoint takes its world out of the index.</summary>
    public static World[] Round(byte[]? bytes) => Whole(bytes, Math.Max(bytes?.Length ?? 0, 48)) && bytes.AsSpan(..16).SequenceEqual(new ByteWriter().Bytes(Hash.Tag("puck.round.v2")).Zeros(2).ToArray())
        ? [.. bytes[16..^32].Chunk(World.Size).Select(e => World.Read(e)!)] : [];

    /// <summary>Reads the record of <paramref name="store"/> with every world of its index.</summary>
    public static InstallRecord Of(string store) {
        T Found<T>(T? one, string what) where T : class => one ?? throw new Refusal("REL17", $"No valid {what} found in `{store}`; restore it from a backup or restart with `--fresh`");
        var both = Files(store).Select(Bytes).ToArray();
        var round = Round(Bytes(RoundOf(store))).ToDictionary(w => w.Name, StringComparer.Ordinal);
        var worlds = Indexed(store).Union(round.Where(r => !r.Value.Newer.IsZero).Select(r => r.Key)).Select(name => {
            var copies = "ab".Select(c => Bytes(Path.Combine(store, name.Replace('?', c)))).ToArray();
            var last = round.GetValueOrDefault(name);
            return World.Newest(copies[0], copies[1]) is { } held && held.Number >= (last?.Number ?? 0) ? held : Found(last, $"index entry `{name}`");
        }).GroupBy(w => w.Of.World).Select(w => w.MaxBy(one => one.Number)!)  // One that has just moved can be in both places.
        .Where(w => w != round.GetValueOrDefault(w.Name) || !w.Newer.IsZero);
        return Found(Newest(both[0], both[1]), "install record") with { Worlds = worlds.OrderBy(w => w.Of.Family, StringComparer.Ordinal).ThenBy(w => w.Of.Nonce, StringComparer.Ordinal).ToArray() };
    }

    /// <summary>Makes <paramref name="store"/> hold this record and an index of these worlds alone. Copies that are equal already stay.</summary>
    public void Write(string store) {
        foreach (var gone in Indexed(store).Except(Worlds.Select(w => w.Name)).ToArray()) {
            foreach (var c in "ab") File.Delete(Path.Combine(store, gone.Replace('?', c)));
        }
        foreach (var (file, bytes) in Files(store).Select(f => (f, Encode())).Concat(Worlds.SelectMany(w => w.Files(store).Select(f => (f, w.Encode()))))) {
            if (Bytes(file) is { } now && now.AsSpan().SequenceEqual(bytes)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }
        File.Delete(RoundOf(store));
    }
}
