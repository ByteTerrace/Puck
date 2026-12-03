using Puck.Maths;

namespace Puck.World.Server;

/// <summary>
/// A non-rigid body's idle floor: once its motion program has produced no motion and it has received no intent for
/// the authored <c>bodies.sleepAfterSeconds</c>, <see cref="WorldPopulation.AdvanceSimulated"/> stops
/// staging and advancing it outright — no motion program, no contact solve — until something wakes it. A rigid or
/// carried body never reaches this: both already return from <see cref="Advance"/> before <see cref="Advance"/>'s
/// own sleep bookkeeping runs. A rigid kit's rest latch (<see cref="Resting"/>) instead parks complete contact
/// islands in the population. A change to any member wakes the whole island before its next solve.
/// </summary>
public sealed partial class WorldBody {
    private WorldPopulation? m_population;
    private int m_populationIndex;
    // The body's island state: 0 while Awake, otherwise Parked(root) as one plus the root slot it parked with. Only
    // the population's island membership writes it (WorldPopulation.ParkIslandMember and WakeIsland), which indexes the
    // same fact by root, so the two can never describe different islands.
    private int m_rigidSleepRootPlusOne;

    /// <summary>Gets the name of the kit row the body runs, or <see langword="null"/> for a body bound to no population.</summary>
    public string? KitName => m_population?.KitName(index: m_populationIndex);
    /// <summary>Gets the name of the look row the body wears, or <see langword="null"/> for a body bound to no population.</summary>
    public string? LookName => m_population?.LookName(index: m_populationIndex);
    internal bool PopulationSleeping => (m_rigidSleepRootPlusOne != 0);
    internal int RigidSleepRootPlusOne => m_rigidSleepRootPlusOne;
    internal ulong LastContactFieldVersion => m_lastContactFieldVersion;

    internal void BindPopulation(int index, WorldPopulation? population) {
        m_populationIndex = index;
        m_population = population;
        m_action.Binding.Bind(notes: population?.SlotNotes, slot: index);
    }
    internal void ParkRigidIsland(int rootPlusOne, ulong contactFieldVersion) {
        m_rigidSleepRootPlusOne = rootPlusOne;
        m_lastContactFieldVersion = contactFieldVersion;
        m_previousPosition = m_position;
    }
    internal void WakeRigidIsland() {
        m_rigidSleepRootPlusOne = 0;
        InvalidateRigidRest();
        // A body woken during this tick's contacts joins the rigid step it was not prepared for: the population
        // prepares it there (WorldPopulation.SolveRigidContacts). Its contacts keep their warm start.
        m_rigidStepTicks = 0UL;
    }

    private void NotifyPopulationWake() {
        if (m_stepLog is { } log) { log.Woke(index: m_populationIndex); } else { m_population?.BodyWoke(index: m_populationIndex); }
    }
    // A changed body fact, through the partition's log while one steps the body.
    private void NotifyPopulationFactChanged() {
        if (m_stepLog is { } log) { log.FactChanged(index: m_populationIndex); } else { m_population?.NoteBodyFactChanged(index: m_populationIndex); }
    }
    // The body's side of the population's discontinuity door (WorldPopulation.DisturbBody): every change that makes
    // the body's contacts describe something it no longer is (a teleport, a collider or rigid-facet change) calls this
    // before it lands, so whatever rests on the body or holds it wakes and the contacts are forgotten. A body outside a
    // population owns no contacts: the door forgets them before the slot lets the body go.
    private void Disturb() => m_population?.DisturbBody(index: m_populationIndex);

