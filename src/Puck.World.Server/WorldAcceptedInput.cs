using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The authority's derived body fold after timed admission or an already admitted body route.
/// This is not a transport or replay submission; held values are derived from the semantic input mapping.</summary>
/// <param name="Tick">The authority tick the input is admitted on.</param>
/// <param name="EntityIndex">The body it drives.</param>
/// <param name="Intent">The motion request.</param>
/// <param name="Principal">The owner the input is taken as.</param>
/// <param name="HeldChannels">The held device levels.</param>
/// <param name="MeasuredHoldTicks">The hold the submission measured.</param>
/// <param name="Presses">The judged time of the earliest press on each of the body's channels the submission's events
/// carry (<see cref="WorldPressImage"/>).</param>
public readonly record struct WorldAcceptedInput(ulong Tick, int EntityIndex, PlayerIntent Intent, Principal Principal,
    PlayerIntent HeldChannels = default, int MeasuredHoldTicks = 0, WorldPressImage Presses = default) {
    /// <summary>Folds an admitted submission onto the channels of the body it drives: each channel of the input mapping
    /// lands on the body's channel of the same name, a relative source as movement since the last batch, a role
    /// channel as the composed motion request quantized to the body's channel, and every other channel as a held
    /// device level; and each press event the batch carries lands as its instant inside the tick on the same channel.
    /// The one fold every body input passes, the authority's and a client's prediction of its own body alike, so both
    /// read the same press instants from the same recorded batch.</summary>
    /// <param name="submission">The admitted submission.</param>
    /// <param name="mapping">The input mapping the submission's batch names.</param>
    /// <param name="target">The channels of the body it drives.</param>
    /// <param name="judgement">Which recorded time a press is judged at (<see cref="WorldInputCatalog.Judgement"/>).</param>
    /// <returns>The body's input.</returns>
    /// <remarks>A press lands at the time the world judges presses by: under <see cref="WorldInputJudgement.Capture"/>,
    /// the tick it was captured in and the seconds into that tick its producer stamped it with, which can be a tick
    /// before the one that admits it; under <see cref="WorldInputJudgement.Admission"/>, the admitting tick's start. The
    /// offset is the capture's own, without the owner's calibration, which moves only what a rhythm judges, and a capture
    /// stamped past the admitting tick lands at its start.</remarks>
    public static WorldAcceptedInput Fold(in IntentSubmission submission, WorldInputMapping mapping, WorldChannelTable target, WorldInputJudgement judgement) {
        ArgumentNullException.ThrowIfNull(argument: mapping);

        var input = submission.Input;
        var channels = mapping.Channels;
        var movement = input.Image with { Channels = default };
        var held = default(PlayerIntent);
        var remap = channels.RemapTo(target: target);
        var presses = default(WorldPressImage);

        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            var destination = remap[ordinal];

            if (destination < 0) { continue; }
            if (channels.Shape(ordinal: ordinal) == ChannelShape.Relative) { movement = movement.WithRelative(ordinal: destination, value: input.Image.Channels.Relative(ordinal: ordinal)); } else if (channels.IsRole(ordinal: ordinal)) { movement = movement.WithChannel(ordinal: destination, value: target.Quantize(ordinal: destination, value: submission.Intent[ordinal])); } else { held = held.WithChannel(ordinal: destination, value: input.Image[ordinal]); }
        }
        foreach (var press in input.Events.Span) {
            if (press.Kind != WorldInputEventKind.Press) { continue; }

            var address = mapping.Address(logicalId: press.Channel);
            var destination = ((((uint)address) < ChannelLimits.MaxChannels) ? remap[address] : -1);

            if (destination < 0) { continue; }
            if ((judgement == WorldInputJudgement.Capture) && (press.CaptureTick <= submission.Tick)) {
                presses.Note(offset: FixedQ4816.Max(x: press.Offset, y: FixedQ4816.Zero), ordinal: destination, tick: press.CaptureTick);
            } else {
                presses.Note(offset: FixedQ4816.Zero, ordinal: destination, tick: submission.Tick);
            }
        }

        return new(submission.Tick, submission.EntityIndex, movement, submission.Principal, held, submission.MeasuredHoldTicks, presses);
    }
    /// <summary>Returns a remote owner's packet as an authority admits it on a tick for the body it drives: stamped with
    /// that tick, that body and that owner. The one rewrite a federated packet takes, at the authority and in a client's
    /// prediction of its own body alike.</summary>
    /// <param name="packet">The packet as sent.</param>
    /// <param name="tick">The authority tick it is admitted on.</param>
    /// <param name="entityIndex">The body's 0-based population index.</param>
    /// <param name="principal">The body's owner.</param>
    /// <returns>The admitted submission.</returns>
    public static IntentSubmission Admitted(in IntentSubmission packet, ulong tick, int entityIndex, Principal principal) =>
        packet with { Tick = tick, EntityIndex = entityIndex, Principal = principal, Input = packet.Input with { Tick = tick } };
    /// <summary>Returns the submission an authority takes again on each tick no newer packet of its owner arrives: the
    /// last one admitted, with every relative channel of its mapping at rest in both its held image and its intent, its
    /// events gone and every relative source at rest, since the movement and the presses it carried were already taken.
    /// The one held input, at the authority and in a client's prediction of its own body alike.</summary>
    /// <param name="admitted">The last admitted submission.</param>
    /// <param name="catalog">The input catalog its mapping belongs to.</param>
    /// <returns>The held submission.</returns>
    public static IntentSubmission HeldRepeat(in IntentSubmission admitted, WorldInputCatalog catalog) {
        ArgumentNullException.ThrowIfNull(argument: catalog);

        var held = admitted.Input.Image;
        var projected = admitted.Intent;
        var mapping = catalog.Mappings[admitted.Input.Mapping];

        foreach (var logical in mapping.Live) {
            if (catalog.Channels[logical].Shape != ChannelShape.Relative) { continue; }
            var address = mapping.Address(logicalId: logical);

            held = held.WithRelative(ordinal: address, value: default);
            projected = projected.WithRelative(ordinal: address, value: default);
        }

        return admitted with {
            Intent = projected,
            Input = admitted.Input with { Image = held, Events = default, Contributions = AtRest(contributions: admitted.Input.Contributions) },
        };
    }
    // The sources with every relative source at rest: a relative source reports movement since the last batch, which a
    // held image must not repeat. Copies only when one moved.
    private static ReadOnlyMemory<WorldInputContribution> AtRest(ReadOnlyMemory<WorldInputContribution> contributions) {
        var moved = false;

        foreach (var contribution in contributions.Span) {
            if ((contribution.Kind == WorldInputContributionKind.Relative) && (contribution.RawValue != 0)) {
                moved = true;
                break;
            }
        }
        if (!moved) { return contributions; }

        var copy = contributions.ToArray();

        for (var source = 0; (source < copy.Length); source++) {
            if (copy[source].Kind == WorldInputContributionKind.Relative) { copy[source] = copy[source] with { RawValue = 0 }; }
        }

        return copy;
    }
}
/// <summary>The instants at which the presses one submission carries landed on a body's channels: for each channel
/// ordinal, the earliest press's judged time (<see cref="WorldAcceptedInput.Fold"/>), as the tick it falls in and the
/// seconds into that tick. A press with no event of its own (a script's, a timed lane press) is no entry and fires at
/// the start of the tick it is taken on.</summary>
public struct WorldPressImage : IEquatable<WorldPressImage> {
    // The tick plus one, so zero is no press.
    private PerChannel<ulong> m_ticks;
    private PerChannel<FixedQ4816> m_offsets;

