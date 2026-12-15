using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;

namespace Puck.Shaders;

/// <summary>A package lost a required binding between frame preparation and its asynchronous build.
/// The graph discards that build and leaves the candidate available for another prepared frame.</summary>
/// <param name="message">The binding the package still needs.</param>
public sealed class RenderGraphPackagePendingException(string message) : InvalidOperationException(message);

/// <summary>Named images sampled at a recording's latch and held until its submission retires.</summary>
public readonly struct RenderGraphFrameSamples {
    private readonly RenderGraphExternalReads? m_reads;
    private readonly DeliveryLatch m_latch;
    private readonly LeaseRetireList m_leases;

    internal RenderGraphFrameSamples(RenderGraphExternalReads? reads, in DeliveryLatch latch, LeaseRetireList leases) {
        m_reads = reads;
        m_latch = latch;
        m_leases = leases;
    }

    /// <summary>Acquires a declared image for the current submission.</summary>
    /// <param name="producer">The producer instance.</param>
    /// <param name="view">The sampled view, or zero when unavailable.</param>
    /// <returns>Whether the producer has an image at this latch.</returns>
    public bool TrySample(string producer, out nint view) {
        view = 0;
        return (m_reads?.IndexOf(producer) is >= 0 and var index) &&
            m_reads.TrySample(index, in m_latch, m_leases, out view, out _);
    }
}

