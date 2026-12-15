using System.Buffers.Binary;
using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// Records one part of a residency's environment producer (SdfSkyEnvironmentGraph): the sky's candidate render, its
// reduction, its publication, or the screen reduction. The graph owns barriers.
//
// The sky parts record what the tables' refresh owes this frame (SdfWorldTables.SkyEnvironmentWork): the candidate render
// and its reduction only for a candidate owed, the publication only for a publication owed. A part asked to record with no
// such work (its signature's binding moved, or a new graph's cadence is unknown) dispatches nothing and draws: its output
// is the tables' borrowed buffer, which holds its last write across frames and graphs, so the version it publishes is that
// write. Only a recording that dispatched submits anything to the tables: a candidate's ticket, a publication's sequence.
internal sealed class SdfSkyEnvironmentRecorder : IRenderGraphPackageRecorder, IRenderGraphPackageReadback {
    private static readonly string[] ScreenWorkDetails = ["screen-images"];

    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly SdfSkyEnvironmentPasses.Built m_built;
    private readonly SdfWorldPasses m_views;
    private readonly RenderGraphPackageSets m_sets;
    private readonly SdfScreenBindings m_screens;
    private readonly RenderGraphPackageWorkCounters m_work;
    private readonly Part m_part;
    // Each slot's submitted publication sequence, latched complete only by the node's proof; the publication and the
    // screen reduction alone publish.
    private readonly RenderGraphSlotResults<long> m_publications;
    // The screen reduction's copy back to the tables whose openings light the room through the irradiance volume
    // (SdfWorldTables.ReadScreenMeans); null for the sky parts.
    private readonly RenderGraphSlotReadback<SdfWorldTables.ScreenMeansReading>? m_means;
    // The picture measured by a reduction may still be in flight after the
    // camera has moved. Its own slot keeps its crop until the copy lands.
    private readonly Vector4[][]? m_windows;
    // The publication's copy of the map it published back to the tables, whose irradiance volume lights its probes' open
    // rays by it (SdfWorldTables.ReadSkyEnvironment, SkyReading); null for the other parts.
    private readonly RenderGraphSlotReadback<SdfWorldTables.SkyMapReading>? m_map;
    // The reduction's copy of a candidate's coefficients back to the tables, which decide on it
    // (SdfWorldTables.DecideSkyCandidate); a copy never read drops the candidate, so its render is owed again. Null for the
    // other parts.
    private readonly RenderGraphSlotReadback<SdfWorldTables.SkyCandidateReading>? m_candidate;
    // The ticket the latest recording dispatched for (a candidate's, or the candidate a publication copied), zero when it
    // dispatched nothing; and the latest candidate ticket submitted, which a release drops if its copy never arrived.
    private long m_recordedTicket;
    private long m_submittedTicket;

    public SdfSkyEnvironmentRecorder(RenderGraphPackageRecorderContext context, RenderGraphPackageGroups groups,
        SdfSkyEnvironmentPasses.Built built, SdfWorldPasses views) {
        m_context = context;
        m_built = built;
        m_screens = new SdfScreenBindings(slots: context.InFlightFrames);
        m_views = views;
        m_part = context.Part switch {
            SdfSkyEnvironmentGraph.Candidate => Part.Candidate,
            SdfSkyEnvironmentGraph.Reduce => Part.Reduce,
            SdfSkyEnvironmentGraph.Publish => Part.Publish,
            SdfSkyEnvironmentGraph.Screens => Part.Screens,
            _ => throw new InvalidOperationException(message: $"The environment fragment has no part '{context.Part}'."),
        };
        if (m_part == Part.Screens) {
            m_windows = new Vector4[context.InFlightFrames][];
            m_means = new RenderGraphSlotReadback<SdfWorldTables.ScreenMeansReading>(context: context, sizeBytes: SdfScreenEmission.Bytes, detail: "screen-means",
                complete: static (bytes, reading) => reading.Tables.ReadScreenMeans(bytes: bytes, label: reading.Label, windows: reading.Windows));
        } else if (m_part == Part.Publish) {
            m_map = new RenderGraphSlotReadback<SdfWorldTables.SkyMapReading>(context: context, sizeBytes: SdfWorldTables.SkyReadingBytes, detail: "sky-map",
                complete: static (bytes, reading) => reading.Tables.ReadSkyEnvironment(bytes: bytes, label: reading.Label, sequence: reading.Sequence));
        } else if (m_part == Part.Reduce) {
            m_candidate = new RenderGraphSlotReadback<SdfWorldTables.SkyCandidateReading>(context: context, sizeBytes: SdfWorldTables.SkyCandidateBytes, detail: "sky-candidate",
                complete: static (bytes, reading) => reading.Tables.DecideSkyCandidate(bytes: bytes, ticket: reading.Ticket),
                discard: static reading => reading.Tables.DropSkyCandidate(ticket: reading.Ticket));
        }
        m_sets = new RenderGraphPackageSets(context: context, groups: groups, groupLayoutHandles: built.Tables.Pipeline(kernel: Kernel).GroupLayoutHandles);
        m_work = new RenderGraphPackageWorkCounters(context: context, sets: m_sets);
        m_publications = new RenderGraphSlotResults<long>(slots: context.InFlightFrames, generation: context.Generation, abandon: Withdraw, complete: sequence => {
            if (m_part == Part.Screens) { m_built.Tables.CompleteScreenEmission(sequence: sequence); } else { m_built.Tables.CompleteSkyEnvironment(sequence: sequence); }
        });
        // Last, so a construction that throws leaves no recorder counted (Dispose detaches it).
        if (m_map is not null) { built.Tables.AttachSkyReadback(); }
    }

