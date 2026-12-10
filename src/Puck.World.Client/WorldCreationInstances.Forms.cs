using Puck.Abstractions.Memory;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

// A body's forms: the creations its look can wear (its own body, or that body in a suit), each a registration of its
// own on slots of its own, all of one body naming one SdfMeshForm owner. The registration its look wears is named
// (m_bodySlots); the bake draws one form of the owner (SdfMeshPathBake's forms: the named one once every group of it has
// landed, the one it drew until then) and answers which through SdfMeshForm.Drawn.
//
// Which forms a body keeps (ReconcileBodies): the one its look wears; every other look of each resident set naming the
// one it wears (WorldRowSelector.Resident, read through WorldRowAssignment.ResidentBeside), each look wearing a creation
// the pool draws (FormCreation), for as long as the body stays; and any form the bake still draws or whose leave effect
// still plays. A body wearing a look no resident set names keeps only that look's form, so a world pays for a resident
// form only on the bodies wearing a form of its set. A switch between a body's resident forms finds the new form planned
// and baked (a dormant form, SdfMeshPathBake's forms, whose meshes wait in the
// library and its store) and changes only which form is named: no registration comes or goes, the program is not
// composed again (EmissionRevision stands), the bake starts nothing, and the body draws its old form until the new one's
// meshes have landed in the mesh region. A switch to a look outside the body's resident sets registers the new form then,
// and the body draws its old form until the new one's meshes land, when the old form leaves.
//
// What a form coming or going costs the program: its own part and nothing else. Each registration is a segment of the
// composed program (EmitSegments, SdfProgramSegments), emitted alone when it is admitted or what it emits moves, kept
// while it stands and dropped when it leaves, and it holds seats nothing else moves: its instance ordinals and material
// ids in the program, and its dynamic slots in the one seat space every owner of the composition's transform table takes
// its rows from (SeatPool, SdfSlotSeats), so no other registration, rigid template, screen or emitter shifts when it
// comes, goes or the table grows. So admitting a form emits that form, releasing one emits nothing, no other owner's
// instances, materials or slots move, and the program's words go back to what they were once the old form has left. The pool keeps no form the authored resident sets do not name: a form kept dormant
// stays in the program, a power suit's is about a quarter of a million words, and a switch back costs one form's
// emission, so which forms are worth their words is the author's to say (WorldRowSelector.Resident).
//
// Forms that share parts share their meshes too, since a
// dynamic group's geometry is its slot's frame and names materials by place: a group whose slot holds the same shapes in
// two forms is one mesh. A creation a look composes from attachments (WorldBodyStampCensus) is one more form of this
// kind, and each attachment shape hanging from the base owns a slot (CreationRigWriters.Attached), so a composition holds
// only what its attachments add. A composition drawing the field the named form draws (WorldPrototype.FieldKey: one that
// differs only by attachments of colours) is no new form: the named form restyles in place (Restyles), so a colourway
// switch composes the program once, as an appearance alone, and admits and releases nothing. A form neither named,
// drawn, lingering nor chosen leaves at the next reconcile, which
// TryTakeFormsMove asks for.
//
// A form neither named nor drawn rests (Rests): its slots hold the rest pose on the body's root, which is all its bake
// reads (the demand box rides the slot; a skin bakes at rest), so it costs no drivers, effectors, cues or rates. One that
// stops resting poses in full at once, as a registration new to its pool entry does.
public sealed partial class WorldCreationInstances {
    // The pose slots each body owns during a change of form.
    private readonly Dictionary<int, object> m_formOwners = [];
    private readonly Dictionary<int, List<int>> m_bodyForms = [];
    private readonly List<int> m_formBodies = [];
    private readonly List<SdfMeshFormRange> m_formRanges = [];
    private bool m_formRangesDirty = true;
    // The forms a body wearing each look keeps resident, kept between reconciles: the reconcile that admitted them already
    // resolved the looks and their creations, and every later one asks again only once the looks or the assignment move.
    private Dictionary<string, SwitchingLook[]> m_switching = new(comparer: StringComparer.Ordinal);
    private IReadOnlyList<WorldLook>? m_switchingLooks;
    private WorldRowAssignment? m_switchingAssignment;
    private IReadOnlyList<WorldPrototype>? m_switchingCreations;
    private readonly Dictionary<int, BodyStamp> m_reconcileStamps = [];
    private readonly List<int> m_reconcileOwnerBodies = [];
    private readonly List<int> m_reconcileKept = [];
    private readonly Dictionary<string, BodyStamp> m_reconcileChoices = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets the revision of what the pool's body registrations emit into a program: one more each time a reconcile
    /// admits, releases or newly latches a body's form (another creation, or the same one under another look), and never
    /// for a switch between forms the pool already keeps, which only names another of them. An owning emitter reports it
    /// as a program-rebuild component.</summary>
    public int EmissionRevision { get; private set; }

