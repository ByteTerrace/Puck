using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The bodies one strike has met, by population index, in the order it met them: a table of
/// <see cref="WorldBodyStrike.MaxMeetings"/> elements stored inline, so the strike holds no reference to it.</summary>
[InlineArray(length: WorldBodyStrike.MaxMeetings)]
public struct WorldStrikeMeetings {
    private int m_element;
}
/// <summary>The strike a body holds: what it reaches with (<see cref="FixedStrike"/>), how far into it the body's own
/// clock has run, and the bodies it has met, each met once. It rides the body's motion section
/// (<see cref="BodyMotionSection.Strike"/>), so a checkpoint, a replay and a refused step's rewind carry it.</summary>
/// <remarks>The body's own step writes <see cref="ElapsedTicks"/> and starts a strike; the population's strike stage
/// (<see cref="WorldPopulation.ResolveStrikes"/>) is the one writer of the met table. A crossing to another world ends
/// the strike.</remarks>
public readonly struct WorldBodyStrike : IEquatable<WorldBodyStrike> {
    /// <summary>The most bodies one strike meets: past them it reports no further meeting.</summary>
    public const int MaxMeetings = 16;

    private readonly WorldStrikeMeetings m_met;

    /// <summary>Initializes a new instance of the <see cref="WorldBodyStrike"/> struct.</summary>
    /// <param name="strike">The strike, or <see langword="null"/> for none.</param>
    /// <param name="elapsedTicks">The body's engine ticks since the strike started.</param>
    /// <param name="met">The bodies it has met, at most <see cref="MaxMeetings"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="met"/> holds more than <see cref="MaxMeetings"/>.</exception>
    public WorldBodyStrike(FixedStrike? strike, ulong elapsedTicks, ReadOnlySpan<int> met) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: met.Length, other: MaxMeetings);

        Strike = strike;
        ElapsedTicks = elapsedTicks;
        MetCount = ((byte)met.Length);
        met.CopyTo(destination: m_met);
    }

    /// <summary>Gets the strike, or <see langword="null"/> when the body holds none.</summary>
    public FixedStrike? Strike { get; }
    /// <summary>Gets the body's engine ticks since the strike started.</summary>
    public ulong ElapsedTicks { get; }
    /// <summary>Gets how many bodies the strike has met.</summary>
    public byte MetCount { get; }
    /// <summary>Gets the bodies the strike has met, by population index, in the order it met them.</summary>
    [UnscopedRef]
    public ReadOnlySpan<int> Met => ((ReadOnlySpan<int>)m_met)[..MetCount];
    /// <summary>Gets whether the body holds a strike.</summary>
    public bool IsActive => (Strike is not null);
    /// <summary>Gets whether the strike can meet another body: its met table has room.</summary>
    public bool CanMeet => (MetCount < MaxMeetings);

    /// <summary>Returns whether the strike has met a body.</summary>
    /// <param name="body">The body's population index.</param>
    /// <returns><see langword="true"/> when the met table holds it.</returns>
    public bool HasMet(int body) => Met.Contains(value: body);
    /// <summary>Returns the strike one step of the body's own clock later: <see langword="default"/> once the step
    /// begins at or past the window's close, so the stage that read the closing step has met what it met.</summary>
    /// <param name="stepTicks">The body's engine ticks this step.</param>
    /// <returns>The advanced strike.</returns>
    public WorldBodyStrike Advance(ulong stepTicks) => ((Strike is not { } strike) || (ElapsedTicks >= strike.EndTicks))
        ? default
        : new(elapsedTicks: Math.Min(val1: (ElapsedTicks + stepTicks), val2: strike.EndTicks), met: Met, strike: strike);
    /// <summary>Returns the strike with one more body met.</summary>
    /// <param name="body">The body's population index.</param>
    /// <returns>The strike; this one when its met table is full or already holds the body.</returns>
    public WorldBodyStrike WithMet(int body) {
        if (!CanMeet || HasMet(body: body)) { return this; }

        Span<int> met = stackalloc int[MaxMeetings];

        Met.CopyTo(destination: met);
        met[MetCount] = body;
        return new(elapsedTicks: ElapsedTicks, met: met[..(MetCount + 1)], strike: Strike);
    }

    /// <inheritdoc/>
    public bool Equals(WorldBodyStrike other) =>
        (Nullable.Equals(n1: Strike, n2: other.Strike) && (ElapsedTicks == other.ElapsedTicks) && Met.SequenceEqual(other: other.Met));
    /// <inheritdoc/>
    public override bool Equals(object? obj) => ((obj is WorldBodyStrike other) && Equals(other: other));
    /// <inheritdoc/>
    public override int GetHashCode() {
        var hash = new HashCode();

        hash.Add(value: Strike);
        hash.Add(value: ElapsedTicks);
        foreach (var body in Met) { hash.Add(value: body); }
        return hash.ToHashCode();
    }
    /// <summary>Returns whether two strikes are equal.</summary>
    /// <param name="left">The first strike.</param>
    /// <param name="right">The second strike.</param>
    /// <returns><see langword="true"/> when they hold the same strike, clock and met table.</returns>
    public static bool operator ==(WorldBodyStrike left, WorldBodyStrike right) => left.Equals(other: right);
    /// <summary>Returns whether two strikes differ.</summary>
    /// <param name="left">The first strike.</param>
    /// <param name="right">The second strike.</param>
    /// <returns><see langword="true"/> when they differ.</returns>
    public static bool operator !=(WorldBodyStrike left, WorldBodyStrike right) => !left.Equals(other: right);

    internal static void Write(WireWriter writer, in WorldBodyStrike value) {
        writer.WriteBoolean(value: value.IsActive);
        if (value.Strike is not { } strike) { return; }

        writer.WriteString(value: strike.Name);
        writer.WriteFixed(value: strike.Radius);
        writer.WriteFixedVector(value: strike.From);
        writer.WriteFixedVector(value: strike.To);
        writer.WriteFixedVector(value: strike.Arc);
        writer.WriteFixed(value: strike.Yaw);
        writer.WriteByte(value: ((byte)strike.Curve));
        writer.WriteUInt64(value: strike.StartupTicks);
        writer.WriteUInt64(value: strike.ActiveTicks);
        writer.WriteUInt64(value: value.ElapsedTicks);
        writer.WriteByte(value: value.MetCount);
        foreach (var body in value.Met) { writer.WriteInt32(value: body); }
    }
    // The bytes Write writes: the active flag, then an active strike's name, lanes, curve, clocks and met table.
    internal static int Size(in WorldBodyStrike value) => ((value.Strike is { } strike)
        ? (1 + WireRecordSupport.StringSize(value: strike.Name) + (2 * sizeof(long)) + (3 * Vector) + 1 + (3 * sizeof(ulong)) + 1 + (value.MetCount * sizeof(int)))
        : 1);
    private const int Vector = (3 * sizeof(long));

    internal static WorldBodyStrike Read(ref WireReader reader) {
        if (!reader.ReadBoolean()) { return default; }

        var name = reader.ReadString(field: "strike name");
        var radius = reader.ReadFixed();
        var from = reader.ReadFixedVector();
        var to = reader.ReadFixedVector();
        var arc = reader.ReadFixedVector();
        var yaw = reader.ReadFixed();
        var curve = ((BodyMotionCurve)reader.ReadByte());
        var startup = reader.ReadUInt64();
        var active = reader.ReadUInt64();
        var elapsed = reader.ReadUInt64();
        var count = reader.ReadByte();

        if ((count > MaxMeetings) || !Enum.IsDefined(value: curve) || (active == 0UL) || (radius <= FixedQ4816.Zero) || (startup > (ulong.MaxValue - active))) {
            reader.Fail(detail: "invalid strike continuation", refusal: WireRefusal.PayloadMalformed);
            return default;
        }

        Span<int> met = stackalloc int[MaxMeetings];

        for (var index = 0; (index < count); index++) {
            met[index] = reader.ReadInt32();
        }
        return new(
            elapsedTicks: elapsed,
            met: met[..count],
            strike: new FixedStrike(ActiveTicks: active, Arc: arc, Curve: curve, From: from, Name: name, Radius: radius, StartupTicks: startup, To: to, Yaw: yaw)
        );
    }
}

