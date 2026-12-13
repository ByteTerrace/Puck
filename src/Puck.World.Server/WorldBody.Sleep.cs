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
    [NotSection(NotSectionKind.Binding)]
    private WorldPopulation? m_population;
    [NotSection(NotSectionKind.Binding)]
    private int m_populationIndex;

    /// <summary>Gets the name of the kit row the body runs, or <see langword="null"/> for a body bound to no population.</summary>
    public string? KitName => m_population?.KitName(index: m_populationIndex);
    /// <summary>Gets the name of the look row the body wears, or <see langword="null"/> for a body bound to no population.</summary>
    public string? LookName => m_population?.LookName(index: m_populationIndex);
    internal bool PopulationSleeping => (Clocks.RigidSleepRootPlusOne != 0);
    internal int RigidSleepRootPlusOne => Clocks.RigidSleepRootPlusOne;
    internal ulong LastContactFieldVersion => m_lastContactFieldVersion;

    internal void BindPopulation(int index, WorldPopulation? population) {
        // The profiled-slot set follows the body: the slot it leaves forgets it, the one it joins learns its profile.
        m_population?.ProfileChanged(index: m_populationIndex, profiled: false);
        m_populationIndex = index;
        m_population = population;
        population?.ProfileChanged(index: index, profiled: (Profile is not null));
        m_action.Binding.Bind(notes: population?.SlotNotes, slot: index);
        m_contacts.Binding.Bind(notes: population?.SlotNotes, slot: index);
    }
    internal void ParkRigidIsland(int rootPlusOne, ulong contactFieldVersion) {
        ClocksEdit.RigidSleepRootPlusOne = rootPlusOne;
        m_lastContactFieldVersion = contactFieldVersion;
        PoseEdit.PreviousPosition = PoseSection.Position;
    }
    internal void WakeRigidIsland() {
        ClocksEdit.RigidSleepRootPlusOne = 0;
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
    internal FixedVector3? IdleSleepGravity {
        get => Clocks.IdleSleepGravity;
        private set {
            if (Clocks.IdleSleepGravity != value) { ClocksEdit.IdleSleepGravity = value; }
        }
    }
    internal FixedVector3? SolvedGravity => TrySolvedGravity(out var acceleration) ? acceleration : null;
    // The population's ContactFieldVersion as of this body's last Advance (ordinary or deferred) — compared on the
    // next tick to decide whether the surface it sleeps against could now answer differently.
    [NotSection(NotSectionKind.Binding)]
    private ulong m_lastContactFieldVersion;

    /// <summary>Gets a value indicating whether this body is asleep.</summary>
    public bool Asleep => (Clocks.AsleepSinceTick != 0UL);
    /// <summary>Gets the simulation tick this body fell asleep at, or 0 while awake — the <c>body.where</c> read-back.</summary>
    public ulong AsleepSinceTick => Clocks.AsleepSinceTick;

    /// <summary>Wakes this body through <see cref="WakeUp"/> when it is asleep or parked in a rigid island, and does
    /// nothing to an awake one: the door a command or a late correction takes when it hands a resting body new input
    /// or a new pose, so the body runs again instead of sleeping through it.</summary>
    internal void WakeIfResting() {
        if ((Clocks.AsleepSinceTick != 0UL) || (Clocks.RigidSleepRootPlusOne != 0)) {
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
        ClocksEdit.AsleepSinceTick = 0UL;
        IdleSleepGravity = null;
        ForgetIdleSpan();
        ClocksEdit.ProducerRests = false;
    }

    /// <summary>Gets whether the body's producer was found at rest at its last run and nothing has woken the body
    /// since.</summary>
    internal bool ProducerRests => Clocks.ProducerRests;
    /// <summary>Records what the population found of the body's producer at the run that just finished
    /// (<see cref="WorldPopulation"/>'s <c>ProducerRests</c>).</summary>
    /// <param name="rests">Whether the producer is at rest.</param>
    internal void NoteProducerRest(bool rests) => ClocksEdit.ProducerRests = rests;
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
        (Clocks.AsleepSinceTick != 0UL) && (contactFieldVersion == m_lastContactFieldVersion) &&
        (TapeCount == 0) && !InputImages.HasSubmitted && !InputImages.HasProducer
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
        if (Clocks.AsleepSinceTick == 0UL) {
            return false;
        }

        if (
            (contactFieldVersion != m_lastContactFieldVersion) ||
            InputImages.HasSubmitted ||
            InputImages.HasProducer ||
            (TapeCount > 0)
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
            (InputImages.Source.IsProducer && !Clocks.ProducerRests) ||
            Motion.TimedMove.IsActive ||
            hadIncomingIntent ||
            moved
        ) {
            ForgetIdleSpan();

            return;
        }
        // The idle time is read from the span, never counted: a body that stays idle writes its clocks once, when the
        // span begins, and again only if its local time rate changes. Without a step clock (a step the population did
        // not admit through TryBeginOrdinaryAdvance) the span neither begins nor moves.
        if (!m_stepClockKnown) { return; }

        var rate = LocalTimeRate;

        if (Clocks.SleepIdleSincePlusOne == 0UL) {
            // The span begins with this step.
            ClocksEdit.SleepIdleSincePlusOne = (m_stepStartEngineTick + 1UL);
            ClocksEdit.SleepIdleRate = rate;
        } else if (Clocks.SleepIdleRate != rate) {
            // A new rate carries what the old one accrued up to this step forward as the base, and starts a new span.
            var accrued = (Clocks.SleepIdleBaseTicks + SpanLocalTicks(elapsed: m_stepStartEngineTick.SubtractSaturating(right: (Clocks.SleepIdleSincePlusOne - 1UL)), rate: Clocks.SleepIdleRate));

            ClocksEdit.SleepIdleBaseTicks = accrued;
            ClocksEdit.SleepIdleSincePlusOne = (m_stepStartEngineTick + 1UL);
            ClocksEdit.SleepIdleRate = rate;
        }

        var idle = (Clocks.SleepIdleBaseTicks + SpanLocalTicks(elapsed: m_stepEndEngineTick.SubtractSaturating(right: (Clocks.SleepIdleSincePlusOne - 1UL)), rate: rate));

        if (idle >= sleepAfterTicks) {
            ClocksEdit.AsleepSinceTick = tick;
            IdleSleepGravity = SolvedGravity;
            // An asleep body takes no step, so no time counts against its timed presses from this step's end until a
            // step begins their span again.
            if (Action.TimerSincePlusOne != 0UL) { FreezeTimers(spent: TimerSpanTicks(atEngineTick: m_stepEndEngineTick)); }
            NotifyPopulationFactChanged();
        }
    }
    // Ends the idle span: the body moved or was woken.
    private void ForgetIdleSpan() {
        if ((Clocks.SleepIdleSincePlusOne != 0UL) || (Clocks.SleepIdleBaseTicks != 0UL)) {
            ClocksEdit.SleepIdleSincePlusOne = 0UL;
            ClocksEdit.SleepIdleBaseTicks = 0UL;
            ClocksEdit.SleepIdleRate = FixedQ4816.Zero;
        }
    }
}