    /// <summary>Gets the slots each form of every body with several forms rides, as the latest
    /// <see cref="PackTransforms"/> placed them (<see cref="ISdfSceneEmitter.MeshForms"/>): the named form first, then
    /// the rest, body by body in body order; each form's range is its seat, so the ranges are not in slot order. The same
    /// list for as long as the pool lives, rewritten by a pack after a reconcile or a moved slot base.</summary>
    public IReadOnlyList<SdfMeshFormRange> MeshForms => m_formRanges;

    /// <summary>Wakes each form whose drawn flag the bake moved, so the next pack poses it as what it now is, and answers
    /// whether a form the pool keeps must leave: one neither named, drawn, lingering nor resident beside the look its body
    /// wears, such as the form a body wore before a look outside its resident sets. Called once a frame by the owning emitter
    /// before it decides whether to reconcile; a <see langword="true"/> answer owes a reconcile, which releases it.</summary>
    /// <returns><see langword="true"/> when the forms the pool keeps must change.</returns>
    public bool TryTakeFormsMove() {
        var moved = false;

        foreach (var body in m_formBodies) {
            if (TryFindBody(bodyIndex: body, live: out var named, poolIndex: out var namedIndex)) { NoteDrawn(index: namedIndex, live: named); }
            if (!m_bodyForms.TryGetValue(key: body, value: out var forms)) { continue; }
            foreach (var index in forms) {
                if (m_pool[index] is not { Form: { } form } live) { continue; }
                NoteDrawn(index: index, live: live);
                moved |= (!form.Drawn && !live.FormLingers && !live.FormChosen);
            }
        }
        return moved;
    }
    // Wakes a form whose drawn flag moved since the pool last acted on it.
    private void NoteDrawn(int index, Registration live) {
        if ((live.Form is not { } form) || (form.Drawn == live.FormDrawnSeen)) { return; }
        live.FormDrawnSeen = form.Drawn;
        WakeEntry(index: index);
    }
    // Whether a registration is a form its body neither wears nor is drawn in, which holds the rest pose on the root.
    private static bool Rests(Registration live) => ((live.Form is { Drawn: false }) && !live.FormNamed && !live.FormLingers);
    // Whether a registration's geometry is drawn: a row's, a body's form the bake draws, or one kept drawn while its leave
    // effect plays. A form drawn by no row carries no volume, mesh draw or door clip, so nothing the frame shows of it
    // precedes its geometry.
    private static bool Shows(Registration live) => ((live.Form?.Drawn ?? true) || live.FormLingers);

