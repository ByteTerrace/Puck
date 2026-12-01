using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldEngagement {
    private readonly List<(int Side, int Body)> m_chairScratch = new();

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

        var held = 0;

        m_chairScratch.Clear();
        Occupants(placementId: placementId, into: m_chairScratch);

        foreach (var (heldSide, occupant) in m_chairScratch) {
            if (occupant != bodyIndex) {
                held |= (1 << heldSide);
            }
        }

        side = WorldTabletopFrame.SeatSide(
            engage: engage,
            held: held,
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
    /// <summary>Reads whether a body's occupant, a local seat or a remote peer, sits at a tabletop: its control set names
    /// the placement, in a chair or at a board that authors none.</summary>
    /// <param name="bodyIndex">The 0-based body index.</param>
    /// <param name="placementId">The tabletop placement's id.</param>
    /// <returns><see langword="true"/> when a human occupies the body and its set names the placement.</returns>
    public bool SitsAt(int bodyIndex, string placementId) {
        if (!m_population.IsHumanOccupied(bodyIndex: bodyIndex)) {
            return false;
        }

        var applications = m_grants.Applications(principal: m_population.OccupantPrincipal(index: bodyIndex));
        var target = GrantSubject.Placement(id: placementId);

        for (var index = 0; (index < applications.Count); index++) {
            if (applications[index].Target == target) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Reads who holds one chair (<see cref="WorldTabletopFrame.ChairOrdinal"/>): the body whose occupant's
    /// control application holds the chair's port, a local seat's or a remote peer's alike, through the same walk as
    /// <see cref="Occupants"/>.</summary>
    /// <param name="chair">The chair's ordinal.</param>
    /// <returns>The holder's 0-based body index, or -1 while the chair stands empty or names no placement.</returns>
    public int ChairHolder(int chair) {
        var (ordinal, side) = WorldTabletopFrame.OfChairOrdinal(chair: chair);
        var placements = m_definition().Placements;
        var holder = -1;

        if (((uint)ordinal) >= ((uint)placements.Count)) {
            return holder;
        }

        m_chairScratch.Clear();
        Occupants(placementId: placements[ordinal].Id, into: m_chairScratch);
        foreach (var (heldSide, occupant) in m_chairScratch) {
            if (heldSide == side) {
                holder = occupant;

                break;
            }
        }
        m_chairScratch.Clear();

        return holder;
    }
    /// <summary>Lists who sits where at a tabletop, the one walk of its holders: <see cref="TryFreeChair"/>,
    /// <see cref="ChairHolder"/> and the console read-back read it.</summary>
    /// <param name="placementId">The tabletop placement's id.</param>
    /// <param name="into">The empty list each held chair's side and its occupant's 0-based body index are added to, in
    /// side order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="into"/> is <see langword="null"/>.</exception>
    public void Occupants(string placementId, List<(int Side, int Body)> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        var target = GrantSubject.Placement(id: placementId);

        m_grants.CollectApplicationHolders(into: m_holderScratch, target: target);

        foreach (var holder in m_holderScratch) {
            if (
                (Body(index: holder.Index) is not null) &&
                (WorldTabletopFrame.SideOfPort(port: HeldPort(applications: m_grants.Applications(principal: holder), target: target)) is var side and >= 0)
            ) {
                into.Add(item: (side, holder.Index));
            }
        }

        m_holderScratch.Clear();
        into.Sort(comparison: static (a, b) => a.Side.CompareTo(value: b.Side));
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
