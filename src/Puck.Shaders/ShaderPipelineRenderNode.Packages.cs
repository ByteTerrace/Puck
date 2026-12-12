using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;

namespace Puck.Shaders;

// A graph's package passes, recorded inside the node's own submission. The planner plans a package pass's barriers and
// layouts from its ports' accesses as it plans a shader pass's, so the node allocates the versions it writes like any
// pass's, records its planned barriers, and hands its recorder the command buffer with the versions bound to its ports
// resolved for the frame slot in their planned layouts, the pass's pass block and the frame's lease list. The recorder
// records no barrier. The package's factory builds its pipelines with the candidate's
// shader passes on the thread pool; its recorder is created from those objects when the graph installs, records its own
// work, binds its own descriptors from the graph's pool, and is disposed with the graph's passes, so a replacement, a
// device loss and disposal each release it with the objects it recorded against. The node ends and submits the command
// buffer.
public sealed partial class ShaderPipelineRenderNode {
    // The host's recorders, or an empty set for a node given none, which refuses every package pass.
    private readonly RenderGraphPackageRecorders m_packages;

    // The images of the instances this instance reads that its graph binds to no version, which the runtime binds before
    // each frame it produces and every package recording of that frame is handed; null when there are none.
    internal RenderGraphExternalReads? Reads { get; set; }

    // The two completed named-output publications survive a graph replacement. Scratch belongs to the installed
    // output shape and is prepared at install, never allocated while a steady frame publishes.
    private BufferOutput[] m_publishedBuffers = [];
    private BufferOutput[] m_previousBuffers = [];
    private BufferOutput[] m_bufferPublicationScratch = [];
    private BufferOutput[] m_bufferPublicationSecondScratch = [];
    private string? m_publishedBufferDefault;

    private void PrepareBufferPublications(int count) {
        m_bufferPublicationScratch = ((m_previousBuffers.Length == count) ? [] : new BufferOutput[count]);
        m_bufferPublicationSecondScratch = ((m_publishedBuffers.Length == count) ? [] : new BufferOutput[count]);
        m_reservedBuffers = new BufferOutput[count];
    }
    private void PublishBuffers(int slot) {
        var outputs = m_pipeline!.Plan.Outputs;
        var next = ((m_previousBuffers.Length == outputs.Count) ? m_previousBuffers : m_bufferPublicationScratch);

        m_bufferPublicationScratch = m_bufferPublicationSecondScratch;
        m_bufferPublicationSecondScratch = [];
        FillBufferOutputs(into: next, predicted: false, revision: m_submissions, slot: slot);
        m_previousBuffers = m_publishedBuffers;
        m_publishedBuffers = next;
        m_publishedBufferDefault = m_pipeline.Plan.DefaultOutput;
    }
    // Writes each named output's publication for a slot into `into`: its buffer and the content identity it carries, or its
    // image as it publishes, under the submission `revision`. The one routine a commit publishes by and a preparation
    // reserves by (ReserveOutputs), which predicts each pass's outcome from its last.
    private void FillBufferOutputs(BufferOutput[] into, int slot, long revision, bool predicted) {
        var outputs = m_pipeline!.Plan.Outputs;

        for (var index = 0; (index < outputs.Count); index++) {
            var name = outputs[index];
            var resource = m_resourceLookup[name];
            var buffer = ((resource.Buffers is { } buffers)
                ? buffers[HistoryIndex(previous: false, resource: resource, slot: slot)] : null);

            var publication = default(ReferenceRevision);

            if (buffer is not null) {
                publication = new ReferenceRevision(Owner: this, Revision: revision);
                foreach (var version in resource.Cadence) {
                    if ((version.Name == name) && version.Valid) {
                        publication = new ReferenceRevision(Owner: version, Revision: version.Generation);
                        break;
                    }
                }
            }
            var image = default(ShaderPipelineExternalImage);
            var ownedImageHandle = ((nint)0);

            if (resource.Spec.Kind == ShaderPipelineResourceKind.Image) {
                var (published, publishedName, instance) = PublicationOf(predicted: predicted, selected: resource, slot: slot);
                var resolved = ResolveImage(index: instance, label: out var imageLabel, name: publishedName, resource: published);
                var layout = (published.Spec.IsExternal ? ResolveExternalLayout(name: publishedName) : m_outputLayout);

                ownedImageHandle = (published.Spec.IsExternal ? 0 : resolved.ImageHandle);
                image = new ShaderPipelineExternalImage(
                    Format: resolved.Format,
                    Height: resolved.Height,
                    ImageHandle: resolved.ImageHandle,
                    ImageViewHandle: resolved.ImageViewHandle,
                    Label: imageLabel,
                    Layout: layout,
                    Publication: resolved.Publication,
                    Width: resolved.Width
                );
                publication = new ReferenceRevision(Owner: this, Revision: revision);
            }
            into[index] = new BufferOutput(Buffer: buffer, Image: image, Name: name, OwnedImageHandle: ownedImageHandle, Publication: publication);
        }
    }
    private void ClearBufferPublications() {
        Array.Clear(array: m_publishedBuffers);
        Array.Clear(array: m_previousBuffers);
        m_publishedBufferDefault = null;
    }