    // Reconciles every body's forms against the census: a body that left releases every form; a body's look's creation
    // names the form it wears (an existing one, updated in place, or a new registration); every form resident beside that
    // look stays, or is registered once, dormant; and any other stays while the bake draws it or its leave effect plays,
    // and leaves otherwise.
    private void ReconcileBodies(IReadOnlyList<BodyStamp> bodyStamps, IReadOnlyList<WorldPrototype> creations, IReadOnlyList<DynamicsRow> dynamics, IReadOnlyList<WorldLook> looks, WorldRowAssignment? lookAssignment) {
        var stamps = m_reconcileStamps;

        stamps.Clear();
        for (var index = 0; (index < bodyStamps.Count); index++) {
            var stamp = bodyStamps[index];

            _ = stamps.TryAdd(key: stamp.BodyIndex, value: stamp);
        }
        for (var index = 0; (index < m_poolCount); index++) {
            if ((m_pool[index] is { BodyIndex: { } body }) && !stamps.ContainsKey(key: body)) {
                Release(index: index);
                if (body < m_bodySlots.Length) { m_bodySlots[body] = 0; }
            }
        }
        m_reconcileOwnerBodies.Clear();
        foreach (var body in m_formOwners.Keys) {
            if (!stamps.ContainsKey(key: body)) {
                m_reconcileOwnerBodies.Add(item: body);
            }
        }
        for (var index = 0; (index < m_reconcileOwnerBodies.Count); index++) {
            var body = m_reconcileOwnerBodies[index];

            _ = m_formOwners.Remove(key: body);
            _ = m_bodyForms.Remove(key: body);
        }

        var switching = SwitchingLooks(assignment: lookAssignment, creations: creations, looks: looks);
        var kept = m_reconcileKept;

        m_formBodies.Clear();
        foreach (var (body, stamp) in stamps) {
            var owner = (m_formOwners.TryGetValue(key: body, value: out var known) ? known : (m_formOwners[body] = new object()));
            var others = (m_bodyForms.Remove(key: body, value: out var held) ? held : []);
            var worn = -1;

            if (TryFindBody(bodyIndex: body, live: out var named, poolIndex: out var namedIndex)) {
                if (SameCreation(live: named, creation: stamp.Creation) || Restyles(live: named, stamp: stamp)) { worn = namedIndex; } else { others.Add(item: namedIndex); }
            }
            for (var at = 0; ((worn < 0) && (at < others.Count)); at++) {
                if (SameCreation(live: m_pool[others[at]]!, creation: stamp.Creation)) {
                    worn = others[at];
                    others.RemoveAt(index: at);
                }
            }
            if (worn < 0) {
                worn = Admit(dynamics: dynamics, owner: owner, stamp: stamp);
            } else {
                Wear(dynamics: dynamics, live: m_pool[worn]!, stamp: stamp);
            }

            var wearing = m_pool[worn]!;

            wearing.Form ??= new SdfMeshForm(Owner: owner);
            wearing.FormNamed = true;
            wearing.FormChosen = false;
            ForgetLinger(live: wearing);
            ArrayCapacity.EnsureLength(array: ref m_bodySlots, required: (body + 1));
            m_bodySlots[body] = (worn + 1);

            // The forms the body keeps resident besides the one it wears, by creation.
            var choices = Choices(stamp: stamp, switching: switching);

            kept.Clear();
            for (var otherAt = 0; (otherAt < others.Count); otherAt++) {
                var index = others[otherAt];
                var form = m_pool[index]!;

                // A form that loses the name while drawn lingers if its look plays a leave effect, so the bake keeps it
                // drawn past the hand-over (SdfMeshFormRange.Lingers) until the effect has played.
                if (form.FormNamed && (form.Form?.Drawn == true) && (form.Look?.Transition?.LeaveTo(look: wearing.Look?.Name.Value) is not null)) { form.FormLingers = true; }
                form.FormNamed = false;

                var choice = default(BodyStamp);

                form.FormChosen = ((choices is not null) && choices.Remove(key: form.Creation.Hash, value: out choice));
                if (form.FormChosen) {
                    Wear(dynamics: dynamics, live: form, stamp: choice);
                    kept.Add(item: index);
                } else if ((form.Form?.Drawn == true) || form.FormLingers) {
                    kept.Add(item: index);
                } else {
                    Release(index: index);
                }
            }
            if (choices is not null) {
                foreach (var choice in choices.Values) {
                    var index = Admit(dynamics: dynamics, owner: owner, stamp: choice);

                    m_pool[index]!.FormNamed = false;
                    m_pool[index]!.FormChosen = true;
                    kept.Add(item: index);
                }
            }
            // A body drawn in no form it keeps has nothing to hold, so the form it wears is drawn.
            var drawn = wearing.Form.Drawn;

            for (var keptAt = 0; (!drawn && (keptAt < kept.Count)); keptAt++) {
                drawn = (m_pool[kept[keptAt]]!.Form?.Drawn == true);
            }

            if (!drawn) { wearing.Form.Drawn = true; }
            if (kept.Count == 0) { continue; }
            others.Clear();
            others.AddRange(collection: kept);
            m_bodyForms[body] = others;
            m_formBodies.Add(item: body);
        }
        m_formBodies.Sort();
        m_formRangesDirty = true;
    }
    // Registers a new form of a body in a free pool entry, drawn by nothing yet, and returns its pool index.
    private int Admit(BodyStamp stamp, object owner, IReadOnlyList<DynamicsRow> dynamics) {
        var fresh = RegisterBody(stamp: stamp);
        var index = FreeSlot();

        ApplyMotion(dynamics: dynamics, live: fresh, motion: stamp.Look.Motion);
        fresh.LatchedDynamics = dynamics;
        fresh.Form = new SdfMeshForm(Owner: owner);
        m_pool[index] = fresh;
        EmissionRevision++;
        return index;
    }
    // Updates a kept form in place from the stamp it now stands for: a same-content edit, a form a switch named, or a
    // restyle (Restyles), whose creation draws the same field in other colours: its palette emits anew, so the program is
    // composed again, as an appearance alone, with no form admitted or released and nothing baked. A form handed the look
    // and the dynamics rows it already latched keeps its motion plan, and only takes the stamp's size; a new look moves
    // what the form emits (its motion plan partitions its shapes), so the program is composed again.
    private void Wear(Registration live, BodyStamp stamp, IReadOnlyList<DynamicsRow> dynamics) {
        if (!SameCreation(live: live, creation: stamp.Creation)) { EmissionRevision++; }
        live.Creation = stamp.Creation;
        live.Scale = stamp.Scale;
        if (ReferenceEquals(objA: live.Look, objB: stamp.Look) && ReferenceEquals(objA: live.LatchedDynamics, objB: dynamics)) { return; }
        if (live.Look != stamp.Look) { EmissionRevision++; }
        LatchLook(live: live, stamp: stamp);
        ApplyMotion(dynamics: dynamics, live: live, motion: stamp.Look.Motion);
        live.LatchedDynamics = dynamics;
    }
    // Releases a pool entry's registration, its reads and its seat.
    private void Release(int index) {
        m_pool[index]!.Reads.Release();
        Unseat(live: m_pool[index]!);
        m_pool[index] = null;
        m_freeSlots.Push(item: index);
        EmissionRevision++;
    }
    private static bool SameCreation(Registration live, WorldPrototype creation) => SameHash(creation: live.Creation, other: creation);
    // Whether a body's named form takes a stamp by restyling in place: the same look, wearing a creation whose field is the
    // form's (WorldPrototype.FieldKey), such as one more attachment of colours alone, so its shapes, slots, meshes and
    // motion plan all stand and only its palette changes.
    private static bool Restyles(Registration live, BodyStamp stamp) =>
        ReferenceEquals(objA: live.Look, objB: stamp.Look) && string.Equals(a: live.Creation.FieldKey, b: stamp.Creation.FieldKey, comparisonType: StringComparison.Ordinal);

