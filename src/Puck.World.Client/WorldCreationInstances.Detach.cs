using System.Numerics;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

// Pieces a body's lanes take off and put back while it wears a form (a creation shape's piece with a lane,
// ShapePieceDocument.Lane), outside any form change. Each pack reads the drawn form's lanes off its root slot and works out
// which slots are off (CreationPieceSlots.Off: a piece whose lane reads at or above its value, and everything hanging from
// it). A slot that turns off plays the look's detach effect in pieces, flying off with whatever hangs from it, and one that
// turns back on plays its attach effect; with no effect it changes at once. A slot that is off and that no running play
// moves is drawn nowhere, every frame, under a band already past its end.
//
// The invariant: the off set a body is first seen with, and the one a form change starts from (whose play hides what is
// off when it starts, BeginPlay), is adopted without a play, so only a lane crossing while the form is worn flies a piece.
// Presentation only: lanes are evaluated from state the client already reads, and every draw is seeded by the body.
public sealed partial class WorldCreationInstances {
    // A drawn form's lane-driven pieces: which slots are off, each slot's reach and centre, and the plays still moving some.
    private sealed class DetachState {
        public required bool[] Off;
        public required bool[] Scratch;
        public required float[] Radii;
        public required Vector3[] Centres;
        public readonly List<DetachPlay> Plays = [];
    }
    // One detach or attach play: its timing and seed, its pieces, and the slots it moves.
    private sealed class DetachPlay {
        public required WorldFormPlay Play;
        public required WorldFormPieces Pieces;
        public required bool[] Moves;
    }

    // The bodies' drawn worn forms this pack found whose creations declare a piece with a lane, and each one's state.
    private readonly List<(Registration Live, int Index)> m_detachBodies = [];
    private readonly Dictionary<Registration, DetachState> m_detaches = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<Registration> m_detachGone = [];
    // The bodies whose named form's creation declares a piece with a lane, each with that form's pool index, and those
    // bodies in body order (WorldCreationInstances.Index, Unindex).
    private readonly Dictionary<int, int> m_detaching = [];
    private readonly List<int> m_detachingBodies = [];

