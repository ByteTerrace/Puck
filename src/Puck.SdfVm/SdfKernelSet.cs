using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The compiled SDF kernels of one backend: each <see cref="SdfKernel"/>'s bytecode, SPIR-V for Vulkan or DXIL for
/// Direct3D 12. <see cref="Load(ShaderTarget)"/> reads the set from the deployed assets, one file a kernel named by
/// <see cref="StemOf"/>, and counts every load into <see cref="LoadWork"/>. Each kernel reads the interface
/// <see cref="LayoutOf"/> names, stamped with the instruction set it was compiled against, and
/// <see cref="InterfaceMismatch"/> holds a kernel's reflected bindings to this host's.
/// </summary>
public sealed class SdfKernelSet {
    /// <summary>The name a counters report heads <see cref="LoadWork"/>'s section with.</summary>
    public const string LoadWorkSourceName = "shaders.sdf-kernels";

    private readonly ReadOnlyMemory<byte>[] m_bytecode;
    private readonly SdfKernelSource?[] m_sources;
    private readonly string?[] m_sourceRefusals;
    private readonly string m_contentKey;

    /// <summary>Initializes a new instance of the <see cref="SdfKernelSet"/> class from each kernel's bytecode and, where
    /// known, the source it was compiled from.</summary>
    /// <param name="bytecode">The bytecode of every kernel in <see cref="Kernels"/> order.</param>
    /// <param name="sources">The source each kernel's bytecode was compiled from in <see cref="Kernels"/> order, an entry
    /// <see langword="null"/> where it is unknown, or <see langword="null"/> when none is known. Only the sources a
    /// specialization recompiles are kept (<see cref="SourceOf"/>).</param>
    /// <param name="sourceRefusals">Why each kernel's source is unknown in <see cref="Kernels"/> order, an entry
    /// <see langword="null"/> where no reason is known, or <see langword="null"/> when none is; kept only for a kernel
    /// whose source is unknown (<see cref="SourceRefusalOf"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="bytecode"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="bytecode"/>, <paramref name="sources"/> or
    /// <paramref name="sourceRefusals"/> does not hold one entry per kernel.</exception>
    public SdfKernelSet(IReadOnlyList<ReadOnlyMemory<byte>> bytecode, IReadOnlyList<SdfKernelSource?>? sources = null, IReadOnlyList<string?>? sourceRefusals = null) {
        ArgumentNullException.ThrowIfNull(argument: bytecode);

        if ((bytecode.Count != Kernels.Count) || ((sources is not null) && (sources.Count != Kernels.Count)) || ((sourceRefusals is not null) && (sourceRefusals.Count != Kernels.Count))) {
            throw new ArgumentException(
                message: $"A kernel set holds one bytecode, one source and one source refusal per kernel, {Kernels.Count}; {bytecode.Count}, {sources?.Count} and {sourceRefusals?.Count} were given.",
                paramName: nameof(bytecode)
            );
        }

        m_bytecode = [.. bytecode];
        m_sources = new SdfKernelSource?[Kernels.Count];
        m_sourceRefusals = new string?[Kernels.Count];

        foreach (var kernel in SdfShadeKernels.Specialized) {
            m_sources[(int)kernel] = sources?[(int)kernel];
            m_sourceRefusals[(int)kernel] = ((m_sources[(int)kernel] is null) ? sourceRefusals?[(int)kernel] : null);
        }

        m_contentKey = Puck.Abstractions.Gpu.GpuPipelineCacheStore.ContentKeyOf(parts: m_bytecode);
    }

    /// <summary>Gets every kernel, in pipeline order.</summary>
    public static IReadOnlyList<SdfKernel> Kernels { get; } = Enum.GetValues<SdfKernel>();

    /// <summary>Returns the precompiled resolve whose stationary layout matches the graph's storage.</summary>
    /// <param name="windowWords">The history window's words per output pixel.</param>
    /// <returns>The on-demand kernel matching that layout.</returns>
    public static SdfKernel ResolveOf(ulong windowWords) => windowWords switch {
        SdfWorldPackage.CompactHistoryWindowWords => SdfKernel.ResolveCompact,
        SdfWorldPackage.HistoryWindowWords => SdfKernel.Resolve,
        _ => throw new ArgumentOutOfRangeException(nameof(windowWords)),
    };

