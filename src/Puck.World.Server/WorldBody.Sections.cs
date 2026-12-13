using System.Collections.Immutable;
using Puck.Networking;

namespace Puck.World.Server;

// A body's continuation as sections: the images a checkpoint entry carries and a continuation fold digests. Every
// section but the owned contacts lives behind its holder, the section's one store, so a capture copies holders' values
// and a restore writes them back; nothing else reads a body's state for a checkpoint. The crossing's transfer state
// (WorldBody.Transfer.cs) projects the same sections into the destination's frame.
public sealed partial class WorldBody {
    // Scratch a view assembles into, reused from one view to the next and shared with no capture.
    [NotSection(NotSectionKind.Scratch)]
    private ulong[]? m_viewLaneRecency;
    [NotSection(NotSectionKind.Scratch)]
    private ulong[]? m_viewMotionRecency;
    [NotSection(NotSectionKind.Scratch)]
    private long[]? m_viewRegisters;
    [NotSection(NotSectionKind.Scratch)]
    private WorldRigidContactSlot[]? m_viewContacts;
    [NotSection(NotSectionKind.Scratch)]
    private WorldRegisterWriteImage[]? m_viewRegisterWrites;

    // The sections behind holders, one bit per WorldContinuationSectionKind: what HeldDigests digests and a fold's
    // view leaves out.
    private const uint HeldSections =
        (1U << ((int)WorldContinuationSectionKind.Pose)) |
        (1U << ((int)WorldContinuationSectionKind.Motion)) |
        (1U << ((int)WorldContinuationSectionKind.Clocks)) |
        (1U << ((int)WorldContinuationSectionKind.MotionRecency)) |
        (1U << ((int)WorldContinuationSectionKind.InputImages)) |
        (1U << ((int)WorldContinuationSectionKind.InputReadbacks)) |
        (1U << ((int)WorldContinuationSectionKind.Action)) |
        (1U << ((int)WorldContinuationSectionKind.LaneRecency)) |
        (1U << ((int)WorldContinuationSectionKind.RegisterWrites)) |
        (1U << ((int)WorldContinuationSectionKind.DurableInput)) |
        (1U << ((int)WorldContinuationSectionKind.ScriptActors)) |
        (1U << ((int)WorldContinuationSectionKind.Tape)) |
        (1U << ((int)WorldContinuationSectionKind.Program)) |
        (1U << ((int)WorldContinuationSectionKind.Contacts));

    /// <summary>Captures this body's sections, read live. A capture owns every table it holds. A view's tables are
    /// the body's own live storage, or scratch the body reuses for the ones that need assembling, so a view allocates
    /// nothing once that scratch has grown to this body's shape; it is valid only until the body next changes or is
    /// viewed again.</summary>
    /// <param name="alias">Whether to take a view instead of a capture.</param>
    /// <param name="sections">The sections.</param>
    /// <param name="registers">The body's register file as the arena's slot lanes hold it, one raw value per slot of
    /// the kit's compiled definitions: state the arena owns, read beside the sections for an entry's tail.</param>
    /// <param name="held">Whether to leave out the sections a holder digests (<see cref="HeldDigests"/>): a fold's
    /// view, which reads those digests from the holders and never the sections.</param>
    internal void CaptureSections(bool alias, out WorldBodySections sections, out ReadOnlyMemory<long> registers, bool held = false) {
        if (held) {
            sections = default;
        } else {
            var motionRecency = Assembled(alias: alias, length: m_motionRecency.Count, scratch: ref m_viewMotionRecency);
            var contacts = Assembled(alias: alias, length: m_contacts.Count, scratch: ref m_viewContacts);

            m_contacts.Read.CopyTo(destination: contacts);
            sections.Contacts = new(Slots: contacts);
            var laneRecency = Assembled(alias: alias, length: m_laneRecency.Count, scratch: ref m_viewLaneRecency);
            var registerWrites = Assembled(alias: alias, length: m_registerWrites.Count, scratch: ref m_viewRegisterWrites);

            m_motionRecency.Read.CopyTo(destination: motionRecency);
            m_laneRecency.Read.CopyTo(destination: laneRecency);
            m_registerWrites.Read.CopyTo(destination: registerWrites);
            sections.Pose = PoseSection;
            sections.Motion = Motion;
            sections.Clocks = Clocks;
            sections.MotionRecency = new(Clocks: motionRecency);
            sections.InputImages = InputImages;
            sections.InputReadbacks = InputReadbacks;
            sections.Action = Action;
            sections.LaneRecency = new(Clocks: laneRecency);
            sections.RegisterWrites = new(Rows: registerWrites);
            sections.DurableInput = DurableInput;
            sections.ScriptActors = ScriptActors;
            sections.Tape = Tape;
            sections.Program = Program;
        }

        var registerImage = Assembled(alias: alias, length: m_actionStateDefinitions.Length, scratch: ref m_viewRegisters);

        ReadActionState(image: registerImage);
        registers = registerImage;
    }