    // One look a body keeps resident beside the one it wears, and the creation it keeps as that look's form.
    private readonly record struct SwitchingLook(WorldLook Look, WorldPrototype Creation);

    /// <summary>Returns the creation a body wearing <paramref name="look"/> keeps as that look's form: the look's own
    /// creation, or <see langword="null"/> where the pool draws no form of it (a catalog look, a look or creation named
    /// through state, a rigid creation, which the rigid catalog copies, or a creation <paramref name="creations"/>
    /// lacks).</summary>
    /// <param name="look">The look.</param>
    /// <param name="creations">The world's creations.</param>
    /// <returns>The creation, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="look"/> or <paramref name="creations"/> is
    /// <see langword="null"/>.</exception>
    public static WorldPrototype? FormCreation(WorldLook look, IReadOnlyList<WorldPrototype> creations) {
        ArgumentNullException.ThrowIfNull(argument: look);
        ArgumentNullException.ThrowIfNull(argument: creations);

        return (((look.Name.Reference is null) && (look.Source is WorldLookSource.Creation { PrototypeId.Reference: null } source) &&
            (WorldDefinitionRows.FindCreation(creations: creations, id: source.PrototypeId.Value) is { } found) && !WorldRigidAssets.IsRigid(creation: found, look: look))
            ? found
            : null);
    }

