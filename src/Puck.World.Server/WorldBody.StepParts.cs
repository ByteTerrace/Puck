using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    /// <summary>The lists a body step emits into for application after every body has advanced: non-self effects,
    /// target-register submissions and staged <c>generate</c> firings. The population owns one for its serial steps and
    /// each kit partition owns one, merged into the population's in partition order at the join.</summary>
    internal sealed class StepOutputs {
        /// <summary>Gets the non-self effects, applied by <see cref="WorldPopulation.CompleteStep"/>.</summary>
        public List<BodyEffectOutput> Effects { get; } = [];
        /// <summary>Gets the target-register submissions.</summary>
        public List<WorldDesignation> Designations { get; } = [];
        /// <summary>Gets the staged <c>generate</c> firings.</summary>
        public List<WorldGeneratorInvocation> Generators { get; } = [];

        /// <summary>Gets whether every list is empty.</summary>
        public bool IsEmpty => ((Effects.Count == 0) && (Designations.Count == 0) && (Generators.Count == 0));

        /// <summary>Appends another set's outputs after this set's own, in their order, and empties the other.</summary>
        /// <param name="other">The outputs to move.</param>
        public void Absorb(StepOutputs other) {
            Effects.AddRange(collection: other.Effects);
            Designations.AddRange(collection: other.Designations);
            Generators.AddRange(collection: other.Generators);
            other.Effects.Clear();
            other.Designations.Clear();
            other.Generators.Clear();
        }
    }

    /// <summary>What a step's first part decided and the later parts read: the merged intent, the engage edge, the
    /// marks a refused step withdraws its outputs to, and whether the step runs inside the input runtime's kit
    /// transaction.</summary>
    private struct StepStart {
        public PlayerIntent Intent;
        public FixedQuaternion PreviousOrientation;
        public ulong InputEpoch;
        public int EffectOutputCount;
        public int DesignationOutputCount;
        public int GeneratorInvocationCount;
        public bool EngageEdge;
        public bool HadIncomingIntent;
        public bool Transactional;
        public bool Refused;
    }

    // Where this body reports to its population while a kit partition steps it: bound by the partition around the
    // body's step, so a wake or fact change lands in the partition's log and the population applies it at the join.
    [NotSection(NotSectionKind.Scratch)]
    private WorldBodyStepLog? m_stepLog;
    // The scratch this body's contact queries borrow from while a partition runs its work (a plan, a producer, a move,
    // a rigid probe or settle): bound by the partition around that work, so a query never borrows from another
    // partition's context or from the thread's.
    [NotSection(NotSectionKind.Scratch)]
    private ScratchContext? m_partitionScratch;

    internal void BindStepLog(WorldBodyStepLog? log) => m_stepLog = log;
    internal void BindScratch(ScratchContext? scratch) => m_partitionScratch = scratch;

    // The scratch every contact query this body asks borrows from (IContactField's remarks): the partition's that runs
    // its work, else its population's serial context, which the one thread stepping the population owns, else, for a
    // body no population holds (a tool's, a test's), the calling thread's.
    private ScratchContext ContactScratch => (m_partitionScratch ?? m_population?.SerialScratch ?? ScratchContext.OfThread);

    // The context button's probe for one tick (ArmEngageProbe) and the tick its rising edge last fired. Both are stamped
    // with the tick they belong to, so a body nothing armed this tick probes nothing without a reset pass, and neither is
    // part of the body's continuation: the tick that arms a probe reads its edge back.
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_engageProbeTick;
    [NotSection(NotSectionKind.Scratch)]
    private int m_engageProbeOrdinal;
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_engagedTick;

    /// <summary>Arms the context-sensitive button (the RPG A-button) for this body's step on one tick: the step tests the
    /// channel for a rising edge against that tick's composed intent before any integration runs, and a fired edge
    /// diverts the press from the body (<see cref="EngagedOn"/> reports it; the caller performs the engage). A local
    /// seat's body and a remote peer's are armed alike, whichever pass steps them.</summary>
    /// <param name="tick">The simulation tick the probe belongs to.</param>
    /// <param name="ordinal">The body's channel ordinal to test.</param>
    internal void ArmEngageProbe(ulong tick, int ordinal) {
        m_engageProbeTick = tick;
        m_engageProbeOrdinal = ordinal;
    }
    /// <summary>Reads whether the probe armed for a tick (<see cref="ArmEngageProbe"/>) fired its rising edge in that
    /// tick's step.</summary>
    /// <param name="tick">The simulation tick.</param>
    /// <returns><see langword="true"/> when the armed channel crossed its threshold that tick.</returns>
    internal bool EngagedOn(ulong tick) => ((tick != 0UL) && (m_engagedTick == tick));

    /// <summary>Advances the body by one exact host-owned simulation step from its single merged intent: a live tape
    /// segment if one is queued, otherwise the tick's submitted intent. The selected program chooses fixed domain
    /// operations while the host retains phase order and the contact point. The producer's observation is admitted
    /// before this runs (<see cref="AdmitProducerObservation"/>): the population admits every moving body, then
    /// advances each (<see cref="WorldPopulation"/>'s kit advance split). A step outside the input runtime's kit
    /// transaction (<see cref="StepIsLocal"/>) reaches nothing beyond the body, so a kit partition runs it.</summary>
    /// <param name="tick">The explicit simulation tick whose staged durable inputs may enter.</param>
    /// <param name="stepTicks">The exact engine ticks this call advances.</param>
    /// <param name="scratch">The step scratch the caller owns, which this step captures the body into before it begins
    /// and restores from if its sweep is refused (<see cref="StepScratch"/>).</param>
    /// <param name="outputs">Receives the step's effects, designations and generator firings.</param>
    /// <param name="transactional">Whether the step runs inside the input runtime's kit transaction.</param>
    /// <param name="entityIndex">The source body's population index.</param>
    /// <param name="effectTargets">The pre-step entity target image.</param>
    /// <param name="sleepAfterTicks">The authored <c>bodies.sleepAfterSeconds</c> idle floor, in engine ticks, this body
    /// sleeps under once cleared with no motion and no incoming intent; 0 never sleeps.</param>
    /// <param name="contactFieldVersion">The population's current <see cref="WorldPopulation.ContactFieldVersion"/>,
    /// folded into this body's own idle bookkeeping so a contact-surface change under it is never mistaken for rest.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    internal void Advance(ulong tick, ulong stepTicks, StepScratch scratch, StepOutputs outputs, bool transactional, int entityIndex, BodyEffectTargets effectTargets, ulong sleepAfterTicks, ulong contactFieldVersion) {
        if (!TryBeginStep(entityIndex: entityIndex, outputs: outputs, scratch: scratch, start: out var start, stepTicks: stepTicks, tick: tick, transactional: transactional)) {
            return;
        }
        // A support answer kept from an earlier step stands only under the contact-field version this step reads.
        m_supportMemo.BeginStep(contactFieldVersion: contactFieldVersion);
        MoveStep(effectTargets: effectTargets, entityIndex: entityIndex, outputs: outputs, start: ref start, stepTicks: stepTicks);
        if (EndStep(contactFieldVersion: contactFieldVersion, outputs: outputs, scratch: scratch, sleepAfterTicks: sleepAfterTicks, start: in start, stepTicks: stepTicks, tick: tick)) {
            m_engagedTick = tick;
        }
    }

    // The step's first part: captures the body for a refusal, opens the kit transaction when transactional, and
    // resolves the merged intent. False for a body that takes no ordinary step this tick: one that cannot
    // (TakesOrdinaryStep), or one that could not when the tick's input pass ran, whose observation was therefore never
    // admitted.
    private bool TryBeginStep(ulong tick, ulong stepTicks, StepScratch scratch, StepOutputs outputs, int entityIndex, bool transactional, out StepStart start) {
        ArgumentOutOfRangeException.ThrowIfZero(value: stepTicks);
        start = default;
        if (m_inputPassTick != tick) {
            throw new InvalidOperationException(message: $"Body {entityIndex} was stepped on tick {tick} before the tick's input pass admitted its observation.");
        }
        if (!TakesOrdinaryStep) {
            // A body that takes no ordinary step counts no time against its timed presses.
            FreezeTimersAtStepStart();
            if (!PopulationSleeping) {
                // The swept portal-crossing scan's segment start. A carried body's pose is derived from its carrier
                // (WorldBody.FollowCarrier, after both advance passes), so its own step does nothing more. A rigid kit
                // hands the whole step to the population's rigid solve: it is prepared here and solved with every other
                // rigid body once all of them have advanced (WorldPopulation.Rigid.cs). Its tick-stamped register input
                // lands here as an ordinary step's does.
                PoseEdit.PreviousPosition = PoseSection.Position;
                ApplyDurableInput(tick: tick);
                if (Motion.CarriedBy >= 0) { AdvanceActionState(stepTicks); }
            }
            return false;
        }

        // Captured before ExecuteProgram can move m_position — the swept portal-crossing scan's segment start for this
        // step. A hard teleport between scans overwrites this separately (CommitTeleport).
        PoseEdit.PreviousPosition = PoseSection.Position;
        if (!m_inputPassSteps) {
            FreezeTimersAtStepStart();
            return false;
        }
        start.PreviousOrientation = PoseSection.Orientation;

        // A refused sweep is a full block: everything this step writes from here on is undone when its contact phase
        // meets a refusal, and the outputs it emitted are withdrawn (WorldBody.SweepRefusal.cs).
        CaptureMotion(restorePoint: true, scratch: scratch);
        if (transactional) { m_stateLane?.Input?.BeginKitStep(); }
        start.Transactional = transactional;
        start.InputEpoch = InputEpoch;
        start.EffectOutputCount = outputs.Effects.Count;
        start.DesignationOutputCount = outputs.Designations.Count;
        start.GeneratorInvocationCount = outputs.Generators.Count;

        ApplyDurableInput(tick: tick);

        // The full merged intent for this sub-step: NextIntent expresses the whole precedence (movement channels —
        // tape > submitted, gated by the possession latch — with the action-track lanes overlaid). StageProducer
        // stages an intent for every body every tick, including a kit with no producer at all (it stages the inert
        // default) — so "had incoming intent" for the sleep floor reads the resolved vector after this call, not the
        // raw pre-resolve flags, which would read true for a body nothing is actually driving.
        var intent = NextIntent(body: entityIndex, scripts: transactional, stepTicks: stepTicks);

        start.HadIncomingIntent = (intent != default);
        // Captured EVERY step, regardless of the latch — a mirrored application set needs this body's resolved intent
        // for its targets' translation/passthrough even while the avatar keeps integrating.
        if (InputReadbacks.EngagedIntent != intent) { InputReadbacksEdit.EngagedIntent = intent; }
        // The SAME edge test ProcessLaneActions uses (bit crossing the ordinal's threshold, previous tick's bit clear),
        // computed ahead of integration so a fired edge can preempt it entirely rather than firing a bound action (a
        // jump) the same tick it engages.
        var probeOrdinal = m_engageProbeOrdinal;

        start.EngageEdge = ((m_engageProbeTick == tick)
            && (intent[probeOrdinal] >= m_channelThresholds[probeOrdinal])
            && !Action.PreviousBit[probeOrdinal]);
        start.Intent = intent;
        return true;
    }

    // Whether the body takes an ordinary step: it is not parked, not carried (its pose follows its carrier) and not
    // rigid (the population's solve steps it). The one test the input pass and the step both read.
    private bool TakesOrdinaryStep => (!PopulationSleeping && (Motion.CarriedBy < 0) && (m_rigid is null));

    // What the tick's input pass found (AdmitProducerObservation): the tick it ran on, and whether the body could take
    // an ordinary step then. A body resolves an intent only on a tick whose pass found it could, so it never moves on
    // an observation the input runtime did not admit; TryBeginStep is the one reader and throws when no pass ran. Both
    // are rewritten by every pass before any step reads them, so they are no part of the body's continuation.
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_inputPassTick;
    [NotSection(NotSectionKind.Scratch)]
    private bool m_inputPassSteps;
    // The engine ticks of the authority tick the pass ran on, which a press's instant is a share of.
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_inputPassTickTicks;

    /// <summary>Runs the body's part of a tick's input pass: decides whether the body takes an ordinary step this tick,
    /// admits the input the body holds for its actors (its pending taps become timed presses here) through their own
    /// controller sessions, and, when it steps and its source names the producer whose image is staged, admits that
    /// observation through the input runtime. Observations enter history before motion, just like external input, and a
    /// refused sweep does not erase an accepted observation or turn the same held sample into another press on the
    /// following tick. The held input is admitted whether or not the body steps, so a carried or rigid body still
    /// releases a press whose time ran out. The one part of a step that touches the input runtime when the step is
    /// local, so the population runs every moving body's pass on the stepping thread before any of them moves, outside
    /// every kit step, and <see cref="Advance"/> refuses a body whose pass did not run.</summary>
    /// <param name="entityIndex">The body's population index.</param>
    /// <param name="tick">The explicit simulation tick.</param>
    /// <param name="stepTicks">The engine ticks the body's step advances, which a pending tap holds for.</param>
    /// <param name="tickTicks">The engine ticks of the authority tick itself.</param>
    internal void AdmitProducerObservation(int entityIndex, ulong tick, ulong stepTicks, ulong tickTicks) {
        m_inputPassTick = tick;
        m_inputPassTickTicks = tickTicks;
        m_inputPassSteps = TakesOrdinaryStep;
        MaterializeDefaultLanePresses(stepTicks: stepTicks);
        AdmitBodyScripts(body: entityIndex, tick: tick);
        if (m_inputPassSteps && InputImages.HasProducer && SourceNamesProducer(source: InputImages.Source) && (m_stateLane?.Input is { } input)) {
            var admitted = input.AdmitProgramSnapshot(body: entityIndex, image: InputImages.Producer, tick: tick);

            if (admitted != InputImages.Producer) { InputImagesEdit.Producer = admitted; }
        }
    }

    /// <summary>The step's second part: runs the motion program and its contact phase on the intent the first part
    /// resolved, unless the intent is captured or diverted into an engage.</summary>
    private void MoveStep(ref StepStart start, ulong stepTicks, int entityIndex, BodyEffectTargets effectTargets, StepOutputs outputs) {
        // Captured (InputImages.Engaged, i.e. capture:true), OR this tick's press is being diverted into an engage
        // instead of reaching the body: either way the resolved intent never reaches the avatar (no pose integration,
        // so the snapshot holds it stable). The action track still advances in EndStep, so a timed press drains
        // identically whether the intent drives the avatar or the route target.
        if (InputImages.Engaged || start.EngageEdge) {
            return;
        }

        // The tether facet reads its own attach/detach/reel channels directly (never through the kit's action table —
        // see WorldBody.Tether.cs), so it runs ahead of the program dispatch, on the SAME "intent reaches the avatar"
        // gate. A detach that fires this tick falls through to the ordinary program in the SAME tick, already carrying
        // the momentum DetachTether wrote. WorldPopulation.ResolveTethers clamps the result to the rope AFTER every
        // body this tick has advanced.
        ProcessTetherIntent(intent: in start.Intent);
        ProcessTetherReel(
            intent: in start.Intent,
            stepTicks: stepTicks
        );

        // moveSpeed goes through ResolveMoveSpeed: the rate reads live off the seated profile every frame, clamped by
        // the kit's own authored Speed.Envelope when declared, so the sim never observes an unclamped speed.
        var moveSpeed = ResolveMoveSpeed();
        var turnSpeed = ResolveTurnRate();

        m_sweepRefusal = ContactRefusal.None;
        ExecuteProgram(
            designationOutputs: outputs.Designations,
            effectOutputs: outputs.Effects,
            effectTargets: effectTargets,
            entityIndex: entityIndex,
            generatorInvocations: outputs.Generators,
            intent: in start.Intent,
            moveSpeed: moveSpeed,
            stepTicks: stepTicks,
            turnSpeed: turnSpeed
        );
        start.Refused = (m_sweepRefusal != ContactRefusal.None);
    }

    /// <summary>The step's last part: restores a refused step whole and withdraws its outputs, or settles an accepted
    /// one's action track, idle floor and kit transaction; then reports a body that moved as awake.</summary>
    /// <returns>Whether the step's engage edge fired.</returns>
    private bool EndStep(in StepStart start, ulong tick, ulong stepTicks, StepScratch scratch, StepOutputs outputs, ulong sleepAfterTicks, ulong contactFieldVersion) {
        try {
            return SettleStep(contactFieldVersion: contactFieldVersion, outputs: outputs, scratch: scratch, sleepAfterTicks: sleepAfterTicks, start: in start, stepTicks: stepTicks, tick: tick);
        } finally {
            // The step's restore point closes however the step ends: nothing after it may be put back.
            m_action.Binding.EndRestore();
            scratch.HeldByRestorePoint = false;
        }
    }
    private bool SettleStep(in StepStart start, ulong tick, ulong stepTicks, StepScratch scratch, StepOutputs outputs, ulong sleepAfterTicks, ulong contactFieldVersion) {
        var inputRuntime = (start.Transactional ? m_stateLane?.Input : null);
        var intent = start.Intent;

        if (start.Refused) {
            RestoreMotion(registers: start.Transactional, scratch: scratch);
            inputRuntime?.CompleteKitStep(accepted: false);
            // Selection reconciliation can retune the body; restore the exact captured motion over that old kit.
            RestoreMotion(registers: start.Transactional, scratch: scratch);
            // A refused motion step still consumes its one-tick publications. They are sampled again by their producers
            // next tick; restoring the motion must not turn a missed impulse into a retained request.
            ClearPresses();
            ConsumeOneTickImages(held: true);
            // A refused step counts no time against the timed presses: their span stops where the step began.
            FreezeTimersAtStepStart();
            m_stepSettled = true;
            outputs.Effects.RemoveRange(index: start.EffectOutputCount, count: (outputs.Effects.Count - start.EffectOutputCount));
            outputs.Designations.RemoveRange(index: start.DesignationOutputCount, count: (outputs.Designations.Count - start.DesignationOutputCount));
            outputs.Generators.RemoveRange(index: start.GeneratorInvocationCount, count: (outputs.Generators.Count - start.GeneratorInvocationCount));
        } else {
            // The step is accepted, so nothing it writes from here on can be put back: the restore point closes before
            // the settlement's writes, which would otherwise each copy a whole section aside for a restore that cannot
            // come. The refusal above is the one place a step's restore is decided.
            m_action.Binding.EndRestore();
            scratch.HeldByRestorePoint = false;
            // A firing may have installed a different bank. Never write old-slot bits over its continuing baseline.
            if (InputEpoch != start.InputEpoch) { intent = InputReadbacks.EngagedIntent; }
            // The previous-bit image is written once after action evaluation; timed presses drain even under capture.
            // Each lane is written only where its value moves: a write reaches the section's door, which moves its
            // version and, under the step's restore point, copies the whole section aside.
            for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
                var bit = (intent[ordinal] >= m_channelThresholds[ordinal]);

                if (Action.PreviousBit[ordinal] != bit) { ActionEdit.PreviousBit[ordinal] = bit; }
            }

            // The timed presses are deadlines read from their span: one whose time stands writes nothing.
            SettleTimers(stepTicks: stepTicks);

            // The held-channel image is a one-tick publish, like the submitted intent: the client republishes it every
            // submission, so a missed tick reads no channels rather than a stale hold.
            if (InputImages.Held != default) { InputImagesEdit.Held = default; }
            if (Motion.AffectingSubject != -1) { MotionEdit.AffectingSubject = -1; }

            UpdateSleepEligibility(
                contactFieldVersion: contactFieldVersion,
                hadIncomingIntent: start.HadIncomingIntent,
                moved: ((PoseSection.Position != PoseSection.PreviousPosition) || (PoseSection.Orientation != start.PreviousOrientation)),
                sleepAfterTicks: sleepAfterTicks,
                stepTicks: stepTicks,
                tick: tick
            );
            inputRuntime?.CompleteKitStep(accepted: true);
        }

        if ((PoseSection.Position != PoseSection.PreviousPosition) || (PoseSection.Orientation != start.PreviousOrientation)) { NotifyPopulationWake(); }
        return start.EngageEdge;
    }

    /// <summary>Gets whether this body's step is local: it writes only the body's own motion, sections and
    /// producer-side state, emits nothing for other bodies or the document, and needs no input-runtime transaction.
    /// That holds for a locomotion kit (<see cref="KitIsLocal"/>) whose registers rest this step, not carried,
    /// tethered or parked, with no tape, timed or pending press, staged durable input, capture, pending continuum or
    /// script controller. The kit partitions run only such bodies; every other body steps on the forking thread, inside
    /// the kit transaction. An entity-aware contact field (<see cref="IEntityContactField"/>) is no bar: its sweep
    /// writes only the correction budget of the body it names (<see cref="WorldPopulation.AdmitAdjacencyResponse"/>).</summary>
    /// <remarks>Every condition reads the body as compiled now, so a kit that gains a state op or a binding is serial
    /// from the tick it changes; the population adds the producer side (<see cref="WorldPopulation"/>'s
    /// <c>ProducerIsLocal</c>).</remarks>
    internal bool StepIsLocal {
        get {
            if (
                !KitIsLocal || (Motion.Tether is not null) || (Motion.CarriedBy >= 0) || PopulationSleeping || (TapeCount != 0) ||
                (Program.PendingContinuum is not null) || InputImages.Engaged || (DurableInput.Tick != 0) ||
                RequiresFullRateAutonomy || !RegistersRestThisStep() || HoldsScriptedPress
            ) {
                return false;
            }
            return ((m_stateLane?.Input is not { } input) || !input.HasBodyScripts(body: m_populationIndex));
        }
    }
    // Whether a body.press is timed or pending on any channel: its step must admit it, which only the kit transaction
    // reaches, or the press would never be observed.
    private bool HoldsScriptedPress => (HoldsTimedPress || ((ReadOnlySpan<bool>)Action.PendingPress).Contains(value: true));
    // The part of StepIsLocal the compiled kit decides, kept until a write of what it reads marks it stale: SetTuning
    // (holds), CopyChannelBindings, CompileActionState, and the facet assignments in the constructor and RecompileKit.
    [NotSection(NotSectionKind.Derived)]
    private bool m_kitLocal;
    [NotSection(NotSectionKind.Derived)]
    private bool m_kitLocalStale = true;

    private void MarkKitLocalStale() => m_kitLocalStale = true;
    // A local kit has no coupling facet, action, hold resource write, fact-driven timer reset or turn-around (whose
    // start writes its timer).
    private bool KitIsLocal {
        get {
            if (!m_kitLocalStale) { return m_kitLocal; }
            var local = ((m_rigid is null) && (m_carry is null) && (m_tetherFacet is null) && (m_tuning.Facing?.TurnAround is null));

            foreach (var binding in m_laneBindings) { local &= (binding is null); }
            foreach (ref readonly var names in m_holds.AllNames) { local &= !names.WritesState; }
            foreach (var definition in m_actionStateDefinitions) { local &= !((definition.Kind == ActionStateKind.Timer) && (definition.ResetFact is not null)); }
            m_kitLocal = local;
            m_kitLocalStale = false;
            return local;
        }
    }
    // Whether the step's action-state pass (AdvanceActionState) writes no register: no timer is running, none resets on
    // a fact, and every counter that resets on a fact already holds its initial value. Nothing earlier in a step outside
    // the kit transaction writes a register, so the values read here are the ones that pass reads.
    private bool RegistersRestThisStep() {
        for (var slot = 0; (slot < m_actionStateDefinitions.Length); slot++) {
            var definition = m_actionStateDefinitions[slot];

            if (definition.Kind == ActionStateKind.Timer) {
                if ((definition.ResetFact is not null) || (StateTimer(slot: slot) != 0UL)) { return false; }
            } else if ((definition.ResetFact is not null) && (StateCounter(slot: slot).Value != InitialRaw(definition: in definition))) {
                return false;
            }
        }
        return true;
    }
}

/// <summary>What a body stepped in a kit partition reports to its population, in the order it reported it: a wake
/// (<see cref="WorldPopulation"/>'s <c>BodyWoke</c>) or a changed body fact. The population applies a partition's log
/// at the join, partitions in ascending order, so the shared sets it writes see the same sequence at every worker
/// count.</summary>
internal sealed class WorldBodyStepLog {
    private readonly List<(int Index, bool Woke)> m_entries = [];

    /// <summary>Records a wake.</summary>
    public void Woke(int index) => m_entries.Add(item: (index, true));
    /// <summary>Records a changed body fact.</summary>
    public void FactChanged(int index) => m_entries.Add(item: (index, false));
    /// <summary>Gets the records in order.</summary>
    public ReadOnlySpan<(int Index, bool Woke)> Entries => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_entries);
    /// <summary>Forgets every record.</summary>
    public void Clear() => m_entries.Clear();
}
