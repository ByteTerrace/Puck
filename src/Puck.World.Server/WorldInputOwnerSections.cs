using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One of an input owner's two streams (its profile, or its own presses' script stream): the complete image
/// its sources last folded to, its event order and whether it holds steady.</summary>
internal struct WorldInputOwnerStream {
    public PlayerIntent Image;
    public uint Sequence;
    public WorldInputInterval LastCapture;
    public FixedQ4816 LastOffset;
    public bool Steady;
}

/// <summary>An input owner's scalars, behind one holder: what an admission, a switch, a refusal, a calibration or a
/// restore moves, with the profile stream. The installed mapping object lives beside it; its identity is
/// <see cref="MappingId"/>, written with it.</summary>
internal struct WorldInputOwnerScalars : IVersionedSection {
    public ulong Epoch;
    public ushort MappingId;
    public FixedQ4816 Calibration;
    public ulong RefusedBatches;
    public ulong EventId;
    public ulong Step;
    public int StepEvents;
    public WorldInputOwnerStream Profile;
}

/// <summary>An input owner's script stream and the highest activation it has admitted, behind one holder.</summary>
internal struct WorldInputOwnerScript : IVersionedSection {
    public WorldInputOwnerStream Stream;
    public ulong Activation;
}

/// <summary>Where an input owner's history ring starts and how many records it holds.</summary>
internal struct WorldInputHistoryCursor : IVersionedSection {
    public int Head;
    public int Count;
}

/// <summary>One source's accepted level: what a batch, a switch or a restore writes of it. Its registration (handle,
/// channel, kind, name, binding) is fixed for the owner's life and kept beside the levels.</summary>
/// <param name="RawValue">The accepted raw level.</param>
/// <param name="Activation">The activation the level arrived under.</param>
/// <param name="AwaitingNeutral">Whether the source must report neutral before it acts again.</param>
internal readonly record struct WorldInputSourceLevel(long RawValue, ulong Activation, bool AwaitingNeutral) {
    public static WorldInputSourceLevel Of(in WorldInputSourceState state) => new(Activation: state.Activation, AwaitingNeutral: state.AwaitingNeutral, RawValue: state.RawValue);
}
