using System.Numerics;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    [NotSection(NotSectionKind.Configuration)]
    private WorldChannelTable m_channels = WorldChannelTable.Empty;
    /// <summary>The body's current compiled input storage; addresses have meaning only in this mapping.</summary>
    public WorldChannelTable Channels => m_channels;

    /// <summary>Reads the step's scalar projection. Relative values round once with conserved fractional residue.</summary>
    public FixedQ4816 ReadChannelScalar(int ordinal) => InputReadbacks.ReadScalar[ordinal];

    // Several ordered packets may reach one simulation interval. Levels take the latest value; relative
    // displacement accumulates until Advance consumes it. The later contribution fold replaces this derived sum.
    internal PlayerIntent MergeSubmittedRelative(PlayerIntent incoming) {
        if (!InputImages.HasSubmitted) { return incoming; }
        var remaining = m_channels.RelativeMask;

        while (remaining != 0) {
            var ordinal = BitOperations.TrailingZeroCount(value: remaining);

            remaining &= (remaining - 1);
            var sum = (((Int128)InputImages.Submitted.Channels.Relative(ordinal: ordinal).Value) + incoming.Channels.Relative(ordinal: ordinal).Value);

            incoming = incoming.WithRelative(ordinal: ordinal, value: FixedQ3232.FromRawBits(value: long.CreateSaturating(value: sum)));
        }
        return incoming;
    }

    /// <summary>Takes the input of the participant that owns this body: the motion request, its relative movement summed
    /// with what this interval already holds, and its held device levels. The one write of an owner's input, the
    /// authority's and a client's prediction of its own body alike.</summary>
    /// <param name="applied">The owner's input, folded onto this body's channels (<see cref="WorldAcceptedInput.Fold"/>).</param>
    /// <returns>The motion request as taken.</returns>
    public PlayerIntent TakeOwnerInput(in WorldAcceptedInput applied) {
        var submitted = MergeSubmittedRelative(incoming: applied.Intent);

        SubmitIntent(intent: submitted);
        SetHeldChannels(channels: applied.HeldChannels);
        if (applied.Presses.Any) {
            // Several packets may reach one interval: each channel keeps its earliest press, as the fold does.
            var presses = WorldPressImage.From(offsets: in InputImages.PressOffsets, ticks: in InputImages.PressTicks);

            presses.Merge(other: applied.Presses);
            presses.To(offsets: ref InputImagesEdit.PressOffsets, ticks: ref InputImagesEdit.PressTicks);
        }
        return submitted;
    }

    private void SetChannelTable(WorldChannelTable? channels) {
        var next = (channels ?? WorldChannelTable.Empty);

        if (ReferenceEquals(objA: m_channels, objB: next)) { return; }
        var sameLayout = (next.RelativeMask == m_channels.RelativeMask);
        var remaining = next.RelativeMask;

        while (sameLayout && (remaining != 0)) {
            var ordinal = BitOperations.TrailingZeroCount(value: remaining);

            remaining &= (remaining - 1);
            sameLayout = ((next.Name(ordinal: ordinal) == m_channels.Name(ordinal: ordinal)) && (next.RelativeUnit(ordinal: ordinal) == m_channels.RelativeUnit(ordinal: ordinal)));
        }
        m_channels = next;
        if (!sameLayout && (((ReadOnlySpan<long>)InputReadbacks.RelativeRemainders).IndexOfAnyExcept(value: 0L) >= 0)) { InputReadbacksEdit.RelativeRemainders = default; }
    }
    private PlayerIntent WithoutRelative(PlayerIntent intent) => m_channels.WithRelativeAtRest(intent: intent);
    private PlayerIntent ProjectRelative(PlayerIntent intent) {
        var remaining = m_channels.RelativeMask;

        while (remaining != 0) {
            var ordinal = BitOperations.TrailingZeroCount(value: remaining);

            remaining &= (remaining - 1);
            var delta = m_channels.ClampRelative(ordinal: ordinal, raw: intent.Channels.Relative(ordinal: ordinal).Value);
            var raw = checked((delta.Value + InputReadbacks.RelativeRemainders[ordinal]));
            var projected = FixedQ3232.FromRawBits(value: raw).ToFixedQ4816();

            InputReadbacksEdit.RelativeRemainders[ordinal] = (raw - (projected.Value << 16));
            intent = intent.WithChannel(ordinal: ordinal, value: projected);
        }
        return intent;
    }
}
