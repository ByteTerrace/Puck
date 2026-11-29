using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldInputRuntime {
    // The proposed state is installed for tuple validation. The application replacement publishes it at one barrier.
    private bool TrySetPossession(Owner owner, Principal actor, string? previous, string? placement, ulong activation, out string reason) {
        reason = "input.mode: actor cannot change this local seat's possession";
        if (owner.Principal.Kind != PrincipalKind.Seat || owner.Body != owner.Principal.Index ||
            (uint)owner.Body >= (uint)m_host.Population.LocalSeatCount ||
            !m_host.GrantTable.Allows(actor, WorldCapability.Drive, GrantSubject.Body(owner.Body)).IsAllowed) {
            return false;
        }
        var openedScope = !m_observingEvaluation;

        if (openedScope) { BeginActivationScope(); }
        ObserveActivation(activation: activation, principal: owner.Principal);
        try {
            var old = BodyAt(previous);
            if (placement is null) {
                var outcome = old is { } oldTarget
                    ? m_host.Engagement.ReleaseTarget(owner.Body, actor, owner.Principal, oldTarget)
                    : ControlOutcome.NotApplied;
                if (outcome == ControlOutcome.Denied) { reason = "input.mode: possession release refused"; return false; }
                if (outcome == ControlOutcome.NotApplied) {
                    if (!TryValidateApplications(owner.Principal, m_host.GrantTable.Applications(owner.Principal), out reason)) { return false; }
                    ResetRoute(owner.Principal);
                }
            } else {
                if (BodyAt(placement) is not { } target) {
                    reason = $"input.mode: no live inhabitant at '{placement}'";
                    return false;
                }
                if (m_host.GrantTable.IsBodyPossessed(target.Value, out _)) {
                    reason = $"input.mode: '{placement}' is already possessed";
                    return false;
                }

                if (!m_host.GrantTable.TryPrepareGrant(new(owner.Principal, WorldCapability.Drive, target, false, Budget: ushort.MaxValue),
                        Principal.Console, out var grant, out reason) ||
                    !m_host.Engagement.ComposeReplacing(owner.Body, target, exclusive: true, actor, owner.Principal, replace: old)) {
                    if (reason.Length == 0) { reason = "input.mode: possession or resulting tuple refused"; }
                    return false;
                }
                grant!.Install();
            }
            if (old is { } released) {
                _ = m_host.GrantTable.Revoke(owner.Principal, WorldCapability.Drive, released, Principal.Console);
            }
            reason = string.Empty;
            return true;
        } finally {
            if (openedScope) { EndActivationScope(); }
        }

        GrantSubject? BodyAt(string? id) {
            if (id is null) { return null; }
            m_host.Population.CollectInhabitants(id, m_modeInhabitants);
            foreach (var body in m_modeInhabitants) {
                if (m_host.Body(body) is not null) { return GrantSubject.Body(body); }
            }
            return null;
        }
    }

    private readonly List<int> m_modeInhabitants = [];

    // Called while the old document and bodies still stand. Unchanged reloads keep both state and application;
    // a changed input contract or inhabited-placement roster ends possession through its ordinary finite-state edge.
    internal void PreparePossessionReconfigure(WorldDefinition definition) {
        var current = m_host.Document.Definition;
        if (WorldInputCatalog.SameContract(current, definition) &&
            current.Placements.Where(static row => row.Inhabit is not null).Select(static row => row.Id)
                .SequenceEqual(definition.Placements.Where(static row => row.Inhabit is not null).Select(static row => row.Id))) { return; }
        foreach (var owner in m_ordered.ToArray()) { EndPossessionModes(owner); }
    }

    // A crossing and a seat leave end possession before the body can disappear or its index can be reused.
    internal void DepartBody(int body) {
        if (!m_bodyOwners.TryGetValue(body, out var owners)) { return; }
        foreach (var owner in owners.ToArray()) { EndPossessionModes(owner); Reset(owner.Principal); }
    }

    private bool EndPossessionModes(Owner owner) {
        if (owner.Controller is not null) { return false; }
        var changed = false;
        foreach (var family in owner.Definition.SeatModes) {
            if (!owner.SeatStates.TryGetValue(family.Name, out var state) ||
                !family.States.Any(row => row.Name == state && row.PlacementFor(owner.Principal.Index) is not null)) { continue; }
            if (!TrySetSeatState(owner.Principal, family.Name, family.DefaultState, 0, out var reason, Principal.Console)) {
                throw new InvalidOperationException(reason);
            }
            changed |= state != family.DefaultState;
        }
        return changed;
    }
}