    // The looks a body wearing each look keeps resident beside it, by the worn look's name (the assignment's resident sets,
    // WorldRowAssignment.ResidentBeside), each with the form it keeps; a look the pool draws no form of is left out. Kept
    // until the looks, the assignment or the creations move.
    private Dictionary<string, SwitchingLook[]> SwitchingLooks(IReadOnlyList<WorldLook> looks, IReadOnlyList<WorldPrototype> creations, WorldRowAssignment? assignment) {
        if (ReferenceEquals(objA: looks, objB: m_switchingLooks) && ReferenceEquals(objA: assignment, objB: m_switchingAssignment) && ReferenceEquals(objA: creations, objB: m_switchingCreations)) {
            return m_switching;
        }

        var switching = new Dictionary<string, SwitchingLook[]>(comparer: StringComparer.Ordinal);

        (m_switchingLooks, m_switchingAssignment, m_switchingCreations, m_switching) = (looks, assignment, creations, switching);
        if ((assignment is null) || (assignment.Selectors.Count == 0)) { return switching; }

        var byName = new Dictionary<string, WorldLook>(comparer: StringComparer.Ordinal);

        foreach (var look in looks) {
            if (look.Name.Reference is null) { _ = byName.TryAdd(key: look.Name.Value, value: look); }
        }
        foreach (var name in assignment.Selectors.SelectMany(selector: static selector => (selector.Resident ?? [])).Distinct(comparer: StringComparer.Ordinal)) {
            if (!byName.TryGetValue(key: name, value: out var worn) || (FormCreation(creations: creations, look: worn) is null)) { continue; }

            var kept = new List<SwitchingLook>();

            foreach (var resident in assignment.ResidentBeside(look: name)) {
                if (byName.TryGetValue(key: resident, value: out var look) && (FormCreation(creations: creations, look: look) is { } creation)) {
                    kept.Add(item: new SwitchingLook(Creation: creation, Look: look));
                }
            }
            if (kept.Count > 0) { switching[name] = [.. kept]; }
        }
        return switching;
    }
    // The forms a body keeps resident besides the one it wears, by creation hash, each as the stamp the body would wear it
    // as: the look's scale in place of the worn look's, the body's live scale kept. Null for a body wearing a look no
    // resident set names, which holds only the creation it wears.
    private Dictionary<string, BodyStamp>? Choices(BodyStamp stamp, Dictionary<string, SwitchingLook[]> switching) {
        if ((switching.Count == 0) || (stamp.Look.Name.Reference is not null) || !switching.TryGetValue(key: stamp.Look.Name.Value, value: out var kept)) { return null; }

        var choices = m_reconcileChoices;
        var unscaled = ((stamp.Look.Scale != 0f) ? (stamp.Scale / stamp.Look.Scale) : stamp.Scale);

        choices.Clear();
        foreach (var (look, creation) in kept) {
            if (SameHash(creation: creation, other: stamp.Creation)) { continue; }
            // A look with attachment choices wears what the body's registers compose, which no resident form can stand
            // for; its base's groups are shared meshes whichever composition it wears.
            if (look.Attachments is { Count: > 0 }) { continue; }
            _ = choices.TryAdd(key: creation.Hash, value: new BodyStamp(BodyIndex: stamp.BodyIndex, Creation: creation, Look: look, Scale: (unscaled * look.Scale)));
        }
        return choices;
    }

