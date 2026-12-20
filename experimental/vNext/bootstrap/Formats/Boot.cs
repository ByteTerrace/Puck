namespace Puck.Formats;

/// <summary>Why the stub calls <c>run</c> (spec/abi.md §1).</summary>
public enum BootReason : uint { Fresh = 1, Restart = 2, Switch = 3 }

/// <summary>A plan a world switches to at a tick, scheduled at boot (a replay's hot update, spec/abi.md §1).</summary>
public sealed record BootSwitch(ulong Tick, Digest Plan) {
    public const int Size = 8 + 32;
}

/// <summary>
/// A world the node runs: which it is, the plan it starts from, a recording its seats play (zero: devices),
/// the switches scheduled for it, ticks ascending, the checkpoint it resumes from (zero: its plan's genesis), and the one that continued,
/// which it resumes from when the first is damaged or refused (zero: none).
/// </summary>
public sealed record BootWorld(Identity Of, Digest Plan, Digest Recording) {
    public const int Size = 32 + 32 + Identity.Size + 32 + 32 + 4 + 4;
    public Seq<BootSwitch> Switches { get; init; } = Seq<BootSwitch>.Empty;
    public Digest Checkpoint { get; init; } = Digest.Zero;
    public Digest Older { get; init; } = Digest.Zero;
}

/// <summary>The boot record: what the stub tells the node when it calls <c>run</c> (spec/abi.md §1).</summary>
public sealed record Boot(BootReason Reason, uint RunOrdinal, ulong Sequence, Digest Manifest, Digest NodePlan, Seq<BootWorld> Worlds) {
    public const uint Version = 4;
    public const int HeaderSize = 104;
    /// <summary>Whether each world of devices keeps what its seats do, and stores it as a recording when the node ends.</summary>
    public bool Record { get; init; }
    /// <summary>Whether the first world takes each plan that a composer writes beside it.</summary>
    public bool Follow { get; init; }
    /// <summary>How many ticks the first world takes, with no clock, before the node ends; 0 until it is quit.</summary>
    public ulong Ticks { get; init; }

    public byte[] Encode() {
        var switches = Worlds.Sum(x => x.Switches.Count);
        var w = new ByteWriter().U32(Version).U32((uint)(HeaderSize + (BootWorld.Size * Worlds.Count) + (BootSwitch.Size * switches))).U32((uint)Reason).U32(RunOrdinal)
            .U64(Sequence).D(Manifest).D(NodePlan).U32(Worlds.Count).U32((Record ? 1u : 0) | (Follow ? 2u : 0)).U64(Ticks);
        var first = 0;
        foreach (var x in Worlds) {
            w.D(x.Plan).D(x.Recording).Bytes(x.Of.Encode()).D(x.Checkpoint).D(x.Older).U32(x.Switches.Count).U32(first);
            first += x.Switches.Count;
        }
        foreach (var s in Worlds.SelectMany(x => x.Switches)) {
            w.U64(s.Tick).D(s.Plan);
        }
        return w.ToArray();
    }
}
