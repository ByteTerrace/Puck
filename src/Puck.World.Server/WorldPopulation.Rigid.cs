using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

// ONE RIGID SOLVER. Every rigid contact, against the static field or between bodies, is solved by FixedRigidWorld's
// substep sequence, from manifolds the bodies own and carry in their continuation. A step runs the exact geometry once
// per candidate pair: one certified probe sweep per awake rigid body against the static field (ProbeRigidSurface) and
// one overlap query per broadphase pair (ResolveDynamicContacts), whose normals and depths FixedRigidContacts spreads
// over the shapes' support features. A guard sweep re-certifies only a body whose solved motion left the motion its
// probe certified. Kit bodies keep FixedStaticContactSolver's certified sweep; a kit body meets a rigid one as a static
// side that pushes with its velocity and is never pushed.
public sealed partial class WorldPopulation {
    /// <summary>The most occupied manifold slots one body's checkpoint entry can carry: one surface contact and up to
    /// <see cref="WorldBodyContactPolicy.MaximumPairsPerBody"/> body contacts, each of
    /// <see cref="FixedPairManifoldSlotTable.Capacity"/> slots.</summary>
    public const int MaximumRigidContactSlotsPerBody = ((WorldBodyContactPolicy.MaximumPairsPerBody + 1) * FixedPairManifoldSlotTable.Capacity);

    // How far a box face corner may lie outside the other box and still be clamped onto it as a contact point.
    private static readonly FixedQ4816 RigidPairClipMargin = FixedQ4816.FromDouble(value: 0.001d);

    /// <summary>Gets the rigid solver's rest offset (<see cref="FixedRigidSolverOptions.RestOffset"/>): the separation, in
    /// metres past a surface's contact skin or a body's own surface, a rigid contact settles at.</summary>
    public static FixedQ4816 RigidRestOffset { get; } = new FixedRigidSolverOptions().RestOffset;

    /// <summary>Gets the rest band, twice <see cref="RigidRestOffset"/>: a resting rigid body lies within this of its
    /// support's skin, and body pairs within it of each other keep their contact.</summary>
    public static FixedQ4816 RigidRestBand => (RigidRestOffset + RigidRestOffset);

    private readonly FixedRigidBody m_rigidSurface = new();
    private readonly List<FixedRigidBody> m_rigidStepBodies = [];
    // The step's contacts: one per pair the step's generation touched, each with its manifold loaded from the owner's
    // stored slots and associated with the step's candidates, and where each lies; reused from step to step. A contact
    // is touched this step exactly when it is here.
    private RigidStepContact[] m_stepContacts = [];
    private int m_stepContactCount;
    private readonly Dictionary<long, int> m_stepContactIndex = [];
    // The step's contacts ordered by owner then partner (the surface first), for an owner's run of them.
    private long[] m_stepContactKeys = [];
    private int[] m_stepContactOrder = [];
    // The step contacts the solve reads, in the order one sweep over every manifold solves them (AddRigidStepManifolds),
    // and each one's two sides as the island split reads them: the roster ordinal of a dynamic side, -1 for a static one.
    private int[] m_stepManifoldContacts = [];
    private int[] m_stepManifoldSideA = [];
    private int[] m_stepManifoldSideB = [];
    // The manifolds the step solves, island by island (WorldPopulation.RigidPartitions.cs), and the step contact each was
    // copied from.
    private FixedRigidManifold[] m_stepManifolds = [];
    private int[] m_islandContacts = [];

    // One contact the step touched: the owning body, its partner and the pair's manifold.
    private struct RigidStepContact {
        public int Owner;
        public int Partner;
        public FixedRigidManifold Manifold;
    }
    // A step contact's key: ascending by owner, then by partner with the surface (-1) first.
    private static long StepContactKey(int owner, int partner) => ((((long)owner) << 32) | ((uint)(partner + 1)));
    // The step's bodies, ascending by entity index: what the rigid partitions cut (WorldPopulation.RigidPartitions.cs).
    private readonly List<int> m_rigidRoster = [];
    private readonly List<FixedTwoBodyContact> m_rigidCandidates = [];
    private readonly List<RigidPairHit> m_rigidPairHits = [];
    private List<int>?[] m_rigidContactReferrers = [];

    private FixedRigidWorld? m_rigidWorld;
    private ulong m_rigidTickStepTicks;

