using Puck.Abstractions.Waiting;
using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions.Machines;

namespace Puck.World.Server;

public sealed partial class WorldMachineHost {
    private Dictionary<string, MachineInstance> m_instances = new(comparer: StringComparer.Ordinal);

    private ulong m_instanceRevision;

    private ulong m_nextInstanceGeneration = 1;

    /// <inheritdoc/>
    public IEnumerable<string> InstanceNames => m_instances.Keys;
    /// <inheritdoc/>
    public ulong InstanceRevision => m_instanceRevision;

    /// <inheritdoc/>
    public event Action? MachinesChanged;

    internal void NotifyMachinesChanged() {
        m_presentedOutputs = null;
        m_presentedFaults = null;
        MachinesChanged?.Invoke();
    }

    /// <inheritdoc/>
    public WorldMachineInstanceState? InstanceState(string name) {
        if (!m_instances.TryGetValue(
            key: name,
            value: out var instance
        )) {
            return null;
        }
        var lease = instance.Lease;
        var queued = (lease.Runtime as IQueuedMachineRuntime);

        return new(
            name,
            lease.Generation,
            instance.Declaration.Engine,
            Runs(instance: instance),
            lease.Runtime.Status,
            (queued?.CompletedSteps ?? CompletedSteps(lease: lease)),
            (queued?.PendingSteps ?? 0),
            lease.Fault,
            MountedContent(lease: lease),
            !m_unattended.Contains(item: name)
        );
    }
    /// <inheritdoc/>
    public WorldMachinePace? Pace(string name) {
        if (!m_instances.TryGetValue(
            key: name,
            value: out var instance
        )) {
            return null;
        }
        var runtime = instance.Lease.Runtime;
        var queued = (runtime as IQueuedMachineRuntime);

        var progress = (runtime as IMachineFrameProgress);

        return new(
            NativeFrames: (progress?.NativeFrameIndex ?? -1L),
            StagedFrames: (progress?.StagedFrames ?? 0L),
            ShownFrames: (progress?.ShownFrames ?? 0L),
            BackpressureEvents: (queued?.BackpressureEvents ?? 0L),
            StepBusyTime: (queued?.StepBusyTime ?? TimeSpan.Zero),
            TimedInputChanges: (queued?.TimedInputChanges ?? 0L)
        );
    }