    // Reads the actual last published default output, not an unrendered replacement's allocations.
    internal BufferOutput LatestOutputBuffer() {
        foreach (var output in m_publishedBuffers) {
            if (output.Name == m_publishedBufferDefault) { return output; }
        }
        return default;
    }
    // The runtime alternates its two completed-frame arrays. Copy the held publication into its reusable array so
    // the node's next publication cannot overwrite the runtime's previous frame.
    internal BufferOutput[] LatestOutputBuffers(BufferOutput[]? reuse) {
        if (m_publishedBufferDefault is null) { return []; }
        var result = (((reuse is not null) && (reuse.Length == m_publishedBuffers.Length))
            ? reuse : new BufferOutput[m_publishedBuffers.Length]);

        m_publishedBuffers.CopyTo(array: result, index: 0);
        return result;
    }

    internal readonly record struct BufferOutput(string Name, IGpuBuffer? Buffer, ReferenceRevision Publication, ShaderPipelineExternalImage Image = default, nint OwnedImageHandle = 0);

    // What a package pass's factory builds and creates its recorder for, captured on the frame thread's request and read
    // on the pool.
    private static RenderGraphPackageRecorderContext PackageContextOf(ShaderPipelinePlannedPass planned, BuildRequest request, IReadOnlyDictionary<string, ShaderPipelineResource> specs, (uint Width, uint Height) extent) => new(
        Device: request.Device,
        Dispatch: planned.Package!.Dispatch,
        Height: extent.Height,
        HostsOnDirectX: request.DirectX,
        InFlightFrames: ((int)request.InFlight),
        Inputs: [.. planned.Inputs.Select(selector: input => specs[input.Name])],
        Instance: request.Instance,
        Outputs: [.. planned.Outputs.Select(selector: output => specs[output.Name])],
        Package: planned.Package!.Package,
        Parameters: planned.Parameters,
        Part: planned.Package.Part,
        Pass: planned.Name,
        Pipelines: request.Pipelines,
        Services: request.Gpu,
        Width: extent.Width
    ) { Generation = request.Generation };
    // Creates a built package pass's recorder once the graph's pool exists. The recorder owns the built objects from
    // here, so a factory that throws releases them itself; the ones it never received are released here.
    // Each output's owned image instances a package can draw into, one per instance and empty for an external or buffer
    // output. Storage the install carries binds the replaced graph's instances, which move into this graph only once
    // nothing else can fail, as a document pass's framebuffers do.
    private static IReadOnlyList<IGpuImage>[] PackageOutputImages(RuntimePass pass, IReadOnlyDictionary<string, RuntimeResource> map, IReadOnlyDictionary<int, CarriedStorage> carried) =>
        [.. pass.Outputs.Select(selector: output => {
            var resource = map[output.Name];

            if (
                resource.Spec.IsExternal ||
                (resource.Spec.Kind == ShaderPipelineResourceKind.Buffer)
            ) {
                return ((IReadOnlyList<IGpuImage>)[]);
            }

            return ((carried.TryGetValue(
                key: resource.Storage.Index,
                value: out var carry
            )
                ? carry.Old.Images
                : resource.Images) ?? []);
        })];
    private void InstallPackage(ShaderPipelinePlannedPass planned, RuntimePass runtime, PassObjects objects, nint descriptorPool, IReadOnlyList<IReadOnlyList<IGpuImage>> outputImages, IGpuComputePipeline? copyPipeline) {
        if (planned.Package is null) {
            return;
        }

        runtime.PackageInputs = new RenderGraphPackageResource[PortTurns][];
        runtime.PackageOutputs = new RenderGraphPackageResource[PortTurns][];
        for (var turn = 0; (turn < PortTurns); turn++) {
            runtime.PackageInputs[turn] = new RenderGraphPackageResource[runtime.Inputs.Length];
            runtime.PackageOutputs[turn] = new RenderGraphPackageResource[runtime.Outputs.Length];
        }
        runtime.PackageInputLayouts = LayoutsOf(
            accesses: runtime.Accesses,
            ports: runtime.Inputs
        );
        runtime.PackageOutputLayouts = LayoutsOf(
            accesses: runtime.Accesses,
            ports: runtime.Outputs
        );
        runtime.PackageAliasRefusal = m_pipeline!.Plan.Derived.AliasRefusal(planned: planned);
        runtime.PackageKeptHistory = [.. runtime.Outputs.Select(selector: output => KeepsHistory(plan: m_pipeline!.Plan, planned: planned, name: output.Name))];
        runtime.PackageArguments = ((planned.Package.Dispatch is { Kind: ShaderPipelineDispatchKind.Indirect, Arguments: { } arguments })
            ? arguments
            : null);

        CreatePackageRegions(
            copyPipeline: copyPipeline,
            declared: (objects.Regions ?? []),
            runtime: runtime
        );

        var built = objects.PackageBuilt;

        // The recorder owns the build from here, whether or not it is created.
        objects.PackageBuilt = null;
        runtime.PackageFactory = objects.PackageFactory;
        runtime.Package = objects.PackageFactory!.Create(
            built: built,
            context: objects.PackageContext!,
            groups: new RenderGraphPackageGroups(
                DescriptorPool: descriptorPool,
                FrameBlocks: [.. Enumerable.Range(
                    count: ((int)m_inFlight),
                    start: 0
                ).Select(selector: slot => m_frameRegion!.Buffer(slot: slot))],
                OutputImages: outputImages,
                PassBlocks: [.. Enumerable.Range(
                    count: ((int)m_inFlight),
                    start: 0
                ).Select(selector: slot => runtime.PassRegion!.Buffer(slot: slot))],
                Regions: (runtime.Regions ?? [])
            )
        );
    }

