using System.Text;

namespace Puck.Formats;

/// <summary>Why the stub calls <c>run</c> (spec/abi.md §1).</summary>
public enum BootReason : uint { Fresh = 1, Restart = 2, Switch = 3 }

/// <summary>A plan a world switches to at a tick, scheduled at boot (a replay's hot update, spec/abi.md §1).</summary>
public sealed record BootSwitch(ulong Tick, Digest Plan) {
    public const int Size = 8 + 32;
}

/// <summary>
/// A world the node runs: its family, the plan it starts from, its identity, a recording its seats play (zero: devices),
/// the switches scheduled for it, ticks ascending, the checkpoint it resumes from (zero: its plan's genesis), and the one that continued,
/// which it resumes from when the first is damaged or refused (zero: none).
/// </summary>
public sealed record BootWorld(string Family, Digest Plan, Digest World, Digest Recording) {
    public const int MostFamily = 64;
    public const int Size = 32 + 32 + 32 + 4 + MostFamily + 4;
    public Seq<BootSwitch> Switches { get; init; } = Seq<BootSwitch>.Empty;
    public Digest Checkpoint { get; init; } = Digest.Zero;
    public Digest Older { get; init; } = Digest.Zero;
    /// <summary>The bytes after every world's switches, for each world.</summary>
    public const int Trailer = 2 * Digest.Size;
}

/// <summary>The boot record: what the stub tells the node when it calls <c>run</c> (spec/abi.md §1).</summary>
public sealed record Boot(BootReason Reason, uint RunOrdinal, ulong Sequence, Digest Manifest, Digest NodePlan, Seq<BootWorld> Worlds) {
    public const uint Version = 2;
    public const int HeaderSize = 96;
    /// <summary>Whether each world of devices keeps what its seats do, and stores it as a recording when the node ends.</summary>
    public bool Record { get; init; }

    public byte[] Encode() {
        var switches = Worlds.Sum(x => x.Switches.Count);
        var w = new ByteWriter().U32(Version).U32((uint)(HeaderSize + ((BootWorld.Size + BootWorld.Trailer) * Worlds.Count) + (BootSwitch.Size * switches))).U32((uint)Reason).U32(RunOrdinal)
            .U64(Sequence).D(Manifest).D(NodePlan).U32(Worlds.Count).U32(Record ? 1u : 0);
        foreach (var x in Worlds) {
            var family = Encoding.UTF8.GetBytes(x.Family);
            w.D(x.Plan).D(x.World).D(x.Recording).U32(family.Length).Bytes(family).Zeros(BootWorld.MostFamily - family.Length).U32((uint)x.Switches.Count);
        }
        foreach (var s in Worlds.SelectMany(x => x.Switches)) {
            w.U64(s.Tick).D(s.Plan);
        }
        foreach (var x in Worlds) {
            w.D(x.Checkpoint).D(x.Older);
        }
        return w.ToArray();
    }

    static Refusal Bad(string field, object value, string why) =>
        new("ABI06", $"the boot record's {field} is {value}, but {why}; the stub and node disagree on it, so restart into a stub of the same release");

    static void Require(bool ok, string field, object value, string why) {
        if (!ok) {
            throw Bad(field, value, why);
        }
    }

    public static Boot Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "ABI06", "boot record");
        var version = r.U32("version");
        Require(version == Version, "version", version, $"this node reads version {Version}");
        var size = r.U32("size");
        var reason = r.U32("reason");
        Require(reason is >= 1 and <= 3, "reason", reason, "it is 1 (fresh), 2 (restart) or 3 (switch)");
        var ordinal = r.U32("run ordinal");
        var sequence = r.U64("sequence");
        var (manifest, plan) = (r.D("manifest"), r.D("node plan"));
        var n = r.U32("world count");
        var flags = r.U32("flags");
        Require(flags <= 1, "flags", flags, "only bit 0 (record) is defined");
        var worlds = new List<BootWorld>();
        var counts = new List<uint>();
        for (var i = 0; i < n; i++) {
            var (from, world, recording) = (r.D("world's plan"), r.D("world's identity"), r.D("world's recording"));
            var length = r.U32("family's length");
            Require(length is >= 1 and <= BootWorld.MostFamily, $"world {i}'s family length", length, $"a family is 1 to {BootWorld.MostFamily} bytes");
            var family = Encoding.UTF8.GetString(r.Bytes((int)length, "family"));
            r.Zeros(BootWorld.MostFamily - (int)length, "family's padding", "ABI06");
            counts.Add(r.U32("world's switch count"));
            Require(!world.IsZero && !from.IsZero, $"world {i}'s plan or identity", "zero", "a world has both");
            if (i > 0) {
                var (a, b) = (Encoding.UTF8.GetBytes(worlds[^1].Family), Encoding.UTF8.GetBytes(family));
                var order = a.AsSpan().SequenceCompareTo(b);
                Require(order < 0 || (order == 0 && worlds[^1].World.CompareTo(world) < 0), $"world {i}", $"'{family}'", "worlds are sorted by family, then identity, each once");
            }
            worlds.Add(new BootWorld(family, from, world, recording));
        }
        ulong total = 0;
        foreach (var c in counts) {
            total += c;
        }
        var whole = HeaderSize + ((ulong)(BootWorld.Size + BootWorld.Trailer) * n) + ((ulong)BootSwitch.Size * total);
        Require(size == whole && size == (uint)bytes.Length, "size", size, $"{n} worlds and {total} switches take {whole} bytes, and it has {bytes.Length}");
        for (var i = 0; i < n; i++) {
            var switches = new List<BootSwitch>();
            for (var k = 0; k < counts[i]; k++) {
                var (tick, target) = (r.U64("switch's tick"), r.D("switch's plan"));
                Require(tick > (switches.Count == 0 ? 0 : switches[^1].Tick), $"world {i}'s switch {k}", $"at tick {tick}", "a world's switches are at ticks above 0, ascending, each once");
                Require(!target.IsZero, $"world {i}'s switch {k}'s plan", "zero", "a switch names its plan");
                switches.Add(new BootSwitch(tick, target));
            }
            worlds[i] = worlds[i] with { Switches = switches.ToArray() };
        }
        for (var i = 0; i < n; i++) {
            worlds[i] = worlds[i] with { Checkpoint = r.D("world's checkpoint"), Older = r.D("world's older checkpoint") };
            Require(!worlds[i].Checkpoint.IsZero || worlds[i].Older.IsZero, $"world {i}'s older checkpoint", worlds[i].Older, "a world with no checkpoint has no older one");
        }
        return new Boot((BootReason)reason, ordinal, sequence, manifest, plan, worlds.ToArray()) { Record = flags == 1 };
    }
}
