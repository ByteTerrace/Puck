using Puck.Maths;
using Puck.State.Rules;

namespace Puck.World;

/// <summary>Places a body at a cell resolved against the current anchored topology.</summary>
/// <param name="body">The addressed body.</param>
/// <param name="topology">The topology name.</param>
/// <param name="expression">The live cell ordinal.</param>
/// <param name="offset">The displacement from its centre.</param>
/// <param name="glide">Whether the body moves there as continuous motion rather than a teleport.</param>
/// <param name="roll">The roll, in radians, a teleport stands the body at.</param>
/// <param name="pitch">The pitch, in radians, a teleport stands the body at.</param>
/// <param name="frame">The placement whose composed frame the cell and the offset are read in, or
/// <see langword="null"/> for the world.</param>
/// <param name="memberTopologies">Each family index's topology when the pose names the binding's own member of a family
/// of boards (<c>topology: board[$member]</c>), <see langword="null"/> at a gap; <see langword="null"/> when it names one
/// topology.</param>
/// <param name="yaw">The yaw, in radians relative to the pose's frame, a teleport turns the body to, or
/// <see langword="null"/> to keep the body's own yaw.</param>
/// <param name="keepVelocity">Whether a teleport carries the body's velocity through the jump rather than setting it
/// down at rest.</param>
public sealed class WorldPoseCellEffect(WorldBodyRef body, string topology, CompiledProgram expression, FixedVector3 offset, bool glide = false, FixedQ4816 roll = default, FixedQ4816 pitch = default, string? frame = null, IReadOnlyList<string?>? memberTopologies = null, FixedQ4816? yaw = null, bool keepVelocity = false) : WorldFactEffect(describe: $"poseCell {topology}", reach: WorldDisclosureReach.Bodies) {
    /// <summary>Gets whether a teleport carries the body's velocity through the jump; by default it arrives at
    /// rest.</summary>
    public bool KeepVelocity { get; } = keepVelocity;
    /// <summary>The position of the cell ordinal among the sources.</summary>
    public const int CellSource = 0;
    /// <summary>The frame spelling that names the placement whose id is the swept key (<see cref="FrameEach"/>).</summary>
    public const string FrameEachSpelling = "placement:$each";

    /// <summary>Gets the addressed body.</summary>
    public WorldBodyRef Body { get; } = body;
    /// <inheritdoc/>
    public override EffectSource[] Sources { get; } = [EffectSource.Expression(kind: CellKind.Int, program: expression)];
    /// <summary>Gets the topology name, the first member's when the pose names a family member's.</summary>
    public string Topology { get; } = topology;
    /// <summary>Gets each family index's topology when the pose names the binding's own member of a family of boards,
    /// or <see langword="null"/> when it names one topology.</summary>
    public IReadOnlyList<string?>? MemberTopologies { get; } = memberTopologies;

    /// <summary>Returns the topology a firing poses on: the one topology, or the member's the binding's own family index
    /// selects.</summary>
    /// <param name="member">The family index the firing binds, or <see langword="null"/> when it binds none.</param>
    /// <returns>The topology name, or <see langword="null"/> when the binding selects no member.</returns>
    public string? TopologyFor(long? member) => ((MemberTopologies is not { } members)
        ? Topology
        : (((member is { } index) && (((ulong)index) < ((ulong)members.Count))) ? members[(int)index] : null));
    /// <summary>Gets the placement whose frame the cells and the offset are read in, or <see langword="null"/> for
    /// the world.</summary>
    public string? Frame { get; } = frame;
    /// <summary>Gets whether the frame is the placement whose id is the key bound to <c>$each</c> when the effect
    /// fires, rather than one named placement.</summary>
    public bool FrameEach => string.Equals(a: Frame, b: FrameEachSpelling, comparisonType: StringComparison.Ordinal);
    /// <summary>Gets the cell expression.</summary>
    public CompiledProgram Expression { get; } = expression;
    /// <summary>Gets the displacement from the cell centre.</summary>
    public FixedVector3 Offset { get; } = offset;
    /// <summary>Gets whether the body moves to the cell as continuous motion, which a client interpolates, rather than
    /// a teleport.</summary>
    public bool Glide { get; } = glide;
    /// <summary>Gets the roll, in radians, a teleport stands the body at; a glide keeps the body's attitude.</summary>
    public FixedQ4816 Roll { get; } = roll;
    /// <summary>Gets the pitch, in radians, a teleport stands the body at; a glide keeps the body's attitude.</summary>
    public FixedQ4816 Pitch { get; } = pitch;
    /// <summary>Gets the yaw, in radians relative to the pose's frame, a teleport turns the body to, or
    /// <see langword="null"/> to keep the body's own yaw; a glide keeps the body's attitude.</summary>
    public FixedQ4816? Yaw { get; } = yaw;

    /// <inheritdoc/>
    public override bool SubmitsMutation => false;


    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        RuleDataflow.CollectExpression(into: into, tokens: Expression);
        if (Body.RowOrdinal >= 0) {
            into.Add(item: new CellAccess(IsSet: false, Key: Body.Key, RowOrdinal: Body.RowOrdinal));
        }
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (1L + RuleWorkBudget.ExpressionCost(Expression, context));
}
