namespace Puck.Formats;

/// <summary>Identifies why the stub invoked the node's <c>run</c> entry point.</summary>
public enum BootReason : uint { Fresh = 1, Restart = 2, Switch = 3 }

/// <summary>Schedules a plan switch at boot for the specified simulation tick.</summary>
public sealed record BootSwitch(ulong Tick, Digest Plan) {
    public const int Size = 8 + 32;
}

/// <summary>
/// Describes a world started by the node: identity, initial plan, optional input recording, scheduled switches, and checkpoints.
/// </summary>
/// <remarks>
/// A zero <see cref="Recording"/> reads live devices. Switches are ordered by ascending tick. A zero <see cref="Checkpoint"/> starts from genesis;
/// <see cref="Older"/> is the fallback checkpoint if <see cref="Checkpoint"/> is damaged or refused (zero for none).
/// </remarks>
public sealed record BootWorld(Identity Of, Digest Plan, Digest Recording) {
    public const int Size = 32 + 32 + Identity.Size + 32 + 32 + 4 + 4;
    public Seq<BootSwitch> Switches { get; init; } = Seq<BootSwitch>.Empty;
    public Digest Checkpoint { get; init; } = Digest.Zero;
    public Digest Older { get; init; } = Digest.Zero;
}

/// <summary>Represents the v5 boot record passed from the stub to the node on startup.</summary>
public sealed record Boot(BootReason Reason, uint RunOrdinal, ulong Sequence, Digest Manifest, Digest NodePlan, Seq<BootWorld> Worlds) {
    public const uint Version = 5;
    public const int HeaderSize = 112;
    /// <summary>Gets whether device-driven worlds record seat inputs and store a recording on exit.</summary>
    public bool Record { get; init; }
    /// <summary>Gets whether each world checks for new plans from the composer.</summary>
    public bool Follow { get; init; }
    /// <summary>Gets how many unthrottled ticks the fastest world runs before exiting (<c>0</c> runs until quit).</summary>
    public ulong Ticks { get; init; }
    /// <summary>Gets how many frames the window draws, without waiting for the display, before the node exits (<c>0</c> runs until quit).</summary>
    public ulong Frames { get; init; }

    public byte[] Encode() {
        var switches = Worlds.Sum(x => x.Switches.Count);
        var w = new ByteWriter().U32(Version).U32((uint)(HeaderSize + (BootWorld.Size * Worlds.Count) + (BootSwitch.Size * switches))).U32((uint)Reason).U32(RunOrdinal)
            .U64(Sequence).D(Manifest).D(NodePlan).U32(Worlds.Count).U32((Record ? 1u : 0) | (Follow ? 2u : 0)).U64(Ticks).U64(Frames);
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