/// <summary>One version a package pass reads or writes, resolved for the frame it records: the image or the buffer
/// that holds it in the frame slot being recorded.</summary>
/// <param name="Version">The version name the pass binds to the port.</param>
/// <param name="Kind">What the version carries.</param>
/// <param name="Image">The image holding an image version, with its extent, its format, and the layout the pass's planned
/// barrier left it in for the recording, the one its port's access needs; default for a buffer.</param>
/// <param name="Buffer">The buffer holding a buffer version, or <see langword="null"/> for an image.</param>
/// <param name="Owned">The instance's own image holding an image version, which a recorder may bind as an attachment, or
/// <see langword="null"/> for a buffer or an external image another producer binds.</param>
public readonly record struct RenderGraphPackageResource(string Version, ShaderPipelineResourceKind Kind, ShaderPipelineExternalImage Image, IGpuBuffer? Buffer, IGpuImage? Owned) {
    /// <summary>Reads the bound image at <paramref name="latch"/>, refusing an unclassified or ended image.</summary>
    /// <param name="latch">The frame's delivery latch.</param>
    /// <returns>The resolved image.</returns>
    /// <exception cref="InvalidDataException"><see cref="Image"/> was refused at <paramref name="latch"/>.</exception>
    public ShaderPipelineResolvedImage ReadImage(DeliveryLatch latch) => (Image.TryRead(latch: in latch, image: out var image)
        ? image
        : throw new InvalidDataException(message: $"Resource '{Version}' was refused at the frame's latch."));
}
/// <summary>What a package recorder records into for one frame: the command buffer the pass owns in its instance's
/// submission, already begun, with the pass's planned barriers recorded, and the versions bound to its ports.</summary>
/// <param name="CommandBuffer">The command buffer to record into. The instance ends and submits it.</param>
/// <param name="Recorder">The instance's recorder, which counts what the package records under the pass.</param>
/// <param name="Slot">The frame slot being recorded, in [0, the instance's frames in flight). The instance has waited
/// the slot's previous submission, so whatever a recorder keeps per slot is free to rewrite.</param>
/// <param name="Width">The pass's extent width, in pixels: its first output's, else the instance's frame
/// width.</param>
/// <param name="Height">The pass's extent height, in pixels.</param>
/// <param name="Inputs">The versions bound to its input ports, in port order.</param>
/// <param name="Outputs">The versions bound to its output ports, in port order.</param>
/// <param name="PassBlock">The pass's pass block for this frame, laid out by
/// <see cref="RenderGraphPackageRecorderContext.Parameters"/>: the instance has written its extent and bound config, and
/// the recorder writes the values its package declares (<see cref="RenderGraphPackage.Members"/>) at their offsets
/// (<see cref="ShaderPipelineParameterLayout.BlockOffsetOf"/>). The instance uploads the block to the slot's constant
/// buffer once the recording returns.</param>
/// <param name="Leases">The frame's lease list: a lease held in it retires once this frame's submission has finished, on
/// device loss or at disposal, and at once when the frame submits nothing.</param>
/// <param name="Context">The host's frame context the instance renders the frame with.</param>
/// <param name="MayStandIn">Whether the recording may draw nothing and leave each output standing for its input
/// (<see cref="RenderGraphPackageOutcome.DrewNothing"/>). It is <see langword="false"/> when the pass's outputs cannot
/// stand for its inputs, and when an input is a host's image in another layout than the instance publishes in: the
/// instance publishes every image in its output layout, and a host's image is handed back in the host's own, so the
/// recording must draw.</param>
/// <param name="Arguments">The buffer holding an indirect dispatch's group counts, which the pass's planned barrier left
/// in the indirect-argument state, or <see langword="null"/> for a pass that is not dispatched indirectly.</param>
/// <param name="Reads">The latest completed image of each instance the pass's instance reads that its graph binds to no
/// version, such as the sources an SDF view's screens show, or <see langword="null"/> when there is none. A recording
/// takes the lease of each image it samples (<see cref="RenderGraphExternalReads.TryTake"/> or
/// <see cref="RenderGraphExternalReads.TrySample"/>) and holds it in
/// <paramref name="Leases"/>; the runtime retires the rest once the frame is produced. Each image rests in its producer's
/// published layout, shader-readable, and the planner plans no barrier for it.</param>
/// <param name="WorkCounters">Where the pass's kernels count their own work this frame: the frame slot's counter
/// buffer and the pass's row, which the node clears before its first pass and copies after its last, or
/// <see langword="null"/> for a pass whose fragment does not count (<see cref="RenderGraphFragmentPass.CountsKernelWork"/>).
/// A recording binds the buffer read-write at every dispatch and tells its kernels the row; it records no barrier for
/// it, since every pass only adds to it atomically.</param>
/// <param name="FrameWidth">The instance output width; zero uses the pass width for standalone recordings.</param>
/// <param name="FrameHeight">The instance output height; zero uses the pass height for standalone recordings.</param>
/// <param name="RenderWidth">The width of the instance's render grid this frame; zero uses the output width.</param>
/// <param name="RenderHeight">The height of the instance's render grid this frame; zero uses the output height.</param>
/// <param name="UnreadFrames">The frames the instance's render graph has left it unread, with no displayed output showing
/// or reading it, including through held consumer outputs.
/// It moves only while the instance is parked, so a recording whose output depends on its preceding renders starts anew
/// when it differs from its preceding render's.</param>
/// <param name="WorkDetailRow">The first named detail row in WorkCounters, or zero when none.</param>
public readonly ref struct RenderGraphPackageRecording(nint CommandBuffer, IGpuRecorder Recorder, int Slot, uint Width, uint Height, ReadOnlySpan<RenderGraphPackageResource> Inputs, ReadOnlySpan<RenderGraphPackageResource> Outputs, Span<byte> PassBlock, LeaseRetireList Leases, FrameContext Context, bool MayStandIn, IGpuBuffer? Arguments = null, RenderGraphExternalReads? Reads = null, GpuKernelCounterRow? WorkCounters = null, uint FrameWidth = 0, uint FrameHeight = 0, uint RenderWidth = 0, uint RenderHeight = 0, long UnreadFrames = 0, uint WorkDetailRow = 0) {
    /// <summary>Gets the first named detail row, or zero for no details.</summary>
    public uint WorkDetailRow { get; } = WorkDetailRow;
    /// <summary>Gets the command buffer to record into.</summary>
    public nint CommandBuffer { get; } = CommandBuffer;
    /// <summary>Gets the instance's counting recorder.</summary>
    public IGpuRecorder Recorder { get; } = Recorder;
    /// <summary>Gets the frame slot being recorded.</summary>
    public int Slot { get; } = Slot;
    /// <summary>Gets the pass's extent width, in pixels.</summary>
    public uint Width { get; } = Width;
    /// <summary>Gets the pass's extent height, in pixels.</summary>
    public uint Height { get; } = Height;
    /// <summary>Gets the instance output width, independently of this pass's render grid.</summary>
    public uint FrameWidth { get; } = ((FrameWidth == 0) ? Width : FrameWidth);
    /// <summary>Gets the instance output height, independently of this pass's render grid.</summary>
    public uint FrameHeight { get; } = ((FrameHeight == 0) ? Height : FrameHeight);
    /// <summary>Gets the width of the render grid every render-sized pass of the instance records at this frame: the
    /// node's one resolution of it, which a pass of another extent reads rather than resolving the grid again.</summary>
    public uint RenderWidth { get; } = ((RenderWidth != 0) ? RenderWidth : ((FrameWidth == 0) ? Width : FrameWidth));
    /// <summary>Gets the height of the render grid every render-sized pass of the instance records at this
    /// frame.</summary>
    public uint RenderHeight { get; } = ((RenderHeight != 0) ? RenderHeight : ((FrameHeight == 0) ? Height : FrameHeight));
    /// <summary>Gets the versions bound to the input ports.</summary>
    public ReadOnlySpan<RenderGraphPackageResource> Inputs { get; } = Inputs;
    /// <summary>Gets the versions bound to the output ports.</summary>
    public ReadOnlySpan<RenderGraphPackageResource> Outputs { get; } = Outputs;
    /// <summary>Gets the pass's pass block for this frame, which the recorder writes its declared values into.</summary>
    public Span<byte> PassBlock { get; } = PassBlock;
    /// <summary>Gets the frame's lease list.</summary>
    public LeaseRetireList Leases { get; } = Leases;
    /// <summary>Gets the host's frame context.</summary>
    public FrameContext Context { get; } = Context;
    /// <summary>Gets the frame's delivery latch.</summary>
    public DeliveryLatch Latch => Context.Latch;
    /// <summary>Gets whether the recording may draw nothing and leave each output standing for its input.</summary>
    public bool MayStandIn { get; } = MayStandIn;
    /// <summary>Gets the named reads a compositor can sample through this recording.</summary>
    public RenderGraphFrameSamples Samples => new(Reads, Latch, Leases);
    /// <summary>Gets the buffer holding an indirect dispatch's group counts, or <see langword="null"/>.</summary>
    public IGpuBuffer? Arguments { get; } = Arguments;
    /// <summary>Gets the images of the instances the pass's instance reads that its graph binds to no version, or
    /// <see langword="null"/>.</summary>
    public RenderGraphExternalReads? Reads { get; } = Reads;
    /// <summary>Gets where the pass's kernels count their own work this frame, or <see langword="null"/>.</summary>
    public GpuKernelCounterRow? WorkCounters { get; } = WorkCounters;
    /// <summary>Gets the frames the instance's render graph has left it unread.</summary>
    public long UnreadFrames { get; } = UnreadFrames;
}
/// <summary>What a package pass's recording did with its outputs this frame.</summary>
public enum RenderGraphPackageOutcome : byte {
    /// <summary>The recording wrote every output.</summary>
    Drew = 0,
    /// <summary>The recording wrote nothing, so each output port stands for the version bound to the input port at its
    /// position: the instance publishes and captures that input's image in place of the output's, with no copy. An
    /// instance accepts it only from a recording told it may (<see cref="RenderGraphPackageRecording.MayStandIn"/>).</summary>