    /// <summary>Gets whether any channel carries a press.</summary>
    public readonly bool Any => (((ReadOnlySpan<ulong>)m_ticks).IndexOfAnyExcept(value: 0UL) >= 0);

    /// <summary>Notes a press on a channel, keeping the earlier of it and one already noted.</summary>
    /// <param name="ordinal">The body's channel ordinal.</param>
    /// <param name="tick">The tick the press's judged time falls in.</param>
    /// <param name="offset">The seconds into that tick, at least zero.</param>
    public void Note(int ordinal, ulong tick, FixedQ4816 offset) {
        var stamp = (tick + 1UL);

        if ((m_ticks[ordinal] != 0UL) && ((m_ticks[ordinal] < stamp) || ((m_ticks[ordinal] == stamp) && (m_offsets[ordinal] <= offset)))) { return; }

        m_ticks[ordinal] = stamp;
        m_offsets[ordinal] = offset;
    }
    /// <summary>Notes every press another image holds, keeping the earlier on each channel.</summary>
    /// <param name="other">The other image.</param>
    public void Merge(in WorldPressImage other) {
        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            if (other.m_ticks[ordinal] != 0UL) { Note(offset: other.m_offsets[ordinal], ordinal: ordinal, tick: (other.m_ticks[ordinal] - 1UL)); }
        }
    }
    /// <summary>Returns the judged time of a channel's earliest press.</summary>
    /// <param name="ordinal">The body's channel ordinal.</param>
    /// <param name="tick">The tick it falls in, when this returns <see langword="true"/>.</param>
    /// <param name="offset">The seconds into that tick.</param>
    /// <returns><see langword="true"/> when the channel carries a press with an event of its own.</returns>
    public readonly bool TryGet(int ordinal, out ulong tick, out FixedQ4816 offset) {
        var pressed = (m_ticks[ordinal] != 0UL);

        tick = (pressed ? (m_ticks[ordinal] - 1UL) : 0UL);
        offset = (pressed ? m_offsets[ordinal] : FixedQ4816.Zero);
        return pressed;
    }
    /// <summary>Reads the image out of a body's input images section.</summary>
    /// <param name="ticks">The section's press ticks, each plus one.</param>
    /// <param name="offsets">The section's press offsets.</param>
    /// <returns>The image.</returns>
    public static WorldPressImage From(in PerChannel<ulong> ticks, in PerChannel<FixedQ4816> offsets) {
        var image = default(WorldPressImage);

        image.m_ticks = ticks;
        image.m_offsets = offsets;
        return image;
    }
    /// <summary>Writes the image into a body's input images section.</summary>
    /// <param name="ticks">The section's press ticks, each plus one.</param>
    /// <param name="offsets">The section's press offsets.</param>
    public readonly void To(ref PerChannel<ulong> ticks, ref PerChannel<FixedQ4816> offsets) {
        ticks = m_ticks;
        offsets = m_offsets;
    }

    /// <inheritdoc/>
    public readonly bool Equals(WorldPressImage other) => (m_ticks.Equals(other: other.m_ticks) && m_offsets.Equals(other: other.m_offsets));
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is WorldPressImage other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(m_ticks, m_offsets);
    /// <summary>Returns whether two images are equal.</summary>
    /// <param name="left">The first image.</param>
    /// <param name="right">The second image.</param>
    /// <returns><see langword="true"/> when they carry the same presses at the same instants.</returns>
    public static bool operator ==(WorldPressImage left, WorldPressImage right) => left.Equals(other: right);
    /// <summary>Returns whether two images differ.</summary>
    /// <param name="left">The first image.</param>
    /// <param name="right">The second image.</param>
    /// <returns><see langword="true"/> when they differ.</returns>
    public static bool operator !=(WorldPressImage left, WorldPressImage right) => !left.Equals(other: right);
}