    private static bool SameHash(WorldPrototype creation, WorldPrototype other) => string.Equals(a: creation.Hash, b: other.Hash, comparisonType: StringComparison.Ordinal);

    // Publishes each body's forms' slots once a reconcile or a seat moved them, the named form first.
    private void PublishForms() {
        if (!m_formRangesDirty) { return; }
        m_formRangesDirty = false;
        m_formRanges.Clear();
        foreach (var body in m_formBodies) {
            if (!TryFindBody(bodyIndex: body, live: out var named, poolIndex: out _) || (named.Form is not { } namedForm)) { continue; }
            m_formRanges.Add(item: new SdfMeshFormRange(Form: namedForm, FirstSlot: named.SeatStart, Named: true, SlotCount: named.SeatLength));
            foreach (var index in m_bodyForms[body]) {
                if (m_pool[index] is { Form: { } form } other) { m_formRanges.Add(item: new SdfMeshFormRange(Form: form, FirstSlot: other.SeatStart, Named: false, SlotCount: other.SeatLength, Lingers: other.FormLingers)); }
            }
        }
    }
    // The first pass for a resting form: it holds the rest pose on its body's root (every slot the root's pose at the
    // registration's scale), rewritten only when the root moves or the slots changed owner.
    private void RestStep(int index, Registration live, ref PackStep step, SdfMovedTransforms moved, Span<DynamicTransform> transforms) {
        var rootSlot = step.RootSlot;
        var packedBefore = (live.Rested && ReferenceEquals(objA: m_packedRegistrations[index], objB: live));

        live.Rested = true;
        live.RateOwed = false;
        m_packedRegistrations[index] = live;
        if (!m_owners.Wake(deltaSeconds: 0f, discontinuity: !packedBefore, moved: moved, orientation: step.RootRotation, owner: index, position: step.RootPosition) &&
            (transforms[rootSlot].Scale == step.PlacementScale)) {
            step.Stage = PackStage.Retained;
            return;
        }

        var rest = new DynamicTransform(Orientation: step.RootRotation, Position: step.RootPosition) { Scale = step.PlacementScale, MaterialScale = step.PlacementScale };
        var changed = false;

        for (var slot = rootSlot; (slot < (rootSlot + step.PackedSlots)); slot++) { changed |= SdfMovedTransforms.Write(slot: slot, table: transforms, value: rest); }
        step.SlotsMoved = changed;
        step.Stage = PackStage.Rested;
    }
    // The last pass for a resting form: settles its slots with the moved set and withdraws what a drawn registration
    // shows beside its geometry (volumes, door clip, mesh draw, a held pose).
    private void EndRest(int index, Registration live, ref PackStep step, SdfMovedTransforms moved, float deltaSeconds, Span<DynamicTransform> transforms) {
        var rootSlot = step.RootSlot;

        if (step.Stage == PackStage.Rested) {
            if (step.SlotsMoved) { m_packPoseMoved = true; }
            m_owners.Settle(deltaSeconds: deltaSeconds, moved: moved.Commit(count: step.PackedSlots, moved: step.SlotsMoved, reseat: m_owners.Reseats(owner: index), start: rootSlot), owner: index);
        }
        live.PackedRoot = transforms[rootSlot];
        if (m_hasAnyVolumes && m_volumeActive[index]) {
            m_volumeActive[index] = false;
            m_packVolumesChanged = true;
        }
        SetClip(clip: null, index: index, live: live);
        SetMeshDraw(draw: null, index: index);
        Unhold(index: index);
        live.VisitPack = m_packCount;
    }
}