    /// <summary>Gets the number of contact manifolds the most recent rigid step solved.</summary>
    public int RigidManifoldsThisTick { get; private set; }
    /// <summary>Gets the number of contact points (constraint slots) the most recent rigid step solved.</summary>
    public int RigidContactPointsThisTick { get; private set; }
    /// <summary>Gets the number of rigid bodies the most recent rigid step integrated.</summary>
    public int RigidBodiesThisTick { get; private set; }
    /// <summary>Gets the number of guard sweeps the most recent rigid step ran: bodies whose solved motion left the
    /// motion their probe certified.</summary>
    public int RigidGuardSweepsThisTick { get; private set; }
    /// <summary>Gets the document-derived speed a <c>body.impulse</c> command's resulting velocity may not exceed —
    /// <see cref="WorldFacePortalPolicy.SpeedCeiling"/>, the fastest travel the document declares.
    /// <see cref="WorldBody.TryApplyRigidImpulse"/> refuses by name rather than applying a delta
    /// that would carry a rigid body past it, so a degenerate impulse magnitude never reaches the solver as an
    /// unrepresentable velocity.</summary>
    public FixedQ4816 RigidVelocityCeiling => m_rigidVelocityCeiling;

    // A broadphase pair within its speculative margin: the correction's direction is the contact normal, and the depth
    // is the signed overlap (negative is a gap the step may close).
    private readonly record struct RigidPairHit(int Left, int Right, FixedVector3 Correction, FixedQ4816 Depth, FixedQ4816 Margin);
    // The bits one volume's index takes in a compound pair's source id ((left << bits) | right): enough for every index
    // under the volume cap, so no two volume pairs of one body pair share an id.
    private static readonly int VolumeIndexBits = (System.Numerics.BitOperations.Log2(value: (uint)(Puck.World.WorldCollider.MaxVolumes - 1)) + 1);

    /// <summary>Describes the rigid solver's current census and last-tick work — the <c>world.budget</c> cost-sheet
    /// segment: rigid body count, resting and sleeping counts, the bodies, manifolds and contact points the last step
    /// solved, its guard sweeps and solver refusals, and the compiled policy.</summary>
    /// <returns>The segment.</returns>
    public string DescribeRigidWork() {
        var rigidCount = 0;
        var restingCount = 0;

        for (var index = 0; (index < m_entries.Length); index++) {
            if (m_entries[index] is not { Active: true, Body: { IsRigid: true } body }) {
                continue;
            }

            rigidCount++;

            if (body.Resting) {
                restingCount++;
            }
        }

        return $"rigid {rigidCount} body/bodies ({restingCount} resting, {SleepingRigidBodies} sleeping), solved {RigidBodiesThisTick} body/bodies over {RigidManifoldsThisTick} manifold(s) and {RigidContactPointsThisTick} contact point(s), substeps={m_bodyContactPolicy.RigidSubstepCeiling}, guardSweeps={RigidGuardSweepsThisTick}, refusals={(m_rigidWorld?.RefusalCount ?? 0)}, contactBudget={(m_bodyContactPolicy.MaxPairsPerBody + 1)}/body, restSpeed<={m_bodyContactPolicy.RigidRestSpeed:0.###} restHold={m_bodyContactPolicy.RigidRestHoldSeconds:0.###}s guardFraction={m_bodyContactPolicy.RigidSubstepTravelFraction:0.###} guardMinTravel={m_bodyContactPolicy.RigidSubstepMinimumTravel:0.####} restitutionSpeed={m_bodyContactPolicy.RigidPairRestitutionSpeed:0.###} impulseVelocityCeiling={((double)m_rigidVelocityCeiling):0.###}";
    }