    /// <summary>The deployed kernel tree (<c>Assets/Shaders/Sdf</c> next to the application, where the <c>Puck.SdfVm</c>
    /// reference copies the bytecode its build compiles; the bytecode is a build product, never tracked in git). A source
    /// checkout's tree is <c>src/Puck.SdfVm/Assets/Shaders/Sdf</c>, whose build writes the bytecode in place.</summary>
    public static string DeployedTree => Path.Combine(
        path1: AppContext.BaseDirectory,
        path2: "Assets",
        path3: "Shaders",
        path4: "Sdf"
    );
    /// <summary>Returns the kernel tree a source checkout carries, whose build writes the bytecode in place beside the
    /// sources.</summary>
    /// <param name="checkout">The checkout's root directory.</param>
    /// <returns>The checkout's <c>src/Puck.SdfVm/Assets/Shaders/Sdf</c>.</returns>
    public static string SourceTree(string checkout) => Path.Combine(checkout, "src", "Puck.SdfVm", "Assets", "Shaders", "Sdf");
    /// <summary>The standard deploy location of the pass entry points' bytecode, the deployed tree's passes directory
    /// (<see cref="PassesDirectory(string)"/>) — <see cref="Load(ShaderTarget)"/>'s default directory, exposed for callers that
    /// load an individual stage directly (the mesh raster pass's stages, the shared <c>fullscreen.vert</c> vertex stage a
    /// 2D overlay decorator reuses) rather than the whole kernel set.</summary>
    public static string DefaultDirectory => PassesDirectory(tree: DeployedTree);

    /// <summary>Gets the kind counting kernel-set loads: one per <see cref="Load(ShaderTarget, string, WorkCounterSet)"/>
    /// that starts reading, each reading every kernel of one backend.</summary>
    public static WorkKind Loads { get; } = new(name: "shaders.sdf-kernels.loads", unit: "count", workClass: WorkClass.PerBackendDeterministic);
    /// <summary>Gets the kind counting the bytecode bytes those loads read; SPIR-V and DXIL sets differ in size, so it
    /// is compared within one backend only.</summary>
    public static WorkKind BytecodeBytes { get; } = new(name: "shaders.sdf-kernels.bytecode-bytes", unit: "bytes", workClass: WorkClass.PerBackendDeterministic);

    /// <summary>Gets the process's kernel-set load counts, which <see cref="Load(ShaderTarget)"/> and
    /// <see cref="Load(ShaderTarget, string)"/> count into and a host registers as its <see cref="LoadWorkSourceName"/>
    /// source. Counts only go up, and any thread may load.</summary>
    public static WorkCounterSet LoadWork =>
        LoadCounts.Process;

    /// <summary>Gets a kernel's bytecode.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The bytecode.</returns>
    public ReadOnlyMemory<byte> this[SdfKernel kernel] => m_bytecode[((int)kernel)];
    /// <summary>Returns the source a kernel's bytecode was compiled from, which only replacing that bytecode replaces
    /// (<see cref="With"/>). Only the kernels a specialization recompiles (<see cref="SdfShadeKernels.Specialized"/>) keep
    /// one.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The source, or <see langword="null"/> when it is unknown: the bytecode arrived without its source, or the
    /// kernel keeps none.</returns>
    public SdfKernelSource? SourceOf(SdfKernel kernel) => m_sources[((int)kernel)];
    /// <summary>Returns why a kernel's source is unknown: the refusal its load met reading the source beside the bytecode
    /// (<see cref="Load(ShaderTarget, string, WorkCounterSet)"/>), which a specialization's refusal names.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The reason, or <see langword="null"/> when the source is known or no reason is.</returns>
    public string? SourceRefusalOf(SdfKernel kernel) => m_sourceRefusals[((int)kernel)];