    // 0 while awake; otherwise the simulation tick this body fell asleep at (see AsleepSinceTick's own read-back
    // contract). sleepAfterTicks is validated non-negative and this only ever gets a value at least that large, so
    // 0 as the sentinel never collides with a genuine sleep tick.
    private ulong m_asleepSinceTick;
    // Consecutive engine ticks (stepTicks accumulated) this body has produced no motion and received no intent —
    // reset to 0 the instant either happens. Meaningless once m_asleepSinceTick is set.
    private ulong m_sleepIdleTicks;
    internal FixedVector3? IdleSleepGravity { get; private set; }
    internal FixedVector3? SolvedGravity => TrySolvedGravity(out var acceleration) ? acceleration : null;
    // The population's ContactFieldVersion as of this body's last Advance (ordinary or deferred) — compared on the
    // next tick to decide whether the surface it sleeps against could now answer differently.
    private ulong m_lastContactFieldVersion;

    /// <summary>Gets a value indicating whether this body is asleep.</summary>
    public bool Asleep => (m_asleepSinceTick != 0UL);
    /// <summary>Gets the simulation tick this body fell asleep at, or 0 while awake — the <c>body.where</c> read-back.</summary>
    public ulong AsleepSinceTick => m_asleepSinceTick;

    /// <summary>Wakes this body through <see cref="WakeUp"/> when it is asleep or parked in a rigid island, and does
    /// nothing to an awake one: the door a command or a late correction takes when it hands a resting body new input
    /// or a new pose, so the body runs again instead of sleeping through it.</summary>
    internal void WakeIfResting() {
        if ((m_asleepSinceTick != 0UL) || (m_rigidSleepRootPlusOne != 0)) {
            WakeUp();
        }
    }
    /// <summary>Wakes this body immediately, clearing both the sleep latch and the idle floor it would otherwise
    /// resume counting from. Every path that can make this body's program or contact answer differently than the
    /// one it fell asleep under calls this: a hard teleport (<see cref="CommitTeleport"/>), a transfer
    /// (<see cref="ApplyTransferState"/>), an admission change resuming a parked body, or a targeted effect
    /// (<see cref="ApplyTargetedEffect"/>); a channel press, a source change and a tether correction that moves the
    /// body take it through <see cref="WakeIfResting"/>. A no-op while already awake.</summary>
    internal void WakeUp() {
        NotifyPopulationWake();
        m_asleepSinceTick = 0UL;
        IdleSleepGravity = null;
        m_sleepIdleTicks = 0UL;
        m_producerRests = false;
    }
    // Whether the body's producer was found at rest at its last run and nothing has woken the body since: the one
    // condition under which a body whose source names a producer counts toward its idle floor. Continuation state,
    // since a batched body's motion steps between two producer runs read the verdict of the run before them. Written
    // by NoteProducerRest and withdrawn by WakeUp, the door every change to what a producer reads passes.
    private bool m_producerRests;

