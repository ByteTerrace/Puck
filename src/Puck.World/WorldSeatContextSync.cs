using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// Publishes each seat's roster/engagement context states and its resolved
/// perception anchor (<see cref="WorldPerceptionAnchor"/>) — the one derivation feed, shared by the post-step sync
/// (<see cref="WorldSimulation"/>, every tick, so a state change flips the derived group and swaps the anchor the
/// same tick it applied) and the post-build wiring (once at boot, so a pre-first-tick read-back reports the boot
/// census truthfully instead of the resolvers' cold defaults). Roster is the client roster's own lifecycle tuple
/// made one value; engagement and the anchor are both reads over the server grant table's control-application set
/// for the seat's acting principal — the same in-process loopback discipline as <c>CheckEngage</c>, never a
/// parallel latch, and the anchor rides this same read rather than opening a second one (one source of truth).
/// State-backed control contexts are published separately by <see cref="WorldSeatBindings.SyncSeat"/> from the
/// seat's routed definition. <see cref="WorldSeatBindings.SetContextState"/> short-circuits on an unchanged value.
/// </summary>
public static class WorldSeatContextSync {
    // The roster family's single value — the joined/claimed/pending booleans the roster already publishes, made one
    // state (claimed before pending/active: an exclusive claim overrides the participant's own lifecycle for gestures).
    private static string RosterStateOf(PlayerRoster roster, int slot) {
        if (!roster.IsJoined(slot: slot)) {
            return WorldContextFamilies.RosterUnjoined;
        }

        if (roster.IsClaimed(slot: slot)) {
            return WorldContextFamilies.RosterClaimed;
        }

        return (roster.IsPending(slot: slot)
            ? WorldContextFamilies.RosterPending
            : WorldContextFamilies.RosterActive
        );
    }

    private static WorldScreen? FindScreen(int screen, IReadOnlyList<WorldScreen> screens) {
        if (screen < 0) { return null; }
        for (var index = 0; (index < screens.Count); index++) {
            var row = screens[index];

            if (row.Index == screen) { return row; }
        }
        return null;
    }

    /// <summary>Publishes roster, engagement, and layout state, and the resolved perception anchor, for every
    /// local seat.</summary>
    /// <param name="seatBindings">The per-seat binding resolver the states publish into.</param>
    /// <param name="roster">The client roster (the roster family's machine, and the seat→acting-principal map).</param>
    /// <param name="grants">The server grant table the engagement family and the anchor read the Control route from.</param>
    /// <param name="anchor">The per-seat perception anchor the resolved possession target publishes into.</param>
    /// <param name="activeLayout">The window composer's active layout selection (window-wide, so every seat
    /// publishes the same value) — an authored layout name, or <see cref="WorldViewComposer"/>'s <c>builtin</c>.</param>
    /// <param name="screens">The screens the delivered document declares, which say whether a captured screen shows a
    /// window or monitor capture (the engagement family's <c>passthrough</c> state).</param>
    public static void Publish(WorldSeatBindings seatBindings, PlayerRoster roster, IWorldGrantsView grants, WorldPerceptionAnchor anchor, string activeLayout, IReadOnlyList<WorldScreen> screens) {
        for (var slot = 0; (slot < WorldSeatBindings.SeatCount); slot++) {
            var principal = roster.PrincipalOf(slot: slot);
            var applications = grants.Applications(principal: principal);
            var own = GrantSubject.Body(index: principal.Index);
            var holdsOwn = false;
            var possessed = -1;
            var screen = -1;
            string? tabletop = null;
            var composed = false;

            for (var appIndex = 0; (appIndex < applications.Count); appIndex++) {
                var application = applications[appIndex];
                if (application.Target == own) {
                    holdsOwn = true;

                    continue;
                }

                composed = true;

                if (
                    (application.Target.Kind == GrantSubjectKind.Body) &&
                    (possessed < 0)
                ) {
                    possessed = application.Target.Value;
                } else if (
                    (application.Target.Kind == GrantSubjectKind.Screen) &&
                    (screen < 0)
                ) {
                    screen = application.Target.Value;
                } else if (
                    (application.Target.Kind == GrantSubjectKind.Placement) &&
                    (tabletop is null)
                ) {
                    tabletop = application.Target.Id;
                }
            }

            // A seat sits at a tabletop only while captured there; a mirrored set still walks its avatar.
            var seated = (holdsOwn
                ? null
                : tabletop);
            // A seat captured on a capture's screen is at the window or desktop the local user may open.
            var framed = (holdsOwn
                ? -1
                : screen);
            var screenRow = FindScreen(framed, screens);
            // Possession: the set names another body and omits the seat's own, so the seat drives and perceives from it.
            var driven = (!holdsOwn && (possessed >= 0));

            seatBindings.SetContextState(
                slot: slot,
                family: WorldContextFamilies.Roster,
                state: RosterStateOf(
                    roster: roster,
                    slot: slot
                )
            );
            seatBindings.SetContextState(
                family: WorldContextFamilies.Engagement,
                slot: slot,
                state: ((seated is not null)
                ? WorldContextFamilies.EngagementTabletop
                : (WorldImageProducerSettings.IsPassthroughCapture(source: screenRow?.Source)
                ? WorldContextFamilies.EngagementPassthrough
                : (driven
                ? WorldContextFamilies.EngagementBody
                : (composed
                ? WorldContextFamilies.EngagementEngaged
                : WorldContextFamilies.EngagementNone))))
            );
            seatBindings.SetContextState(
                family: WorldContextFamilies.Layout,
                slot: slot,
                state: activeLayout
            );

            // Possession means possession: a set naming a BODY while OMITTING its own-body application swaps the
            // seat's entire perceived world onto that body, in this one place. A set that retains its own-body
            // application keeps walking the seat's avatar, so it stays perceiving from that avatar; a screen
            // application never swaps either.
            anchor.Publish(
                bodyIndex: (driven
                ? possessed
                : slot),
                slot: slot
            );
            // A seat captured on a screen (no own-body application beside it) engages that screen; a mirrored one
            // still walks its avatar and engages nothing the camera or overlay would frame.
            anchor.PublishEngagedScreen(
                screenIndex: framed,
                frames: screenRow?.Route.Frames,
                slot: slot
            );
            anchor.PublishEngagedTabletop(
                placementId: seated,
                slot: slot
            );
        }
    }
}