public sealed partial class WorldBody {
    private WorldBodyStrike m_strike;

    /// <summary>Gets the strike the body holds.</summary>
    public ref readonly WorldBodyStrike Strike => ref m_strike;
    /// <summary>Gets the factor the body's strikes scale by: its reach, as a timed move's travel scales.</summary>
    public FixedQ4816 StrikeReach => MotionFactor(m_tuning.Factors.Reach);

    // A strike effect starts the strike afresh: its clock at zero and nothing met, replacing the one the body held.
    private void StartStrike(FixedStrike strike) => m_strike = new(elapsedTicks: 0UL, met: [], strike: strike);
    // Runs at the top of the body's program, before its triggers, so a strike started this step begins at zero.
    private void AdvanceStrike(ulong stepTicks) {
        if (m_strike.IsActive) { m_strike = m_strike.Advance(stepTicks: stepTicks); }
    }
    // The body.where fragment: the strike, its clock, what it met and its predicted sweep's box from this pose over what is
    // left of its window, sampled in eighths of the window.
    private string DescribeStrike() {
        if (m_strike.Strike is not { } strike) { return string.Empty; }

        var horizon = (strike.EndTicks - Math.Min(val1: m_strike.ElapsedTicks, val2: strike.EndTicks));
        var step = Math.Max(val1: 1UL, val2: ((strike.ActiveTicks + 7UL) / 8UL));
        Span<FixedStrikeCapsule> capsules = stackalloc FixedStrikeCapsule[FixedStrike.SweepCapacity(horizonTicks: horizon, stepTicks: step)];
        var written = strike.Sweep(bounds: out var bounds, capsules: capsules, elapsedTicks: m_strike.ElapsedTicks, horizonTicks: horizon,
            orientation: m_orientation, position: m_position, reach: StrikeReach, stepTicks: step);
        var sweep = ((written == 0)
            ? "none"
            : string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{new VectorText(decimals: 2, padded: false, value: bounds.Minimum.ToVector3())}..{new VectorText(decimals: 2, padded: false, value: bounds.Maximum.ToVector3())}"));

        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $" strike={strike.Name} at={((double)FixedTickConversion.SecondsOf(ratePerSecond: FixedTickConversion.TicksPerSecond, ticks: m_strike.ElapsedTicks)):0.###}s met=[{string.Join(separator: ',', values: m_strike.Met.ToArray())}] sweep={sweep}");
    }
    /// <summary>Records that the body's strike met another body. The population's strike stage is the one caller.</summary>
    /// <param name="body">The met body's population index.</param>
    internal void NoteStrikeMet(int body) => m_strike = m_strike.WithMet(body: body);
}