    // The solver for the step's rate, formed once per rate and policy.
    private FixedRigidWorld RigidWorld(ulong stepTicks) {
        var ticksPerSecond = FixedTickConversion.TicksPerSecond;

        if ((stepTicks == 0UL) || ((ticksPerSecond % stepTicks) != 0UL)) {
            throw new InvalidOperationException(message: $"a rigid step of {stepTicks} engine ticks does not divide one second of {ticksPerSecond}.");
        }

        var rateHz = checked((int)(ticksPerSecond / stepTicks));

        if (
            (m_rigidWorld is not { } world) ||
            (world.Options.RateHz != rateHz) ||
            (world.Options.SubstepCount != m_rigidContactPolicy.SubstepCeiling) ||
            (world.Options.RestitutionThreshold != m_rigidContactPolicy.PairRestitutionThreshold) ||
            (world.Options.ContactHertz != m_rigidContactPolicy.ContactHertz) ||
            (world.Options.ContactDampingRatio != m_rigidContactPolicy.ContactDampingRatio) ||
            (world.Options.ContactSpeed != m_rigidContactPolicy.ContactSpeed)
        ) {
            m_rigidWorld = world = new FixedRigidWorld(options: new FixedRigidSolverOptions {
                ContactDampingRatio = m_rigidContactPolicy.ContactDampingRatio,
                ContactHertz = m_rigidContactPolicy.ContactHertz,
                ContactSpeed = m_rigidContactPolicy.ContactSpeed,
                RateHz = rateHz,
                RestOffset = RigidRestOffset,
                RestitutionThreshold = m_rigidContactPolicy.PairRestitutionThreshold,
                Scales = FixedWorldRigid.Scales,
                SubstepCount = m_rigidContactPolicy.SubstepCeiling,
            });
        }

        return world;
    }
    // Solves one step of every awake rigid body: probes, candidates, the solve, the commit and the rest latch. The pair
    // hits are the broadphase's overlapping pairs with a rigid side, every sleeper among them already woken. The probes
    // and the commits run in the rigid partitions, forked across jobs (WorldPopulation.RigidPartitions.cs); the result
    // is the same at any worker count.
    private void SolveRigidContacts(Puck.Hosting.Jobs.JobPool? jobs) {
        RigidBodiesThisTick = 0;
        RigidManifoldsThisTick = 0;
        RigidContactPointsThisTick = 0;
        RigidGuardSweepsThisTick = 0;
        m_rigidRoster.Clear();
        m_stepContactCount = 0;
        m_stepContactIndex.Clear();

        if (m_rigidTickStepTicks == 0UL) {
            m_rigidPairHits.Clear();

            return;
        }

        foreach (var index in m_awakeBodies) {
            if (
                !m_entries[index].Active ||
                (m_entries[index].Body is not { IsRigid: true, CarriedBy: null, Collider: not null } body)
            ) {
                continue;
            }

            // A body woken during this tick's contacts joins the step it was not prepared for.
            if (!body.RigidStepPrepared) {
                body.PrepareRigidStep(entityIndex: index, stepTicks: m_rigidTickStepTicks);
            }

            if (body.RigidStepPrepared) {
                m_rigidRoster.Add(item: index);
            }
        }

        if (m_rigidRoster.Count == 0) {
            m_rigidPairHits.Clear();

            return;
        }

        var world = RigidWorld(stepTicks: m_rigidTickStepTicks);

        // One exact query per surface within each body's reach, and its surface contacts' manifold: the probe phase. The
        // partitions' surface contacts open in roster order, as a serial probe of the roster opens them.
        PlanRigidPartitions();
        ForkRigidPartitions(jobs: jobs, phase: RigidPhase.Probe);
        foreach (var partition in m_activeRigidPartitions) {
            ApplyStepLog(log: partition.Log);
            for (var member = 0; (member < partition.Count); member++) {
                if (partition.Touched[member]) {
                    _ = OpenStepContact(manifold: in partition.SurfaceManifolds[member], owner: m_rigidRoster[(partition.Start + member)],
                        partner: WorldRigidContacts.Surface);
                }
            }
        }

        // One overlap query per pair, already run by the broadphase: its body contacts.
        foreach (var hit in m_rigidPairHits) {
            var left = m_entries[hit.Left].Body!;
            var right = m_entries[hit.Right].Body!;
            var normal = hit.Correction.Normalize();
            var depth = hit.Depth;

            m_rigidCandidates.Clear();

            var (owner, partner) = WorldRigidContacts.Owner(left: hit.Left, leftRigid: left.IsRigid, right: hit.Right, rightRigid: right.IsRigid);
            var ownerBody = m_entries[owner].Body!;
            var partnerBody = m_entries[partner].Body!;
            var ownerVolumes = ownerBody.ScaledColliderVolumes();
            var partnerVolumes = partnerBody.ScaledColliderVolumes();
            var ownerIsA = WorldRigidContacts.OwnerIsA(partnerRigid: partnerBody.IsRigid);

            if ((ownerVolumes.Length == 1) && (partnerVolumes.Length == 1)) {
                if (ownerIsA) {
                    // The owner is the pair's A side; the normal runs from right to left.
                    _ = FixedRigidContacts.AppendPair(
                        a: ownerBody.RigidContactShape(id: owner),
                        b: partnerBody.RigidContactShape(id: partner),
                        candidates: m_rigidCandidates,
                        clipMargin: RigidPairClipMargin,
                        depth: depth,
                        normal: ((owner == hit.Right) ? normal : -normal),
                        sourceId: 0
                    );
                } else {
                    // The owner is the pair's B side; the kit body is a static A side.
                    _ = FixedRigidContacts.AppendWitness(
                        aCenter: partnerBody.FixedPosition,
                        aId: partner,
                        b: ownerBody.RigidContactShape(id: owner),
                        candidates: m_rigidCandidates,
                        depth: depth,
                        normal: ((owner == hit.Left) ? normal : -normal),
                        sourceId: 0
                    );
                }
            } else {
                for (var va = 0; (va < ownerVolumes.Length); va++) {
                    for (var vb = 0; (vb < partnerVolumes.Length); vb++) {
                        if (!FixedDynamicBodyContacts.TryVolumeCorrection(
                            leftPosition: ownerBody.FixedPosition,
                            leftOrientation: ownerBody.FixedOrientation,
                            left: in ownerVolumes[va],
                            rightPosition: partnerBody.FixedPosition,
                            rightOrientation: partnerBody.FixedOrientation,
                            right: in partnerVolumes[vb],
                            tieBreaker: (((hit.Left ^ hit.Right) ^ (va * 17)) ^ (vb * 31)),
                            margin: hit.Margin,
                            correction: out var volCorrection
                        )) {
                            continue;
                        }

                        var volNormal = volCorrection.Normalize();

                        if (volNormal == FixedVector3.Zero) {
                            continue;
                        }

                        var volDepth = (volCorrection.Length - hit.Margin);
                        var pairSourceId = ((va << VolumeIndexBits) | vb);
                        var featureOffset = (pairSourceId << 6);

                        if (ownerIsA) {
                            _ = FixedRigidContacts.AppendPair(
                                a: ownerBody.RigidContactShape(id: owner, volumeIndex: va),
                                b: partnerBody.RigidContactShape(id: partner, volumeIndex: vb),
                                candidates: m_rigidCandidates,
                                clipMargin: RigidPairClipMargin,
                                depth: volDepth,
                                featureOffset: featureOffset,
                                normal: -volNormal,
                                sourceId: pairSourceId
                            );
                        } else {
                            _ = FixedRigidContacts.AppendWitness(
                                aCenter: partnerBody.FixedPosition,
                                aId: partner,
                                b: ownerBody.RigidContactShape(id: owner, volumeIndex: va),
                                candidates: m_rigidCandidates,
                                depth: volDepth,
                                featureOffset: featureOffset,
                                normal: volNormal,
                                sourceId: pairSourceId
                            );
                        }
                    }
                }

                TrimRigidCandidates(candidates: m_rigidCandidates, limit: FixedPairManifoldSlotTable.Capacity);
            }

            if (!ownerBody.RigidStepPrepared && !partnerBody.RigidStepPrepared) {
                continue;
            }

            Associate(owner: owner, partner: partner);
        }

        m_rigidPairHits.Clear();

        // The solver views, in roster order, then the touched manifolds in owner then partner order: every body contact
        // first and every surface contact last, so within each pass the static surfaces answer what the body contacts
        // did. A push between bodies is then met by the ground before the bodies integrate, rather than a pass later.
        // That is the order one sweep over every manifold solves them in; the islands keep it, filtered.
        m_rigidStepBodies.Clear();
        OrderStepContacts();

        foreach (var index in m_rigidRoster) {
            m_rigidStepBodies.Add(item: m_entries[index].Body!.RigidSolverHandle());
        }

        var solved = 0;

        MapRigidRoster(mapped: true);
        try {
            for (var surfaces = 0; (surfaces < 2); surfaces++) {
                foreach (var index in m_rigidRoster) {
                    solved = AddRigidStepManifolds(index: index, solved: solved, surfaces: (surfaces == 1));
                }
                if (surfaces == 0) {
                    // A carried lower-index body can own the pair, but is never an integrated member of the roster.
                    for (var carry = 0; (carry < m_activeCarryCount); carry++) {
                        solved = AddRigidStepManifolds(index: m_activeCarries[carry].TargetIndex, solved: solved, surfaces: false);
                    }
                }
            }
        } finally {
            MapRigidRoster(mapped: false);
        }

        // The solve, island by island, forked across jobs (WorldPopulation.RigidPartitions.cs).
        SolveRigidIslands(jobs: jobs, solved: solved, world: world);
        // The solve's slots go back to the contacts they were copied from, which the support reads and the store take.
        for (var position = 0; (position < solved); position++) {
            m_stepContacts[m_islandContacts[position]].Manifold = m_stepManifolds[position];
        }
        RigidBodiesThisTick = m_rigidRoster.Count;
        RigidManifoldsThisTick = solved;
        RigidContactPointsThisTick = world.LastStepConstraintCount;

        // Each body's commit of the solve and its finish: the settle phase.
        ForkRigidPartitions(jobs: jobs, phase: RigidPhase.Settle);
        foreach (var partition in m_activeRigidPartitions) {
            ApplyStepLog(log: partition.Log);
            RigidGuardSweepsThisTick += partition.GuardSweeps;
        }

        // Stored only once every body has read its support: a contact another body owns supports this one too. Every
        // contact the step touched stores what its association and solve left; then a stepped body's contact the step
        // produced no candidates for is released.
        for (var at = 0; (at < m_stepContactCount); at++) {
            ref var contact = ref m_stepContacts[at];

            if (!m_entries[contact.Owner].Body!.StoreRigidContact(manifold: ref contact.Manifold, partner: contact.Partner) && (contact.Partner >= 0)) {
                RemoveRigidReferrer(owner: contact.Owner, partner: contact.Partner);
            }
        }
        foreach (var index in m_rigidRoster) {
            ReleaseUntouchedRigidContacts(index: index);
        }
        for (var carry = 0; (carry < m_activeCarryCount); carry++) {
            ReleaseUntouchedRigidContacts(index: m_activeCarries[carry].TargetIndex);
        }
    }
    // Sorts the step's contacts by owner then partner, the order an owner's run of them is read in.
    private void OrderStepContacts() {
        ArrayCapacity.EnsureLength(ref m_stepContactKeys, m_stepContactCount);
        ArrayCapacity.EnsureLength(ref m_stepContactOrder, m_stepContactCount);
        for (var at = 0; (at < m_stepContactCount); at++) {
            m_stepContactKeys[at] = StepContactKey(owner: m_stepContacts[at].Owner, partner: m_stepContacts[at].Partner);
            m_stepContactOrder[at] = at;
        }
        Array.Sort(keys: m_stepContactKeys, items: m_stepContactOrder, index: 0, length: m_stepContactCount);
    }
    // The step contacts one body owns: a run of the sorted order, ascending by partner (the surface first).
    private ReadOnlySpan<int> StepContactsOf(int owner) {
        var keys = m_stepContactKeys.AsSpan(length: m_stepContactCount, start: 0);
        var start = keys.BinarySearch((((long)owner) << 32));

        start = ((start < 0) ? ~start : start);

        var end = start;

        while ((end < keys.Length) && ((keys[end] >> 32) == owner)) { end++; }
        return m_stepContactOrder.AsSpan(length: (end - start), start: start);
    }
    // The step contact of a pair, or -1 when the step did not touch it.
    private int StepContact(int owner, int partner) => (m_stepContactIndex.TryGetValue(key: StepContactKey(owner: owner, partner: partner), value: out var at) ? at : -1);
    // Adds one body's touched manifolds of one kind (its surface contact, or its body contacts) to the step, each with
    // its solver views and the pair's coefficients, in the solve's order with the sides the island split reads; answers
    // the solve's new count.
    private int AddRigidStepManifolds(int index, int solved, bool surfaces) {
        var body = m_entries[index].Body!;

        foreach (var at in StepContactsOf(owner: index)) {
            ref var contact = ref m_stepContacts[at];

            if ((contact.Partner == WorldRigidContacts.Surface) != surfaces) {
                continue;
            }

            ref var manifold = ref contact.Manifold;
            int sideA;
            int sideB;

            if (contact.Partner == WorldRigidContacts.Surface) {
                manifold.BodyA = m_rigidSurface;
                manifold.BodyB = body.RigidSolverHandle();
                manifold.Friction = body.RigidFriction;
                manifold.Restitution = body.RigidRestitution;
                manifold.RollingResistance = body.RigidRollingResistance;
                sideA = -1;
                sideB = RigidIslandSide(handle: manifold.BodyB, index: index);
            } else if (m_entries[contact.Partner].Body is { IsRigid: true } other) {
                if (!other.RigidStepPrepared && (other.CarriedBy is null)) {
                    continue;
                }

                manifold.BodyA = body.RigidSolverHandle();
                manifold.BodyB = other.RigidSolverHandle();
                manifold.Friction = AverageNonnegative(left: body.RigidFriction, right: other.RigidFriction);
                manifold.Restitution = AverageNonnegative(left: body.RigidRestitution, right: other.RigidRestitution);
                manifold.RollingResistance = AverageNonnegative(left: body.RigidRollingResistance, right: other.RigidRollingResistance);
                sideA = RigidIslandSide(handle: manifold.BodyA, index: index);
                sideB = RigidIslandSide(handle: manifold.BodyB, index: contact.Partner);
            } else {
                manifold.BodyA = m_entries[contact.Partner].Body!.RigidSolverHandle();
                manifold.BodyB = body.RigidSolverHandle();
                manifold.Friction = body.RigidFriction;
                manifold.Restitution = body.RigidRestitution;
                manifold.RollingResistance = body.RigidRollingResistance;
                sideA = RigidIslandSide(handle: manifold.BodyA, index: contact.Partner);
                sideB = RigidIslandSide(handle: manifold.BodyB, index: index);
            }

            ArrayCapacity.EnsureLength(ref m_stepManifoldContacts, (solved + 1));
            ArrayCapacity.EnsureLength(ref m_stepManifoldSideA, (solved + 1));
            ArrayCapacity.EnsureLength(ref m_stepManifoldSideB, (solved + 1));
            m_stepManifoldContacts[solved] = at;
            m_stepManifoldSideA[solved] = sideA;
            m_stepManifoldSideB[solved] = sideB;
            solved++;
        }
        return solved;
    }
    // Whether a pair with a sleeper is the resting contact the sleeper was parked in: an occupied contact between them
    // whose overlap reaches no deeper than the contact reach plus the rigid support travel (FieldWakeMargin).
    private bool RestingContactHolds(int left, int right, FixedQ4816 depth) {
        if (((m_entries[left].Body is { CarriedBy: not null } heldLeft) &&
                ((heldLeft.FixedPosition != heldLeft.FixedPreviousPosition) || (heldLeft.ApproximateWorldVelocity() != FixedVector3.Zero))) ||
            ((m_entries[right].Body is { CarriedBy: not null } heldRight) &&
                ((heldRight.FixedPosition != heldRight.FixedPreviousPosition) || (heldRight.ApproximateWorldVelocity() != FixedVector3.Zero)))) {
            return false;
        }
        var (owner, partner) = WorldRigidContacts.Owner(left: left, leftRigid: m_entries[left].Body!.IsRigid, right: right, rightRigid: m_entries[right].Body!.IsRigid);

        return (m_entries[owner].Body!.HasRigidContact(partner: partner) && (depth <= FieldWakeMargin()));
    }
    // Associates the step's candidates into a pair's contact, which the step touches: on its first touch this step its
    // manifold is loaded from the owner's stored slots.
    private void Associate(int owner, int partner) {
        ThrowIfManifoldOverflows(candidates: m_rigidCandidates.Count);

        if (!m_stepContactIndex.TryGetValue(key: StepContactKey(owner: owner, partner: partner), value: out var at)) {
            at = OpenStepContact(manifold: default, owner: owner, partner: partner);
            m_entries[owner].Body!.LoadRigidContact(manifold: ref m_stepContacts[at].Manifold, partner: partner);
            if (partner >= 0) { AddRigidReferrer(owner: owner, partner: partner); }
        }
        m_stepContacts[at].Manifold.Associate(candidates: m_rigidCandidates);
    }
    // Opens the step contact of a pair the step has not touched yet, holding a manifold, and answers where it lies.
    private int OpenStepContact(int owner, int partner, in FixedRigidManifold manifold) {
        var at = m_stepContactCount++;

        ArrayCapacity.EnsureLength(ref m_stepContacts, m_stepContactCount);
        m_stepContactIndex.Add(key: StepContactKey(owner: owner, partner: partner), value: at);

        ref var created = ref m_stepContacts[at];

        created.Owner = owner;
        created.Partner = partner;
        created.Manifold = manifold;
        return at;
    }
    // A pair's candidates fill at most the slots of its manifold.
    private static void ThrowIfManifoldOverflows(int candidates) {
        if (candidates > FixedPairManifoldSlotTable.Capacity) {
            throw new InvalidOperationException(message: $"a rigid contact generated {candidates} candidates, past the {FixedPairManifoldSlotTable.Capacity} slots of its manifold.");
        }
    }
    // Whether a contact under the walkable slope carried load this step, whichever body owns it.
    private bool RigidSupported(int index) {
        foreach (var at in StepContactsOf(owner: index)) {
            ref var contact = ref m_stepContacts[at];
            var ownerIsA = WorldRigidContacts.OwnerIsA(partnerRigid: ((contact.Partner >= 0) && (m_entries[contact.Partner].Body is { IsRigid: true })));

            if (Supports(manifold: ref contact.Manifold, towardB: !ownerIsA)) {
                return true;
            }
        }

        if ((index < m_rigidContactReferrers.Length) && (m_rigidContactReferrers[index] is { } referrers)) {
            foreach (var owner in referrers) {
                if ((StepContact(owner: owner, partner: index) is var at and >= 0) && Supports(manifold: ref m_stepContacts[at].Manifold, towardB: true)) {
                    return true;
                }
            }
        }

        return false;
    }
    private bool Supports(ref FixedRigidManifold manifold, bool towardB) {
        for (var slot = 0; (slot < FixedPairManifoldSlotTable.Capacity); slot++) {
            ref readonly var state = ref manifold.Slots[slot];

            if (
                (state.Disposition == FixedPairManifoldSlotDisposition.Constraint) &&
                (state.NormalImpulseRaw > 0L) &&
                ((towardB ? state.Normal.Y : -state.Normal.Y) >= m_walkableThreshold)
            ) {
                return true;
            }
        }

        return false;
    }
    // The world point of the most loaded surface contact point, for the contact diagnostics.
    private FixedVector3? LoadedSurfacePoint(int index) {
        var at = StepContact(owner: index, partner: WorldRigidContacts.Surface);

        if (at < 0) {
            return null;
        }

        ref var surface = ref m_stepContacts[at].Manifold;
        var loaded = -1;

        for (var slot = 0; (slot < FixedPairManifoldSlotTable.Capacity); slot++) {
            if (
                (surface.Slots[slot].NormalImpulseRaw > 0L) &&
                ((loaded < 0) || (surface.Slots[slot].NormalImpulseRaw > surface.Slots[loaded].NormalImpulseRaw))
            ) {
                loaded = slot;
            }
        }

        return ((loaded < 0) ? null : (m_entries[index].Body!.RigidCenterOfMass + surface.Slots[loaded].AnchorB));
    }
    // A stepped body's contact the step produced no candidates for is released; a touched one was stored.
    private void ReleaseUntouchedRigidContacts(int index) {
        var body = m_entries[index].Body!;
        Span<int> untouched = stackalloc int[(WorldBodyContactPolicy.MaximumPairsPerBody + 1)];
        var count = 0;

        foreach (var partner in body.RigidContactPartners) {
            if ((StepContact(owner: index, partner: partner) < 0) && (count < untouched.Length)) { untouched[count++] = partner; }
        }
        foreach (var partner in untouched[..count]) {
            if (partner >= 0) {
                RemoveRigidReferrer(owner: index, partner: partner);
            }

            body.ReleaseRigidContact(partner: partner);
        }
    }
    private void AddRigidReferrer(int owner, int partner) {
        if (m_rigidContactReferrers.Length != Capacity) {
            Array.Resize(array: ref m_rigidContactReferrers, newSize: Capacity);
        }

        var referrers = (m_rigidContactReferrers[partner] ??= []);
        var position = referrers.BinarySearch(item: owner);

        if (position < 0) {
            referrers.Insert(index: ~position, item: owner);
        }
    }
    private void RemoveRigidReferrer(int owner, int partner) {
        if (
            (partner < m_rigidContactReferrers.Length) &&
            (m_rigidContactReferrers[partner] is { } referrers)
        ) {
            var position = referrers.BinarySearch(item: owner);

            if (position >= 0) {
                referrers.RemoveAt(index: position);
            }
        }
    }
    /// <summary>Releases every contact a slot's body owns and every contact another body owns with it: the slot's body
    /// left, or changed into one whose contacts no longer mean anything.</summary>
    /// <param name="index">The slot's population index.</param>
    /// <param name="keepReferred">Whether contacts other bodies own with this slot stay: the slot still holds a body
    /// they may touch.</param>
    private void ForgetRigidContacts(int index, bool keepReferred) {
        if (m_entries[index].Body is { } body) {
            foreach (var partner in body.RigidContactPartners) {
                if (partner >= 0) {
                    RemoveRigidReferrer(owner: index, partner: partner);
                }
            }
            body.ReleaseRigidContacts();
        }

        if (
            keepReferred ||
            (index >= m_rigidContactReferrers.Length) ||
            (m_rigidContactReferrers[index] is not { } referrers)
        ) {
            return;
        }

        foreach (var owner in referrers) {
            if (m_entries[owner].Body is not { } ownerBody) {
                continue;
            }

            ownerBody.ReleaseRigidContact(partner: index);
        }

        referrers.Clear();
    }
    // The partner index derives from the owned contacts alone; a restore rebuilds it whole.
    private void RebuildRigidContactReferrers() {
        if (m_rigidContactReferrers.Length != Capacity) {
            m_rigidContactReferrers = new List<int>?[Capacity];
        }

        foreach (var referrers in m_rigidContactReferrers) {
            referrers?.Clear();
        }

        for (var index = 0; (index < Capacity); index++) {
            if (m_entries[index] is not { Active: true, Body: { } body }) {
                continue;
            }

            foreach (var partner in body.RigidContactPartners) {
                if (partner >= 0) {
                    AddRigidReferrer(owner: index, partner: partner);
                }
            }
        }
    }
    // Writes a checkpoint entry's contact slots into its body; the partner index is rebuilt after every entry.
    private void ApplyRigidContactImages(int index, ReadOnlySpan<WorldRigidContactSlot> images) =>
        m_entries[index].Body!.RestoreRigidContactSlots(slots: images);

