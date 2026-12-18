using System.Text;

namespace Puck.Formats;

/// <summary>Why the stub calls <c>run</c> (spec/abi.md §1).</summary>
public enum BootReason : uint { Fresh = 1, Restart = 2, Switch = 3 }

/// <summary>A world the node runs: its family, the plan it starts from, its identity, and a recording its seats play (zero: devices).</summary>
public sealed record BootWorld(string Family, Digest Plan, Digest World, Digest Recording) {
    public const int MostFamily = 64;
    public const int Size = 32 + 32 + 32 + 4 + MostFamily + 4;
}

/// <summary>The boot record: what the stub tells the node when it calls <c>run</c> (spec/abi.md §1).</summary>
public sealed record Boot(BootReason Reason, uint RunOrdinal, ulong Sequence, Digest Manifest, Digest NodePlan, Seq<BootWorld> Worlds) {
    public const uint Version = 1;
    public const int HeaderSize = 96;

    public byte[] Encode() {
        var w = new ByteWriter().U32(Version).U32(HeaderSize + (BootWorld.Size * Worlds.Count)).U32((uint)Reason).U32(RunOrdinal)
            .U64(Sequence).D(Manifest).D(NodePlan).U32(Worlds.Count).U32(0);
        foreach (var x in Worlds) {
            var family = Encoding.UTF8.GetBytes(x.Family);
            w.D(x.Plan).D(x.World).D(x.Recording).U32(family.Length).Bytes(family).Zeros(BootWorld.MostFamily - family.Length).U32(0);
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
        r.Zeros(4, "boot record's reserved word", "ABI06");
        Require(size == HeaderSize + ((ulong)BootWorld.Size * n) && size == (uint)bytes.Length, "size", size, $"{n} worlds take {HeaderSize + ((ulong)BootWorld.Size * n)} bytes, and it has {bytes.Length}");
        var worlds = new List<BootWorld>();
        for (var i = 0; i < n; i++) {
            var (from, world, recording) = (r.D("world's plan"), r.D("world's identity"), r.D("world's recording"));
            var length = r.U32("family's length");
            Require(length is >= 1 and <= BootWorld.MostFamily, $"world {i}'s family length", length, $"a family is 1 to {BootWorld.MostFamily} bytes");
            var family = Encoding.UTF8.GetString(r.Bytes((int)length, "family"));
            r.Zeros(BootWorld.MostFamily - (int)length + 4, "family's padding", "ABI06");
            Require(!world.IsZero && !from.IsZero, $"world {i}'s plan or identity", "zero", "a world has both");
            if (i > 0) {
                var (a, b) = (Encoding.UTF8.GetBytes(worlds[^1].Family), Encoding.UTF8.GetBytes(family));
                var order = a.AsSpan().SequenceCompareTo(b);
                Require(order < 0 || (order == 0 && worlds[^1].World.CompareTo(world) < 0), $"world {i}", $"'{family}'", "worlds are sorted by family, then identity, each once");
            }
            worlds.Add(new BootWorld(family, from, world, recording));
        }
        return new Boot((BootReason)reason, ordinal, sequence, manifest, plan, worlds.ToArray());
    }
}