    /// <summary>Gets whether the body's producer was found at rest at its last run and nothing has woken the body
    /// since.</summary>
    internal bool ProducerRests => m_producerRests;
    /// <summary>Records what the population found of the body's producer at the run that just finished
    /// (<see cref="WorldPopulation"/>'s <c>ProducerRests</c>).</summary>
    /// <param name="rests">Whether the producer is at rest.</param>
    internal void NoteProducerRest(bool rests) => m_producerRests = rests;
    /// <summary>Gets how far past its broadphase radius, in metres, a contact-field change can still decide this idle
    /// body's next step: the farthest of its holds' reach, its ground snap and its step height, at its scale or at one,
    /// whichever is farther. The population grows a sleeper's bounds by this before testing a change against it, so a
    /// surface that supports the body from within a hold's reach is never moved away unseen.</summary>
    internal FixedQ4816 IdleFieldReach {
        get {
            var reach = FixedQ4816.Max(x: m_tuning.GroundSnap, y: m_tuning.StepHeight);

            foreach (ref readonly var hold in m_holds.Rows) { reach = FixedQ4816.Max(x: reach, y: hold.Reach); }
            return FixedQ4816.Max(x: reach, y: (reach * MotionFactor(m_tuning.Factors.Reach)));
        }
    }
    /// <summary>Records that this sleeper answered a contact-field change it could not be reached by: the population
    /// settled the change (<see cref="WorldPopulation"/>'s field observation) and found this body outside everything
    /// it moved, so the body now stands observed against <paramref name="contactFieldVersion"/>.</summary>
    /// <param name="contactFieldVersion">The population's <see cref="WorldPopulation.ContactFieldVersion"/> the
    /// settlement observed.</param>
    internal void ObserveContactField(ulong contactFieldVersion) => m_lastContactFieldVersion = contactFieldVersion;
    /// <summary>Gets whether this body is asleep and nothing this tick wakes it: what
    /// <see cref="TryDeferSleepingAdvance"/> answers, read without waking a body that is due to wake or moving its
    /// observation, which already equals <paramref name="contactFieldVersion"/> whenever this answers
    /// <see langword="true"/>. A caller may pass such a body by before it decides how the body's step would run.</summary>
    /// <param name="contactFieldVersion">The population's current <see cref="WorldPopulation.ContactFieldVersion"/>.</param>
    /// <returns><see langword="true"/> when the body sleeps through the tick.</returns>
    internal bool SleepsThrough(ulong contactFieldVersion) => (
        (m_asleepSinceTick != 0UL) && (contactFieldVersion == m_lastContactFieldVersion) &&
        (m_tapeCount == 0) && !InputImages.HasSubmitted && !InputImages.HasProducer
    );
    /// <summary>Returns <see langword="true"/> when this body is asleep and nothing this tick wakes it, so the
    /// caller may skip <see cref="Advance"/> outright. Wakes (and returns <see langword="false"/>) on a
    /// <paramref name="contactFieldVersion"/> this body never observed or a tape/submitted/producer intent staged for
    /// this tick — every other wake path (<see cref="WakeUp"/>) already cleared the latch before this runs. A field
    /// change the population settled has already woken the sleepers it reaches and advanced the rest's observation
    /// (<see cref="ObserveContactField"/>), so the version test here wakes only a body whose observation no
    /// settlement covered: one restored or handed over behind the field.</summary>
    /// <param name="contactFieldVersion">The population's current <see cref="WorldPopulation.ContactFieldVersion"/>.</param>
    internal bool TryDeferSleepingAdvance(ulong contactFieldVersion) {
        if (m_asleepSinceTick == 0UL) {
            return false;
        }

        if (
            (contactFieldVersion != m_lastContactFieldVersion) ||
            InputImages.HasSubmitted ||
            InputImages.HasProducer ||
            (m_tapeCount > 0)
        ) {
            WakeUp();
            m_lastContactFieldVersion = contactFieldVersion;

            return false;
        }

        m_lastContactFieldVersion = contactFieldVersion;

        return true;
    }

    // Folds one ordinary Advance's outcome into the idle floor. Called at the end of Advance, after every effect the
    // program could have fired this tick, so "moved" reflects where the body actually ended up. A body driven by a
    // producer counts idle only while its population found the producer at rest (m_producerRests, decided by
    // WorldPopulation's ProducerRests): a producer reads the world (a target, a sensor, a route) only while the body
    // advances, so one that could answer differently with nothing waking the body must keep it awake.
    private void UpdateSleepEligibility(ulong tick, ulong stepTicks, ulong sleepAfterTicks, ulong contactFieldVersion, bool hadIncomingIntent, bool moved) {
        m_lastContactFieldVersion = contactFieldVersion;

        if (
            (sleepAfterTicks == 0UL) ||
            (InputImages.Source.IsProducer && !m_producerRests) ||
            m_timedMove.IsActive ||
            hadIncomingIntent ||
            moved
        ) {
            m_sleepIdleTicks = 0UL;

            return;
        }

        m_sleepIdleTicks += stepTicks;

        if (m_sleepIdleTicks >= sleepAfterTicks) {
            m_asleepSinceTick = tick;
            IdleSleepGravity = SolvedGravity;
            NotifyPopulationFactChanged();
        }
    }
}