    /// <summary>Restores one live body's owned contacts from its captured image: the scoped replay's restore of a body
    /// continuation.</summary>
    /// <param name="index">The body's population index.</param>
    /// <param name="images">The captured contact slots.</param>
    internal void RestoreRigidContacts(int index, ReadOnlySpan<WorldRigidContactSlot> images) {
        ForgetRigidContacts(index: index, keepReferred: true);
        ApplyRigidContactImages(images: images, index: index);

        foreach (var partner in m_entries[index].Body!.RigidContactPartners) {
            if (partner >= 0) {
                AddRigidReferrer(owner: index, partner: partner);
            }
        }
    }

    // A captured contact image names valid slots in ascending (partner, slot) order, on a rigid body, with partners the
    // owner rule (WorldRigidContacts.Owner) gives this body: the static field, a kit body, or a rigid body of higher index.
    private void ValidateRigidContactImages(in WorldPopulationEntryCheckpoint captured, WorldPopulationEntryCheckpoint?[] restored, byte seatKit) {
        var images = captured.Body.Contacts.Slots.Span;

        if (images.Length == 0) {
            return;
        }

        if (m_kits[CapturedKitIndex(captured: captured, seatKit: seatKit)].Rigid is null) {
            throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} carries rigid contacts without a rigid facet.");
        }