    DrewNothing = 1,
}
/// <summary>Records one package pass of one installed graph. The instance creates it when the graph installs and
/// disposes it with that graph: when a replacement retires it, on device loss and at disposal, always after the
/// submissions that recorded it are done with and before the device it recorded on is released.</summary>
public interface IRenderGraphPackageRecorder : IDisposable {
    /// <summary>Returns the ordered, grow-only labels its kernels count into this frame, excluding the reserved
    /// plain remainder. Once a label appears, its index is retained until this recorder is disposed.</summary>
    /// <param name="context">The frame being prepared, before any pass records.</param>
    /// <returns>The named detail labels in kernel index order.</returns>
    IReadOnlyList<string> WorkDetails(in FrameContext context) => [];
    /// <summary>Whether a kernel can produce detail data that a runtime consumer needs this frame, even outside a
    /// diagnostic work reading. When no such work is possible, an executed pass reports zero and a standing pass keeps
    /// its preceding result.</summary>
    /// <param name="context">The same frame supplying the pass's bindings.</param>
    /// <returns>True when the pass can produce dependency detail counts.</returns>
    bool NeedsDependencyDetails(in FrameContext context) => false;
    /// <summary>Records the pass's work for one frame. It must not submit, wait or create a pipeline, and records no
    /// barrier on a bound version but to move it and return it within the recording (a mesh pass reading its own
    /// target between two draws of it): the instance submits the command buffer with the rest of its frame, the
    /// pipelines were built off the frame thread (<see cref="IRenderGraphPackageFactory.BuildAsync"/>), and the planned
    /// barriers the instance recorded before it left each bound version in the layout its port's access needs
    /// (<see cref="RenderGraphPortAccess"/>): a sampled input shader-readable and a color-attachment output in
    /// <see cref="GpuImageLayout.RenderTarget"/>, which a render pass the package draws through must leave it in. A recording that draws nothing records nothing and says so, and never
    /// copies an input into an output to stand for it.</summary>
    /// <param name="recording">The frame's command buffer and bound versions.</param>
    /// <returns>Whether the recording wrote its outputs, or left each to stand for its input.</returns>
    RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording);
    /// <summary>Commits package-owned history metadata once the frame's submission has reached the queue. Called only for
    /// a pass that recorded, before its export handoff: when the frame commits, or, for a submission an open batch
    /// defers, once that batch's hand-over has taken it, which may be after other instances of the frame have recorded
    /// but always before this pass records again. Recording failures, a submission that never reaches the queue, skipped
    /// passes and standing passes call nothing. The default has no metadata to commit.</summary>
    void Submitted() { }
    /// <summary>Notifies a pass that its retained outputs stood for this frame. No work or barriers were recorded.</summary>
    void Stood() { }
    /// <summary>Returns the identity of the portion of an input this pass consumes. The default consumes every write.
    /// A package may return a derived identity only when it covers every value it reads; null requires execution.
    /// An input the current mode does not read may return a constant. Access barriers remain graph-owned.</summary>
    /// <param name="input">The graph resource name.</param>
    /// <param name="generation">The latest successful write's generation.</param>
    /// <returns>The consumed content identity.</returns>
    ulong? InputSignature(string input, long generation) => unchecked((ulong)generation);
    /// <summary>Returns whether the pass records nothing this frame: neither its work nor the planned barriers of its
    /// accesses, which the instance asks before it records them. Every storage the pass would have accessed stays in the
    /// state its last recorded access left it in, which the next access starts from, so a pass that skips must be one
    /// whose outputs no later pass reads the contents of on the frames it skips. The default records every
    /// frame.</summary>
    /// <param name="context">The frame being recorded.</param>
    /// <returns><see langword="true"/> when the pass records nothing this frame.</returns>
    bool Skips(in FrameContext context) => false;
    /// <summary>Returns whether this frame's recording would draw nothing and leave each output standing for its input
    /// (<see cref="RenderGraphPackageOutcome.DrewNothing"/>), asked once its pass block is filled and before its barriers
    /// are recorded, only of a recording that may stand in (<see cref="RenderGraphPackageRecording.MayStandIn"/>). The
    /// instance then records the barriers of the pass's reads alone, leaves each output where its last recorded access
    /// left it, records no work, and lets each output stand for its input, as <see cref="Record"/> drawing nothing
    /// would. The default never answers yes, leaving the decision to <see cref="Record"/>.</summary>
    /// <param name="passBlock">The pass block the instance filled for this frame.</param>
    /// <returns><see langword="true"/> when the recording would draw nothing.</returns>
    bool DrawsNothing(ReadOnlySpan<byte> passBlock) => false;
    /// <summary>Returns the identity of every package-owned input determining this pass's output, or null to execute.
    /// The node asks after <see cref="Skips"/> and before recording. The recorder may use its existing preparation of
    /// borrowed dependencies here, preserving that preparation's counting and queue ordering; it records no access to
    /// this pass's graph-bound versions. Include borrowed regions, view state, config, unbound reads and every other input not
    /// represented by graph versions; return null when an input has no reliable identity or the pass is forced.
    /// A previous-frame input creates no demand for a write. Equal signatures permit standing only while every
    /// current-frame graph input's last write and the retained or history output contents
    /// also remain valid. A standing pass records neither work nor barriers; its consumers read its retained result.</summary>
    /// <param name="context">The frame being recorded.</param>
    /// <param name="reads">The same acquired unbound image reads the recording receives, or null when none. A signature
    /// may inspect their publication identities, but must not take their leases: a standing pass samples nothing, and
    /// the runtime retires those acquisitions. A pass that records takes the leases through its recording.</param>
    /// <returns>The output's package-input identity, or null to force execution.</returns>
    ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) => null;
    /// <summary>Prepares the frame's recording on the frame thread, after the instance has waited its frame slot and
    /// before any recording of the frame is handed to another thread: whatever the recording would otherwise change
    /// outside its own instance (the view it follows, a shared residency it begins or stages, a hold on another owner) is
    /// changed here, so that <see cref="Skips"/>, <see cref="Signature"/>, <see cref="Record"/> and the rest of the
    /// recording read and write nothing but their instance's own state and their <see cref="RecordingDomain"/>. Called
    /// once for every package pass of an instance about to record, whether or not the pass then skips or stands. The
    /// default changes nothing.</summary>
    /// <param name="context">The frame being prepared.</param>
    void PrepareRecord(in FrameContext context) { }
    /// <summary>Gets the state the pass's recording shares with the recordings of other instances, read on the frame
    /// thread after <see cref="PrepareRecord"/>. The runtime records the instances of one wave side by side on the job
    /// pool, and every instance whose recording names a domain another names (by reference) records on the same thread,
    /// in schedule order, so a recording may read and write its domain without a lock. A recorder that shares nothing
    /// names itself; the default, <see langword="null"/>, names the recorder's package factory, so every instance of the
    /// package records on one thread.</summary>
    object? RecordingDomain => null;
}
/// <summary>A package recorder whose recording splits in two: a decision its instance takes on one thread, in its passes'
/// order, and an emission that records what was decided and may run on another thread, beside the emissions of the
/// instance's other passes, into a command list of its own that the instance submits in pass order. Its
/// <see cref="IRenderGraphPackageRecorder.Record"/> is the two in a row, into one command buffer.</summary>
public interface IRenderGraphPackageEmitter : IRenderGraphPackageRecorder {
    /// <summary>Decides the pass's work for one frame: writes the pass block, changes every state outside the recorder that
    /// a later pass of the frame or the frame's commit reads (a view's history, a staged camera, a lease the recording
    /// samples), and keeps in the recorder what <see cref="Emit"/> needs. It records no command: the recording's
    /// <see cref="RenderGraphPackageRecording.CommandBuffer"/> is zero when the instance emits the pass apart.</summary>
    /// <param name="recording">The frame's bound versions and pass block.</param>
    /// <returns>Whether the recording writes its outputs, or leaves each to stand for its input; <see cref="Emit"/> runs
    /// only for <see cref="RenderGraphPackageOutcome.Drew"/>.</returns>
    RenderGraphPackageOutcome Decide(in RenderGraphPackageRecording recording);
    /// <summary>Records into the recording's command buffer the work the frame's <see cref="Decide"/> chose. It may run on
    /// any thread once every pass of the instance's frame has decided, beside the emissions of the instance's other passes
    /// and of other instances: it reads only the recorder's own state, the recording's bound versions and state nothing
    /// changes until the frame commits (its residency's staged tables and frame), and writes only the recorder's own
    /// state, the command buffer and the descriptor sets the recorder alone binds. Its recording carries a copy of the pass
    /// block, which the instance uploaded when the decision returned, no external reads and no leases to take.</summary>
    /// <param name="recording">The frame's command buffer, begun, with the pass's planned barriers recorded.</param>
    void Emit(in RenderGraphPackageRecording recording);
    /// <summary>Gets whether an emission that drew records into a command list of its own, which a lane begins, records
    /// and ends beside the instance's other lanes, rather than in a run the instance's passes share. An instance with
    /// such an emission joins no other instance's run, and the runtime may hand the instances before it to the queue
    /// while it records. The default keeps the emission in its ordinary run.</summary>
    bool EmitsApart => false;
    RenderGraphPackageOutcome IRenderGraphPackageRecorder.Record(in RenderGraphPackageRecording recording) {
        var outcome = Decide(recording: in recording);

        if (outcome == RenderGraphPackageOutcome.Drew) {
            Emit(recording: in recording);
        }
        return outcome;
    }
}
/// <summary>A package output allocation the graph borrows. The graph takes a loan on each allocation it adopts
/// (<see cref="GpuLentBuffer.Lend"/>) and returns it once its submissions and every reader of its publication have
/// finished, so the package may dispose its own claim whenever it lets the allocation go: a package's park or release
/// never disposes a buffer a graph still records or publishes.</summary>
/// <param name="Buffer">The package-owned allocation.</param>
public readonly record struct RenderGraphBorrowedBuffer(GpuLentBuffer Buffer);

