using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldInputRuntime {
    /// <summary>Takes a live <c>body.press</c> as its actor's own input when the actor is an input owner that admits its
    /// own presses and routes the body: the owner's script stream holds it (<see cref="WorldInputOwner.Press"/>), and the
    /// tick's script pass (<see cref="AdmitScripts"/>) admits it into the owner's history as a key's press would be.
    /// Every other press is the body's to hold for its actor.</summary>
    /// <param name="actor">The principal the press was issued under.</param>
    /// <param name="body">The body's population index.</param>
    /// <param name="ordinal">The channel's ordinal in the body's channel table.</param>
    /// <param name="value">The pressed value; a binary channel reads it against the body's threshold.</param>
    /// <param name="holdTicks">The engine ticks the press lasts; zero for one admission.</param>
    /// <returns><see langword="true"/> when the owner took the press; <see langword="false"/> when the actor is not such
    /// an owner of the body, or the channel is relative or text, which only the body holds.</returns>
    internal bool TryPress(Principal actor, int body, int ordinal, FixedQ4816 value, ulong holdTicks) {
        if (!TryOwnPresser(actor: actor, body: body, owner: out var owner) || (m_host.Body(index: body) is not { } target) ||
            (target.Channels.Name(ordinal: ordinal) is not { } name) || !Catalog.TryGetLogicalId(name, out var channel)) {
            return false;
        }
        var level = Catalog.Channels[channel].Shape switch {
            ChannelShape.Binary => (((value > FixedQ4816.Zero) && target.HoldsBinary(ordinal: ordinal, value: value)) ? FixedQ4816.One.Value : 0L),
            ChannelShape.Unipolar => FixedQ4816.Clamp(value: value, minimum: FixedQ4816.Zero, maximum: FixedQ4816.One).Value,
            ChannelShape.Bipolar => FixedQ4816.Clamp(value: value, minimum: -FixedQ4816.One, maximum: FixedQ4816.One).Value,
            _ => (long?)null,
        };

        return ((level is { } held) && owner.Input.Press(channel: ((ushort)channel), level: held, holdTicks: Math.Max(val1: 1UL, val2: holdTicks)));
    }
    /// <summary>Ends every press the actor's own input owner holds for the body (<c>body.stop</c> from that owner).</summary>
    /// <param name="actor">The principal the stop was issued under.</param>
    /// <param name="body">The body's population index.</param>
    /// <returns>How many presses had time left; zero when the actor is not an owner pressing the body.</returns>
    internal int StopPresses(Principal actor, int body) => (TryOwnPresser(actor: actor, body: body, owner: out var owner) ? owner.Input.StopPresses() : 0);
    // The actor's own input owner when it admits its own presses and routes the body as the body now stands. The lookup
    // is by the actor alone, so no other owner of the body changes the answer.
    private bool TryOwnPresser(Principal actor, int body, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out Owner? owner) =>
        (m_owners.TryGetValue(key: actor, value: out owner) && (owner.Controller is null) && owner.Input.HasScripts &&
            (owner.Body == body) && (body >= 0) && (owner.Generation == m_host.Population.Generation(index: body)));

    /// <summary>Admits every input owner's own presses for the current interval and counts their time down: the one pass
    /// that writes a script stream. It runs once a tick, after the tick's commands and producer input and before any body
    /// steps, so it reads no body, no step and no other owner, and runs outside every kit step.</summary>
    internal void AdmitScripts() {
        m_host.Population.ThrowIfPartitioned();
        // By index: an admission that resets its owner changes no list.
        for (var index = 0; (index < m_ordered.Count); index++) {
            var owner = m_ordered[index];

            if ((owner.Controller is not null) || !owner.Input.HasScripts || !owner.Input.ScriptActive) { continue; }
            if (!TryAdmitScripts(owner: owner, reason: out var reason)) { m_host.Output.Narrate("input.refused", $"{owner.Principal.Describe()}: {reason}"); }
        }
    }
    private bool TryAdmitScripts(Owner owner, out string reason) {
        if (!TrySynchronize(activation: 0, owner: owner, reason: out reason)) { return false; }
        var permitted = Permitted(owner: owner, reach: out var reach);
        var refusal = (permitted ? string.Empty : "input.permission: the owner no longer holds Drive over its route");

        if (permitted && (reach is { } selected)) {
            var channels = Catalog.Channels;

            foreach (var source in owner.Input.ScriptSources) {
                var name = channels[source.Source.Channel].Name;

                if (owner.Input.Presses(channel: source.Source.Channel) && !selected.Contains(name: name)) {
                    refusal = $"input.permission: Drive reach excludes '{name}'";
                    break;
                }
            }
        }
        // A refused press ends, and the admission below releases what it held.
        if (refusal.Length != 0) { _ = owner.Input.StopPresses(); }
        var priorEpoch = owner.Input.Epoch;
        var priorMapping = owner.Input.Mapping;

        RefreshFacing(owner: owner);
        var admitted = owner.Input.TryAdmitScripts(admission: Interval, facing: owner.Facing, reason: out reason);

        if (owner.Input.Epoch != priorEpoch) { InstallBodyMapping(owner, priorMapping, reset: true); }
        if (refusal.Length != 0) { reason = refusal; return false; }
        return admitted;
    }

    /// <summary>Returns the level the input owners routing a body hold through their own presses, as their script streams
    /// admitted it, composed by each channel's shape and addressed onto the body's channels. This is the owners'
    /// checkpointed state: the body keeps no copy, so a restored authority reads what the live one did.</summary>
    /// <param name="body">The body's population index.</param>
    /// <param name="target">The body's channel table.</param>
    /// <returns>The composed level; neutral when no such owner holds one.</returns>
    internal PlayerIntent OwnScriptImage(int body, WorldChannelTable target) {
        if (!m_bodyOwners.TryGetValue(key: body, value: out var owners)) { return default; }
        var composed = default(PlayerIntent);
        var generation = m_host.Population.Generation(index: body);

        foreach (var owner in owners) {
            if ((owner.Controller is not null) || (owner.Generation != generation) || !owner.Input.HasScripts || !owner.Input.ScriptActive) { continue; }
            var image = Project(image: owner.Input.ScriptImage, mapping: owner.Input.Mapping, target: target);

            if (composed == default) { composed = image; continue; }
            for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
                if (!target.IsDeclared(ordinal: ordinal) || (target.Shape(ordinal: ordinal) == ChannelShape.Relative) || (image[ordinal] == FixedQ4816.Zero)) { continue; }
                composed = composed.WithChannel(ordinal: ordinal, value: FixedQ4816.FromRawBits(value: WorldChannelTable.ComposeHeld(
                    a: composed[ordinal].Value, b: image[ordinal].Value, shape: target.Shape(ordinal: ordinal))));
            }
        }
        return composed;
    }
}