    // Why a pass that draws nothing cannot leave its outputs standing for its inputs, or null when it can: output i
    // stands for input i (a buffer output that forwards its predecessor's storage, and a history the pass alone writes,
    // stand for nothing and are skipped), so each output must be an owned image a surface carries, bound beside an input image of its format, that
    // no pass of the graph touches except later package passes reading this frame's instance, since a package pass
    // resolves each input through what it stands for (RecordPackage): publishing the input in its place changes nothing
    // any pass reads, and a chain of passes that draw nothing resolves to the first input it stands for. Every read of
    // an image is shader-readable and made visible to every shader stage, so a later reader finds the input as the pass
    // left it. The input must be this frame's: a previous frame's instance rests in the layout its own role left it in,
    // which this frame's plan does not state, so presenting it would start from a layout it is not in. And no later pass
    // may write the input's storage, as a version forwarding it does, or the published input, and every later read of
    // the output, would hold that pass's contents. A published output never stands for a retained or transient input
    // either: that storage is one image every frame slot shares, which the next frame's writer overwrites while a
    // consumer may still read the publication. The instance-chain check uses the same rule before any graph installs.
    internal static string? AliasRefusalOf(ShaderPipelinePlan plan, ShaderPipelinePlannedPass planned) {
        var pass = planned.Package!;

        for (var index = 0; (index < pass.Outputs.Count); index++) {
            // A buffer the pass forwards from its predecessor holds the predecessor's contents whether or not the pass
            // writes it, so it stands for nothing.
            if (ForwardsBuffer(plan: plan, name: pass.Outputs[index].Name) || KeepsHistory(plan: plan, planned: planned, name: pass.Outputs[index].Name)) {
                continue;
            }

            var output = plan.Storages[plan.FindResource(name: pass.Outputs[index].Name)!.Storage];
            var why = ((index >= pass.Inputs.Count)
                ? "has no input at its position"
                : (pass.Inputs[index].PreviousFrame
                ? $"would stand for the previous frame of '{pass.Inputs[index].Name}', which rests in the layout that frame's role left it in"
                : (((output.Declaration.Kind != ShaderPipelineResourceKind.Image) ||
                   (plan.Storages[plan.FindResource(name: pass.Inputs[index].Name)!.Storage].Declaration.Kind != ShaderPipelineResourceKind.Image) ||
                   !string.Equals(
                       a: output.Declaration.Format,
                       b: plan.Storages[plan.FindResource(name: pass.Inputs[index].Name)!.Storage].Declaration.Format,
                       comparisonType: StringComparison.OrdinalIgnoreCase
                   ) ||
                   !Surface.IsImageFormat(format: ParseFormat(format: output.Declaration.Format)))
                    ? "is not an image a surface carries bound beside an input image of its format"
                    : ((output.History || plan.Passes.Any(predicate: other => (
                        (other.Index != planned.Index) &&
                        other.Accesses.Any(predicate: access => (
                            (access.Storage == output.Index) &&
                            !ResolvesThroughStandIn(
                                access: access,
                                reader: other,
                                standIn: planned
                            )
                        ))
                    )))
                        ? "is read by another pass or as history"
                        : ((Publishes(plan: plan, storage: output) && (plan.Storages[plan.FindResource(name: pass.Inputs[index].Name)!.Storage].Declaration is { Retained: true } or { Transient: true }))
                            ? $"is published and would stand for '{pass.Inputs[index].Name}', one image every frame slot shares, which the next frame overwrites while a consumer may still read the publication"
                            : ((LaterWriterOf(plan: plan, planned: planned, storage: plan.FindResource(name: pass.Inputs[index].Name)!.Storage) is { } writer)
                                ? $"would stand for '{pass.Inputs[index].Name}', which pass '{writer}' overwrites later in the frame"
                                : null))))));

            if (why is not null) {
                return $"Package pass '{planned.Name}' drew nothing, but its output '{pass.Outputs[index].Name}' {why}, so it cannot stand for its input.";
            }
        }

        return null;
    }