/// <summary>Makes the recorders of one package id. A candidate graph's package passes build with its shader passes:
/// <see cref="BuildAsync"/> creates a pass's shader modules, pipelines and render passes on the thread pool before the
/// graph installs, and <see cref="Create"/> takes those objects on the frame thread when it installs.</summary>
public interface IRenderGraphPackageFactory {
    /// <summary>Returns whether a part's buffer outputs are package-owned. Their owner accounts for their bytes and
    /// supplies every allocation through <see cref="BorrowedBuffer"/>. Other parts may use graph-owned scratch.</summary>
    /// <param name="part">The fragment part, or null for a package without a fragment.</param>
    /// <returns>Whether the part supplies its buffer outputs.</returns>
    bool OwnsBuffer(string? part) => false;
    /// <summary>Acquires a package-owned output after build and before each recording: the allocation the package lends
    /// now, the previous one for a stable acquisition. The graph takes its own loan on every allocation it adopts and
    /// returns it after submissions and publication readers finish (<see cref="RenderGraphBorrowedBuffer"/>), so the
    /// package keeps no allocation alive for the graph. Current-frame consumers may declare ComputeReadWrite input
    /// ports; the owner reacquires their accesses before its next recording.</summary>
    /// <param name="context">The package pass that writes the storage.</param>
    /// <param name="built">The successful package build at installation; null during later acquisitions.</param>
    /// <param name="resource">The output storage declaration.</param>
    /// <param name="previous">The currently acquired buffer, or null at installation.</param>
    /// <returns>The borrowed allocation, or null.</returns>
    RenderGraphBorrowedBuffer? BorrowedBuffer(RenderGraphPackageRecorderContext context, IDisposable? built, ShaderPipelineResource resource, IGpuBuffer? previous) => null;
    /// <summary>Returns the instance edges bound to a selected implicit fragment's external input versions.</summary>
    /// <param name="instance">The package instance.</param>
    /// <returns>The external bindings.</returns>
    IReadOnlyList<RenderGraphRuntimeInput> InputsOf(string instance) => [];
    /// <summary>Builds what a pass's recorder needs that the frame thread must not create: its shader modules,
    /// pipelines and render passes. It runs on the thread pool, awaits whatever it waits for (a pipeline lease, a
    /// residency's tables) so a waiting build holds no thread, creates objects through
    /// <see cref="RenderGraphPackageRecorderContext.Services"/> only, checks the token between creations, and releases
    /// what it created when it fails or is canceled.</summary>
    /// <param name="context">The pass it builds for.</param>
    /// <param name="cancellationToken">Cancels the build when the candidate is superseded, the device is lost or the
    /// instance is disposed.</param>
    /// <returns>The built objects, which <see cref="Create"/> takes, or <see langword="null"/> when the package builds
    /// nothing. The instance disposes them when the candidate never installs.</returns>
    ValueTask<IDisposable?> BuildAsync(RenderGraphPackageRecorderContext context, CancellationToken cancellationToken);
    /// <summary>Creates a pass's recorder on the frame thread when its graph installs. It takes ownership of
    /// <paramref name="built"/>, allocates its frame and pass group sets from the instance's pool
    /// (<see cref="RenderGraphPackageSets"/>), and creates no pipeline.</summary>
    /// <param name="context">The pass it records.</param>
    /// <param name="built">What <see cref="BuildAsync"/> returned for this pass.</param>
    /// <param name="groups">The instance's pool, which holds the pass's two sets once per frame slot, and the constant
    /// buffers its frame group and pass group blocks live in, one per frame slot.</param>
    /// <returns>The recorder, which the instance disposes with its graph.</returns>
    IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context, IDisposable? built, RenderGraphPackageGroups groups);
    /// <summary>States the host-written regions a pass's recorder writes, which the instance creates for it when its graph
    /// installs and hands over in <see cref="RenderGraphPackageGroups.Regions"/>, in this order. The instance chooses each
    /// region's residency (<see cref="GpuResidency.Select"/>, with a reader in flight), flushes each frame slot's share
    /// after the frame's recordings and records every staged copy with its buffer barriers ahead of the frame's passes,
    /// so a recorder only writes a region's contents and binds <see cref="GpuRegion.Buffer"/>. It runs on the thread
    /// pool with <see cref="BuildAsync"/>; a package that writes no region states none.</summary>
    /// <param name="context">The pass it states the regions of.</param>
    /// <returns>The regions, in the order the recorder receives them.</returns>
    IReadOnlyList<RenderGraphPackageRegion> Regions(RenderGraphPackageRecorderContext context) => [];

    /// <summary>Gets whether the package's recorders sample the images of the instances their instance reads that its
    /// graph binds to no version (<see cref="RenderGraphPackageRecording.Reads"/>), as an SDF view's screens do. The
    /// runtime binds those reads, and acquires what they read, only for an instance whose graph runs such a
    /// package.</summary>
    bool SamplesReads => false;

    /// <summary>Returns what an instance's passes of the package allocate their counted storages by
    /// (<see cref="ShaderPipelineResource.Count"/>) beside the extent, or <see langword="null"/> for the extent alone. An
    /// instance's node reads it for every graph it builds that runs a pass of the package, and rebuilds its graph beside
    /// the installed one whenever the counter's revision moves.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns>The counter, or <see langword="null"/>.</returns>
    IShaderPipelineStorageCounter? CounterOf(string instance) => null;
    /// <summary>Returns the instance's render extent inside its output, or null when both extents are the same.
    /// Render-relative resources allocate at its ceiling; unsized package passes and render-relative passes record at
    /// its current grid. A ceiling revision rebuilds beside the installed graph.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns>The render-extent provider, or null.</returns>
    IShaderPipelineRenderExtent? RenderExtentOf(string instance) => null;
    /// <summary>Selects an implicit package instance's fragment, or null for the catalog's fragment. Returning another
    /// immutable fragment rebuilds its graph beside the installed one; unchanged frames return the same object.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns>The selected fragment, or null.</returns>
    RenderGraphPackageFragment? FragmentOf(string instance) => null;
    /// <summary>Returns whether nothing an instance's passes of the package render from has changed since the instance's
    /// latest completed render, so that render stands for the frame. The runtime asks on the frame thread before it
    /// schedules each frame, for every instance whose graph binds no input and runs only package passes, and declares an
    /// instance unchanged (<see cref="RenderGraphFrame.Unchanged"/>) when every one of its passes' packages answers
    /// <see langword="true"/> and no capture of it is pending.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <param name="unreadFrames">The frames the runtime's schedules have left the instance unread, with no displayed
    /// output showing or reading it, including through held consumer outputs. Its recordings carry the count too
    /// (<see cref="RenderGraphPackageRecording.UnreadFrames"/>). It moves only
    /// while the instance is parked, so an instance shown again is asked with a count its latest render did not
    /// see.</param>
    /// <param name="context">The host's frame context of the frame being scheduled.</param>
    /// <param name="reads">What the instance's reads of other instances' images will bind this frame: a package whose
    /// passes sample such an image stands only while each image it samples stands with the publication its latest render
    /// sampled.</param>
    /// <returns><see langword="true"/> when the instance's latest render stands for this frame.</returns>
    bool IsUnchanged(string instance, long unreadFrames, in FrameContext context, in RenderGraphReadStands reads) => false;
    /// <summary>Returns why the package cannot build or record an instance's passes until something they are built from
    /// changes, naming the refusal, or <see langword="null"/> while it can or is still building. A refusal is permanent
    /// until its inputs move, so the runtime reports a frame such an instance cannot render as
    /// <see cref="Puck.Hosting.FrameCompletion.Refused"/> (<see cref="RenderGraphRuntime.Render"/>), and an offscreen
    /// host steps on rather than waiting for it; a wait reports <see langword="null"/>.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <returns>The refusal, or <see langword="null"/>.</returns>
    string? RefusalOf(string instance) => null;
    /// <summary>Returns why the instance's rendered image is still incomplete, or null when it shows this frame's
    /// content. Recording continues while waiting, so GPU work and readbacks needed to complete it can progress.</summary>
    /// <param name="instance">The instance whose recording just submitted.</param>
    /// <returns>The pending work, or null.</returns>
    string? WaitingOf(string instance) => null;
    /// <summary>Returns why the package cannot build or record this frame. The runtime asks after preparation,
    /// before starting even the first build. It leaves any valid publication standing and tries again next frame.
    /// Work which needs the first recording to progress must allow it. A wait that recording advances is
    /// <see cref="WaitingOf"/>'s instead.</summary>
    /// <param name="instance">The instance whose render was prepared.</param>
    /// <param name="published">Whether the instance already has an image under the current delivery latch.</param>
    /// <returns>The work the image waits on, or null.</returns>
    string? WithheldOf(string instance, bool published) => null;
    /// <summary>Names the retained package state the instance consumes that contains unfilled external pixels, or
    /// returns <see langword="null"/> when none does. This joins the current graph inputs' taint; replacing those inputs
    /// cannot relabel an older retained result. The name reaches a waiting capture's reason, so it says which state holds
    /// the content (a temporal history, a lighting source and the screen that fed it). It allocates only while tainted.</summary>
    /// <param name="instance">The instance whose next output is being prepared or whose recording just submitted.</param>
    /// <returns>The tainted state's name, or <see langword="null"/>.</returns>
    string? TaintOf(string instance) => null;
    /// <summary>Discards retained state that holds unfilled external pixels (<see cref="TaintOf"/>) and that the capture
    /// gate's fills cannot replace on their own, such as a history every render blends into the next, so the instance's
    /// next render over filled sources is clean. The runtime calls it on the frame thread, before any instance renders, on
    /// every frame a capture is pending and still to be served, for each instance the capture reads; a presented capture
    /// skips the renders this returns, and a settled one converges over them (<c>FrameCaptureRequest.ConvergeOver</c>)
    /// unless it converges already or its instance cannot. State the next render
    /// derives again from its now-filled sources is left to that render. A factory whose state is clean does nothing.</summary>
    /// <param name="instance">The instance whose tainted state is discarded.</param>
    /// <returns>The renders the instance needs after the discard before its output is the steady image it would have
    /// shown; zero when nothing was discarded.</returns>
    int DiscardTaintedState(string instance) => 0;
    /// <summary>Releases whatever the factory holds on the device after the device was lost, without waiting for any
    /// submission. The runtime calls it once its nodes have released theirs.</summary>
    void OnDeviceLost() { }
    /// <summary>Drops everything the factory keeps for an instance under <paramref name="generation"/> or an earlier
    /// generation (<see cref="RenderGraphPackageRecorderContext.Generation"/>): the instance's node reset its retained
    /// state because a span it was made under ended, or its unnamed graph was released. The runtime calls each registered
    /// factory on the frame thread, at the frame's latch, before the instance renders again. State a factory keeps per
    /// instance is also stamped with the generation it was made under and refused at use when the instance's generation
    /// has moved, so this call frees memory early and a factory that misses it still fails closed. A factory that has no
    /// state for this instance does nothing; other instances and shared residency state stay intact.</summary>
    /// <param name="instance">The instance whose retained state ended.</param>
    /// <param name="generation">The latest generation whose state is dropped.</param>
    void DropGeneration(string instance, long generation) { }
    /// <summary>Starts a produced frame. The runtime calls it on the frame thread once a frame, before it asks any package
    /// whether an instance is unchanged and before any instance renders.</summary>
    /// <param name="context">The host's frame context of the frame being produced.</param>
    /// <param name="jobs">The pool the frame's forks run on, or <see langword="null"/> for a host with none, whose
    /// factories do the work on the frame thread.</param>
    void BeginFrame(in FrameContext context, Puck.Hosting.Jobs.JobPool? jobs) { }
    /// <summary>Prepares what an instance one of whose passes runs the factory's package reads this frame (an SDF view's
    /// captured frame, which <see cref="ReadsPrepared"/> packs), before the runtime asks whether the instance is
    /// unchanged and before the frame is scheduled. The runtime calls it on the frame thread once a frame for each instance something reads this frame (a
    /// root, a same-frame footprint of a read consumer, a buffer or bound input of one), after
    /// <see cref="BeginFrame"/>, in turn until preparing finds no new reader; an instance nothing reads is neither
    /// prepared nor asked whether it is unchanged, since no schedule of the frame can render it.</summary>
    /// <param name="instance">The instance something reads this frame.</param>
    /// <param name="context">The host's frame context of the frame being produced.</param>
    void PrepareRead(string instance, in FrameContext context) { }
    /// <summary>Completes a round of reader preparation before the runtime seals any footprints those readers placed.</summary>
    /// <param name="context">The host's frame context.</param>
    /// <param name="jobs">The pool for any independent work left over from <see cref="PrepareRead"/>.</param>
    void ReadRoundPrepared(in FrameContext context, Puck.Hosting.Jobs.JobPool? jobs) { }
    /// <summary>Finishes what <see cref="PrepareRead"/> began once the frame's readers are all prepared, before the
    /// runtime asks whether any instance is unchanged: work the factory left until it knew every reader, so it can run
    /// the readers' shares side by side (an SDF package packs each captured residency as a partition of one fork). The
    /// runtime calls it on the frame thread once a frame, after the last <see cref="PrepareRead"/>.</summary>
    /// <param name="context">The host's frame context of the frame being produced.</param>
    /// <param name="jobs">The pool the frame's forks run on, or <see langword="null"/> for a host with none, whose
    /// factories do the work on the frame thread.</param>
    void ReadsPrepared(in FrameContext context, Puck.Hosting.Jobs.JobPool? jobs) { }
    /// <summary>Tells the factory which instances that run its package the frame's schedule renders, once the frame is
    /// scheduled and before the runtime prepares each of them (<see cref="PrepareRender"/>), so a factory can do the
    /// renders' shared work side by side (an SDF package records each residency's upload as a partition of one fork)
    /// and leave <see cref="PrepareRender"/> nothing to do for them. The runtime calls it on the frame thread once a
    /// frame, inside the frame's submission batch; a factory that ignores it does the work in
    /// <see cref="PrepareRender"/>.</summary>
    /// <param name="instances">The scheduled instances one of whose passes runs the factory's package, in schedule
    /// order; the list is the runtime's and is valid only during the call.</param>
    /// <param name="context">The host's frame context of the frame being produced.</param>
    /// <param name="jobs">The pool the frame's forks run on, or <see langword="null"/> for a host with none.</param>
    void RendersScheduled(IReadOnlyList<string> instances, in FrameContext context, Puck.Hosting.Jobs.JobPool? jobs) { }
    /// <summary>Prepares a scheduled render of an instance one of whose passes runs the factory's package: the frame's
    /// shared work its recording reads (an upload, a background pump), done once here so that no node's recording pays
    /// for it. The runtime calls it on the frame thread once the frame is scheduled, for every render the schedule
    /// names, inside the frame's submission batch and before any instance renders, so work submitted here joins the
    /// batch ahead of every render's submission. A render whose node then records nothing (paused, or waiting on an
    /// extent) was still prepared.</summary>
    /// <param name="instance">The scheduled instance.</param>
    /// <param name="context">The host's frame context of the frame being produced.</param>
    void PrepareRender(string instance, in FrameContext context) { }
    /// <summary>Starts a frozen capture epoch for a captured instance or one of its dependencies, including a capture
    /// requesting no additional convergence samples. A package that
    /// samples on the capture's behalf takes each render's sample index from the convergence's counted samples
    /// (<see cref="RenderGraphConvergence.Samples"/>), so a frame the runtime does not count renders the same sample
    /// again.</summary>
    /// <param name="instance">The instance whose output contributes to the capture.</param>
    /// <param name="convergence">The capture as the runtime counts it; its request's completion ends the frozen
    /// interval.</param>
    void BeginConvergence(string instance, RenderGraphConvergence convergence) { }
}
/// <summary>A host-written region a package pass's recorder writes (<see cref="IRenderGraphPackageFactory.Regions"/>).</summary>
/// <param name="Name">The region's part name, which names its buffers after the instance and the pass.</param>
/// <param name="ByteCount">The region's size, in bytes; positive and a whole number of uints.</param>
public readonly record struct RenderGraphPackageRegion(string Name, int ByteCount) {
    /// <summary>Gets the package writer's retained CPU scratch payload for this region, in bytes. The node separately
    /// counts the region's own CPU shadow and upload header; this value must not include either.</summary>
    public ulong CpuScratchBytes { get; init; }
}
/// <summary>What a recorder is built and created for: one package pass of one instance's graph, on one device.</summary>
/// <param name="Instance">The instance's name.</param>
/// <param name="Pass">The pass's name in the instance's graph.</param>
/// <param name="Package">The package id the pass names.</param>
/// <param name="Device">The device the instance records on.</param>
/// <param name="Services">The instance's services, which count what they create under the instance.</param>
/// <param name="Pipelines">The composition's pass pipelines, which a package leases every pipeline it records with from,
/// so the same pass in two instances or two installs is one pipeline, counted under the cache rather than the
/// instance.</param>
/// <param name="HostsOnDirectX">Whether the device is Direct3D 12.</param>
/// <param name="InFlightFrames">The instance's frames in flight, the range of <see cref="RenderGraphPackageRecording.Slot"/>.</param>
/// <param name="Width">The pass's extent width, in pixels, at which its graph installs.</param>
/// <param name="Height">The pass's extent height, in pixels.</param>
/// <param name="Inputs">The versions bound to its input ports, in port order: each the declaration of the storage that
/// holds it (its kind, format and extent) under the name the pass bound, so a version forwarded from another keeps its
/// own name.</param>
/// <param name="Outputs">The versions bound to its output ports, in port order, named as <paramref name="Inputs"/>
/// are.</param>
/// <param name="Parameters">The pass's interface as the plan lays it out: the frame group at set 0, and the pass group at
/// set 3, whose block holds the extent, the package's config and the values it declares, followed by its declared
/// resources. A recorder creates its pipeline through its <see cref="ShaderInterfaceLayout.PipelineLayout"/> and reads
/// its values' offsets and its resources' bindings from it.</param>
/// <param name="Part">The fragment pass the pass runs (<see cref="RenderGraphFragmentPass.Name"/>), or
/// <see langword="null"/> for a package that runs as one pass.</param>
/// <param name="Dispatch">The pass's dispatch shape, or <see langword="null"/> for one invocation per pixel of its
/// extent.</param>
public sealed record RenderGraphPackageRecorderContext(string Instance, string Pass, string Package, IGpuDeviceContext Device, GpuDeviceServices Services, GpuPassPipelineCache Pipelines, bool HostsOnDirectX, int InFlightFrames, uint Width, uint Height, IReadOnlyList<ShaderPipelineResource> Inputs, IReadOnlyList<ShaderPipelineResource> Outputs, ShaderPipelineParameterLayout Parameters, string? Part = null, ShaderPipelineDispatch? Dispatch = null) {
    /// <summary>Gets the generation of the instance's retained state, which its node advances at each withdrawal reset;
    /// a result the recorder completes after its frame is recorded against it (<see cref="RenderGraphSlotResults{T}"/>).
    /// A context no node created holds a generation of its own that never advances.</summary>
    public RenderGraphGeneration Generation { get; init; } = new();
}
/// <summary>What an external producer is created for: one external instance, on one device.</summary>
/// <param name="Instance">The instance's name.</param>
/// <param name="Package">The package id the instance names.</param>
/// <param name="Device">The device the runtime records on.</param>
/// <param name="HostsOnDirectX">Whether the device is Direct3D 12.</param>
/// <param name="Settings">A source instance's settings object (<see cref="RenderGraphInstance.Settings"/>), which its
/// producer opens the image with, or <see langword="null"/> for its defaults and for any other instance.</param>
public sealed record RenderGraphExternalProducerContext(string Instance, string Package, IGpuDeviceContext Device, bool HostsOnDirectX, IReadOnlyDictionary<string, JsonElement>? Settings = null) {
    /// <summary>Mints a public <see cref="DeliveryLabel"/> for a device or capture source producer.</summary>
    /// <param name="external">Whether the output holds external pixels the capture gate did not fill.</param>
    /// <returns>The classified public label.</returns>
    public DeliveryLabel PublicLabel(bool external = false) =>
        DeliveryLabel.ForSource(external: external, source: DeliveryPublicSource.DeviceOrCapture);
}
/// <summary>The engine work a host offers render graphs, by package id: the recorders that run a package pass inside a
/// graph instance's submission, the external producers that render an external instance
/// (<see cref="RenderGraphInstanceKind.External"/>) through submissions of their own, and the uploads an uploaded
/// source instance's graph converts. A package id has at most one producer or upload. A graph whose package pass names an
/// id no recorder serves, and an external instance whose package neither a producer nor an upload serves, are refused by
/// name when they are installed.</summary>
/// <param name="regionCopy">The device's region-copy pipelines, which an instance leases when a region it records selects
/// the staged policy, or <see langword="null"/> for a host whose regions never stage; an instance refuses a staged
/// region by name then.</param>
public sealed class RenderGraphPackageRecorders(GpuRegionCopyPass? regionCopy = null) {
    private readonly Dictionary<string, IRenderGraphPackageFactory> m_factories = new(comparer: StringComparer.Ordinal);
    private readonly List<IRenderGraphPackageFactory> m_distinctFactories = [];
    private readonly Dictionary<string, Func<RenderGraphExternalProducerContext, IRenderGraphExternalProducer>> m_producers = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, Func<RenderGraphExternalProducerContext, IRenderGraphSourceUpload>> m_sources = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets the device's region-copy pipelines the host offers, or <see langword="null"/> for none.</summary>
    public GpuRegionCopyPass? RegionCopy { get; } = regionCopy;

