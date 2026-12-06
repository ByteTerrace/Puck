using Puck.Abstractions.Gpu;

namespace Puck.World.Tests;

/// <summary>
/// The tables the mesh module (frame/sdf-mesh.hlsli) reads beyond a device probe's own inputs, bound for a probe whose
/// every draw is rigid and unbent. A probe declares them at three consecutive bindings from its <c>first</c>, in this
/// order: <c>sdfMeshPoseTable</c>, read for each draw; <c>sdfMeshPosed</c>, fetched only for a posed draw; and the
/// program words <c>sdfWords</c>, which a bent draw's flow reads. A new table the mesh module reads is added here and
/// in both probes' declarations, so the probes keep compiling against it.
/// </summary>
internal static class MeshModuleStandIns {
    /// <summary>The pose table's word for a rigid draw; <c>SDF_MESH_UNPOSED</c> in isa/sdf-render.hlsli.</summary>
    private const uint Unposed = 0xFFFFFFFFu;

    /// <summary>The layout entries of the three tables, at consecutive bindings from <paramref name="first"/>.</summary>
    /// <param name="first">The binding of <c>sdfMeshPoseTable</c>.</param>
    /// <returns>The pose table's, the posed vertices' and the program words' bindings.</returns>
    public static GpuGroupBinding[] Layout(uint first) => [
        new(binding: first, kind: GpuBindingKind.ReadOnlyBuffer),
        new(binding: (first + 1u), kind: GpuBindingKind.ReadOnlyBuffer),
        new(binding: (first + 2u), kind: GpuBindingKind.ReadOnlyBuffer),
    ];

    /// <summary>
    /// Creates and binds a pose table that marks every draw rigid, a one-pair posed vertex table no draw reads, and one
    /// zero program word, whose header holds no materials, so no draw finds a flow.
    /// </summary>
    /// <param name="first">The binding of <c>sdfMeshPoseTable</c> in <paramref name="set"/>.</param>
    /// <param name="regionWords">The words of the mesh region the draw records sit in, which bounds every record index.</param>
    /// <param name="services">The device whose buffers and bindings are used.</param>
    /// <param name="set">The descriptor set to write.</param>
    /// <returns>The three buffers, which the caller disposes after its dispatch completes.</returns>
    public static IGpuStorageBuffer[] Bind(uint first, int regionWords, GpuDeviceServices services, nint set) {
        var words = Math.Max(1, regionWords);
        var table = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: ((ulong)(words * sizeof(uint))), usage: GpuBufferUsage.Storage);
        var posed = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: (2 * sizeof(uint)), usage: GpuBufferUsage.Storage);
        var program = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: (4 * sizeof(uint)), usage: GpuBufferUsage.Storage);

        table.Write<uint>(data: Enumerable.Repeat(element: Unposed, count: words).ToArray());
        posed.Write<uint>(data: [0u, 0u]);
        program.Write<uint>(data: [0u, 0u, 0u, 0u]);
        services.Bindings.WriteBuffer(binding: first, bufferHandle: table.BufferHandle, bufferSize: table.SizeBytes,
            descriptorSetHandle: set, elementStride: sizeof(uint), kind: GpuBindingKind.ReadOnlyBuffer);
        services.Bindings.WriteBuffer(binding: (first + 1u), bufferHandle: posed.BufferHandle, bufferSize: posed.SizeBytes,
            descriptorSetHandle: set, elementStride: (2 * sizeof(uint)), kind: GpuBindingKind.ReadOnlyBuffer);
        services.Bindings.WriteBuffer(binding: (first + 2u), bufferHandle: program.BufferHandle, bufferSize: program.SizeBytes,
            descriptorSetHandle: set, elementStride: (4 * sizeof(uint)), kind: GpuBindingKind.ReadOnlyBuffer);
        return [table, posed, program];
    }
}