    // Whether a version is a buffer whose writer preserves every field its predecessor owns (a forwarding version,
    // ShaderPipelineResource.PreservesPredecessor): it shares its predecessor's storage, so a pass that writes nothing
    // leaves it holding the predecessor's contents.
    private static bool ForwardsBuffer(ShaderPipelinePlan plan, string name) => (
        plan.FindResource(name: name) is { Declaration: { Kind: ShaderPipelineResourceKind.Buffer, PreservesPredecessor: true } }
    );
    // Whether a version is a history buffer no pass but the planned one writes: a recording of that pass that draws
    // nothing leaves the history as its last write left it, as a pass that stands does (SkipAccess), so the output stands
    // for nothing and the next frame reads that write.
    private static bool KeepsHistory(ShaderPipelinePlan plan, ShaderPipelinePlannedPass planned, string name) {
        if ((plan.FindResource(name: name) is not { } resource) || !plan.Storages[resource.Storage].History ||
            (plan.Storages[resource.Storage].Declaration.Kind != ShaderPipelineResourceKind.Buffer)) {
            return false;
        }

        return !plan.Passes.Any(predicate: other => ((other.Index != planned.Index) && other.Accesses.Any(predicate: access => (
            (access.Storage == resource.Storage) && access.Use.Writes && !access.PreviousFrame))));
    }
    // Whether an access to a stand-in's output reads whatever the output stands for: a later package pass reading this
    // frame's instance, which it resolves through the stand-in when it records.
    private static bool ResolvesThroughStandIn(ShaderPipelineAccess access, ShaderPipelinePlannedPass reader, ShaderPipelinePlannedPass standIn) => (
        (reader.Kind == ShaderPipelinePassKind.Package) &&
        (reader.Index > standIn.Index) &&
        !access.PreviousFrame &&
        !access.Use.Writes
    );
    // Names the pass that writes this frame's instance of a storage at a later position in execution order than the
    // planned pass, or returns null.
    private static string? LaterWriterOf(ShaderPipelinePlan plan, ShaderPipelinePlannedPass planned, int storage) => plan.Passes.FirstOrDefault(predicate: other => (
        (other.Index > planned.Index) &&
        other.Accesses.Any(predicate: access => (
            !access.PreviousFrame &&
            (access.Storage == storage) &&
            access.Use.Writes
        ))
    ))?.Name;
    // The position of the first input an output of the pass would stand for that is, or itself stands for, a host's
    // image bound in another layout than the node publishes in, or -1 when there is none. The node publishes every image
    // in its output layout, which is the layout its consumer's descriptor is written with, and hands a host's image back
    // in the host's own layout, so an output cannot stand for such an input: the recording must draw.
    private int HostInputInAnotherLayout(RuntimePass pass, int slot) {
        var count = Math.Min(
            val1: pass.Inputs.Length,
            val2: pass.Outputs.Length
        );

        for (var index = 0; (index < count); index++) {
            var (resource, name, _) = StandingOf(
                input: pass.Inputs[index],
                slot: slot
            );

            if (
                resource.Spec.IsExternal &&
                TryResolveExternalImage(
                    label: out _,
                    name: name,
                    resolved: out var image
                ) &&
                (image.Layout != m_outputLayout)
            ) {
                return index;
            }
        }

        return -1;
    }
    // The position of the first input an output of the pass would stand for that is bound to one of the node's own images
    // (its own previous output, through a host's read of itself or a loop of instances), or -1 when there is none. The
    // node renders into its own images again a few frames later, so publishing one in its output's place would publish
    // pixels it is about to overwrite: the recording must draw.
    private int OwnImageInput(RuntimePass pass, int slot) {
        var count = Math.Min(
            val1: pass.Inputs.Length,
            val2: pass.Outputs.Length
        );

        for (var index = 0; (index < count); index++) {
            var (resource, name, _) = StandingOf(
                input: pass.Inputs[index],
                slot: slot
            );

            if (
                resource.Spec.IsExternal &&
                TryResolveExternalImage(
                    label: out _,
                    name: name,
                    resolved: out var image
                ) &&
                OwnsImage(imageHandle: image.ImageHandle)
            ) {
                return index;
            }
        }

        return -1;
    }
    // Whether an image is one the node created: an image of its installed graph, or one held from a replaced graph.
    private bool OwnsImage(nint imageHandle) {
        foreach (var resource in m_resources) {
            if (resource?.Images is not { } images) {
                continue;
            }

            foreach (var image in images) {
                if (image?.ImageHandle == imageHandle) {
                    return true;
                }
            }
        }
        foreach (var held in m_held) {
            if ((held.Kind != ShaderPipelineResourceKind.Buffer) && !held.Leased && (held.Handle == imageHandle)) {
                return true;
            }
        }

        return false;
    }
    // What a package pass's input reads this frame: the version bound to it, or, when that version is the output of an
    // earlier pass that drew nothing, the input that output stands for, which is never itself a stand-in, since each
    // stand-in resolved through the one before it.
    private (RuntimeResource Resource, string Name, int Instance) StandingOf(ResourceReference input, int slot) {
        var resource = m_resourceLookup[input.Name];

        return ((!input.PreviousFrame && (resource.Alias.Target is { } target))
            ? (target, resource.Alias.Name!, resource.Alias.Instance)
            : (resource, input.Name, InstanceIndex(
                previous: input.PreviousFrame,
                resource: resource,
                slot: slot
            )));
    }
    // Records what a package's recording did with its outputs: each output of a recording that drew nothing stands for
    // the input at its position until the pass records again, and a recording that drew clears that.
    private void ApplyOutcome(RuntimePass pass, int slot, RenderGraphPackageOutcome outcome) {
        if (outcome == RenderGraphPackageOutcome.DrewNothing) {
            if (pass.PackageAliasRefusal is { } refusal) {
                throw new InvalidOperationException(message: refusal);
            }
            if (OwnImageInput(pass: pass, slot: slot) is var own and >= 0) {
                var name = StandingOf(input: pass.Inputs[own], slot: slot).Name;

                throw new InvalidOperationException(message: $"Package pass '{pass.Name}' drew nothing, but its input '{name}' is bound to an image the instance itself owns, which a later frame of it overwrites, so its output cannot stand for it.");
            }
            if (HostInputInAnotherLayout(pass: pass, slot: slot) is var host and >= 0) {
                var name = StandingOf(input: pass.Inputs[host], slot: slot).Name;

                throw new InvalidOperationException(message: $"Package pass '{pass.Name}' drew nothing, but its input '{name}' is a host's image in {ResolveExternalLayout(name: name)} layout and the instance publishes in {m_outputLayout}, so its output cannot stand for it.");
            }
        }

        for (var index = 0; (index < pass.Outputs.Length); index++) {
            var output = m_resourceLookup[pass.Outputs[index].Name];

            if (outcome != RenderGraphPackageOutcome.DrewNothing) {
                output.Alias = default;

                continue;
            }
            if (ForwardsBuffer(plan: m_pipeline!.Plan, name: pass.Outputs[index].Name)) {
                output.Alias = default;

                continue;
            }
            // A history the pass alone writes keeps the instance its last write left: the reservation PrepareHistoryWrites
            // made for this recording is withdrawn, so the next frame reads that write as its previous frame.
            if (pass.PackageKeptHistory[index]) {
                output.Alias = default;
                output.HistoryWriting = false;

                continue;
            }

            var (target, name, instance) = StandingOf(
                input: pass.Inputs[index],
                slot: slot
            );

            output.Alias = new PackageAlias(
                Instance: instance,
                Name: name,
                Pass: pass,
                Position: index,
                Target: target
            );
        }
    }
    // The image an output publishes in its place: its own, or the input it stands for this frame. A prediction, made
    // while the frame is prepared and before any pass records (ReserveOutputs), takes each pass's last outcome as this
    // frame's and resolves the input an output stands for again at this frame's slot, since the alias names the instance
    // the pass read in the frame that drew nothing.
    private (RuntimeResource Resource, string Name, int Instance) PublicationOf(RuntimeResource selected, int slot, bool predicted = false) {
        if (selected.Alias.Target is { } target) {
            return ((predicted && (selected.Alias.Pass is { } pass))
                ? PredictedStandingOf(input: pass.Inputs[selected.Alias.Position], slot: slot)
                : (target, selected.Alias.Name!, selected.Alias.Instance));
        }
        return (selected, selected.Spec.Name, HistoryIndex(previous: false, resource: selected, slot: slot));
    }
    // What an input reads at a slot if every pass repeats its last outcome: StandingOf, with each hop of a chain of passes
    // that drew nothing resolved again at the slot.
    private (RuntimeResource Resource, string Name, int Instance) PredictedStandingOf(ResourceReference input, int slot) {
        var resource = m_resourceLookup[input.Name];

        for (var depth = 0; (!input.PreviousFrame && (resource.Alias is { Target: not null, Pass: { } pass } alias) && (depth <= m_passes.Length)); depth++) {
            input = pass.Inputs[alias.Position];
            resource = m_resourceLookup[input.Name];
        }
        return (resource, input.Name, InstanceIndex(previous: input.PreviousFrame, resource: resource, slot: slot));
    }