    /// <summary>Gets the package ids a recorder serves, in ordinal order.</summary>
    public IReadOnlyList<string> Ids => [.. m_factories.Keys.Order(comparer: StringComparer.Ordinal)];
    /// <summary>Gets the package ids an external producer serves, in ordinal order.</summary>
    public IReadOnlyList<string> ProducerIds => [.. m_producers.Keys.Order(comparer: StringComparer.Ordinal)];
    /// <summary>Gets the package ids an upload serves, in ordinal order.</summary>
    public IReadOnlyList<string> SourceIds => [.. m_sources.Keys.Order(comparer: StringComparer.Ordinal)];

    // Every registered recorder factory, each once however many ids it serves, in registration order.
    internal IReadOnlyList<IRenderGraphPackageFactory> Factories => m_distinctFactories;

    /// <summary>Registers the external producer factory for a package id.</summary>
    /// <param name="package">The package id.</param>
    /// <param name="factory">Creates the producer for one external instance; the runtime that installs the instance
    /// owns it.</param>
    /// <exception cref="ArgumentException"><paramref name="package"/> is empty or already has a producer or an
    /// upload.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public void RegisterProducer(string package, Func<RenderGraphExternalProducerContext, IRenderGraphExternalProducer> factory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: package);
        ArgumentNullException.ThrowIfNull(argument: factory);

