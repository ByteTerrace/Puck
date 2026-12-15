using Puck.Abstractions.Gpu;
using Puck.Shaders;

namespace Puck.SdfVm;

// One submission's shading identities, held by the residency whose commands carry them from its submission
// (SdfWorldResidency.SubmittedShade), and the specialized kernel set its dispatches recorded with, which it pins. It stays
// reported in flight until its completion is proven, and only a proof removes it: the node waited the slot it was
// submitted on (SdfShadeSlots.Completed), or its recorder was released after its submissions completed and its package
// began another frame (SdfShadeReleases.BeginFrame). A device loss before either proof marks it lost, and a lost
// submission stays reported until the quarantine reads it. No fence is queried: a reusable slot fence reads signaled
// after an abandoned submission and after a loss's teardown drain alike. The pin drops on the proof, on a loss, or when
// the recording is discarded before any submission; the residency frees a retired set only at zero pins.
internal sealed class SdfShadeSubmission {
    private SdfShadePipelines[] m_pipelines = [];
    private SdfWorldResidency? m_residency;

    private SdfShadePipelines? m_plain;

    internal void Capture(SdfWorldResidency residency, IReadOnlyList<string> identities, SdfShadePipelines[] pipelines, SdfShadePipelines? plain) {
        m_residency = residency;
        Identities = identities;
        m_pipelines = pipelines;
        m_plain = plain;
        m_plain?.Pin();
        foreach (var pipeline in m_pipelines) { pipeline.Pin(); }
    }

    // The residency that recorded the submission's dispatches, whichever residency its recorder follows afterwards.
    internal SdfWorldResidency Residency => m_residency!;
    internal IReadOnlyList<string> Identities { get; private set; } = [];
    internal bool Lost { get; private set; }

    internal void Complete() {
        Unpin();
        if (!Lost) { Residency.RetireShade(submission: this); }
    }
    internal void Lose() {
        Lost = true;
        Unpin();
    }
    // A recording that never reached a submission: nothing of it is in flight.
    internal void Discard() => Unpin();

    internal void ClearCapture() {
        m_residency = null;
        Identities = [];
    }

    private void Unpin() {
        foreach (var pipeline in m_pipelines) { pipeline.Unpin(); }
        m_pipelines = [];
        m_plain?.Unpin();
        m_plain = null;
    }
}

/// <summary>A shading recorder's submissions by frame slot. A recording captures the residency that recorded, the
/// shading identities its dispatches may execute and the specialized kernels it recorded with; a submission of that slot
/// moves exactly that capture into the residency's in-flight set (<see cref="SdfWorldResidency.InFlightShadeIdentities"/>);
/// the node's wait of the slot completes it; releasing the recorder hands every unproven submission to its package's
/// <see cref="SdfShadeReleases"/>. Nothing reaches a residency except through a capture its own recording made, so a pass
/// that skipped or stood, or a residency the recorder has since followed away from, never receives another recording's
/// identities. Used by one thread at a time: the frame thread, or the fork partition recording the residency's views
/// (<see cref="IRenderGraphPackageRecorder.RecordingDomain"/>), which records every recorder of that residency.</summary>
public sealed class SdfShadeSlots : IRenderGraphSlotObserver {
    private readonly RenderGraphSlotResults<SdfShadeSubmission> m_slots;
    // One entry per outstanding capture, returned on this recorder's thread. Release transfers
    // unproven entries to the package instead. A lost entry remains available for quarantine.
    private readonly Stack<SdfShadeSubmission> m_free = [];

    /// <summary>Initializes a new instance of the <see cref="SdfShadeSlots"/> class.</summary>
    /// <param name="slots">The frames the recorder's graph keeps in flight; positive.</param>
    /// <param name="generation">The generation of the instance the recorder records for; a submission recorded under an
    /// earlier one leaves the in-flight set as an abandoned one does.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slots"/> is not positive.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="generation"/> is <see langword="null"/>.</exception>
    // An abandoned submission ran nothing, so it can have executed no identity: it leaves the in-flight set as a
    // completed one does.
    public SdfShadeSlots(int slots, RenderGraphGeneration generation) => m_slots = new RenderGraphSlotResults<SdfShadeSubmission>(slots: slots, generation: generation,
        complete: Complete, discard: Discard,
        submit: static submission => submission.Residency.SubmittedShade(submission: submission),
        abandon: Complete);

    private void Complete(SdfShadeSubmission submission) {
        submission.Complete();
        if (!submission.Lost) { Return(submission); }
    }

    private void Discard(SdfShadeSubmission submission) {
        submission.Discard();
        Return(submission);
    }

    private void Return(SdfShadeSubmission submission) {
        submission.ClearCapture();
        m_free.Push(submission);
    }