    // An output a package that drew nothing leaves standing for one of its inputs: the input's storage, name and the
    // instance the pass read, and the pass and input position it stands for, which a prediction resolves again.
    private readonly record struct PackageAlias(RuntimeResource? Target, string? Name, int Instance, RuntimePass? Pass = null, int Position = 0);

    // Records a package pass whole into one command list: its decision and its commands in a row.
    private void RecordPackage(RuntimePass pass, int slot, in FrameContext context, nint command) {
        var handle = command;
        var recorder = m_gpu.Recorder;
        var region = pass.PassRegion!;
        var sink = new CommandSink(command: handle, node: this, recorder: recorder);
        Span<byte> passBlock = stackalloc byte[checked((int)region.ByteCount)];

        ResolvePackagePorts(pass: pass, slot: slot);
        FillPassBlock(
            block: passBlock,
            pass: pass
        );
        InitializeResources(
            command: handle,
            recorder: recorder
        );

        var mayStandIn = MayStandIn(pass: pass, slot: slot);

        // A pass that will draw nothing records its reads' barriers, which leave each input shader-readable for the output
        // standing for it, and none for the outputs it would have written.
        if (mayStandIn && (pass.Package is not IRenderGraphPackageReadback) && pass.Package!.DrawsNothing(passBlock: passBlock)) {
            RecordAccesses(command: handle, pass: pass, readsOnly: true, recorder: recorder, slot: slot);
            _ = region.Write(bytes: passBlock, offset: 0);
            region.Flush(slot: slot);
            ApplyOutcome(outcome: RenderGraphPackageOutcome.DrewNothing, pass: pass, slot: slot);
            return;
        }
        RecordAccesses(
            command: handle,
            pass: pass,
            recorder: recorder,
            slot: slot
        );
        var outcome = pass.Package!.Record(recording: new RenderGraphPackageRecording(
            Arguments: PackageArgumentsOf(pass: pass, slot: slot),
            CommandBuffer: handle,
            Context: context,
            FrameWidth: m_width,
            FrameHeight: m_height,
            RenderWidth: m_renderWidth,
            RenderHeight: m_renderHeight,
            Height: pass.Height,
            Inputs: pass.PackageInputs![m_portTurn],
            Leases: m_frameLeases,
            MayStandIn: mayStandIn,
            Outputs: pass.PackageOutputs![m_portTurn],
            PassBlock: passBlock,
            Reads: Reads,
            Recorder: recorder,
            Slot: slot,
            UnreadFrames: UnreadFrames,
            Width: pass.Width,
            WorkDetailRow: pass.WorkDetailRow,
            WorkCounters: WorkCountersOf(pass: pass, slot: slot)
        ));

        RecordPackageReadback(pass: pass, sink: ref sink, slot: slot);

        // The recorder wrote its declared values beside the extent and config; the slot takes whichever words changed.
        _ = region.Write(
            bytes: passBlock,
            offset: 0
        );
        region.Flush(slot: slot);

        ApplyOutcome(
            outcome: outcome,
            pass: pass,
            slot: slot
        );
        pass.Drew = (outcome == RenderGraphPackageOutcome.Drew);
    }
    // Resolves the versions a package pass's ports bind this frame into the frame's turn of its port arrays, which its
    // recording reads. A port whose resolution stands (PortStands) is left as it is, so a frame resolves only the ports
    // whose storage moved since the turn last recorded: a host's image or buffer, a history whose writer missed a frame,
    // an input that began or stopped standing for another, a borrowed buffer its owner replaced.
    private void ResolvePackagePorts(RuntimePass pass, int slot) {
        var inputs = pass.PackageInputs![m_portTurn];
        var outputs = pass.PackageOutputs![m_portTurn];
        var resolved = 0;

        // An input standing for another is handed over as the one it stands for, which the planned read of that one
        // left in the shader-readable layout every image read leaves.
        for (var index = 0; (index < inputs.Length); index++) {
            var (resource, name, instance) = StandingOf(
                input: pass.Inputs[index],
                slot: slot
            );

            if (PortStands(instance: instance, name: name, port: in inputs[index], resource: resource)) { continue; }
            inputs[index] = Resolve(
                index: instance,
                layout: pass.PackageInputLayouts![index],
                name: name,
                resource: resource
            );
            resolved++;
        }
        for (var index = 0; (index < outputs.Length); index++) {
            var name = pass.Outputs[index].Name;
            var resource = m_resourceLookup[name];
            var instance = HistoryIndex(resource: resource, slot: slot, previous: false);

            if (PortStands(instance: instance, name: name, port: in outputs[index], resource: resource)) { continue; }
            outputs[index] = Resolve(
                index: instance,
                layout: pass.PackageOutputLayouts![index],
                name: name,
                resource: resource
            );
            resolved++;
        }
        m_portsResolved += resolved;
        m_portsStood += ((inputs.Length + outputs.Length) - resolved);
    }
    // The ports the node's recordings resolved, and those they left standing, since the node was made; read on the frame
    // thread between frames (AppendRecordTimes), written by the one thread that walks the node's passes.
    private long m_portsResolved;
    private long m_portsStood;
    // How many frames bring every storage a port can name back to the instance it named: a slot's own instance returns
    // every m_inFlight frames and a history's every two or every m_inFlight (InstancesOf), so both return together every
    // least common multiple of the two. A pass keeps one array of resolved ports a turn. The count only decides how
    // often a port stands; whether one stands is judged against its storage every frame (PortStands).
    private int PortTurns => checked((int)(((m_inFlight % 2u) == 0u) ? m_inFlight : (m_inFlight * 2u)));
    // The turn the frame being recorded resolves its ports in, fixed before its first pass so a lane's emission reads the
    // ports its pass's decision resolved.
    private int m_portTurn;