        if (
            m_sources.ContainsKey(key: package) ||
            !m_producers.TryAdd(
                key: package,
                value: factory
            )
        ) {
            throw new ArgumentException(
                message: $"Package '{package}' already has an external producer or an upload.",
                paramName: nameof(package)
            );
        }
    }
    /// <summary>Registers the upload factory for an uploaded source's package id (<c>source.&lt;producer id&gt;</c>): the
    /// runtime renders each instance of it through the one-pass conversion graph its upload's descriptor names, reading
    /// the region the upload writes.</summary>
    /// <param name="package">The package id.</param>
    /// <param name="factory">Opens the upload for one source instance from its settings; the runtime that installs the
    /// instance owns it.</param>
    /// <exception cref="ArgumentException"><paramref name="package"/> is empty or already has a producer or an
    /// upload.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public void RegisterSource(string package, Func<RenderGraphExternalProducerContext, IRenderGraphSourceUpload> factory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: package);
        ArgumentNullException.ThrowIfNull(argument: factory);

        if (
            m_producers.ContainsKey(key: package) ||
            !m_sources.TryAdd(
                key: package,
                value: factory
            )
        ) {
            throw new ArgumentException(
                message: $"Package '{package}' already has an external producer or an upload.",
                paramName: nameof(package)
            );
        }
    }
    /// <summary>Returns whether an external producer serves a package id.</summary>
    /// <param name="package">The package id.</param>
    /// <returns><see langword="true"/> when a producer is registered for it.</returns>
    public bool ServesProducer(string package) => m_producers.ContainsKey(key: package);
    /// <summary>Returns whether an upload serves a package id.</summary>
    /// <param name="package">The package id.</param>
    /// <returns><see langword="true"/> when an upload is registered for it.</returns>
    public bool ServesSource(string package) => m_sources.ContainsKey(key: package);
    /// <summary>Registers the recorder factory for a package id.</summary>
    /// <param name="package">The package id.</param>
    /// <param name="factory">Builds and creates the recorder for one pass of one installed graph.</param>
    /// <exception cref="ArgumentException"><paramref name="package"/> is empty or already served.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public void Register(string package, IRenderGraphPackageFactory factory) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: package);
        ArgumentNullException.ThrowIfNull(argument: factory);

        if (!m_factories.TryAdd(
            key: package,
            value: factory
        )) {
            throw new ArgumentException(
                message: $"Package '{package}' already has a recorder.",
                paramName: nameof(package)
            );
        }
        if (!m_distinctFactories.Contains(item: factory)) {
            m_distinctFactories.Add(item: factory);
        }
    }
    /// <summary>Returns whether a recorder serves a package id.</summary>
    /// <param name="package">The package id.</param>
    /// <returns><see langword="true"/> when a recorder is registered for it.</returns>
    public bool Serves(string package) => m_factories.ContainsKey(key: package);
    /// <summary>Finds the first package pass of a plan, in execution order, that no recorder serves.</summary>
    /// <param name="plan">The plan.</param>
    /// <param name="pass">The unserved pass, when this returns <see langword="true"/>; its
    /// <see cref="ShaderPipelinePlannedPass.Package"/> step names the package.</param>
    /// <returns><see langword="true"/> when a package pass is unserved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> is <see langword="null"/>.</exception>
    public bool TryFindUnserved(ShaderPipelinePlan plan, [NotNullWhen(returnValue: true)] out ShaderPipelinePlannedPass? pass) {
        ArgumentNullException.ThrowIfNull(argument: plan);

        for (var index = 0; index < plan.Passes.Count; index++) {
            var planned = plan.Passes[index];

            if (
                (planned.Package is { } step) &&
                !Serves(package: step.Package)
            ) {
                pass = planned;

                return true;
            }
        }

        pass = null;

        return false;
    }
    /// <summary>Returns the factory that serves a package id.</summary>
    /// <param name="package">The package id.</param>
    /// <param name="factory">The factory, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a recorder is registered for it.</returns>
    public bool TryGetFactory(string package, [NotNullWhen(returnValue: true)] out IRenderGraphPackageFactory? factory) => m_factories.TryGetValue(
        key: package,
        value: out factory
    );
    /// <summary>Returns whether a package owns the buffer allocation behind a planned storage, as declared by its
    /// writer's factory. Such storage has one allocation across submissions and permits current mutable imports.</summary>
    /// <param name="plan">The producer's plan.</param>
    /// <param name="storage">The planned storage.</param>
    /// <returns>Whether its buffer is supplied by an owning package.</returns>
    public bool OwnsBuffer(ShaderPipelinePlan plan, ShaderPipelinePlannedStorage storage) {
        ArgumentNullException.ThrowIfNull(argument: plan);
        ArgumentNullException.ThrowIfNull(argument: storage);
        if (storage.Declaration.Kind != ShaderPipelineResourceKind.Buffer) { return false; }
        foreach (var (package, part) in plan.Derived.Writers(storage: storage.Index)) {
            if (TryGetFactory(package: package, factory: out var factory) && factory.OwnsBuffer(part: part)) { return true; }
        }
        return false;
    }

    internal IRenderGraphPackageFactory FactoryFor(string instance, string pass, string package) => (m_factories.TryGetValue(
        key: package,
        value: out var factory
    )
        ? factory
        : throw new InvalidDataException(message: Unserved(
            instance: instance,
            package: package,
            pass: pass
        )));
    internal IRenderGraphExternalProducer CreateProducer(RenderGraphExternalProducerContext context) => (m_producers[context.Package](arg: context) ?? throw new InvalidOperationException(message: $"The external producer factory for package '{context.Package}' returned null."));
    internal IRenderGraphSourceUpload CreateSource(RenderGraphExternalProducerContext context) => (m_sources[context.Package](arg: context) ?? throw new InvalidOperationException(message: $"The upload factory for package '{context.Package}' returned null."));
    internal static string Unserved(string instance, string pass, string package) =>
        $"Instance '{instance}' pass '{pass}' names package '{package}', which no recorder serves.";
}