    private enum Part : byte { Candidate, Reduce, Publish, Screens }

    private SdfKernel Kernel => m_part switch {
        Part.Candidate => SdfKernel.SkyEnvironment,
        Part.Reduce => SdfKernel.SkyEnvironmentReduce,
        Part.Publish => SdfKernel.SkyEnvironmentPublish,
        _ => SdfKernel.ScreenEmission,
    };
    // The work of this frame's refresh this part records.
    private SdfSkyEnvironmentWork PartWork => m_part switch {
        Part.Candidate or Part.Reduce => SdfSkyEnvironmentWork.Candidate,
        Part.Publish => SdfSkyEnvironmentWork.Publish,
        _ => SdfSkyEnvironmentWork.None,
    };

    public ulong ReadbackBytes => ((m_means?.ReadbackBytes ?? 0UL) + (m_map?.ReadbackBytes ?? 0UL) + (m_candidate?.ReadbackBytes ?? 0UL));

    public IReadOnlyList<string> WorkDetails(in FrameContext context) => m_part switch {
        Part.Screens => ScreenWorkDetails,
        Part.Candidate => m_built.Residency.SkyDetails.Labels,
        _ => [],
    };
    // The residency is the state every recording of it shares (IRenderGraphPackageRecorder.RecordingDomain).
    public object? RecordingDomain => m_built.Residency;
    private int m_view;
    public void PrepareRecord(in FrameContext context) {
        m_views.PrepareResidency(residency: m_built.Residency, context: in context);
        m_view = (m_built.Residency.Frame?.ViewIndex(view: m_built.View) ?? 0);
    }
    public bool Skips(in FrameContext context) {
        return (!m_built.Residency.Prepare(context: context) ||
            !ReferenceEquals(objA: m_built.Tables, objB: m_built.Residency.Tables) || ((m_part != Part.Screens) && !m_built.Tables.SkyEnvironmentDemand));
    }
    public ulong? Signature(in FrameContext context, RenderGraphExternalReads? reads) {
        var tables = m_built.Residency.Staged(context: context);

        return ((m_part == Part.Screens) ? tables.ScreenEmissionSignature(m_built.Residency, m_view, reads, context.Latch)
            : tables.SkyEnvironmentSignature(latch: context.Latch, residency: m_built.Residency, view: m_view, reads: reads, publication: (m_part == Part.Publish)));
    }
    // The publication reads the candidate map only when it publishes, which its own signature names, so a candidate
    // rendered and skipped leaves it, and every view reading its buffers, standing.
    public ulong? InputSignature(string input, long generation) => ((m_part == Part.Publish) ? 0UL : unchecked((ulong)generation));
    public RenderGraphPackageOutcome Record(in RenderGraphPackageRecording recording) {
        var tables = m_built.Residency.Staged(context: recording.Context);

        m_recordedTicket = 0;
        if (m_part == Part.Screens) {
            _ = tables.ScreenEmissionSignature(m_built.Residency, m_view, recording.Reads, recording.Latch);
        } else {
            _ = tables.SkyEnvironmentSignature(latch: recording.Latch, residency: m_built.Residency, view: m_view, reads: recording.Reads, publication: (m_part == Part.Publish));
            // A part with no work owed this frame, or whose panorama sources are not yet known, writes nothing: its
            // borrowed buffer holds its last write.
            if (((tables.SkyEnvironmentWork & PartWork) == 0) || !tables.SkyEnvironmentCanRecord) {
                return RenderGraphPackageOutcome.Drew;
            }
        }
        var set = m_sets.PassSet(slot: recording.Slot);

        tables.BindSkyEnvironment(set: set, bindings: m_context.Services.Bindings, role: m_part switch {
            Part.Candidate => SdfWorldTables.SkyEnvironmentRole.Candidate,
            Part.Reduce => SdfWorldTables.SkyEnvironmentRole.Reduce,
            Part.Publish => SdfWorldTables.SkyEnvironmentRole.Publish,
            _ => SdfWorldTables.SkyEnvironmentRole.Screens,
        });
        m_screens.Take(residency: m_built.Residency, view: m_view, tables: tables, recording: in recording,
            shown: m_part switch { Part.Screens => tables.ScreenEmissionScreens, Part.Candidate => tables.SkyEnvironmentScreens, _ => UInt128.Zero });
        var emissionMask = m_screens.Write(slot: recording.Slot, tables: tables, binding: m_sets.BindingOf(member: SdfWorldPackage.ScreenSources), set: set);
        SdfWorldInterfaces.EnvironmentParameters.WriteExtent(block: recording.PassBlock, width: SdfSkyEnvironment.Size, height: SdfSkyEnvironment.Size);
        var maskBlock = recording.PassBlock[((int)SdfWorldInterfaces.EnvironmentParameters.BlockOffsetOf(member: SdfKernelInterfaces.ScreenEmissionMask))..];

        // An emitter face is reduced from its material, with no image to bind: its slot joins the mask the images left.
        if (m_part == Part.Screens) { emissionMask |= tables.EmitterScreens; }
        for (var word = 0; (word < 4); word++) {
            BinaryPrimitives.WriteUInt32LittleEndian(destination: maskBlock[(word * sizeof(uint))..], value: BitWords.Word32(mask: emissionMask, word: word));
        }
        var lanes = ((m_built.Residency.Frame is { } frame) ? SdfFrameBlock.WorldLanesOf(frame: frame) : System.Numerics.Vector4.Zero);
        var lanesBlock = recording.PassBlock[((int)SdfWorldInterfaces.EnvironmentParameters.BlockOffsetOf(member: SdfWorldPackage.WorldLanes))..];

        for (var lane = 0; (lane < 4); lane++) {
            BinaryPrimitives.WriteSingleLittleEndian(destination: lanesBlock[(lane * sizeof(float))..], value: lanes[lane]);
        }
        m_work.Write(passSet: set, recording: recording);
        var pipeline = tables.Pipeline(kernel: Kernel);

        recording.Recorder.BindPipeline(commandBufferHandle: recording.CommandBuffer, bindPoint: GpuBindPoint.Compute, pipelineHandle: pipeline.Handle);
        m_sets.Bind(recorder: recording.Recorder, commandBuffer: recording.CommandBuffer, bindPoint: GpuBindPoint.Compute,
            pipelineLayout: pipeline.LayoutHandle, slot: recording.Slot);
        // The candidate runs an 8 by 8 group a block of texels; a reduction and a publication run one group of a map row
        // an invocation. The screen reduction runs a group a slot up to the highest bound screen, so a bound slot with no
        // acquired image this frame writes zero rather than keeping an old record, which its face light reads
        // (sdfFaceLight).
        var (groupsX, groupsY) = m_part switch {
            Part.Candidate => ((SdfSkyEnvironment.Size / 8u), (SdfSkyEnvironment.Size / 8u)),
            Part.Screens => ((uint)Math.Max(val1: 1, val2: Math.Max(val1: BitWords.Span(mask: emissionMask), val2: (int)tables.BoundScreenCount())), 1u),
            _ => (1u, 1u),
        };

        recording.Recorder.Dispatch(commandBufferHandle: recording.CommandBuffer, groupCountX: groupsX, groupCountY: groupsY, groupCountZ: 1);
        // The views of this residency record after this pass on this thread (RecordingDomain), so they classify the buffer
        // they sample by what this recording writes, before the node commits it.
        if (m_part == Part.Screens) {
            tables.RecordScreenEmission(frame: m_built.Residency.PackageFrame);
            if (tables.ReadsScreenMeans) {
                foreach (var output in recording.Outputs) {
                    if ((output.Buffer is { } buffer) && (buffer.BufferHandle == tables.ScreenEmission.BufferHandle)) {
                        var windows = m_windows![recording.Slot] ??= new Vector4[SdfWorldTables.MaxScreenSurfaces];
                        m_views.ScreenWindowsOf(m_built.Residency, tables, m_view, windows);
                        m_means!.Prepare(slot: recording.Slot, version: output.Version, sourceOffsetBytes: 0UL,
                            state: new SdfWorldTables.ScreenMeansReading(Label: tables.ScreenEmissionOpeningLabel, Tables: tables, Windows: windows));
                        break;
                    }
                }
            }
        } else if (m_part == Part.Reduce) {
            m_recordedTicket = tables.SkyCandidateTicket;
            foreach (var output in recording.Outputs) {
                if ((output.Buffer is { } buffer) && (buffer.BufferHandle == tables.SkyEnvironmentCandidateCoefficients.BufferHandle)) {
                    m_candidate!.Prepare(slot: recording.Slot, version: output.Version, sourceOffsetBytes: 0UL,
                        state: new SdfWorldTables.SkyCandidateReading(Tables: tables, Ticket: m_recordedTicket));
                    break;
                }
            }
        } else if (m_part == Part.Publish) {
            var sequence = tables.RecordSkyEnvironment(frame: m_built.Residency.PackageFrame);

            m_recordedTicket = tables.SkyPublishedTicket;
            // The copy reads the map this publication just wrote, so it is of exactly the submission it publishes.
            foreach (var output in recording.Outputs) {
                if ((output.Buffer is { } buffer) && (buffer.BufferHandle == tables.SkyEnvironmentMap.BufferHandle)) {
                    m_map!.Prepare(slot: recording.Slot, version: output.Version, sourceOffsetBytes: 0UL,
                        state: new SdfWorldTables.SkyMapReading(Label: tables.SkyEnvironmentLabel, Sequence: sequence, Tables: tables));
                    break;
                }
            }
        }
        return RenderGraphPackageOutcome.Drew;
    }
    public bool TryReadback(int slot, int index, out RenderGraphBufferReadback readback) {
        if ((index == 0) && (m_means is not null)) { return m_means.Take(readback: out readback, slot: slot); }
        if ((index == 0) && (m_map is not null)) { return m_map.Take(readback: out readback, slot: slot); }
        if ((index == 0) && (m_candidate is not null)) { return m_candidate.Take(readback: out readback, slot: slot); }
        readback = default;
        return false;
    }
    // Called only after this frame's recording drew (ShaderPipelineRenderNode.SubmitPackageReadbacks).
    public void Submitted(int slot) {
        m_means?.Submitted(slot: slot);
        m_map?.Submitted(slot: slot);
        m_candidate?.Submitted(slot: slot);
        switch (m_part) {
            case Part.Screens:
                m_publications.Record(slot: slot, result: m_built.Tables.SubmitScreenEmission());
                m_publications.Submitted(slot: slot);
                break;
            case Part.Reduce when (m_recordedTicket != 0):
                m_built.Tables.SubmitSkyCandidate(ticket: m_recordedTicket);
                m_submittedTicket = m_recordedTicket;
                break;
            case Part.Publish when (m_recordedTicket != 0):
                m_publications.Record(slot: slot, result: m_built.Tables.SubmitSkyEnvironment(ticket: m_recordedTicket));
                m_publications.Submitted(slot: slot);
                break;
        }
        m_recordedTicket = 0;
    }
    public void Completed(int slot) {
        m_publications.Completed(slot: slot);
        m_means?.Completed(slot: slot);
        m_map?.Completed(slot: slot);
        m_candidate?.Completed(slot: slot);
    }
    public void Abandoned(int slot) {
        m_publications.Abandoned(slot: slot);
        m_means?.Abandoned(slot: slot);
        m_map?.Abandoned(slot: slot);
        m_candidate?.Abandoned(slot: slot);
    }
    private void Withdraw(long sequence) {
        if (m_part == Part.Screens) { m_built.Tables.WithdrawScreenEmission(sequence: sequence); } else { m_built.Tables.WithdrawSkyEnvironment(sequence: sequence); }
    }
    public void Dispose() {
        m_publications.Release(unproven: Withdraw);
        m_means?.Dispose();
        if (m_candidate is not null) {
            m_candidate.Dispose();
            // A release after a device loss reads no copy still in flight: its candidate is owed again.
            m_built.Tables.DropSkyCandidate(ticket: m_submittedTicket);
        }
        if (m_map is not null) {
            m_map.Dispose();
            m_built.Tables.DetachSkyReadback();
        }
        m_built.Dispose();
    }
}
