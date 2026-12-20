namespace Puck.Formats;

/// <summary>The launcher's paired install record (spec/release.md §4).</summary>
public sealed record InstallRecord {
    public sealed record World(Identity Of, Digest Newer = default, Digest Older = default, Digest Aside = default);

    const int Most = 120;
    public const int HeaderSize = 312, Size = HeaderSize + (Most * WorldSize) + 32;
    const int WorldSize = Identity.Size + (3 * 32);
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
    public Seq<World> Worlds { get; init; } = Seq<World>.Empty;

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Hash.Tag("puck.install.v2")).U64(Number).U64(Sequence).U64(TriedSequence).U32(Attempts).U32(Worlds.Count);
        foreach (var (text, room) in new[] { (Channel, 40), (Server, 64) }) w.Ascii(text).Zeros(room - text.Length);
        foreach (var d in new[] { Active, Previous, Trial, Manifest, Tried }) w.D(d);
        foreach (var x in Worlds) w.Bytes(x.Of.Encode()).D(x.Newer).D(x.Older).D(x.Aside);
        w.Zeros((Most - Worlds.Count) * WorldSize);
        return w.D(Digest.Of(w.ToArray())).ToArray();
    }

    /// <summary>The record in these bytes, or null where they are not one, whole.</summary>
    public static InstallRecord? Read(byte[]? bytes) {
        if (bytes?.Length != Size || Digest.Of(bytes.AsSpan(..^32)) != new Digest(bytes.AsSpan(^32..))) return null;
        var r = new ByteReader(bytes, "REL17", "install record");
        Require.That(r.Bytes(16, "tag").SequenceEqual(Hash.Tag("puck.install.v2")), "REL17", "unsupported install record version");
        var (number, sequence, tried, attempts, count) = (r.U64("number"), r.U64("sequence"), r.U64("tried"), r.U32("attempts"), r.U32("count"));
        string Text(ref ByteReader from, int room) => System.Text.Encoding.ASCII.GetString(from.Bytes(room, "text")).TrimEnd('\0');
        Require.That(count <= Most, "REL17", "too many worlds in the record");
        var channel = Text(ref r, 40);
        var server = Text(ref r, 64);
        var (active, previous, trial, manifest, triedName) = (r.D("active"), r.D("previous"), r.D("trial"), r.D("manifest"), r.D("tried"));
        var worlds = new World[count];
        for (var i = 0; i < count; i++) worlds[i] = new(Identity.Read(ref r), r.D("newer"), r.D("older"), r.D("aside"));
        r.Zeros((Most - (int)count) * WorldSize, "the worlds it has not", "REL17");
        return new() {
            Number = number, Sequence = sequence, TriedSequence = tried, Attempts = attempts, Channel = channel, Server = server,
            Active = active, Previous = previous, Trial = trial, Manifest = manifest, Tried = triedName, Worlds = worlds,
        };
    }

    /// <summary>The newer of two copies, where one is whole.</summary>
    public static InstallRecord? Newest(byte[]? a, byte[]? b) {
        var x = Read(a);
        var y = Read(b);
        if (x == null) return y;
        if (y == null) return x;
        Require.That(x.Number != y.Number || a.AsSpan().SequenceEqual(b), "REL17", "conflicting copies of the install record");
        return x.Number >= y.Number ? x : y;
    }

    public static string[] Files(string store) => [.. Copies.Select(c => Path.Combine(store, c))];

    /// <summary>One file's bytes as they lie there, beside a program that has it open; null where there is none.</summary>
    public static byte[]? Bytes(string file) {
        if (!File.Exists(file)) return null;
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[f.Length];
        f.ReadExactly(bytes);
        return bytes;
    }

    public static InstallRecord Of(string store) => Files(store).Select(Bytes).ToArray() is var both && Newest(both[0], both[1]) is { } r ? r : throw new Refusal("REL17", $"no whole install record in {store}");

    public void Write(string store) {
        foreach (var file in Files(store)) File.WriteAllBytes(file, Encode());
    }
}