    // The content path a lease mounted: the prepared asset of its configuration's content field, which a boot whose
    // authored content file is absent leaves out.
    private static string? MountedContent(MachineLease lease) {
        foreach (var asset in lease.Assets.Values) {
            if (asset.Role == MachineFieldRole.ContentPath) {
                return asset.Path;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public IAudioMachine? AudioOutput(string instance, string output) =>
        ((m_instances.TryGetValue(
            key: instance,
            value: out var entry
        ) && (entry.Lease.Runtime is IMachineAudioOutputs outputs) &&
        outputs.AudioOutputs.TryGetValue(
            key: output,
            value: out var selected
        ))
            ? selected
            : null
        );
    /// <inheritdoc/>
    /// <remarks>A machine running the folder default it booted reports its authored declaration, so a capture of the
    /// session never writes the default's name into a document.</remarks>
    public IReadOnlyList<WorldMachine> CaptureInstances() => [.. m_instances.Values.Select(selector: static instance => Documented(
        declaration: instance.Declaration,
        folderBoot: instance.FolderBoot
    ))];

    // The form of a machine's declaration the world document holds: one running the folder default the machine booted
    // carries its authored content there, so the default's name never enters the document, a capture or a replay.
    private static WorldMachine Documented(WorldMachine declaration, FolderDefaultBoot? folderBoot) => (
        ((folderBoot is { } boot) && JsonElement.DeepEquals(element1: declaration.Configuration, element2: boot.Configuration))
            ? (declaration with { Configuration = boot.Authored })
            : declaration
    );

    /// <summary>Resolves a prepared content symbol for a named machine without coupling the lookup to a display.</summary>
    public bool TryResolveSymbol(string instance, string symbol, out int address) {
        if (m_instances.TryGetValue(
            key: instance,
            value: out var entry
        )) {
            foreach (var asset in entry.Lease.Assets.Values) {
                if (
                    (asset.PreparedContent?.Symbols.TryGetValue(
                    key: symbol,
                    value: out var exported
                ) == true) &&
                    (exported.Space == "bus") &&
                    (exported.Address <= int.MaxValue)
                ) {
                    address = ((int)exported.Address);
                    return true;
                }
            }
        }
        address = 0;
        return false;
    }
    /// <inheritdoc/>
    public bool TryPrepareOperation(string instance, ulong expectedGeneration, MachineOperationRequest request,
        out IWorldMachineOperationPreparedPlan? plan, out MachineOperationResult refusal) {
        plan = null;

        if (!m_instances.TryGetValue(
            key: instance,
            value: out var live
        )) {
            refusal = new(
                MachineOperationStatus.Refused,
                reason: $"Machine '{instance}' is not declared."
            );
            return false;
        }
        if (live.Lease.Generation != expectedGeneration) {
            refusal = new(
                MachineOperationStatus.Refused,
                reason: $"Machine '{instance}' generation {expectedGeneration} was replaced."
            );
            return false;
        }
        if (
            !Catalog.Engines.TryGetValue(
            key: live.Declaration.Engine,
            value: out var engine
        ) ||
            (engine is not IMachineOperationProvider provider)
        ) {
            refusal = new(
                MachineOperationStatus.Unsupported,
                reason: $"Machine '{instance}' provider does not support operations ({nameof(WorldMachineOperationRefusal.ProviderWithoutOperations)})."
            );
            return false;
        }
        if (TryGetLiveLinkForInstance(
            instance: instance,
            linkName: out var linkName
        )) {
            refusal = new(
                MachineOperationStatus.Refused,
                reason: $"Machine '{instance}' participates in live link '{linkName}'; unlink first."
            );
            return false;
        }

        try {
            var current = live.Declaration;
            // A machine that booted with its authored content absent runs without it, so an operation built from its
            // configuration (a reset) recreates the machine it runs rather than reading the absent file.
            var requestForProvider = new MachineCreationRequest(
                Configuration: WithoutFields(
                    configuration: current.Configuration,
                    fieldPaths: ((live.Lease as MachineLease.Running)?.AbsentContent ?? [])
                ),
                Assets: live.Lease.Assets,
                AudioSampleRate: AudioSampleRate
            );
            var prepared = provider.PrepareOperation(
                current: requestForProvider,
                request: request
            );

            if (AdmitContent(
                current: current,
                engine: engine,
                prepared: ref prepared
            ) is { } unlisted) {
                refusal = unlisted;
                return false;
            }

            switch (prepared) {
                case MachineOperationPreparation.Refusal refused:
                    refusal = refused.Result;
                    return false;
                case MachineOperationPreparation.Replacement replacement: {
                        var requestForReplacement = PrepareCreation(
                            absentContent: out _,
                            engine: engine,
                            configuration: replacement.Configuration,
                            documentDirectory: m_documentDirectory
                        );
                        var runtime = engine.CreateMachine(request: requestForReplacement);

                        try {
                            ValidateRuntimeOutputs(
                                descriptor: engine.Descriptor,
                                runtime: runtime
                            );
                            ValidateInputRoute(
                                current.Name,
                                engine.Descriptor
                            );
                            if (runtime.Status == MachineRuntimeStatus.Faulted) {
                                refusal = new(
                                    MachineOperationStatus.Faulted,
                                    reason: "The provider returned a faulted runtime."
                                );
                                return false;
                            }

                            var lease = new MachineLease.Running(
                                runtime,
                                m_nextInstanceGeneration,
                                requestForReplacement.Assets
                            );
                            var candidate = current with { Configuration = requestForReplacement.Configuration };
                            var bindings = ResolveBindings(
                                declaration: candidate,
                                lease: lease
                            );

                            plan = new PreparedMachineOperation(
                                owner: this,
                                revision: m_instanceRevision,
                                current: current,
                                candidate: candidate,
                                generation: expectedGeneration,
                                oldLease: live.Lease,
                                replacementLease: lease,
                                replacementBindings: bindings,
                                operation: null,
                                folderBoot: live.FolderBoot
                            );
                            refusal = default;
                            return true;
                        } finally {
                            if (plan is null) {
                                runtime.Dispose();
                            }
                        }
                    }
                case MachineOperationPreparation.Runtime when (live.Lease is MachineLease.Refused refusedLease):
                    refusal = new(
                        MachineOperationStatus.Refused,
                        reason: $"{refusedLease.Reason}; only an operation that replaces the machine applies to it."
                    );
                    return false;
                case MachineOperationPreparation.Runtime runtime:
                    if (runtime.Configuration is { } configuration) {
                        MachineConfigurationValidation.Validate(
                            descriptor: engine.Descriptor.Configuration,
                            value: configuration
                        );
                    }
                    plan = new PreparedMachineOperation(
                        owner: this,
                        revision: m_instanceRevision,
                        current: current,
                        candidate: current with { Configuration = (runtime.Configuration ?? current.Configuration).Clone() },
                        generation: expectedGeneration,
                        oldLease: live.Lease,
                        replacementLease: null,
                        replacementBindings: live.Bindings,
                        operation: runtime.Operation,
                        folderBoot: live.FolderBoot
                    );
                    refusal = default;
                    return true;
                default:
                    refusal = new(
                        MachineOperationStatus.Faulted,
                        reason: "The provider returned an unknown operation preparation."
                    );
                    return false;
            }
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or MachineContentException)) {
            refusal = new(
                MachineOperationStatus.Faulted,
                reason: $"Machine '{instance}' operation preparation failed: {exception.Message}"
            );
            return false;
        }
    }
    /// <inheritdoc/>
    public MachineOperationResult TryCommitOperation(IWorldMachineOperationPreparedPlan plan) {
        ArgumentNullException.ThrowIfNull(plan);
        if (
            (plan is not PreparedMachineOperation prepared) ||
            !ReferenceEquals(
            objA: prepared.Owner,
            objB: this
        ) ||
            prepared.Disposed ||
            prepared.Committed
        ) {
            return new(
                MachineOperationStatus.Refused,
                reason: "The machine operation plan is foreign, stale, disposed, or already committed."
            );
        }
        if (
            (prepared.Revision != m_instanceRevision) ||
            !m_instances.TryGetValue(
            key: prepared.Current.Name,
            value: out var live
        ) ||
            !ReferenceEquals(
            objA: live.Lease,
            objB: prepared.OldLease
        ) ||
            (live.Lease.Generation != prepared.Generation)
        ) {
            return new(
                MachineOperationStatus.Refused,
                reason: $"Machine '{prepared.Current.Name}' changed before its operation committed."
            );
        }

        if (TryGetLiveLinkForInstance(
            instance: prepared.Current.Name,
            linkName: out var linkName
        )) {
            return new(
                MachineOperationStatus.Refused,
                reason: $"Machine '{prepared.Current.Name}' participates in live link '{linkName}'; unlink first."
            );
        }
        var result = new MachineOperationResult(MachineOperationStatus.Applied);

        if (prepared.Operation is { } operation) {
            try {
                result = operation.Apply(runtime: live.Lease.Runtime);
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException)) {
                return new(
                    MachineOperationStatus.Faulted,
                    reason: exception.Message
                );
            }
            if (result.Status != MachineOperationStatus.Applied) {
                return result;
            }
        }

        var replaced = (prepared.ReplacementLease is not null);

        if (prepared.ReplacementLease is { } replacement) {
            m_instances[prepared.Current.Name] = new MachineInstance(
                prepared.HostCandidate,
                replacement,
                prepared.ReplacementBindings
            ) {
                FolderBoot = live.FolderBoot,
            };
            m_nextInstanceGeneration = Math.Max(
                val1: m_nextInstanceGeneration,
                val2: (replacement.Generation + 1)
            );
        } else {
            m_instances[prepared.Current.Name] = live with { Declaration = prepared.HostCandidate };
        }
        m_instanceRevision++;
        prepared.Committed = true;
        if (replaced) { NotifyMachinesChanged(); }
        return result;
    }
    /// <inheritdoc/>
    public MachineAccessResult Inspect(string instance, MachineMemoryAddress address) {
        if (!m_instances.TryGetValue(
            key: instance,
            value: out var entry
        )) {
            return new(
                MachineAccessStatus.Unavailable,
                Reason: $"Machine '{instance}' is not declared."
            );
        }
        return ((entry.Lease.Runtime is IMachineHardwareAccess hardware)
            ? hardware.Read(
                address: address,
                mode: MachineAccessMode.Inspect
            )
            : new(
                MachineAccessStatus.Unsupported,
                Reason: $"Machine '{instance}' has no hardware inspection capability."
            )
        );
    }
    /// <inheritdoc/>
    public bool TryBindingAddress(string instance, string binding, out MachineMemoryAddress address) {
        address = default;
        return (
            m_instances.TryGetValue(
            key: instance,
            value: out var entry
        ) &&
            entry.Bindings.TryGetValue(
            key: binding,
            value: out address
        )
        );
    }
    /// <inheritdoc/>
    public MachineAccessResult WriteHardware(string instance, ulong generation, MachineMemoryAddress address,
        ulong value, MachineAccessMode mode) {
        if (!m_instances.TryGetValue(
            key: instance,
            value: out var entry
        )) {
            return new(
                MachineAccessStatus.Unavailable,
                Reason: $"Machine '{instance}' is not declared."
            );
        }
        if (entry.Lease.Generation != generation) {
            return new(
                MachineAccessStatus.Refused,
                Reason: $"Machine '{instance}' generation {generation} was replaced."
            );
        }
        return ((entry.Lease.Runtime is IMachineHardwareAccess hardware)
            ? hardware.Write(
                address: address,
                mode: mode,
                value: value
            )
            : new(
                MachineAccessStatus.Unsupported,
                Reason: $"Machine '{instance}' has no hardware write capability."
            )
        );
    }

    private WaitReason? AdvanceInstance(MachineInstance instance, ulong stepTicks, ReadOnlySpan<ScreenPadSnapshot> pads, WaitDeadline deadline) {
        if (
            !Runs(instance: instance) ||
            (instance.Lease is not MachineLease.Running lease) ||
            m_linkedInstances.Contains(item: instance.Declaration.Name)
        ) {
            return null;
        }
        var runtime = lease.Runtime;

        if ((m_stepBarrier == 0) && (runtime is IMachineInputPorts ports)) {
            var sole = (ports.InputPorts.Count == 1);

            if (ports.InputPorts is FrozenDictionary<string, IMachineInputPort> frozen) {
                for (var index = 0; (index < frozen.Count); index++) {
                    SetPort(instance: instance.Declaration.Name, pads: pads, name: frozen.Keys[index], port: frozen.Values[index], sole: sole);
                }
            } else {
                foreach (var (name, port) in ports.InputPorts) {
                    SetPort(instance: instance.Declaration.Name, pads: pads, name: name, port: port, sole: sole);
                }
            }
        }
        if (runtime is IQueuedMachineRuntime queued) {
            if (m_stepBarrier == 0) {
                queued.SetSegmentClock(endTicks: m_presentClock);
            }

            var submitted = queued.StepSegment(deadline: deadline, deltaTicks: stepTicks, drain: m_drainsMachines, generation: ref m_stepBarrier);

            if (PendingMachineStep(submission: submitted) is { } pending) { return pending; }

            if (
                (submitted == QueuedMachineSubmission.Rejected) &&
                (runtime.Status is MachineRuntimeStatus.Running or MachineRuntimeStatus.Faulted)
            ) {
                throw new InvalidOperationException(message: $"Machine '{instance.Declaration.Name}' rejected an authoritative segment: {queued.QueueFault}");
            }
            if (submitted != QueuedMachineSubmission.Rejected) {
                AnyEverPumped = true;
            }
        } else if (runtime.Advance(deltaTicks: stepTicks)) {
            if (runtime is not IQueuedMachineRuntime) { lease.CompletedSteps++; }
            AnyEverPumped = true;
        }
        return null;
    }
    // Hands one port of a named machine its image over the tick: the image the tick starts with, then each change
    // inside it at its offset.
    private void SetPort(string instance, ReadOnlySpan<ScreenPadSnapshot> pads, string name, IMachineInputPort port, bool sole) {
        MachineInput(
            instance: instance,
            pads: pads,
            port: name,
            sole: sole
        );

        var start = m_portTimeline.Start;

        port.SetState(state: in start);

        foreach (ref readonly var change in m_portTimeline.Changes) {
            port.SetState(
                offsetTicks: change.OffsetTicks,
                state: change.Pad
            );
        }
    }
    // Fills m_portTimeline with the input one port of a named machine receives over the tick: the engaged pads of every
    // screen showing the machine that the engagement fold seated on that port (ScreenPadSnapshot.Port), or on no port
    // when the port is the machine's sole one, merged instant by instant; neutral when none is engaged.
    private void MachineInput(string instance, ReadOnlySpan<ScreenPadSnapshot> pads, string port, bool sole) {
        var routed = false;

        m_portTimeline.Reset(start: MachinePadState.Neutral);

        foreach (var slot in m_slots.Values) {
            if (
                (slot.DeclaredSource is WorldScreenSource.Machine source) &&
                string.Equals(
                a: source.Instance,
                b: instance,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                foreach (ref readonly var snapshot in pads) {
                    if (
                        (snapshot.ScreenIndex != slot.Index) ||
                        !((snapshot.Port is { } seated)
                        ? string.Equals(
                            a: seated,
                            b: port,
                            comparisonType: StringComparison.Ordinal
                        )
                        : sole)
                    ) {
                        continue;
                    }

                    var start = (snapshot.Timeline?.Start ?? snapshot.Pad);
                    var changes = ((snapshot.Timeline is { } timeline)
                        ? timeline.Changes
                        : default
                    );

                    if (routed) {
                        m_portTimeline.Merge(
                            changes: changes,
                            start: in start
                        );
                    } else {
                        m_portTimeline.Reset(start: in start);

                        foreach (ref readonly var change in changes) {
                            m_portTimeline.Add(
                                offsetTicks: change.OffsetTicks,
                                pad: change.Pad
                            );
                        }
                    }

                    routed = true;
                }
            }
        }
    }
    // Every engageable screen showing the machine must resolve to one of its input ports: the port its route names, or
    // the machine's sole port when the route names none. A passive display routes no input and needs no port. The ports
    // are the provider's declared ones, which every created runtime matches (ValidateRuntimeOutputs), so a route is
    // checked the same whether the machine prepared or was refused.
    private void ValidateInputRoute(string instance, MachineEngineDescriptor descriptor, IReadOnlyList<WorldScreen>? candidateScreens = null) {
        var routes = ((candidateScreens is not null)
            ? candidateScreens.Select(selector: static screen => (screen.Index, Source: ((WorldScreenSource?)screen.Source), screen.Route))
            : m_slots.Values.Select(selector: static slot => (slot.Index, Source: slot.DeclaredSource, slot.Route))
        );

        foreach (var (index, source, route) in routes) {
            if (
                (source is WorldScreenSource.Machine machine) &&
                string.Equals(
                a: machine.Instance,
                b: instance,
                comparisonType: StringComparison.Ordinal
            ) &&
                (InputRouteRefusal(
                index: index,
                machine: $"machine '{instance}'",
                route: route,
                ports: descriptor.InputPorts
            ) is { } refusal)
            ) {
                throw new ArgumentException(message: refusal);
            }
        }
    }
    // Why an engageable screen's route resolves to no input port of the machine it shows, or null when it resolves.
    private static string? InputRouteRefusal(int index, string machine, WorldScreenRoute route, IReadOnlyList<MachinePortDescriptor> ports) {
        if (!route.Engageable) {
            return null;
        }
        if (route.Ports is { Count: > 0 } routed) {
            foreach (var port in routed) {
                if (!ports.Any(predicate: declared => string.Equals(a: declared.Name, b: port, comparisonType: StringComparison.Ordinal))) {
                    return $"Screen {index} routes to input port '{port}', which {machine} does not have ({DescribePorts(ports: ports)}).";
                }
            }
            return null;
        }
        return ((ports.Count > 1)
            ? $"The {machine} on screen {index} has input ports {DescribePorts(ports: ports)}; the screen's route must name the ports it drives."
            : null
        );

        static string DescribePorts(IReadOnlyList<MachinePortDescriptor> ports) => ((ports.Count == 0)
            ? "none"
            : string.Join(
                separator: ", ",
                values: ports.Select(selector: static declared => declared.Name).Order(comparer: StringComparer.Ordinal)
            ));
    }
    private bool TryPrepareInstances(WorldDefinition? current, WorldDefinition candidate,
        out PreparedInstances? prepared, out string? reason, bool reload = false) {
        var plan = new PreparedInstances(
            documentDirectory: candidate.DocumentDirectory,
            nextGeneration: m_nextInstanceGeneration,
            owner: this,
            revision: m_instanceRevision
        );
        var preparing = string.Empty;
        // A machine whose declaration is unchanged is still prepared again when the document moves: its relative
        // content now resolves beside another directory.
        var directoryChanged = !string.Equals(
            a: candidate.DocumentDirectory,
            b: m_documentDirectory,
            comparisonType: StringComparison.OrdinalIgnoreCase
        );

        try {
            foreach (var authored in candidate.Machines) {
                preparing = authored.Name;

                WorldMachine declaration;
                FolderDefaultBoot? folderBoot;
                string? folderNarration = null;
                // A kept machine keeps the library title it runs; a re-decided one starts on its own content and the next
                // tick's SelectContent mounts its cell's title again.
                var selection = 0;
                StockBoot? stock = null;

                // A row the candidate shares with the current document is one nothing changed, so its machine keeps
                // what it runs, a swap the document adopted included. A reload re-reads every folder-defaulting row,
                // so it decides the folder default afresh.
                if (
                    !directoryChanged &&
                    !(reload && authored.PreferFolderDefault) &&
                    (current?.Machines.FirstOrDefault(predicate: row => string.Equals(a: row.Name, b: authored.Name, comparisonType: StringComparison.Ordinal)) is { } standing) &&
                    ReferenceEquals(objA: standing, objB: authored) &&
                    m_instances.TryGetValue(key: authored.Name, value: out var untouched)
                ) {
                    declaration = untouched.Declaration;
                    folderBoot = untouched.FolderBoot;
                    selection = untouched.ContentSelection;
                    stock = untouched.Stock;
                } else {
                    declaration = WithFolderDefault(
                        declaration: authored,
                        documentDirectory: candidate.DocumentDirectory,
                        narration: out folderNarration
                    );
                    folderBoot = (ReferenceEquals(objA: declaration, objB: authored)
                        ? null
                        : new FolderDefaultBoot(Authored: authored.Configuration, Configuration: declaration.Configuration)
                    );
                }
                if (
                    m_instances.TryGetValue(
                    key: declaration.Name,
                    value: out var linkedLive
                ) &&
                    TryGetLiveLinkForInstance(
                    instance: declaration.Name,
                    linkName: out var linkName
                ) &&
                    !MachineDeclarationsMatch(
                    first: linkedLive.Declaration,
                    second: declaration
                )
                ) {
                    throw new InvalidOperationException(message: $"Machine '{declaration.Name}' participates in live link '{linkName}'; unlink first.");
                }
                var engine = Catalog.Engines[declaration.Engine];

                // A running machine whose declaration is unchanged keeps its runtime. A refused one is never kept: every
                // rebuild prepares it again, so a fixed cause (a toolchain installed, a file unlocked) recovers on the
                // next world.reload.
                if (
                    (current is not null) &&
                    !directoryChanged &&
                    m_instances.TryGetValue(
                    key: declaration.Name,
                    value: out var live
                ) &&
                    (live.Lease is MachineLease.Running kept) &&
                    (live.Declaration.Engine == declaration.Engine) &&
                    JsonElement.DeepEquals(
                    element1: live.Declaration.Configuration,
                    element2: declaration.Configuration
                )
                ) {
                    ValidateInputRoute(declaration.Name, engine.Descriptor, candidate.Screens);
                    plan.Candidate.Add(
                        key: declaration.Name,
                        value: new(
                            declaration,
                            kept,
                            ResolveBindings(declaration: declaration, lease: kept)
                        ) {
                            ContentSelection = selection,
                            FolderBoot = folderBoot,
                            Stock = stock,
                        }
                    );
                    continue;
                }
                if ((folderNarration is not null) && (m_narrationHub is { HasNarrationSink: true })) {
                    m_narrationHub.Narrate(channel: "machine", text: folderNarration);
                }

                var generation = plan.NextGeneration++;
                MachineLease lease;

                // Creating the runtime is the one step a machine's own failure (absent toolchain, unreadable content, a
                // provider fault) refuses alone; the rest of the inventory still prepares.
                try {
                    lease = CreateRunning(
                        declaration: declaration,
                        documentDirectory: candidate.DocumentDirectory,
                        engine: engine,
                        generation: generation
                    );
                } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or MachineContentException)) {
                    lease = new MachineLease.Refused(
                        generation: generation,
                        reason: $"Machine '{declaration.Name}' preparation refused: {exception.Message}"
                    );
                }
                plan.Created.Add(item: lease);
                // A screen route or memory binding the document gets wrong is an admission error, and refuses the whole
                // transaction like any other invalid row. A refused machine has no memory spaces to bind against.
                ValidateInputRoute(declaration.Name, engine.Descriptor, candidate.Screens);
                plan.Candidate.Add(
                    key: declaration.Name,
                    value: new(
                        declaration,
                        lease,
                        ((lease is MachineLease.Running running) ? ResolveBindings(declaration: declaration, lease: running) : FrozenDictionary<string, MachineMemoryAddress>.Empty)
                    ) {
                        ContentSelection = selection,
                        FolderBoot = folderBoot,
                        Stock = stock,
                    }
                );
            }
            foreach (var live in m_instances.Values) {
                if (
                    !plan.Candidate.TryGetValue(
                    key: live.Declaration.Name,
                    value: out var next
                ) ||
                    !ReferenceEquals(
                    objA: live.Lease,
                    objB: next.Lease
                )
                ) {
                    if (TryGetLiveLinkForInstance(
                        instance: live.Declaration.Name,
                        linkName: out var linkName
                    )) {
                        throw new InvalidOperationException(message: $"Machine '{live.Declaration.Name}' participates in live link '{linkName}'; unlink first.");
                    }
                    plan.Retired.Add(item: live.Lease);
                }
            }
            prepared = plan;
            reason = null;
            return true;
        } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or
            IOException or UnauthorizedAccessException or MachineContentException)) {
            plan.Dispose();
            prepared = null;
            reason = $"Machine '{preparing}' preparation refused: {exception.Message}";
            return false;
        }
    }
    // Creates a declared machine's runtime from its configuration, or throws why it cannot; a runtime that fails its
    // provider's descriptor or arrives faulted is disposed before the throw.
    private MachineLease.Running CreateRunning(WorldMachine declaration, string? documentDirectory, IMachineEngine engine, ulong generation) {
        var request = PrepareCreation(
            engine,
            declaration.Configuration,
            documentDirectory,
            absentContent: out var absentContent,
            declaredBy: declaration.Name
        );

        return Start(absentContent: absentContent, engine: engine, generation: generation, request: request);
    }
    // Creates a runtime from a prepared request and leases it, or throws why it cannot; a runtime that fails its
    // provider's descriptor or arrives faulted is disposed before the throw. A declared machine and a copy of another
    // host's machine (AdoptReplica) both start here.
    private static MachineLease.Running Start(IMachineEngine engine, MachineCreationRequest request, ulong generation, IReadOnlyList<string> absentContent) {
        var runtime = engine.CreateMachine(request: request);

        try {
            ValidateRuntimeOutputs(
                descriptor: engine.Descriptor,
                runtime: runtime
            );
            if (runtime.Status == MachineRuntimeStatus.Faulted) {
                throw new InvalidOperationException(message: "The provider returned a faulted runtime.");
            }
        } catch {
            runtime.Dispose();
            throw;
        }
        return new MachineLease.Running(
            runtime,
            generation,
            request.Assets
        ) {
            AbsentContent = absentContent,
        };
    }
    // The declaration a machine boots: as authored, or, for a machine preferring a folder default whose folders name one
    // it can mount, as authored with the default as its content. The narration names the deciding folder, never the
    // default's file, so no content name reaches a log.
    private WorldMachine WithFolderDefault(WorldMachine declaration, string? documentDirectory, out string? narration) {
        narration = null;

        if (
            !declaration.PreferFolderDefault ||
            !WorldMachineContentFolder.TryList(
                catalog: Catalog,
                documentDirectory: documentDirectory,
                entries: out var entries,
                folders: out var folders,
                machine: declaration,
                reason: out _
            )
        ) {
            return declaration;
        }
        if (WorldMachineContentFolder.TryDefault(entries: entries, entry: out var entry, folders: folders, refusal: out var refusal)) {
            narration = $"[machine: '{declaration.Name}' boots the default its folder '{entry.Folder}' names]";
            return (declaration with {
                Configuration = MachineOperationValidation.ReplaceContent(
                    configuration: declaration.Configuration,
                    path: entry.ContentPath
                ),
            });
        }
        if (refusal is not null) {
            narration = $"[machine: '{declaration.Name}' {refusal}; it boots its authored content]";
        }
        return declaration;
    }
    // An operation mounts content only from the machine's authored contentFolders: every content path the operation's
    // configuration names that the machine's current declaration does not already name must be a file directly in one
    // of those folders (WorldMachineContentFolder.TryAdmit), whichever verb or wire submission asked for it. Content the
    // declaration already names (its authored boot content, or a file an earlier operation admitted) stays mountable,
    // so a reset recreates what runs. An admitted path is respelled as its folder listing spells it, so machine.content
    // marks the file mounted however the operation spelled it.
    private MachineOperationResult? AdmitContent(WorldMachine current, IMachineEngine engine, ref MachineOperationPreparation prepared) {
        var next = ((prepared as MachineOperationPreparation.Replacement)?.Configuration ?? (prepared as MachineOperationPreparation.Runtime)?.Configuration);

        if (next is not { } configuration) {
            return null;
        }

        var kept = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var tree = JsonNode.Parse(configuration.GetRawText())!.AsObject();
        string? refusal = null;

        MachineConfigurationFields.Visit(configuration: JsonNode.Parse(current.Configuration.GetRawText())!.AsObject(), descriptor: engine.Descriptor.Configuration, visitor: site => {
            if ((site.Field.Role == MachineFieldRole.ContentPath) && (site.Value?.GetValue<string>() is { } path)) {
                kept[site.Path] = path;
            }
        });
        MachineConfigurationFields.Visit(configuration: tree, descriptor: engine.Descriptor.Configuration, visitor: site => {
            if (
                (refusal is null) &&
                (site.Field.Role == MachineFieldRole.ContentPath) &&
                (site.Value?.GetValue<string>() is { } path) &&
                !(kept.TryGetValue(key: site.Path, value: out var authored) && string.Equals(a: authored, b: path, comparisonType: StringComparison.Ordinal))
            ) {
                refusal = (WorldMachineContentFolder.TryAdmit(admitted: out var admitted, contentPath: path, documentDirectory: m_documentDirectory, machine: current, reason: out var reason)
                    ? null
                    : $"Machine '{current.Name}' configuration.{site.Path}: {reason}.");
                site.Value = JsonValue.Create(value: ((refusal is null) ? admitted : path));
            }
        });
        if (refusal is not null) {
            return new MachineOperationResult(MachineOperationStatus.Refused, reason: refusal);
        }

        var admittedConfiguration = MachineOperationValidation.CloneJson(value: tree);

        prepared = ((prepared is MachineOperationPreparation.Runtime runtime) ? new MachineOperationPreparation.Runtime(configuration: admittedConfiguration, operation: runtime.Operation) : new MachineOperationPreparation.Replacement(configuration: admittedConfiguration));
        return null;
    }
    private static bool MachineDeclarationsMatch(WorldMachine first, WorldMachine second) =>
        (string.Equals(
            a: first.Engine,
            b: second.Engine,
            comparisonType: StringComparison.Ordinal
        ) &&
        (first.Running == second.Running) &&
        JsonElement.DeepEquals(
            element1: first.Configuration,
            element2: second.Configuration
        ));
    // Reads a configuration's content and asset paths, each relative path beside documentDirectory: the directory of
    // the document that declares the machine. A document's own declaration whose content file is absent boots the
    // machine with no cartridge, named once, so a world whose content lives only on some machines boots everywhere; an
    // operation that names absent content is refused.
    private MachineCreationRequest PrepareCreation(IMachineEngine engine, JsonElement configuration, string? documentDirectory,
        out IReadOnlyList<string> absentContent, string? declaredBy = null) {
        MachineConfigurationValidation.Validate(
            descriptor: engine.Descriptor.Configuration,
            value: configuration
        );
        var tree = JsonNode.Parse(configuration.GetRawText())!.AsObject();
        var assets = new Dictionary<string, PreparedMachineAsset>(comparer: StringComparer.Ordinal);
        var absent = new List<string>();

        MachineConfigurationFields.Visit(
            configuration: tree,
            descriptor: engine.Descriptor.Configuration,
            visitor: site => {
                if (site.Field.Role is not (MachineFieldRole.ContentPath or MachineFieldRole.AssetPath)) {
                    return;
                }
                var path = site.Value!.GetValue<string>();

                if (
                    (declaredBy is not null) &&
                    (site.Field.Role == MachineFieldRole.ContentPath) &&
                    WorldDocumentPaths.TryResolve(
                        documentDirectory: documentDirectory,
                        path: path,
                        reason: out _,
                        resolved: out var resolvedContent
                    ) &&
                    !File.Exists(path: resolvedContent)
                ) {
                    absent.Add(item: site.Path);
                    return;
                }
                if (!TryReadContent(
                    content: out var source,
                    contentPath: path,
                    documentDirectory: documentDirectory,
                    fault: out var fault
                )) {
                    throw new ArgumentException(message: $"configuration.{site.Path}: {fault}");
                }
                var image = source;
                PreparedMachineContent? content = null;

                if (
                    (site.Field.Role == MachineFieldRole.ContentPath) &&
                    !TryResolveContent(
                    bytes: out image,
                    compilation: out content,
                    content: source,
                    contentPath: path,
                    documentDirectory: documentDirectory,
                    engine: engine,
                    fault: out fault
                )
                ) {
                    throw new ArgumentException(message: $"configuration.{site.Path}: {fault}");
                }
                var admission = m_contentAdmissionPolicy.Evaluate(request: new MachineContentAdmissionRequest(
                    EngineId: engine.Id,
                    FieldPath: site.Path,
                    Role: site.Field.Role,
                    VerifiedSourceFormat: content?.VerifiedSourceFormat,
                    SourceBytes: source,
                    ExecutableBytes: image
                ));

                if (!admission.Allowed) {
                    throw new MachineContentException($"configuration.{site.Path}: content admission refused ({admission.Code}): {admission.Detail}");
                }
                assets.Add(
                    key: site.Path,
                    value: new(
                        path,
                        image,
                        WorldDefinitionFileSource.ComputeContentHash(content: source),
                        source,
                        content,
                        site.Field.Role,
                        ((content is null)
                            ? null
                            : WorldDefinitionFileSource.ComputeContentHash(content: image))
                    )
                );
            }
        );
        foreach (var fieldPath in absent) {
            if (m_narrationHub is { HasNarrationSink: true }) {
                m_narrationHub.Narrate(
                    channel: "machine",
                    text: $"[machine: '{declaredBy}' configuration.{fieldPath} names content absent here; it runs with no cartridge]"
                );
            }
        }
        absentContent = absent;
        configuration = WithoutFields(
            configuration: configuration,
            fieldPaths: absent
        );
        return new(
            configuration.Clone(),
            assets.ToFrozenDictionary(comparer: StringComparer.Ordinal),
            AudioSampleRate
        );
    }
    // A configuration without the named content fields: each field's whole object leaves it, so the engine creates its
    // empty machine rather than asking for an asset that was never read.
    private static JsonElement WithoutFields(JsonElement configuration, IReadOnlyList<string> fieldPaths) {
        if (fieldPaths.Count == 0) {
            return configuration.Clone();
        }

        var tree = JsonNode.Parse(configuration.GetRawText())!.AsObject();

        foreach (var fieldPath in fieldPaths) {
            var segments = fieldPath.Split(separator: '.');
            var removed = Math.Max(val1: 0, val2: (segments.Length - 2));
            JsonNode? holder = tree;

            for (var index = 0; (index < removed); index++) {
                holder = holder?[segments[index]];
            }
            _ = (holder as JsonObject)?.Remove(propertyName: segments[removed]);
        }
        return JsonSerializer.SerializeToElement(value: tree);
    }
    private static void ValidateRuntimeOutputs(MachineEngineDescriptor descriptor, IMachineRuntime runtime) {
        ValidatePorts(
            descriptor.VideoOutputs,
            (runtime as IMachineVideoOutputs)?.VideoOutputs.Keys,
            "video"
        );
        ValidatePorts(
            descriptor.AudioOutputs,
            (runtime as IMachineAudioOutputs)?.AudioOutputs.Keys,
            "audio"
        );
        ValidatePorts(
            descriptor.InputPorts,
            (runtime as IMachineInputPorts)?.InputPorts.Keys,
            "input"
        );

        static void ValidatePorts(IReadOnlyList<MachinePortDescriptor> declared, IEnumerable<string>? actual, string kind) {
            var names = new HashSet<string>(
                collection: (actual ?? []),
                comparer: StringComparer.Ordinal
            );

            if (
                (names.Count != declared.Count) ||
                declared.Any(predicate: port => !names.Contains(item: port.Name))
            ) {
                throw new ArgumentException(message: $"Runtime {kind} ports do not match the provider descriptor.");
            }
        }
    }
    private void CommitInstances(PreparedInstances plan) {
        if (
            !ReferenceEquals(
            objA: plan.Owner,
            objB: this
        ) ||
            (plan.Revision != m_instanceRevision) ||
            plan.Disposed ||
            plan.Committed
        ) {
            throw new InvalidOperationException(message: "The machine plan is foreign, stale, disposed, or already committed.");
        }
        m_instances = plan.Candidate;
        m_nextInstanceGeneration = plan.NextGeneration;
        m_instanceRevision++;
        if (!string.Equals(
            a: plan.DocumentDirectory,
            b: m_documentDirectory,
            comparisonType: StringComparison.OrdinalIgnoreCase
        )) {
            m_documentDirectory = plan.DocumentDirectory;
            m_documentDirectoryChanged = true;
        }
        plan.Committed = true;
        foreach (var lease in plan.Created) {
            if (lease is MachineLease.Refused refused) { m_narrationHub?.Narrate(channel: "machine", text: $"[machine: {refused.Reason}]"); }
        }
        NotifyMachinesChanged();
    }
    private void DisposeInstances() {
        var hadInstances = (m_instances.Count > 0);

        foreach (var instance in m_instances.Values) {
            instance.Lease.Runtime.Dispose();
        }
        m_instances.Clear();
        if (hadInstances) {
            m_instanceRevision++;
            NotifyMachinesChanged();
        }
    }

    // The runtime face of a refused lease, shared by every one: it reports Refused, never advances, and has no output,
    // input, memory or checkpoint capability.
    private sealed class RefusedRuntime : IMachineRuntime {
        public static RefusedRuntime Instance { get; } = new();
        public MachineRuntimeStatus Status => MachineRuntimeStatus.Refused;

        public bool Advance(ulong deltaTicks) => false;
        public void Dispose() { }
    }

    internal sealed record MachineInstance(WorldMachine Declaration, MachineLease Lease,
        IReadOnlyDictionary<string, MachineMemoryAddress> Bindings) {
        // The authored and booted configurations of a machine that booted its folders' default in place of its authored
        // content, or null for one that booted as authored.
        public FolderDefaultBoot? FolderBoot { get; init; }
        // The library title the machine's ContentBy cell last selected (SelectContent), 0 for its own content.
        public int ContentSelection { get; init; }
        // The machine as it runs with no title selected, kept while a title runs so 0 restores it; null while none runs.
        public StockBoot? Stock { get; init; }
    }
    internal sealed record FolderDefaultBoot(JsonElement Authored, JsonElement Configuration);
    internal sealed record StockBoot(WorldMachine Declaration, FolderDefaultBoot? FolderBoot);
    // A named machine's lease: the runtime its provider created, or the refusal that took its place. The private
    // constructor closes the pair, so every decision that differs by kind (advancing, checkpointing, keeping a lease
    // across a rebuild) is a switch over exactly these two.
    internal abstract class MachineLease {
        private MachineLease(ulong generation) => Generation = generation;

        public ulong Generation { get; set; }
        // What screens, outputs and status reads see: the provider's runtime, or the shared refused face.
        public abstract IMachineRuntime Runtime { get; }
        public abstract IReadOnlyDictionary<string, PreparedMachineAsset> Assets { get; }
        public abstract string? Fault { get; }
        public abstract WorldMachineCheckpointKind Kind { get; }

        internal sealed class Running(IMachineRuntime runtime, ulong generation, IReadOnlyDictionary<string, PreparedMachineAsset> assets)
            : MachineLease(generation) {
            public override IMachineRuntime Runtime { get; } = runtime;
            public override IReadOnlyDictionary<string, PreparedMachineAsset> Assets { get; } = assets;

            public override string? Fault => (Runtime as IQueuedMachineRuntime)?.QueueFault;
            // A runtime holding no content has no image to capture and never advances.
            public override WorldMachineCheckpointKind Kind => ((Runtime.Status == MachineRuntimeStatus.Empty)
                ? WorldMachineCheckpointKind.Empty
                : WorldMachineCheckpointKind.Running);

            // The configuration's content fields whose files were absent when the runtime was created, so it runs
            // without them.
            public IReadOnlyList<string> AbsentContent { get; init; } = [];

            public long CompletedSteps { get; set; }
        }
        internal sealed class Refused(string reason, ulong generation) : MachineLease(generation) {
            public override IReadOnlyDictionary<string, PreparedMachineAsset> Assets => FrozenDictionary<string, PreparedMachineAsset>.Empty;
            public override string? Fault => Reason;
            public override WorldMachineCheckpointKind Kind => WorldMachineCheckpointKind.Refused;
            public string Reason { get; } = reason;
            public override IMachineRuntime Runtime => RefusedRuntime.Instance;
        }
    }

    // A lease's synchronous step count: a refused machine never steps.
    private static long CompletedSteps(MachineLease lease) => ((lease as MachineLease.Running)?.CompletedSteps ?? 0L);

    internal sealed class PreparedInstances(WorldMachineHost owner, ulong revision, ulong nextGeneration, string? documentDirectory) : IDisposable {
        public WorldMachineHost Owner { get; } = owner;
        // The directory the candidate document's relative content resolved beside.
        public string? DocumentDirectory { get; } = documentDirectory;
        public ulong Revision { get; } = revision;
        public ulong NextGeneration { get; set; } = nextGeneration;
        public Dictionary<string, MachineInstance> Candidate { get; } = new(comparer: StringComparer.Ordinal);
        public List<MachineLease> Created { get; } = [];
        public List<MachineLease> Retired { get; } = [];

        public bool Committed { get; set; }
        public bool Disposed { get; private set; }

        public void Dispose() {
            if (Disposed) {
                return;
            }
            Disposed = true;
            foreach (var lease in (Committed
                ? Retired
                : Created)) {
                lease.Runtime.Dispose();
            }
        }
    }
    internal sealed class PreparedMachineOperation : IWorldMachineOperationPreparedPlan {
        internal bool Committed { get; set; }
        internal bool Disposed { get; private set; }
        internal MachineLease OldLease { get; }
        internal IMachinePreparedOperation? Operation { get; }
        internal WorldMachineHost Owner { get; }
        internal IReadOnlyDictionary<string, MachineMemoryAddress> ReplacementBindings { get; }
        internal MachineLease? ReplacementLease { get; }
        internal ulong Revision { get; }
        // The declaration the host keeps for the machine once the operation commits; Candidate is the form the
        // document holds (Documented).
        internal WorldMachine HostCandidate { get; }

        public WorldMachine Candidate { get; }
        public WorldMachine Current { get; }
        public ulong Generation { get; }

        internal PreparedMachineOperation(WorldMachineHost owner, ulong revision, WorldMachine current, WorldMachine candidate,
            ulong generation, MachineLease oldLease, MachineLease? replacementLease,
            IReadOnlyDictionary<string, MachineMemoryAddress> replacementBindings, IMachinePreparedOperation? operation,
            FolderDefaultBoot? folderBoot) {
            Owner = owner;
            Revision = revision;
            Current = Documented(declaration: current, folderBoot: folderBoot);
            Candidate = Documented(declaration: candidate, folderBoot: folderBoot);
            HostCandidate = candidate;
            Generation = generation;
            OldLease = oldLease;
            ReplacementLease = replacementLease;
            ReplacementBindings = replacementBindings;
            Operation = operation;
        }

        public void Dispose() {
            if (Disposed) {
                return;
            }
            Disposed = true;
            if (
                Committed &&
                (ReplacementLease is not null)
            ) {
                OldLease.Runtime.Dispose();
            } else {
                ReplacementLease?.Runtime.Dispose();
            }
        }
    }
}
