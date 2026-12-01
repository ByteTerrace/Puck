using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldEngagement {
    /// <summary>Finds the chair a body takes at a tabletop: the free chair its position most directly faces. A chair is
    /// held by the control application that names its side as its port (<see cref="ControlApplication.Port"/>), so
    /// occupancy is the grant table's own state, which a checkpoint holds and a restored authority reads again.</summary>
    /// <param name="bodyIndex">The 0-based index of the body asking.</param>
    /// <param name="placementId">The tabletop placement's id.</param>
    /// <param name="side">The chair's side, 0 through 3, or -1 when the placement authors no chairs (it seats any number
    /// of bodies, none of them posed).</param>
    /// <returns><see langword="false"/> when the placement authors chairs and every one is held by another body.</returns>
    public bool TryFreeChair(int bodyIndex, string placementId, out int side) {
        side = -1;

        if (
            (Body(index: bodyIndex) is not { } body) ||
            !WorldTabletopFrame.TryFind(definition: m_definition(), engage: out var engage, placementId: placementId, topology: out var topology) ||
            (engage.Seats is not { Count: > 0 })
        ) {
            return true;
        }

        side = WorldTabletopFrame.SeatSide(
            engage: engage,
            held: HeldChairs(except: m_population.OccupantPrincipal(index: bodyIndex), placementId: placementId),
            position: body.FixedPosition,
            topology: topology
        );

        return (side >= 0);
    }
    /// <summary>Reads the chair a body holds at a tabletop.</summary>
    /// <param name="bodyIndex">The 0-based body index.</param>
    /// <param name="placementId">The tabletop placement's id.</param>
    /// <returns>The chair's side, 0 through 3, or -1 when the body holds none there.</returns>
    public int HeldChair(int bodyIndex, string placementId) {
        var applications = m_grants.Applications(principal: m_population.OccupantPrincipal(index: bodyIndex));

        return WorldTabletopFrame.SideOfPort(port: HeldPort(
            applications: applications,
            target: GrantSubject.Placement(id: placementId)
        ));
    }
    /// <summary>Lists who sits where at a tabletop.</summary>
    /// <param name="placementId">The tabletop placement's id.</param>
    /// <returns>Each held chair's side and its occupant's 0-based body index, in side order.</returns>
    public IReadOnlyList<(int Side, int Body)> Occupants(string placementId) {
        var occupants = new List<(int Side, int Body)>();
        var target = GrantSubject.Placement(id: placementId);

        m_grants.CollectApplicationHolders(into: m_holderScratch, target: target);

        foreach (var holder in m_holderScratch) {
            if (
                (Body(index: holder.Index) is not null) &&
                (WorldTabletopFrame.SideOfPort(port: HeldPort(applications: m_grants.Applications(principal: holder), target: target)) is var side and >= 0)
            ) {
                occupants.Add(item: (side, holder.Index));
            }
        }

        m_holderScratch.Clear();
        occupants.Sort(comparison: static (a, b) => a.Side.CompareTo(value: b.Side));

        return occupants;
    }
    // The sides of a tabletop other principals hold, one bit per side.
    private int HeldChairs(Principal except, string placementId) {
        var target = GrantSubject.Placement(id: placementId);
        var held = 0;

        m_grants.CollectApplicationHolders(into: m_holderScratch, target: target);

        foreach (var holder in m_holderScratch) {
            if (
                (holder != except) &&
                (Body(index: holder.Index) is not null) &&
                (WorldTabletopFrame.SideOfPort(port: HeldPort(applications: m_grants.Applications(principal: holder), target: target)) is var side and >= 0)
            ) {
                held |= (1 << side);
            }
        }

        m_holderScratch.Clear();

        return held;
    }
    // The pose of the chair a body sits in under its control set, when that chair poses it: the set holds a tabletop
    // application with a chair's port, and leaves the body's own body out.
    private bool TryChairOf(int index, out WorldTabletopFrame.Chair chair) {
        chair = default;

        var applications = m_grants.Applications(principal: m_population.OccupantPrincipal(index: index));

        if (HoldsOwnBody(applications: applications, bodyIndex: index)) {
            return false;
        }

        for (var slot = 0; (slot < applications.Count); slot++) {
            var application = applications[slot];

            if (
                (application.Target.Kind == GrantSubjectKind.Placement) &&
                (WorldTabletopFrame.SideOfPort(port: application.Port) is var side and >= 0) &&
                WorldTabletopFrame.TryFind(definition: m_definition(), engage: out var engage, placementId: (application.Target.Id ?? string.Empty), topology: out var topology) &&
                WorldTabletopFrame.TryChair(chair: out chair, engage: engage, side: side, topology: topology)
            ) {
                return true;
            }
        }

        return false;
    }
}