    /// <summary>Captures what a recording into the slot dispatched: the residency that recorded it and the identities its
    /// plan may execute. It replaces any earlier capture of the slot that never reached a submission; a plan that may
    /// execute no identity captures nothing.</summary>
    /// <param name="slot">The frame slot recorded into.</param>
    /// <param name="residency">The residency whose tables the dispatches bind.</param>
    /// <param name="plan">The recorded plan.</param>
    /// <exception cref="ArgumentNullException"><paramref name="residency"/> or <paramref name="plan"/> is null.</exception>
    public void Recorded(int slot, SdfWorldResidency residency, SdfShadeDispatch plan) {
        ArgumentNullException.ThrowIfNull(residency);
        ArgumentNullException.ThrowIfNull(plan);
        Capture(pipelines: [], identities: plan.Identities, residency: residency, slot: slot);
    }
    // The one door through which a views or glass recording takes its kernels: the residency's shading selection, pinned
    // by the capture before any native handle reaches the recorder, so the pin travels with the submission even if a later
    // frame publishes another set or this recorder follows another residency. The selection answers every kernel of the
    // recording from that one capture.
    //
    // Invariant: a recording shades with the kernels its plan was priced for. A plan bounds a job's work only on the
    // kernels it was priced for and those before them (SdfShadeTier): the interpreter runs a straight-priced plan's pixels
    // at its per-instruction cost, and either runs programs a neutral plan never priced. An indirect pass's plan is the one
    // whose arguments another pass wrote (SdfWorldPasses.ShadePlanOf), which can stand on a frame that publishes a later
    // tier while the shading pass records; such a plan, which does not cover the residency's tier
    // (SdfShadeDispatch.Covers), records with the units it priced alone and the plain kernel for every other pixel, so a
    // pixel of a program it never priced shades plainly for that frame, and the writer records again
    // (SdfWorldPasses.SignatureOf). A recording never refuses its plan. A unit records only with a kernel it holds: the
    // views kernel of the plan's binning, or the glass kernel; a pixel of a unit that lacks it is the interpreter's, as its
    // readiness bits say, and the tier the recording is held to says so (SdfWorldResidency.ShadeTierOf).
    internal SdfShadeSelection RecordSelection(int slot, SdfWorldResidency residency, SdfWorldTables tables, SdfShadeDispatch plan, bool glass = false) {
        ArgumentNullException.ThrowIfNull(residency);
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(plan);
        var kernel = (glass ? SdfKernel.Glass : (plan.Binned ? SdfKernel.ViewsShade : SdfKernel.Views));
        var pipelines = glass ? tables.GlassShadeSelection(residency.Frame!, residency.ShadeSelection)
            : Subset(units: residency.ShadeSelection, state: kernel, keep: static (unit, kernel) => unit.Holds(kernel: kernel));
        var priced = plan.Covers(tier: (glass ? residency.ShadeTier : residency.ShadeTierOf(binned: plan.Binned)));

        // A plan below the residency's tier keeps the units whose program it priced (SdfShadeDispatch.Identities): none
        // for a neutral plan.
        if (!priced) {
            pipelines = (plan.Identities.Count == 0) ? []
                : Subset(units: pipelines, state: plan, keep: static (unit, plan) => Priced(unit: unit, plan: plan));
        }
        // OwnsAll can send programmed rows to plain. Only ordinary plain ownership has the empty unit's proof.
        var plainUnit = priced && kernel == SdfKernel.ViewsShade ? residency.PlainUnit : null;
        Capture(pipelines: pipelines, identities: plan.Identities, residency: residency, slot: slot, plain: plainUnit);
        return new SdfShadeSelection(pipelines: pipelines, residency: residency, plain: !priced, plainUnit: plainUnit,
            interprets: (priced && ((glass ? residency.ShadeTier : residency.ShadeTierOf(binned: plan.Binned)) == SdfShadeTier.Interpreted)));
    }
    // The door a particle recording takes its kernels through: the residency's published units that hold the particle
    // kernel, pinned by the capture with the particle programs the recording may execute, as RecordSelection pins a views
    // recording's. An emitter whose program no returned unit holds draws with the residency's particle interpreter, and
    // one with no program with its plain kernel (SdfSkyRecorder.DispatchParticles).
    internal SdfShadePipelines[] RecordParticles(int slot, SdfWorldResidency residency, IReadOnlyList<string> identities) {
        ArgumentNullException.ThrowIfNull(residency);
        ArgumentNullException.ThrowIfNull(identities);
        var pipelines = Subset(units: residency.ShadeSelection, state: SdfKernel.Particles, keep: static (unit, kernel) => unit.Holds(kernel: kernel));

        Capture(pipelines: pipelines, identities: identities, residency: residency, slot: slot);
        return pipelines;
    }
    // The units a filter keeps, in order: the array itself when it keeps every unit, so a steady recording allocates
    // nothing.
    private static SdfShadePipelines[] Subset<TState>(SdfShadePipelines[] units, TState state, Func<SdfShadePipelines, TState, bool> keep) {
        var count = 0;

        foreach (var unit in units) {
            if (keep(arg1: unit, arg2: state)) { count++; }
        }
        if (count == units.Length) { return units; }
        if (count == 0) { return []; }

        var kept = new SdfShadePipelines[count];
        var next = 0;

        foreach (var unit in units) {
            if (keep(arg1: unit, arg2: state)) { kept[next++] = unit; }
        }

        return kept;
    }
    // Whether a unit holds a program a plan priced. A boot unit's other programs are ones the plan's view does not show,
    // so they shade no pixel of it.
    private static bool Priced(SdfShadePipelines unit, SdfShadeDispatch plan) {
        foreach (var program in unit.Request.Programs) {
            if (plan.Identities.Contains(value: program.Identity)) { return true; }
        }
        return false;
    }
    /// <summary>Reports the slot's recording submitted: its capture enters the recording residency's in-flight set. A slot
    /// with no capture since its last submission submits nothing.</summary>
    /// <param name="slot">The submitted frame slot.</param>
    public void Submitted(int slot) => m_slots.Submitted(slot: slot);
    /// <summary>Reports the slot's previous submission completed: its identities leave the residency that recorded them,
    /// and a capture that never reached a submission is dropped.</summary>
    /// <param name="slot">The frame slot whose previous submission completed.</param>
    public void Completed(int slot) => m_slots.Completed(slot: slot);
    /// <summary>Reports the slot's previous submission abandoned (it never reached the queue): its identities leave the
    /// residency that recorded them, since nothing of it ran, and a capture that never reached a submission is
    /// dropped.</summary>
    /// <param name="slot">The frame slot whose previous submission was abandoned.</param>
    public void Abandoned(int slot) => m_slots.Abandoned(slot: slot);
    /// <summary>Hands every submission not yet proven complete to the package's releases, as the recorder is released.</summary>
    /// <param name="releases">The releases of the recorder's package.</param>
    /// <exception cref="ArgumentNullException"><paramref name="releases"/> is null.</exception>
    public void Release(SdfShadeReleases releases) {
        ArgumentNullException.ThrowIfNull(releases);
        m_slots.Release(unproven: releases.Add);
    }

