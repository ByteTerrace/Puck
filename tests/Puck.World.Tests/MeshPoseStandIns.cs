using Puck.Abstractions.Gpu;

namespace Puck.World.Tests;

/// <summary>
/// The pose tables a device probe binds when every draw it resolves is rigid: the mesh module (frame/sdf-mesh.hlsli)
/// reads <c>sdfMeshPoseTable</c> for each draw and fetches <c>sdfMeshPosed</c> only for a posed one.
/// </summary>
internal static class MeshPoseStandIns {
    /// <summary>The pose table's word for a rigid draw; <c>SDF_MESH_UNPOSED</c> in isa/sdf-render.hlsli.</summary>
    private const uint Unposed = 0xFFFFFFFFu;

    /// <summary>Creates and binds a pose table that marks every draw rigid, and a one-pair posed vertex table no draw reads.</summary>
    /// <param name="posedBinding">The binding of <c>sdfMeshPosed</c> in <paramref name="set"/>.</param>
    /// <param name="poseTableBinding">The binding of <c>sdfMeshPoseTable</c> in <paramref name="set"/>.</param>
    /// <param name="regionWords">The words of the mesh region the draw records sit in, which bounds every record index.</param>
    /// <param name="services">The device whose buffers and bindings are used.</param>
    /// <param name="set">The descriptor set to write.</param>
    /// <returns>The two buffers, which the caller disposes after its dispatch completes.</returns>
    public static IGpuStorageBuffer[] Bind(uint posedBinding, uint poseTableBinding, int regionWords, GpuDeviceServices services, nint set) {
        var words = Math.Max(1, regionWords);
        var table = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: ((ulong)(words * sizeof(uint))), usage: GpuBufferUsage.Storage);
        var posed = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: (2 * sizeof(uint)), usage: GpuBufferUsage.Storage);

        table.Write<uint>(data: Enumerable.Repeat(element: Unposed, count: words).ToArray());
        posed.Write<uint>(data: [0u, 0u]);
        services.Bindings.WriteBuffer(binding: poseTableBinding, bufferHandle: table.BufferHandle, bufferSize: table.SizeBytes,
            descriptorSetHandle: set, elementStride: sizeof(uint), kind: GpuBindingKind.ReadOnlyBuffer);
        services.Bindings.WriteBuffer(binding: posedBinding, bufferHandle: posed.BufferHandle, bufferSize: posed.SizeBytes,
            descriptorSetHandle: set, elementStride: (2 * sizeof(uint)), kind: GpuBindingKind.ReadOnlyBuffer);
        return [table, posed];
    }
}