        var previous = (Partner: int.MinValue, Slot: int.MinValue);

        foreach (var image in images) {
            var key = (image.Partner, image.Slot);

            if (
                (key.CompareTo(other: previous) <= 0) ||
                (((uint)image.Slot) >= FixedPairManifoldSlotTable.Capacity) ||
                (image.IdleSteps < 0) ||
                (image.NormalImpulseRaw < 0L) ||
                ((image.Partner != WorldRigidContacts.Surface) && (
                    (((uint)image.Partner) >= ((uint)Capacity)) ||
                    (image.Partner == captured.Index) ||
                    (restored[image.Partner] is not { } partner) ||
                    (WorldRigidContacts.Owner(
                        left: captured.Index,
                        leftRigid: true,
                        right: image.Partner,
                        rightRigid: (m_kits[CapturedKitIndex(captured: partner, seatKit: seatKit)].Rigid is not null)
                    ).Owner != captured.Index)
                ))
            ) {
                throw new InvalidOperationException(message: $"population checkpoint entry {captured.Index} has an invalid rigid contact slot.");
            }

            previous = key;
        }
    }
    // (left + right) / 2 rounded to nearest, ties to even — the same value (left + right) * 0.5 yields through the
    // fixed-point multiply — computed on the halves so the intermediate sum can never leave the raw.
    private static FixedQ4816 AverageNonnegative(FixedQ4816 left, FixedQ4816 right) {
        var leftRaw = Math.Max(
            val1: 0L,
            val2: left.Value
        );
        var rightRaw = Math.Max(
            val1: 0L,
            val2: right.Value
        );
        var halvesRaw = ((leftRaw >> 1) + (rightRaw >> 1));
        var lowBits = ((leftRaw & 1L) + (rightRaw & 1L));
        var averageRaw = (halvesRaw + ((lowBits == 2L)
            ? 1L
            : ((lowBits == 1L)
                ? halvesRaw & 1L
                : 0L)));

        return FixedQ4816.FromRawBits(value: averageRaw);
    }

    private static void TrimRigidCandidates(List<FixedTwoBodyContact> candidates, int limit) {
        if (candidates.Count <= limit) {
            return;
        }

        for (var i = 1; (i < candidates.Count); i++) {
            var current = candidates[i];
            var j = (i - 1);

            while ((j >= 0) && (CompareCandidate(left: candidates[j], right: current) > 0)) {
                candidates[(j + 1)] = candidates[j];
                j--;
            }

            candidates[(j + 1)] = current;
        }

        candidates.RemoveRange(index: limit, count: (candidates.Count - limit));

        static int CompareCandidate(in FixedTwoBodyContact left, in FixedTwoBodyContact right) {
            var order = left.Separation.Value.CompareTo(value: right.Separation.Value);

            if (order != 0) {
                return order;
            }

            order = left.SourceId.CompareTo(value: right.SourceId);

            if (order != 0) {
                return order;
            }

            return left.FeatureId.CompareTo(value: right.FeatureId);
        }
    }
}
