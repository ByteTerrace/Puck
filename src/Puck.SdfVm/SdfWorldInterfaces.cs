using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>
/// The SDF kernels' pass interfaces (<see cref="SdfKernelInterfaces"/>) as this build's engine binds them: stamped with
/// the instruction set <c>puck shaders generate</c> recorded (<see cref="SdfIsaFingerprint.Value"/>) when it wrote the
/// kernels' declarations, so a host names its instruction set without describing the encoding. A reload holds each
/// kernel to its interface's layout, stamp included (<see cref="SdfKernelSet.LayoutOf"/>,
/// <see cref="SdfWorldPipelines.PrepareReload"/>), and the mesh pass draws with <see cref="Mesh"/>
/// (<see cref="SdfMeshRasterPass"/>).
/// </summary>
public static class SdfWorldInterfaces {
    private static readonly SdfKernelInterfaces Recorded = new(
        fieldStamp: SdfIsaHlsl.StampOf(fingerprint: SdfIsaFingerprint.Field),
        stamp: SdfIsaHlsl.StampOf(fingerprint: SdfIsaFingerprint.Value)
    );
    /// <summary>The software probe trace's generated resource layout.</summary>
    public static ShaderInterfaceLayout ProbeTraceLayout { get; } = new(Recorded.ProbeTrace);
    /// <summary>The background relight's resources.</summary>
    public static ShaderInterfaceLayout ProbeRelightLayout { get; } = new(Recorded.ProbeRelight);
    /// <summary>The ray-query probe trace's resources: <see cref="ProbeTraceLayout"/>'s at the same bindings, and the
    /// scene's top level.</summary>
    public static ShaderInterfaceLayout ProbeTraceRaysLayout { get; } = new(Recorded.ProbeTraceRays);
    /// <summary>The ray-query relight's and camera sample's resources: <see cref="ProbeRelightLayout"/>'s at the same
    /// bindings, and the scene's top level.</summary>
    public static ShaderInterfaceLayout ProbeRelightRaysLayout { get; } = new(Recorded.ProbeRelightRays);
    /// <summary>The shadow block reduction's resources.</summary>
    public static ShaderInterfaceLayout ShadowBlocksLayout { get; } = new(Recorded.ShadowBlocks);
    /// <summary>The shadow window's resources.</summary>
    public static ShaderInterfaceLayout ShadowWindowLayout { get; } = new(Recorded.ShadowWindow);

    /// <summary>Gets the stamp the SDF kernels' interfaces carry for this build's instruction set:
    /// <see cref="SdfIsaHlsl.StampOf"/> of <see cref="SdfIsaFingerprint.Value"/>.</summary>
    public static string Stamp => Recorded.Stamp;
    /// <summary>The camera's optical tail's layout: the bloom filters and the display pass.</summary>
    public static ShaderPipelineParameterLayout OpticsParameters => Recorded.OpticsParameters;
    /// <summary>Gets the stamp the mesh bake's interface carries for this build's field instruction set:
    /// <see cref="SdfIsaHlsl.StampOf"/> of <see cref="SdfIsaFingerprint.Field"/>.</summary>
    public static string FieldStamp => Recorded.FieldStamp;
    /// <summary>Gets <see cref="SdfKernelInterfaces.WorldParameters"/> for this build's instruction set.</summary>
    public static ShaderPipelineParameterLayout WorldParameters => Recorded.WorldParameters;
    /// <summary>Gets <see cref="SdfKernelInterfaces.MeshBakeParameters"/> for this build's field instruction set.</summary>
    public static ShaderPipelineParameterLayout MeshBakeParameters => Recorded.MeshBakeParameters;
    /// <summary>Gets the layout of <see cref="SdfKernelInterfaces.MeshBake"/> for this build's field instruction
    /// set.</summary>
    public static ShaderInterfaceLayout MeshBakeLayout => Recorded.MeshBakeParameters.Layout;
    /// <summary>Gets <see cref="SdfKernelInterfaces.ResolveParameters"/> for this build's instruction set.</summary>
    public static ShaderPipelineParameterLayout ResolveParameters => Recorded.ResolveParameters;
    /// <summary>Gets <see cref="SdfKernelInterfaces.SkyParameters"/> for this build's instruction set.</summary>
    public static ShaderPipelineParameterLayout SkyParameters => Recorded.SkyParameters;
    /// <summary>Gets <see cref="SdfKernelInterfaces.GlassParameters"/> for this build's instruction set.</summary>
    public static ShaderPipelineParameterLayout GlassParameters => Recorded.GlassParameters;
    /// <summary>Gets <see cref="SdfKernelInterfaces.EnvironmentParameters"/> for this build's instruction set.</summary>
    public static ShaderPipelineParameterLayout EnvironmentParameters => Recorded.EnvironmentParameters;
    /// <summary>Gets <see cref="SdfKernelInterfaces.World"/> for this build's instruction set.</summary>
    public static ShaderInterface World => Recorded.World;
    /// <summary>Gets <see cref="SdfKernelInterfaces.Mesh"/>.</summary>
    public static ShaderInterface Mesh => Recorded.Mesh;
    /// <summary>Gets <see cref="SdfKernelInterfaces.WorldLayout"/> for this build's instruction set.</summary>
    public static ShaderInterfaceLayout WorldLayout => Recorded.WorldLayout;
    /// <summary>Gets <see cref="SdfKernelInterfaces.MeshLayout"/>.</summary>
    public static ShaderInterfaceLayout MeshLayout => Recorded.MeshLayout;
    /// <summary>Gets <see cref="SdfKernelInterfaces.Includes"/> for this build's instruction set.</summary>
    public static IReadOnlyList<(string Path, ShaderInterface Interface)> Includes => Recorded.Includes;
}