    // Whether a port already holds what resolving it now would write. A resolved port is a cache of its storage, never the
    // truth: for storage the instance owns or borrows it is a function of the storage object alone (its handles, extent
    // and format, fixed for the object's life), the port's own layout, which its access fixes when the graph installs, and
    // the version's name, so the port stands while it names the same object under the same name. A replaced borrowed
    // buffer and a graph's install bring another object, and so a miss. An image or buffer a host binds is read at the
    // frame's latch, whose answer no object identity proves, so it never stands and is resolved every frame. This is the
    // one place the cache is judged, and Resolve the one place it is filled.
    private static bool PortStands(in RenderGraphPackageResource port, RuntimeResource resource, string name, int instance) {
        if (resource.Spec.IsExternal || !string.Equals(a: port.Version, b: name, comparisonType: StringComparison.Ordinal)) {
            return false;
        }

        var at = InstanceAt(index: instance, resource: resource);

        return ((resource.Spec.Kind == ShaderPipelineResourceKind.Buffer)
            ? ((port.Buffer is { } buffer) && (resource.Buffers is { } buffers) && ReferenceEquals(objA: buffer, objB: buffers[at]))
            : ((port.Owned is { } image) && (resource.Images is { } images) && ReferenceEquals(objA: image, objB: images[at])));
    }
    // Whether a package pass's recording may draw nothing and leave each output standing for its input.
    private bool MayStandIn(RuntimePass pass, int slot) =>
        ((pass.PackageAliasRefusal is null) && (HostInputInAnotherLayout(pass: pass, slot: slot) < 0) && (OwnImageInput(pass: pass, slot: slot) < 0));
    // The buffer an indirectly dispatched package pass reads its group counts from, or null. The arguments resolve as
    // their access's barrier did (InstanceIndex), so a history buffer's dispatch reads the instance its writer last wrote,
    // not the submission slot's.
    private IGpuBuffer? PackageArgumentsOf(RuntimePass pass, int slot) => ((pass.PackageArguments is { } arguments)
        ? ResolveBuffer(
            index: InstanceIndex(
                previous: false,
                resource: m_resourceLookup[arguments],
                slot: slot
            ),
            name: arguments,
            resource: m_resourceLookup[arguments]
        )
        : null);
    // Where a counting package pass's kernels count their work this frame: its row, or the disabled row on a frame no
    // reading demands the counts; null for a pass that does not count.
    private GpuKernelCounterRow? WorkCountersOf(RuntimePass pass, int slot) => (pass.CountsKernelWork
        ? (m_kernelCounting
            ? m_passes[0].KernelCounters!.RowOf(
                row: pass.Index,
                slot: slot
            )
            : m_passes[0].KernelCounters!.DisabledOf(slot: slot))
        : null);
    // The layout each port's image is in when the recorder records: the one its planned access's barrier left it in.
    private static GpuImageLayout[] LayoutsOf(ShaderPipelineAccess[] accesses, ResourceReference[] ports) {
        var layouts = new GpuImageLayout[ports.Length];

        for (var index = 0; (index < ports.Length); index++) {
            var port = ports[index];

            foreach (var access in accesses) {
                if (
                    string.Equals(
                        a: access.Version,
                        b: port.Name,
                        comparisonType: StringComparison.Ordinal
                    ) &&
                    (access.PreviousFrame == port.PreviousFrame)
                ) {
                    layouts[index] = access.Use.Layout;
                }
            }
        }

        return layouts;
    }
    private RenderGraphPackageResource Resolve(RuntimeResource resource, string name, int index, GpuImageLayout layout) {
        if (resource.Spec.Kind == ShaderPipelineResourceKind.Buffer) {
            return new RenderGraphPackageResource(
                Buffer: ResolveBuffer(
                    index: index,
                    name: name,
                    resource: resource
                ),
                Image: default,
                Kind: ShaderPipelineResourceKind.Buffer,
                Owned: null,
                Version: name
            );
        }

        var resolved = ResolveImage(
            index: index,
            label: out var label,
            name: name,
            resource: resource
        );

        return new RenderGraphPackageResource(
            Buffer: null,
            Image: new ShaderPipelineExternalImage(
                Format: resolved.Format,
                Height: resolved.Height,
                ImageHandle: resolved.ImageHandle,
                ImageViewHandle: resolved.ImageViewHandle,
                Label: label,
                Layout: layout,
                Publication: resolved.Publication,
                Width: resolved.Width
            ),
            Kind: resource.Spec.Kind,
            Owned: (resource.Spec.IsExternal
                ? null
                : resource.Images?[InstanceAt(
                    index: index,
                    resource: resource
                )]),
            Version: name
        );
    }
    // A graph whose package pass nothing records is refused when it is swapped in, naming the pass and its package.
    private void ValidatePackages(ShaderPipelinePlan plan) {
        if (m_packages.TryFindUnserved(
            pass: out var unserved,
            plan: plan
        )) {
            throw new InvalidDataException(message: RenderGraphPackageRecorders.Unserved(
                instance: m_name,
                package: unserved.Package!.Package,
                pass: unserved.Name
            ));
        }
    }
}