    /// <summary>Digests the sections this body keeps behind holders, each through its holder: the cached digest
    /// while the section's version stands or its content is unchanged, a fresh encoding otherwise. A fold folds these
    /// in the sections' places, so a section that did not change is neither captured nor encoded.</summary>
    /// <param name="writer">The scratch the sections encode into.</param>
    /// <param name="digests">The digests, by <see cref="WorldContinuationSectionKind"/>; only the held sections' are written.</param>
    /// <param name="work">What each digest read did, by <see cref="WorldContinuationSectionKind"/>.</param>
    /// <returns>The held sections, one bit per <see cref="WorldContinuationSectionKind"/>.</returns>
    internal uint HeldDigests(WireWriter writer, Span<ulong> digests, Span<SectionDigestWork> work) {
        digests[((int)WorldContinuationSectionKind.Pose)] = m_pose.Digest<ContinuationSectionCodec<BodyPoseSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Pose)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.Motion)] = m_motion.Digest<ContinuationSectionCodec<BodyMotionSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Motion)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.Clocks)] = m_clocks.Digest<ContinuationSectionCodec<BodyClocksSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Clocks)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.MotionRecency)] = m_motionRecency.Digest<ContinuationTableCodec<BodyMotionRecencySection, ulong>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.MotionRecency)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.Action)] = m_action.Digest<ContinuationSectionCodec<BodyActionSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Action)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.ScriptActors)] = m_scriptActors.Digest<ContinuationSectionCodec<BodyScriptActorsSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.ScriptActors)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.LaneRecency)] = m_laneRecency.Digest<ContinuationTableCodec<BodyLaneRecencySection, ulong>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.LaneRecency)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.RegisterWrites)] = m_registerWrites.Digest<ContinuationTableCodec<BodyRegisterWritesSection, WorldRegisterWriteImage>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.RegisterWrites)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.DurableInput)] = m_durableInput.Digest<ContinuationSectionCodec<BodyDurableInputSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.DurableInput)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.InputImages)] = m_inputImages.Digest<ContinuationSectionCodec<BodyInputImagesSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.InputImages)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.InputReadbacks)] = m_inputReadbacks.Digest<ContinuationSectionCodec<BodyInputReadbacksSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.InputReadbacks)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.Tape)] = m_tapeSection.Digest<ContinuationSectionCodec<BodyTapeSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Tape)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.Program)] = m_programSection.Digest<ContinuationSectionCodec<BodyProgramSection>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Program)],
            writer: writer
        );
        digests[((int)WorldContinuationSectionKind.Contacts)] = m_contacts.Digest<ContinuationTableCodec<BodyContactsSection, WorldRigidContactSlot>, WireWriter>(
            work: ref work[((int)WorldContinuationSectionKind.Contacts)],
            writer: writer
        );
        return HeldSections;
    }
    // Overwrites the staged incoming write from a captured one: the tick, and as many rows as both tables hold. The
    // table is replaced only when a row or the tick differs.
    private void RestoreDurableInput(ulong tick, ReadOnlySpan<WorldDurableInputImage> rows) {
        var current = DurableInput.Rows.AsSpan();
        var count = Math.Min(val1: current.Length, val2: rows.Length);

        if (current[..count].SequenceEqual(other: rows[..count])) {
            if (DurableInput.Tick != tick) { m_durableInput.Write = (DurableInput with { Tick = tick }); }
            return;
        }

        var restored = current.ToArray();

        rows[..count].CopyTo(destination: restored);
        m_durableInput.Write = new(Rows: ImmutableArray.Create(items: restored), Tick: tick);
    }
    // An array of exactly length elements: the body's view scratch for a view (replaced only when this body's shape
    // changes), a fresh array for a capture.
    private static T[] Assembled<T>(bool alias, int length, ref T[]? scratch) {
        if (!alias) {
            return ((length == 0) ? [] : new T[length]);
        }
        if ((scratch is null) || (scratch.Length != length)) {
            scratch = ((length == 0) ? [] : new T[length]);
        }

        return scratch;
    }

    /// <summary>Restores this body's continuation from captured sections, onto a body already built for the entry's
    /// kit, scaled, and posed at the captured position. The order is fixed: the motion program is selected first,
    /// because switching it resets state every copy after it must have the last word on; then every section is
    /// copied; then the one process-local value, the contact-field observation, is rebased onto this population's
    /// counter. The scale, island membership, the owned contacts and the work sets are the population's to adopt
    /// afterwards. Nothing here wakes the body: the sections carry the sleep state the captured body had. A section
    /// already equal to the capture is not written.</summary>
    /// <param name="sections">The captured sections.</param>
    /// <param name="registers">The captured register file, written back into the arena's slot lanes.</param>
    /// <param name="contactFieldObservationCurrent">Whether the captured body had observed the contact field as it
    /// stood at capture.</param>
    /// <param name="contactFieldVersion">The restoring population's current contact-field version.</param>
    /// <param name="heldByRestorePoint">Whether every section is put back from the body's open restore point
    /// (<see cref="Puck.State.SlotBinding.Restore"/>) and <paramref name="sections"/> holds only the program's name:
    /// a step's own capture.</param>
    internal void RestoreSections(in WorldBodySections sections, ReadOnlySpan<long> registers, bool contactFieldObservationCurrent, ulong contactFieldVersion, bool heldByRestorePoint = false) {
        // A restore re-reads every input, so no support answer kept before it is given after it.
        m_supportMemo.Clear();
        if (!string.IsNullOrEmpty(value: sections.Program.BodyMotionProgramName)) {
            SetBodyMotionProgram(programName: sections.Program.BodyMotionProgramName);
        }

        if (heldByRestorePoint) {
            // After the program switch above, which writes through the same doors: each holder the step wrote goes
            // back to the value it held when the step began.
            m_action.Binding.Restore();
            RestoreActionState(image: registers);
        } else {
            // The scale is the population's to restore (SetScale rebuilds the collider volumes with it).
            var pose = (sections.Pose with { Scale = PoseSection.Scale });

            if (!PoseSection.Equals(other: pose)) { PoseEdit = pose; }

            var motion = (CanStartTimedMove ? sections.Motion : (sections.Motion with { TimedMove = default }));

            if (!Motion.Equals(other: motion)) { MotionEdit = motion; }

            // The island root is not written here: the population parks the restored body under it
            // (WorldPopulation.RestoreSleepingIslands, AdoptRestoredIsland), the one writer of island membership.
            var clocks = (sections.Clocks with { RigidSleepRootPlusOne = Clocks.RigidSleepRootPlusOne });

            if (!Clocks.Equals(other: clocks)) { ClocksEdit = clocks; }
            RestoreTable(holder: m_motionRecency, source: sections.MotionRecency.Clocks.Span);

            if (!InputImages.Equals(other: sections.InputImages)) { InputImagesEdit = sections.InputImages; }

            var readbacks = sections.InputReadbacks;

            // A body with no relative channel carries no fractions, whatever the capture held.
            if (m_channels.RelativeMask == 0) { readbacks.RelativeRemainders = default; }
            if (!InputReadbacks.Equals(other: readbacks)) { InputReadbacksEdit = readbacks; }
            if (!Action.Equals(other: sections.Action)) { ActionEdit = sections.Action; }

            // The clocks are laid out by this body's own lanes, in lane order: the table takes as many as it holds
            // from what the capture carried.
            RestoreTable(holder: m_laneRecency, source: sections.LaneRecency.Clocks.Span);
            RestoreActionState(image: registers);
            RestoreTable(holder: m_registerWrites, source: sections.RegisterWrites.Rows.Span);
            RestoreDurableInput(
                rows: (sections.DurableInput.Rows.IsDefault ? default : sections.DurableInput.Rows.AsSpan()),
                tick: sections.DurableInput.Tick
            );
            SetScriptActors(
                pending: (sections.ScriptActors.Pending.IsDefault ? default : sections.ScriptActors.Pending.AsSpan()),
                timers: (sections.ScriptActors.Timers.IsDefault ? default : sections.ScriptActors.Timers.AsSpan())
            );

            var tape = (sections.Tape.Segments.IsDefault ? BodyTapeSection.Empty : sections.Tape);

            if (!Tape.Equals(other: tape)) { TapeEdit = tape; }
            if (Program.PendingContinuum != sections.Program.PendingContinuum) { ProgramEdit.PendingContinuum = sections.Program.PendingContinuum; }
        }

        // A stale observation must stay stale against every version the next step can present. Versions only grow,
        // so the version just below the current one is never seen again; flipping the low bit would equal the next
        // version whenever the current one is even, and a sleeping body would then skip the wake the live run took.
        m_lastContactFieldVersion = (contactFieldObservationCurrent
            ? contactFieldVersion
            : unchecked((contactFieldVersion - 1UL))
        );
    }
}