    private void Capture(int slot, SdfWorldResidency residency, IReadOnlyList<string> identities, SdfShadePipelines[] pipelines, SdfShadePipelines? plain = null) {
        if (plain is null && (identities.Count == 0) && (pipelines.Length == 0)) {
            m_slots.Withdraw(slot: slot);
        } else {
            m_slots.Withdraw(slot: slot);
            if (!m_free.TryPop(out var submission)) { submission = new SdfShadeSubmission(); }
            submission.Capture(residency, identities, pipelines, plain);
            m_slots.Record(slot: slot, result: submission);
        }
    }
}

// The kernels one recording shades with, as SdfShadeSlots.RecordSelection captured them: a published set's
// specialization of a kernel, or with none the residency's fixed kernel (the interpreter, or the plain one for a frame
// with no active program, or for a plan priced below the residency's tier, `plain`); and a kernel's plain counterpart,
// which shades no program whatever the selection. Whether a pixel is the interpreter's at all (`interprets`): a priced
// plan whose tier is interpreted, some active program's unit lacking the recording's kernel; with every active program
// held, the interpreter owns no pixel and is not dispatched. Valid only for the recording that captured it, whose capture
// pins the set.
internal readonly struct SdfShadeSelection(SdfShadePipelines[] pipelines, SdfWorldResidency residency, bool plain = false, bool interprets = true, SdfShadePipelines? plainUnit = null) {
    internal IGpuComputePipeline Pipeline(SdfKernel kernel) => (plain ? residency.ShadePlain(kernel: kernel) : residency.ShadeFallback(kernel: kernel));
    internal IReadOnlyList<SdfShadePipelines> Programs => pipelines;
    internal IGpuComputePipeline Plain(SdfKernel kernel) => plainUnit?.Pipeline(kernel) ?? residency.ShadePlain(kernel: kernel);
    // Whether the recording's plan priced fewer programs than the residency's tier, so the plain kernel shades every pixel
    // no priced unit owns.
    internal bool PlainOnly => plain;
    internal bool Interprets => (interprets && !plain);
}

/// <summary>The shading submissions of a package's released recorders. A render node releases a recorder only after the
/// submissions that recorded it completed, except on a device loss, where it releases them without waiting; so the
/// package's next frame completes what was released before it, and a loss first marks everything released since the last
/// frame lost, together with whatever its own teardown releases before the next frame. A lost submission stays in its
/// residency's <see cref="SdfWorldResidency.InFlightShadeIdentities"/>. Single-threaded, on the frame thread.</summary>
public sealed class SdfShadeReleases {
    private readonly List<SdfShadeSubmission> m_released = [];
    private bool m_lost;

    /// <summary>Completes every submission released since the previous frame began, and ends a device loss's
    /// teardown.</summary>
    public void BeginFrame() {
        foreach (var submission in m_released) { submission.Complete(); }
        m_released.Clear();
        m_lost = false;
    }
    /// <summary>Marks every submission released since the previous frame began lost, and every one released before the
    /// next frame begins.</summary>
    public void DeviceLost() {
        foreach (var submission in m_released) { submission.Lose(); }
        m_released.Clear();
        m_lost = true;
    }

    internal void Add(SdfShadeSubmission submission) {
        if (m_lost) { submission.Lose(); } else { m_released.Add(item: submission); }
    }
}
