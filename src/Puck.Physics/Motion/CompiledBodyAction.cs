using Puck.Maths;
using Puck.State;

namespace Puck.Physics.Motion;

/// <summary>One compiled instruction shared by program phases and action triggers.</summary>
/// <remarks><c>StateName</c> carries <see cref="BodyMotionOp.Generate"/>'s draw site — the one row a generate names,
/// since a site's source and cursor are its own. Nothing
/// is bound at kit-compile time here: the generate site is a world-global <c>state</c> row, not part of this kit's
/// per-body slot table. A timed move reads <c>Arc</c> as the height its path stands off the straight line at its
/// middle, along the body's up, <c>Exclusive</c> as whether it owns the body's translation while it runs, and
/// <c>WorldFrame</c> as whether <c>Direction</c> is a displacement in world axes, resolved when the effect fired,
/// rather than travel in the body's own frame; a planar impulse reads <c>WorldFrame</c> as whether <c>Direction</c> is
/// its unit direction in world axes, turned when the effect fired. A <see cref="BodyMotionOp.Strike"/> carries in <c>Strike</c> the index
/// of its strike in the strike table of the action that compiled it, so an instruction that strikes is no larger than
/// one that does not.</remarks>
public readonly record struct CompiledBodyInstruction(BodyMotionOp Operation, FixedQ4816 Value, FixedVector3 Direction, ulong DurationTicks, int StateSlot, ActionTarget Target = ActionTarget.Self, string? StateName = null, bool UseMoveDirection = false, BodyMotionCurve Curve = BodyMotionCurve.Linear, FixedQ4816 Arc = default, bool Exclusive = false, bool WorldFrame = false, FixedContactTarget? Contact = null, int Strike = -1);
/// <summary>A slot envelope compiled into the slot's fixed counter or engine-tick domain.</summary>
/// <param name="Minimum">The inclusive range minimum, or zero for a set.</param>
/// <param name="Maximum">The inclusive range maximum, or zero for a set.</param>
/// <param name="Values">The closed set, or <see langword="null"/> for a range.</param>
public sealed record CompiledActionStateEnvelope(long Minimum, long Maximum, long[]? Values) {
    /// <summary>Clamps a raw value to the range, or substitutes the authored initial value for a closed-set miss.</summary>
    public long Clamp(long value, long initial) => ((Values is null)
        ? Math.Clamp(
            value: value,
            min: Minimum,
            max: Maximum
        )
        : (Contains(value: value)
            ? value
            : initial
    ));
    /// <summary>Returns whether a raw slot-domain value is admitted.</summary>
    public bool Contains(long value) => ((Values is { } values)
        ? (Array.IndexOf(
            array: values,
            value: value
        ) >= 0)
        : ((value >= Minimum) && (value <= Maximum))
    );
}
/// <summary>One compiled named action-state slot.</summary>
public readonly record struct CompiledActionStateSlot(
    string Name,
    ActionStateKind Kind,
    FixedQ4816 InitialValue,
    ulong InitialTicks,
    ActionFact? ResetFact,
    ActionStateLifetime Lifetime,
    bool PlayerWritable,
    CompiledActionStateEnvelope? Envelope
);

/// <summary>Contact geometry used for a motion target.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<BodyContactSample>))]
public enum BodyContactSample : byte { Support, Grip }
/// <summary>Axis a motion query takes from its command or surface frame.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<BodyContactDirection>))]
public enum BodyContactDirection : byte { Command, HeldUp, HeldSide }
/// <summary>Compiled operands for a timed move targeting contact.</summary>
public sealed record FixedContactTarget(BodyContactSample Sample, BodyContactDirection Direction, FixedQ4816 Depth,
    FixedQ4816 Reach, FixedQ4816 Height, FixedQ4816 Via, FixedQ4816 Carry, bool Bind, bool Face);