    // Reads each drawn form's off set, begins the plays a crossing owes, steps them, and hides what is off and unmoved.
    private void StepDetaches(DynamicTransform[] transforms, IWorldStampSource client, SdfMovedTransforms moved, float deltaSeconds) {
        // Every body's worn form while it is drawn, not only the bodies a form change keeps a second form for: of the
        // bodies whose named form has lane pieces (m_detaching, kept by entry), those drawn now.
        m_detachBodies.Clear();
        foreach (var body in m_detachingBodies) {
            if (!TryFindBody(bodyIndex: body, live: out var worn, poolIndex: out var wornIndex)) { continue; }
            if ((worn.Form?.Drawn != false) && worn.Motion.Pieces.Detaches) { m_detachBodies.Add(item: (worn, wornIndex)); }
        }
        m_detachGone.Clear();
        foreach (var live in m_detaches.Keys) {
            if (!ContainsDetachBody(bodies: m_detachBodies, live: live)) { m_detachGone.Add(item: live); }
        }
        for (var goneAt = 0; (goneAt < m_detachGone.Count); goneAt++) { _ = m_detaches.Remove(key: m_detachGone[goneAt]); }
        for (var bodyAt = 0; (bodyAt < m_detachBodies.Count); bodyAt++) {
            var (live, index) = m_detachBodies[bodyAt];

            if ((index >= m_poolCount) || !ReferenceEquals(objA: m_pool[index], objB: live)) { continue; }

            var rootSlot = live.SeatStart;
            var pieces = live.Motion.Pieces;
            bool[] now;

            if (!m_detaches.TryGetValue(key: live, value: out var state)) {
                now = new bool[live.Slots];
                _ = pieces.Off(lanes: transforms[rootSlot].Lanes, off: now);
                var measure = MeasureSlots(live: live, transforms: transforms, rootSlot: rootSlot);

                m_detaches[live] = state = new DetachState { Off = now, Scratch = new bool[live.Slots], Radii = measure.Radii, Centres = measure.Centres };
            } else {
                now = ((state.Scratch.Length == live.Slots) ? state.Scratch : (state.Scratch = new bool[live.Slots]));
                Array.Clear(array: now);
                _ = pieces.Off(lanes: transforms[rootSlot].Lanes, off: now);
                if (!now.AsSpan().SequenceEqual(state.Off) && !m_formPlays.ContainsKey(key: live)) {
                    BeginDetach(live: live, index: index, state: state, now: now, arriving: false, transforms: transforms, rootSlot: rootSlot);
                    BeginDetach(live: live, index: index, state: state, now: now, arriving: true, transforms: transforms, rootSlot: rootSlot);
                }
                (state.Off, state.Scratch) = (now, state.Off);
            }

            var hider = (live.Look?.Transition?.Detach ?? HiddenEffect);

            for (var at = (state.Plays.Count - 1); (at >= 0); at--) {
                var play = state.Plays[at];
                var elapsed = play.Play.Elapsed(clock: m_formClock);

                using var fieldRead = client.StaticField;
                play.Pieces.Step(bands: m_bandScratch, deltaSeconds: deltaSeconds, elapsed: elapsed, field: fieldRead.Field, firstSlot: rootSlot, moved: moved, root: transforms[rootSlot], table: transforms);
                if (elapsed > play.Pieces.Length) {
                    state.Plays.RemoveAt(index: at);
                    WakeEntry(index: index);
                }
            }
            for (var slot = 0; (slot < now.Length); slot++) {
                if (!now[slot] || (state.Radii[slot] <= 0f) || ((rootSlot + slot) >= transforms.Length) || AnyPlayMovesSlot(plays: state.Plays, slot: slot)) { continue; }
                m_bandScratch.Add(item: WorldFormPieces.Hidden(effect: hider, seed: 0u, slot: (rootSlot + slot), pose: transforms[(rootSlot + slot)], centre: state.Centres[slot], radius: state.Radii[slot]));
            }
        }
    }
    private static bool ContainsDetachBody(List<(Registration Live, int Index)> bodies, Registration live) {
        for (var index = 0; (index < bodies.Count); index++) {
            if (ReferenceEquals(objA: bodies[index].Live, objB: live)) { return true; }
        }
        return false;
    }
    private static bool AnyPlayMovesSlot(List<DetachPlay> plays, int slot) {
        for (var index = 0; (index < plays.Count); index++) {
            if (plays[index].Moves[slot]) { return true; }
        }
        return false;
    }
    // Begins the play that takes off the slots that turned off (or, arriving, puts back the ones that turned on): the piece
    // at the top of each such run flies, what hangs from it rides it, and every other slot is left alone.
    private void BeginDetach(Registration live, int index, DetachState state, bool[] now, bool arriving, DynamicTransform[] transforms, int rootSlot) {
        if ((arriving ? live.Look?.Transition?.Attach : live.Look?.Transition?.Detach) is not { } effect) { return; }
        bool[]? moves = null;
        for (var slot = 0; slot < now.Length; slot++) {
            var changed = arriving ? !now[slot] && state.Off[slot] : now[slot] && !state.Off[slot];
            if (changed) { (moves ??= new bool[now.Length])[slot] = true; }
        }
        if (moves is null) { return; }

        var pieces = live.Motion.Pieces;
        var roles = new WorldFormPieceRole[now.Length];

        for (var slot = 0; (slot < now.Length); slot++) {
            var parent = pieces.Parents[slot];

            roles[slot] = (!moves[slot] ? WorldFormPieceRole.Still
                : (((parent < 0) || !moves[parent]) && (pieces.Layers[slot] >= 0)) ? WorldFormPieceRole.Flies
                : WorldFormPieceRole.Rides);
        }

        var play = WorldFormEffects.Begin(arriving: arriving, body: (live.BodyIndex ?? -1), creation: live.Creation, effect: effect, ordinal: m_formPlaysBegun++, start: m_formClock);
        var measure = MeasureSlots(live: live, transforms: transforms, rootSlot: rootSlot);

        state.Plays.Add(item: new DetachPlay {
            Play = play,
            Pieces = new WorldFormPieces(effect: effect, arriving: arriving, seed: play.Seed, radii: measure.Radii, centres: measure.Centres, outward: measure.Outward, roles: roles, parents: pieces.Parents),
            Moves = moves,
        });
        WakeEntry(index: index);
    }

    // The effect a hidden piece's band is drawn under when the look names no detach effect: only its timing is read.
    private static readonly WorldFormEffect HiddenEffect = new();
}
