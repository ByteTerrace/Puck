using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>
/// The residencies a frame captures against those it holds, process-wide. A frame holds every residency an instance
/// resolves to or a recorder keeps, serves each one's upkeep (<see cref="SdfWorldResidency.Upkeep"/>) and captures its
/// host's frame, and captures any other only for an instance the frame reads (<see cref="SdfWorldPasses.PrepareRead"/>),
/// a recording that reaches it, or the minimum a residency nothing reads is owed (<see cref="Minimum"/>), so
/// <c>held</c> less <c>run</c> over the same frames is the captures the frame order spared. Counts of work, never
/// compared with a wall clock.
/// </summary>
public static class SdfCaptureWork {
    /// <summary>Counts the residencies the SDF package held at each frame's start, one per residency per frame.</summary>
    public static readonly WorkKind Held = new(name: "sdf.captures.held", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts the captures residencies ran from their frame sources (<see cref="ISdfFrameSource.CaptureFrame"/>),
    /// at most one a residency a frame; a residency holding its frame for a capture's convergence runs none.</summary>
    public static readonly WorkKind Run = new(name: "sdf.captures.run", unit: "captures", workClass: WorkClass.Pacing);
    /// <summary>Counts the residencies a frame's start prepared for their minimum
    /// (<see cref="SdfWorldResidency.OwesPreparation"/>) before any reader asked: every owed residency on a frame that
    /// rates nothing, and at most one a frame otherwise (<see cref="SdfWorldPasses.BeginFrame"/>).</summary>
    public static readonly WorkKind Minimum = new(name: "sdf.captures.minimum", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts the owed residencies a frame's start left for a later frame's minimum, one per residency per
    /// frame; a reader of the frame still prepares such a residency.</summary>
    public static readonly WorkKind MinimumHeld = new(name: "sdf.captures.minimum-held", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts routed captures whose composition packed transforms and draw journals in a reader round.</summary>
    public static readonly WorkKind CapturePacks = new(name: "sdf.captures.capture-packs", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts those capture packs that ran on a job-pool worker.</summary>
    public static readonly WorkKind CapturePacksOnWorker = new(name: "sdf.captures.capture-packs-on-worker", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts the residencies whose frames were packed as partitions of one fork of the job pool
    /// (<see cref="SdfWorldPasses.ReadsPrepared"/>), the forking thread's own share included.</summary>
    public static readonly WorkKind PackedBeside = new(name: "sdf.captures.packed-beside", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts those of <see cref="PackedBeside"/> a job-pool worker packed, as against the frame thread.</summary>
    public static readonly WorkKind PackedOnWorker = new(name: "sdf.captures.packed-on-worker", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts the packs a frame handed to the residency's own lane once its host had captured
    /// (<see cref="SdfWorldResidency.PackAhead"/>), which run beside the readers' capture rounds.</summary>
    public static readonly WorkKind PackedAhead = new(name: "sdf.captures.packed-ahead", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts the joins of a pack run ahead that found it still running, so the frame thread waited for it.</summary>
    public static readonly WorkKind PackAheadWaits = new(name: "sdf.captures.pack-ahead-waits", unit: "joins", workClass: WorkClass.Pacing);
    /// <summary>Counts the residencies whose uploads were recorded as partitions of one fork of the job pool
    /// (<see cref="SdfWorldPasses.RendersScheduled"/>), the forking thread's own share included.</summary>
    public static readonly WorkKind UploadedBeside = new(name: "sdf.captures.uploaded-beside", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts those of <see cref="UploadedBeside"/> whose upload a job-pool worker recorded, as against the
    /// frame thread.</summary>
    public static readonly WorkKind UploadedOnWorker = new(name: "sdf.captures.uploaded-on-worker", unit: "residencies", workClass: WorkClass.Pacing);

    /// <summary>Counts the uploads a frame opened for copies the shared mesh region owed that only an upload carries
    /// (<see cref="SdfMeshRegionStore.OwesUploadCopies"/>), staged after the packs whether or not a view of the residency
    /// renders (<see cref="SdfWorldPasses.ReadsPrepared"/>): at most one a frame.</summary>
    public static readonly WorkKind CopiesStaged = new(name: "sdf.captures.copies-staged", unit: "residencies", workClass: WorkClass.Pacing);
    /// <summary>Counts the uploads a frame opened for a retirement that waits on one
    /// (<see cref="SdfWorldTables.RetirementOwesUpload"/>), staged after the packs and the minimum whether or not a view of
    /// the residency renders (<see cref="SdfWorldPasses.ReadsPrepared"/>).</summary>
    public static readonly WorkKind RetirementsStaged = new(name: "sdf.captures.retirements-staged", unit: "residencies", workClass: WorkClass.Pacing);

    /// <summary>Counts the residencies whose background GPU work a frame's upkeep stepped (<see cref="SdfGpuWork.Pump"/>):
    /// against <see cref="Held"/>, the upkeep visits only a residency with a completed job, a client's offer, a new
    /// upload, a held frame or a budget hold the passing of time lifts.</summary>
    public static readonly WorkKind Pumped = new(name: "sdf.captures.pumped", unit: "residencies", workClass: WorkClass.Pacing);

    /// <summary>Counts the captures a residency stood on its held frame because its world's content stands
    /// (<see cref="SdfWorldResidency.ContentHoldHertz"/>): no view moved, so it neither captured, packed nor dressed.
    /// Each is a capture <see cref="Run"/> does not count.</summary>
    public static readonly WorkKind ContentHeld = new(name: "sdf.captures.content-held", unit: "captures", workClass: WorkClass.Pacing);
    /// <summary>Counts the captures a residency answered with its held content and this frame's views
    /// (<see cref="ISdfRefitDresser"/>): its world's content stands while a view moved, so the views were fitted again
    /// and the composition was not asked. Each is a capture <see cref="Run"/> does not count.</summary>
    public static readonly WorkKind ContentRefit = new(name: "sdf.captures.content-refit", unit: "captures", workClass: WorkClass.Pacing);
    /// <summary>Counts the full captures that found their world's content where the capture before left it, which arms
    /// the next frames' holds; against <see cref="Run"/>, the share of captures a still world spends confirming it
    /// stands.</summary>
    public static readonly WorkKind ContentStill = new(name: "sdf.captures.content-still", unit: "captures", workClass: WorkClass.Pacing);

    /// <summary>Counts the frames whose emitter faces kept the copies' grouping by template from an earlier frame, the copy
    /// journal naming no copy changed since (<see cref="SdfWorldResidency"/>'s screen binding).</summary>
    public static readonly WorkKind EmitterGroupsKept = new(name: "sdf.captures.emitter-groups-kept", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Counts the copies the emitter faces' grouping by template visited when it was rebuilt: every copy of a
    /// frame whose copy journal named a change or could not prove its window.</summary>
    public static readonly WorkKind EmitterCopiesGrouped = new(name: "sdf.captures.emitter-copies-grouped", unit: "copies", workClass: WorkClass.Pacing);

    // One kind per cause (Puck.Hosting.HostPrepareCause), in cause order: the captures a residency opened on the frame
    // thread, and the preparations it began, under the door that asked first (Opened, Prepared).
    private static readonly WorkKind[] OpenedKinds = KindsByCause(what: "opened", unit: "captures");
    private static readonly WorkKind[] PreparedKinds = KindsByCause(what: "prepared", unit: "residencies");

    private static WorkKind[] KindsByCause(string what, string unit) {
        var kinds = new WorkKind[(int)Puck.Hosting.HostPrepareCause.Count];

        for (var cause = 0; (cause < kinds.Length); cause++) {
            kinds[cause] = new WorkKind(name: $"sdf.captures.{what}.{Puck.Hosting.HostFrameWork.Spell(cause: (Puck.Hosting.HostPrepareCause)cause)}", unit: unit, workClass: WorkClass.Pacing);
        }
        return kinds;
    }
    /// <summary>Gets the kind counting the captures residencies opened past their film gate for one cause
    /// (<c>sdf.captures.opened.&lt;cause&gt;</c>): the door whose ask reached the residency first in its frame (the host's
    /// frame start, a wake, a consumer minimum, a reader, an owed upload, the freshness check, a scheduled render, a late
    /// staging), each residency opening at most one capture a frame. A content hold or refit answers some of them
    /// cheaply; <see cref="Run"/> counts the full ones.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>The kind.</returns>
    public static WorkKind Opened(Puck.Hosting.HostPrepareCause cause) => OpenedKinds[(int)cause];
    /// <summary>Gets the kind counting the preparations (packs) residencies began on the frame thread for one cause
    /// (<c>sdf.captures.prepared.&lt;cause&gt;</c>): the door that asked, or, for a pack the frame's packing round ran for
    /// every residency captured, the cause of the residency's capture. A residency begins at most one a frame.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>The kind.</returns>
    public static WorkKind Prepared(Puck.Hosting.HostPrepareCause cause) => PreparedKinds[(int)cause];

    /// <summary>Gets the process's capture counts.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.captures", kinds: [Held, Run, Minimum, MinimumHeld, CapturePacks, CapturePacksOnWorker, PackedBeside, PackedOnWorker, PackedAhead, PackAheadWaits, UploadedBeside, UploadedOnWorker, CopiesStaged, RetirementsStaged, Pumped, ContentHeld, ContentRefit, ContentStill, EmitterGroupsKept, EmitterCopiesGrouped, .. OpenedKinds, .. PreparedKinds]);
}
