namespace Puck.SdfVm;

/// <summary>
/// The C# a mesh bake executes, read from a build's assemblies: every method the bake's own code reaches through calls,
/// delegates and the overrides of the types it constructs, across the <c>Puck</c> assemblies (a call through an abstract
/// or interface member reaches only the implementations the walk constructs, so a job lane the bake posts to does not
/// bring in every other unit posted to lanes), each hashed by its IL with every token written as the member it names rather than its
/// number, with its locals, its exception regions and the field data it loads; and the layout of every type that code
/// names. Its <see cref="Hash"/> is the code half of the final bake identity
/// (<see cref="SdfMeshBakeIdentity.Code"/>). Sampling, contouring and simplification also have their own reachable code
/// identities. Each walk starts at the actual producing or restoring calls.
/// <para>The contour walk ends at <see cref="SdfMeshPathBake.SimplificationStage"/>. The simplification walk starts
/// there, and the landing identity covers the complete production path and entry encoder.
/// The walk stops at the library and the store, which hold meshes rather than make them; at a mesh's claims and the parts
/// its store can restore (<see cref="SdfMesh"/>'s payload and restorable storage), which own a mesh's memory once it is made; at the bake's report
/// (<see cref="SdfMeshBakeReport"/>), which words, counts and writes what the bake says about itself and so changes no
/// mesh, however its text or counters change; at the GPU region and its owed
/// runs and bake-input transport, which allocate and carry a table's words rather than choose them, as the driver does; at
/// host waits, measured GPU rates and work counters; at the bake queues, which schedule stages whose callbacks are
/// visible to the walk from their callers; at the demand measure, which orders the groups and chooses their tiers from
/// the views, a tier being in its group's geometry key; at
/// memory accounting and storage (the process memory account and the machine's free memory, which pace when a group is
/// admitted to hold its final lattice, never what it meshes, and the allocators and owned buffers that hold the words the
/// bake's own code writes and reads), as the runtime's arrays are; at the kernels' interfaces and
/// the render graph's package, whose declarations reach the bake through the kernels' bytecode; and at assemblies outside
/// <c>Puck</c>: the runtime is the platform the bake runs on, as the driver is for its kernels. A type a parameter, a
/// local or a field merely carries joins the closure only where code makes, converts or calls into it, and a record's
/// synthesized printing and equality follow its layout. Code the bake reaches only through reflection, or through a
/// runtime callback into a type it never constructs, is outside the walk and needs a root. Immutable.</para>
/// </summary>
public sealed partial class SdfMeshBakeClosure {
    private static readonly (string Assembly, string Type, string? Method)[] SampleInputs = [
        // The words and addresses read by the sampling kernels, including the field and the glyph atlas.
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshBakeBatch", "PointRuns"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshBakeBatch", "get_InputRows"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshBakeBatch", "PoseBase"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshBakeBatch", "WriteSampledDirectory"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshBakeBlock", "Write"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfWorldTables", "WriteFieldWords"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfWorldTables", nameof(SdfWorldTables.SetGlyphAtlas)),
        ("Puck.SignedDistance", "Puck.SignedDistance.SdfProgram", ".ctor"),
    ];
    private static readonly (string Assembly, string Type, string? Method)[] MeshRoots = [
        // Positive production entries, including defaults, frame reconciliation and external GPU readback. The call
        // graph reaches planning, geometry, contours, material cuts, skin and levels; drawing is a separate type.
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshPathBake", ".ctor"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshPathBake", "PrepareFrame"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshPathBake", "PlanAhead"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshPathBake", "TryTake"),
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshPathBake", "Complete"),
        .. SampleInputs,
    ];

    /// <summary>The roots of the bake's closure: each an assembly, a type's full name, and one method of it by name (every
    /// overload), or <see langword="null"/> for every method of the type and of the types nested in it.</summary>
    public static readonly IReadOnlyList<(string Assembly, string Type, string? Method)> BakeRoots = [
        .. MeshRoots,
        // A world's far product is kept in the same store under the same identity, so its derivation is the bake's code.
        ("Puck.SdfVm", "Puck.SdfVm.SdfFarProduct", nameof(SdfFarProduct.Build)),
        // The encoder and the vertex grid it codes on determine the stored product and the published mesh's planes.
        ("Puck.SdfVm", "Puck.SdfVm.SdfMeshStoreCodec", nameof(SdfMeshStoreCodec.Encode)),
        ("Puck.SdfVm.Model", "Puck.SdfVm.SdfMeshVertexGrid", null),
    ];

    private static readonly HashSet<string> StopTypes = new(collection: [
        // Work counters count what the bake did and waits pace when it runs; neither changes what it makes.
        "Puck.Abstractions.Counting.WorkClass",
        "Puck.Abstractions.Counting.WorkCount",
        "Puck.Abstractions.Counting.WorkCounterSet",
        "Puck.Abstractions.Counting.WorkKind",
        "Puck.Abstractions.Counting.WorkKindRegistry",
        "Puck.Abstractions.Counting.RuntimeEvents",
        "Puck.Abstractions.Counting.ForwardingWorkCounterSource",
        "Puck.Abstractions.Counting.IWorkCounterSource",
        "Puck.Abstractions.Counting.ShardedWorkCounterSet",
        // What the bake reports: its long-step lines and the diagnostics they and its other lines are written through,
        // which read the clock and the bake's own values and return nothing a stage meshes by.
        "Puck.Abstractions.EngineDiagnostics",
        "Puck.Abstractions.EngineDiagnostics/Destination",
        "Puck.Abstractions.IEngineDiagnosticSink",
        "Puck.Abstractions.LongSteps",
        "Puck.Abstractions.Gpu.GpuFenceWait",
        "Puck.Abstractions.Jobs.HostThreads",
        "Puck.Hosting.HostFrameWork",
        "Puck.Hosting.Jobs.IJobLaneUnit",
        // The engine's job pool decides when a stage runs, on which worker and after what, never what it makes: the bake's
        // jobs carry its own callbacks (SdfMeshPathBake.BakeJob), which the walk reaches where the bake makes them.
        "Puck.Hosting.Jobs.BackgroundJob",
        "Puck.Hosting.Jobs.JobAdmission",
        "Puck.Hosting.Jobs.JobChannel",
        "Puck.Hosting.Jobs.JobChannel`1",
        "Puck.Hosting.Jobs.JobOwner",
        "Puck.Hosting.Jobs.JobPeers",
        "Puck.Hosting.Jobs.JobPool",
        "Puck.Hosting.Jobs.JobUrgency",
        "Puck.Hosting.Jobs.JobResult`1",
        "Puck.Hosting.Jobs.JobUnit",
        "Puck.Hosting.Jobs.JobWorkers",
        // A unit's budget says only where resumable work stops (IResumableWork), whose output is the same wherever it
        // stops; the work itself the walk reaches where the bake constructs it.
        "Puck.Abstractions.Jobs.WorkBudget",
        // The pool a bake no host composed runs on, which only sizes and starts the workers its stages run on.
        "Puck.SdfVm.SdfMeshJobs",
        // The demand measure (SdfMeshPathBake.MeasureDemands, run on the measure's offload) reads the views' demand points
        // to order the groups and choose the tier each bakes at next; a tier is in its group's geometry key, so the
        // measure decides which mesh is asked for and when, never what a tier meshes.
        "Puck.SdfVm.SdfMeshPathBake/DemandMeasure",
        "Puck.Abstractions.Gpu.GpuRegion",
        "Puck.Abstractions.Gpu.GpuUploadRuns",
        // Memory accounting and storage: admission paces when a group holds its final lattice, never what it meshes, and a
        // buffer allocates and holds the words the bake's code writes and reads through it.
        "Puck.Abstractions.Memory.GuardedAllocator",
        "Puck.Abstractions.Memory.IAllocationObserver",
        "Puck.Abstractions.Memory.IAllocator",
        "Puck.Abstractions.Memory.OwnedBuffer`1",
        "Puck.Abstractions.Memory.RentedArrays",
        "Puck.Abstractions.Memory.RentedArrays/Lease`1",
        "Puck.Abstractions.Memory.RentedScope",
        "Puck.Abstractions.Waiting.HostWaits",
        "Puck.Abstractions.Waiting.WaitConsumer",
        "Puck.Abstractions.Waiting.WaitDeadline",
        "Puck.Abstractions.Waiting.WaitReason",
        "Puck.Abstractions.Waiting.WaitRecord",
        "Puck.Hosting.HostMemory",
        "Puck.Hosting.Jobs.MemoryAccount",
        // A counted work ratio prices whether a lattice's bounds go on walking (SdfMeshPathBake.BoundsDescent); a bound skips
        // only blocks the surface cannot reach and sampling a block is always correct, so the price moves only the work,
        // never the mesh.
        "Puck.SdfVm.SdfGpuWorkRate",
        "Puck.SdfVm.SdfKernelInterfaces",
        "Puck.SdfVm.SdfMesh/Payload",
        "Puck.SdfVm.SdfMesh/Restorable",
        // The backlog paces admission by counted stages.
        "Puck.SdfVm.SdfMeshBakeBacklog",
        "Puck.SdfVm.SdfMeshBakeClosure",
        "Puck.SdfVm.SdfMeshBakeIdentity",
        "Puck.SdfVm.SdfMeshBakeReport",
        // Which group bakes a geometry never changes what it meshes: a share is keyed by the geometry and identity.
        "Puck.SdfVm.SdfMeshBakeShare",
        "Puck.SdfVm.SdfMeshBakeShare/Waiter",
        "Puck.SdfVm.SdfMeshLibrary",
        "Puck.SdfVm.SdfMeshStore",
        // The selector budgets which tier a group bakes at and what its region holds, never what a tier meshes.
        "Puck.SdfVm.SdfResidencyGrant",
        "Puck.SdfVm.SdfResidencySelector",
        "Puck.SdfVm.SdfWorldInterfaces",
        "Puck.Shaders.SdfWorldPackage",
    ], comparer: StringComparer.Ordinal);
    private static readonly Lazy<SdfMeshBakeClosure> Running = new(valueFactory: static () => Of(directory: AppContext.BaseDirectory));

    private readonly Puck.Assets.CodeIdentity m_code;
    private readonly Puck.Assets.CodeIdentity? m_sampling;
    private readonly Puck.Assets.CodeIdentity? m_contouring;
    private readonly Puck.Assets.CodeIdentity? m_simplification;
    private readonly Puck.Assets.CodeIdentity? m_checkpoints;

    private SdfMeshBakeClosure(Puck.Assets.CodeIdentity code, string entryVersion,
        Puck.Assets.CodeIdentity? sampling = null, Puck.Assets.CodeIdentity? contouring = null,
        Puck.Assets.CodeIdentity? simplification = null, Puck.Assets.CodeIdentity? checkpoints = null) {
        m_code = code;
        EntryVersion = entryVersion;
        m_sampling = sampling;
        m_contouring = contouring;
        m_simplification = simplification;
        m_checkpoints = checkpoints;
    }

    internal UInt128 Sampling => RunningHash(code: m_sampling);
    internal UInt128 Contouring => RunningHash(code: m_contouring);
    internal UInt128 Simplification => RunningHash(code: m_simplification);
    internal UInt128 Checkpoints => RunningHash(code: m_checkpoints);

    private static UInt128 RunningHash(Puck.Assets.CodeIdentity? code) => ((code is null) ? 0
        : SdfMeshBakeIdentity.Fold(code: code.Hash, applied: Puck.Abstractions.CodeRevision.AppliedTo(reads: code.Reads)));

    /// <summary>Gets the running build's bake closure. Each of its closures is remembered for the build
    /// (<see cref="Puck.Assets.CodeIdentity"/>), so a process of a build an earlier one walked walks none of them.</summary>
    public static SdfMeshBakeClosure Current => Running.Value;
    /// <summary>Gets the store entry format tag in the walked build.</summary>
    public string EntryVersion { get; }
    /// <summary>Gets the reachable code identity.</summary>
    public UInt128 Hash => m_code.Hash;
    /// <summary>Gets normalized members and their hashes; walks the closure on first use.</summary>
    public IReadOnlyDictionary<string, UInt128> Members => m_code.Closure.Members;
    /// <summary>Gets the first member reaching each member in the main walk.</summary>
    public IReadOnlyDictionary<string, string> Reasons => m_code.Closure.Reasons;
    /// <summary>Gets the bake and stage walks' hidden members. A member's reason is absent if any walk folded it in.</summary>
    public IReadOnlyDictionary<string, (string Chain, string? Reason)> Hidden {
        get {
            var hidden = new SortedDictionary<string, (string Chain, string? Reason)>(comparer: StringComparer.Ordinal);

            foreach (var code in new[] { m_code, m_sampling, m_contouring, m_checkpoints, m_simplification }) {
                if (code is null) { continue; }
                foreach (var (member, finding) in code.Closure.Hidden) {
                    if (!hidden.TryAdd(key: member, value: finding) && (finding.Reason is null) && (hidden[member].Reason is not null)) {
                        hidden[member] = finding;
                    }
                }
            }
            return hidden;
        }
    }

    /// <summary>Whether the closure reads an updated type.</summary>
    /// <param name="type">The updated type.</param>
    /// <returns>Whether it is read.</returns>
    public bool Reads(Type type) => m_code.Reads(type: type);
    /// <summary>Names the bake's production roots and its stages' roots; nothing is walked until an identity is asked
    /// for, and an identity an earlier process of the same build walked is read back.</summary>
    /// <param name="directory">The deployed build directory.</param>
    /// <param name="reportUnlisted">Whether to report folded hidden members through engine diagnostics.</param>
    /// <returns>The bake closure.</returns>
    public static SdfMeshBakeClosure Of(string directory, bool reportUnlisted = true) {
        var codec = typeof(SdfMeshStoreCodec).FullName!;
        var simplification = typeof(SdfMeshPathBake.SimplificationStage).FullName!.Replace(newChar: '/', oldChar: '+');
        var contourStops = new HashSet<string>(collection: StopTypes, comparer: StringComparer.Ordinal) { simplification };
        (string Assembly, string Type, string? Method)[] sampleRoots = [
            .. SampleInputs,
            ("Puck.SdfVm", typeof(SdfMeshPathBake).FullName!, "SampleInput"),
            ("Puck.SdfVm", typeof(SdfMeshPathBake).FullName!, "SampleFieldInput"),
            ("Puck.SdfVm", typeof(SdfMeshPathBake).FullName!, "GroupInput"),
            ("Puck.SdfVm", typeof(SdfMeshPathBake).FullName!, "CheckpointInput"),
            ("Puck.SdfVm", typeof(SdfMeshStore).FullName!, nameof(SdfMeshStore.TryReadSamples)),
            ("Puck.SdfVm", codec, nameof(SdfMeshStoreCodec.EncodePayload)),
        ];
        var sampling = Puck.Assets.CodeIdentity.Of(directory: directory, neutralHidden: NeutralMembers, reportUnlisted: reportUnlisted, roots: sampleRoots, stopTypes: StopTypes);
        var contouring = Puck.Assets.CodeIdentity.Of(directory: directory, neutralHidden: NeutralMembers, reportUnlisted: reportUnlisted, roots: MeshRoots, stopTypes: contourStops);
        var meshCheckpoints = Puck.Assets.CodeIdentity.Of(directory: directory, stopTypes: StopTypes, roots: [
            ("Puck.SdfVm", codec, nameof(SdfMeshStoreCodec.EncodeExact)),
            ("Puck.SdfVm", codec, nameof(SdfMeshStoreCodec.EncodePayload)),
            ("Puck.SdfVm", typeof(SdfMeshStoreDecoder).FullName!, nameof(SdfMeshStoreDecoder.TryDecode)),
        ], neutralHidden: NeutralMembers, reportUnlisted: reportUnlisted);
        var simplified = Puck.Assets.CodeIdentity.Of(directory: directory, neutralHidden: NeutralMembers, reportUnlisted: reportUnlisted, roots: [
            ("Puck.SdfVm", simplification, null),
        ], stopTypes: StopTypes);

        return new SdfMeshBakeClosure(
            Puck.Assets.CodeIdentity.Of(directory: directory, neutralHidden: NeutralMembers, reportUnlisted: reportUnlisted, roots: BakeRoots, stopTypes: StopTypes), ReadEntryVersion(directory: directory),
            sampling: sampling, contouring: contouring, simplification: simplified, checkpoints: meshCheckpoints);
    }
    /// <summary>Names explicit roots with the bake's transport boundaries and its neutral members.</summary>
    /// <param name="directory">The deployed build directory.</param>
    /// <param name="roots">Assembly, type and method roots.</param>
    /// <param name="reportUnlisted">Whether to report folded hidden members through engine diagnostics.</param>
    /// <returns>The closure.</returns>
    public static SdfMeshBakeClosure Of(string directory, IReadOnlyList<(string Assembly, string Type, string? Method)> roots, bool reportUnlisted = true) =>
        new(Puck.Assets.CodeIdentity.Of(directory: directory, neutralHidden: NeutralMembers, reportUnlisted: reportUnlisted, roots: roots, stopTypes: StopTypes), ReadEntryVersion(directory: directory));

    private static string ReadEntryVersion(string directory) {
        using var modules = Puck.Assets.CodeClosure.ModuleSet.Acquire(directory: directory);

        return SdfMeshStore.VersionText(magic: modules.ReadUInt64Constant(assembly: "Puck.SdfVm", field: "Magic", type: "Puck.SdfVm.SdfMeshStore"));
    }

    /// <summary>Lists added, changed and removed members in ordinal order.</summary>
    /// <param name="members">The current members.</param>
    /// <param name="earlier">The earlier members.</param>
    /// <returns>The changed names.</returns>
    public static IReadOnlyList<string> Changed(IReadOnlyDictionary<string, UInt128> members, IReadOnlyDictionary<string, UInt128> earlier) => Puck.Assets.CodeClosure.Changed(earlier: earlier, members: members);
}