    /// <summary>Returns the file stem a kernel's bytecode ships under, completed by the backend's extension: the one
    /// spelling of each kernel's name, which its pipeline carries too.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The stem, such as <c>sdf-world-surface</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kernel"/> names no kernel.</exception>
    public static string StemOf(SdfKernel kernel) => kernel switch {
        SdfKernel.ProbeTrace => "sdf-probe-trace",
        SdfKernel.ProbeRelight => "sdf-probe-relight",
        SdfKernel.ProbeCombine => "sdf-probe-combine",
        SdfKernel.ProbeSelect => "sdf-probe-select",
        SdfKernel.ProbeCameraSample => "sdf-probe-camera-sample",
        SdfKernel.ProbeCache => "sdf-probe-cache",
        SdfKernel.ProbeCompact => "sdf-probe-compact",
        SdfKernel.ProbeLights => "sdf-probe-lights",
        SdfKernel.ProbeTraceRays => "sdf-probe-trace-rays",
        SdfKernel.ProbeRelightRays => "sdf-probe-relight-rays",
        SdfKernel.ProbeCameraSampleRays => "sdf-probe-camera-sample-rays",
        SdfKernel.MeshBakeMask => "sdf-mesh-bake-mask",
        SdfKernel.MeshBake => "sdf-mesh-bake",
        SdfKernel.MeshBakeGradient => "sdf-mesh-bake-gradient",
        SdfKernel.MeshBakeSurface => "sdf-mesh-bake-surface",
        SdfKernel.MeshBakeCrossings => "sdf-mesh-bake-crossings",
        SdfKernel.MeshBakeContour => "sdf-mesh-bake-contour",
        SdfKernel.ShadowBlocks => "sdf-shadow-blocks",
        SdfKernel.ShadowWindow => "sdf-shadow-window",
        SdfKernel.MeshPose => "sdf-mesh-pose",
        SdfKernel.MeshStill => "sdf-mesh-still",
        SdfKernel.MeshPyramid => "sdf-mesh-pyramid",
        SdfKernel.Surface => "sdf-world-surface",
        SdfKernel.DrawThinning => "sdf-world-draw-thinning",
        SdfKernel.ViewsProbes => "sdf-world-views-probes",
        SdfKernel.ViewsProbeGathers => "sdf-world-views-probe-gathers",
        SdfKernel.GlassProbes => "sdf-glass-probes",
        SdfKernel.GlassProbeGathers => "sdf-glass-probe-gathers",
        SdfKernel.ViewsReflections => "sdf-world-views-reflections",
        SdfKernel.ViewsReflectionsTiles => "sdf-world-views-reflections-tiles",
        SdfKernel.ViewsReflectionsAnswer => "sdf-world-views-reflections-answer",
        SdfKernel.Views => "sdf-world-views",
        SdfKernel.ViewsPlain => "sdf-world-views-plain",
        SdfKernel.ViewsFilter => "sdf-world-views-filter",
        SdfKernel.ViewsBins => "sdf-world-views-bins",
        SdfKernel.ViewsShade => "sdf-world-views-shade",
        SdfKernel.ViewsShadePlain => "sdf-world-views-shade-plain",
        SdfKernel.FieldView => "sdf-world-field",
        SdfKernel.Sky => "sdf-sky-runs",
        SdfKernel.Composite => "sdf-composite",
        SdfKernel.CompositeSurvey => "sdf-composite-survey",
        SdfKernel.CompositeOrdinary => "sdf-composite-ordinary",
        SdfKernel.CompositeDeferred => "sdf-composite-deferred",
        SdfKernel.Particles => "sdf-particles",
        SdfKernel.ParticlesPlain => "sdf-particles-plain",
        SdfKernel.Glass => "sdf-glass",
        SdfKernel.GlassPlain => "sdf-glass-plain",
        SdfKernel.GlassTiles => "sdf-glass-tiles",
        SdfKernel.GlassReflections => "sdf-glass-reflections",
        SdfKernel.BloomDown => "sdf-bloom-down",
        SdfKernel.BloomUp => "sdf-bloom-up",
        SdfKernel.Display => "sdf-display",
        SdfKernel.SkyEnvironment => "sdf-sky-environment",
        SdfKernel.SkyEnvironmentReduce => "sdf-sky-environment-reduce",
        SdfKernel.SkyEnvironmentPublish => "sdf-sky-environment-publish",
        SdfKernel.ScreenEmission => "sdf-screen-emission",
        SdfKernel.Resolve => "sdf-resolve",
        SdfKernel.ResolveCompact => "sdf-resolve-compact",
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(kernel), actualValue: kernel, message: "Not an SDF kernel."),
    };
    /// <summary>Returns the optional device capabilities a kernel variant depends on (<see cref="GpuOptionalCapabilities"/>):
    /// a pipeline set builds it only on a device created with every one (<see cref="GpuDeviceCapabilities.Has"/>), and
    /// its caller takes the path it replaces wherever the set lacks it (<see cref="SdfWorldPipelines.Leases"/>). Every
    /// kernel ships on every machine, since compiling one needs no device.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The capabilities, or <see cref="GpuOptionalCapabilities.None"/> for a kernel every device runs.</returns>
    public static GpuOptionalCapabilities RequiresOf(SdfKernel kernel) => kernel switch {
        SdfKernel.ProbeTraceRays or SdfKernel.ProbeRelightRays or SdfKernel.ProbeCameraSampleRays => GpuOptionalCapabilities.RayQuery,
        _ => GpuOptionalCapabilities.None,
    };
    /// <summary>Returns the ray-query variant of a probe kernel that traces rays, the kernel it replaces where the device
    /// runs it (<see cref="RequiresOf"/>).</summary>
    /// <param name="kernel">The software kernel.</param>
    /// <returns>The variant, or <paramref name="kernel"/> itself for a kernel that traces no ray.</returns>
    public static SdfKernel RaysOf(SdfKernel kernel) => kernel switch {
        SdfKernel.ProbeTrace => SdfKernel.ProbeTraceRays,
        SdfKernel.ProbeRelight => SdfKernel.ProbeRelightRays,
        SdfKernel.ProbeCameraSample => SdfKernel.ProbeCameraSampleRays,
        _ => kernel,
    };
    /// <summary>Returns the layout of the interface a kernel reads: reconstruction's
    /// (<see cref="SdfWorldInterfaces.ResolveParameters"/>), the sky's and composite's
    /// (<see cref="SdfWorldInterfaces.SkyParameters"/>), the environment map's and its reduction's
    /// (<see cref="SdfWorldInterfaces.EnvironmentParameters"/>), the mesh bake's mask's and sampler's
    /// (<see cref="SdfWorldInterfaces.MeshBakeLayout"/>, stamped with the field's instruction set alone), or every other
    /// native per-view dispatch's (<see cref="SdfWorldInterfaces.WorldLayout"/>), each stamped with this host's
    /// instruction set.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The layout.</returns>
    public static ShaderInterfaceLayout LayoutOf(SdfKernel kernel) =>
        kernel switch {
            SdfKernel.ProbeTrace => SdfWorldInterfaces.ProbeTraceLayout,
            SdfKernel.ProbeRelight => SdfWorldInterfaces.ProbeRelightLayout,
            SdfKernel.ProbeTraceRays => SdfWorldInterfaces.ProbeTraceRaysLayout,
            SdfKernel.ProbeRelightRays or SdfKernel.ProbeCameraSampleRays => SdfWorldInterfaces.ProbeRelightRaysLayout,
            SdfKernel.ProbeCameraSample or SdfKernel.ProbeSelect or SdfKernel.ProbeCompact or SdfKernel.ProbeCache or SdfKernel.ProbeCombine or SdfKernel.ProbeLights => SdfWorldInterfaces.ProbeRelightLayout,
            SdfKernel.MeshBakeMask or SdfKernel.MeshBake or SdfKernel.MeshBakeGradient or SdfKernel.MeshBakeSurface
                or SdfKernel.MeshBakeCrossings or SdfKernel.MeshBakeContour => SdfWorldInterfaces.MeshBakeLayout,
            SdfKernel.ShadowBlocks => SdfWorldInterfaces.ShadowBlocksLayout,
            SdfKernel.ShadowWindow => SdfWorldInterfaces.ShadowWindowLayout,
            SdfKernel.MeshPose or SdfKernel.MeshStill => SdfWorldInterfaces.MeshLayout,
            SdfKernel.Resolve or SdfKernel.ResolveCompact => SdfWorldInterfaces.ResolveParameters.Layout,
            SdfKernel.Sky or SdfKernel.Composite or SdfKernel.CompositeSurvey or SdfKernel.CompositeOrdinary or SdfKernel.CompositeDeferred or SdfKernel.Particles or SdfKernel.ParticlesPlain => SdfWorldInterfaces.SkyParameters.Layout,
            SdfKernel.Glass or SdfKernel.GlassPlain or SdfKernel.GlassTiles or SdfKernel.GlassReflections => SdfWorldInterfaces.GlassParameters.Layout,
            SdfKernel.BloomDown or SdfKernel.BloomUp or SdfKernel.Display => SdfWorldInterfaces.OpticsParameters.Layout,
            SdfKernel.SkyEnvironment or SdfKernel.SkyEnvironmentReduce or SdfKernel.SkyEnvironmentPublish or SdfKernel.ScreenEmission => SdfWorldInterfaces.EnvironmentParameters.Layout,
            _ => SdfWorldInterfaces.WorldLayout,
        };
    /// <summary>Returns the compute pipeline a kernel is created as: its interface's layout (<see cref="LayoutOf"/>),
    /// named by its stem.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>The pipeline description.</returns>
    public static GpuComputePipelineDescription PipelineOf(SdfKernel kernel) =>
        new(
            Bindings: [],
            Layout: LayoutOf(kernel: kernel).PipelineLayout(stages: GpuShaderStage.Compute),
            Name: StemOf(kernel: kernel),
            PushConstantBinding: null
        );
    /// <summary>Returns why a kernel's compiled bytecode reads something other than this host's interface, or
    /// <see langword="null"/> when it reads that interface: <see cref="ShaderInterfaceLayout.Mismatch"/> against
    /// <see cref="LayoutOf"/>, which refuses a kernel whose pass block carries another instruction set's stamp or none, and
    /// any binding the layout does not place.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="reflected">The bindings its bytecode declares, as <see cref="ShaderBytecodeReflector"/> reads
    /// them.</param>
    /// <returns>The disagreement, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reflected"/> is <see langword="null"/>.</exception>
    public static string? InterfaceMismatch(SdfKernel kernel, IReadOnlyList<ShaderInterfaceBinding> reflected) =>
        LayoutOf(kernel: kernel).Mismatch(reflected: reflected);
    /// <summary>Returns the directory of a kernel tree that holds its pass entry points and their bytecode: the one
    /// statement of where, under a tree, a kernel set loads from.</summary>
    /// <param name="tree">The kernel tree: <see cref="DeployedTree"/> or a source checkout's.</param>
    /// <returns>The tree's <c>passes</c> directory.</returns>
    public static string PassesDirectory(string tree) => Path.Combine(
        path1: tree,
        path2: "passes"
    );
    /// <summary>Loads the kernel set from the standard deploy location (<see cref="DefaultDirectory"/>).</summary>
    /// <param name="target">The backend's shader target: its compiled-kernel extension names the bytecode loaded.</param>
    /// <returns>The loaded kernel set.</returns>
    public static SdfKernelSet Load(ShaderTarget target) =>
        Load(
            target: target,
            directory: DefaultDirectory
        );
    /// <summary>Loads the kernel set from an explicit directory (for hosts with a non-standard asset layout).</summary>
    /// <param name="target">The backend's shader target: its compiled-kernel extension names the bytecode loaded.</param>
    /// <param name="directory">The directory holding the compiled <c>sdf-*.comp</c> kernels.</param>
    /// <returns>The loaded kernel set.</returns>
    public static SdfKernelSet Load(ShaderTarget target, string directory) =>
        Load(
            target: target,
            directory: directory,
            work: LoadWork
        );
    /// <summary>Loads the kernel set from an explicit directory, counting the load and the bytes it read into
    /// <paramref name="work"/> rather than the process's <see cref="LoadWork"/>.</summary>
    /// <param name="target">The backend's shader target: its compiled-kernel extension names the bytecode loaded.</param>
    /// <param name="directory">The directory holding the compiled <c>sdf-*.comp</c> kernels.</param>
    /// <param name="work">The counts the load adds to; it must count <see cref="Loads"/> and <see cref="BytecodeBytes"/>.</param>
    /// <returns>The loaded kernel set.</returns>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is
    /// empty, or <paramref name="work"/> does not count <see cref="Loads"/> and <see cref="BytecodeBytes"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">A kernel file is missing or cannot be read.</exception>
    public static SdfKernelSet Load(ShaderTarget target, string directory, WorkCounterSet work) {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(work);

        work.Count(kind: Loads);

        var bytecode = new ReadOnlyMemory<byte>[Kernels.Count];

        foreach (var kernel in Kernels) {
            var path = target.DeployedPath(directory: directory, stage: "comp", stem: StemOf(kernel: kernel));

            // A Windows development build of one project ships DXIL alone (build/Shaders.targets).
            if ((target == ShaderTarget.Spirv) && !File.Exists(path: path)) {
                throw new FileNotFoundException(
                    fileName: path,
                    message: $"The Vulkan kernel '{path}' is missing: a Windows development build ships Direct3D 12 kernels alone. Build with -p:PuckShaderSpirvEnabled=true (or build the solution) to run on Vulkan."
                );
            }

            var bytes = File.ReadAllBytes(path: path);

            work.Add(
                amount: bytes.LongLength,
                kind: BytecodeBytes
            );
            bytecode[((int)kernel)] = bytes;
        }

        // The build publishes each kernel's source beside its bytecode; read together, the source describes the bytecode.
        // A source that cannot be read leaves the kernel interpreted, and its refusal travels with the set, so every
        // specialization refused for it names why.
        var sources = new SdfKernelSource?[Kernels.Count];
        var refusals = new string?[Kernels.Count];

        foreach (var kernel in SdfShadeKernels.Specialized) {
            try {
                sources[((int)kernel)] = SdfKernelSource.Read(directory: directory, kernel: kernel);
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ShaderClosureRefusedException) {
                refusals[((int)kernel)] = exception.Message;
            }
        }

        return new SdfKernelSet(bytecode: bytecode, sourceRefusals: refusals, sources: sources);
    }
    /// <summary>Returns the kernel set's content key: a hash over every kernel's bytecode, in <see cref="Kernels"/> order.
    /// A host keys its persistent pipeline cache by it (<see cref="Puck.Abstractions.Gpu.GpuPipelineCacheStore"/>), so a
    /// changed kernel starts a new cache file.</summary>
    /// <returns>A lowercase 16-digit hexadecimal key.</returns>
    public string ContentKey() => m_contentKey;
    /// <summary>Returns a copy of the set with one kernel's bytecode replaced, together with the source it describes.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="bytecode">Its new bytecode.</param>
    /// <param name="source">The source the new bytecode was compiled from, or <see langword="null"/> when it is unknown;
    /// the replaced bytecode's source never survives it.</param>
    /// <returns>The new set.</returns>
    public SdfKernelSet With(SdfKernel kernel, ReadOnlyMemory<byte> bytecode, SdfKernelSource? source = null) {
        var copy = m_bytecode.ToArray();
        var sources = m_sources.ToArray();
        var refusals = m_sourceRefusals.ToArray();

        copy[((int)kernel)] = bytecode;
        sources[((int)kernel)] = source;
        refusals[((int)kernel)] = null;

        return new SdfKernelSet(bytecode: copy, sourceRefusals: refusals, sources: sources);
    }

    // A nested holder initializes after every kind above, whatever order the members are declared in.
    private static class LoadCounts {
        internal static readonly WorkCounterSet Process = new(
            kinds: [Loads, BytecodeBytes],
            name: LoadWorkSourceName
        );
    }
}
