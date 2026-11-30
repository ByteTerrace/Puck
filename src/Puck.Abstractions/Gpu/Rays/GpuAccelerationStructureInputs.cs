namespace Puck.Abstractions.Gpu;

/// <summary>Which level of the two-level hierarchy a GPU's ray hardware walks an acceleration structure is.</summary>
public enum GpuAccelerationStructureLevel {
    /// <summary>A bottom level: one geometry's triangles, in the geometry's own frame.</summary>
    Bottom,
    /// <summary>A top level: instances, each a bottom level under a transform.</summary>
    Top,
}

/// <summary>
/// What one acceleration-structure build reads, as both backends describe it to their drivers: one opaque triangle
/// geometry for a bottom level, or an array of instance records for a top level. Every bottom level Puck builds holds
/// one geometry of signed-normalized 16-bit positions (<c>R16G16B16A16_SNORM</c>, four components a vertex, the fourth
/// ignored), placed in the geometry's frame by a 3x4 row-major float transform, and 32-bit indices, all read in place from
/// a buffer created with <see cref="GpuBufferUsage.AccelerationStructureInput"/>; it is built for fast tracing and
/// compaction, since a baked geometry never changes. Both formats are ones every ray-tracing device must take as
/// acceleration-structure vertices on both backends. A top level is built for fast tracing from instance records
/// <see cref="GpuAccelerationStructureInstance.Write"/> wrote, rebuilt whole when its scene changes.
/// </summary>
/// <param name="Level">The level built.</param>
/// <param name="Source">The buffer the build reads: the vertices, indices and transform of a bottom level, the instance
/// records of a top level.</param>
/// <param name="VertexOffsetBytes">The byte offset of a bottom level's first vertex in <paramref name="Source"/>; each
/// vertex starts with four signed-normalized 16-bit components, the fourth ignored.</param>
/// <param name="VertexStrideBytes">The bytes from one vertex to the next; a multiple of four.</param>
/// <param name="VertexCount">The vertices an index may name.</param>
/// <param name="IndexOffsetBytes">The byte offset of a bottom level's first 32-bit index in <paramref name="Source"/>,
/// a multiple of four, three a triangle, each naming a vertex from <paramref name="VertexOffsetBytes"/>.</param>
/// <param name="Count">The triangles of a bottom level, or the instances of a top level.</param>
/// <param name="InstanceOffsetBytes">The byte offset of a top level's first instance record in
/// <paramref name="Source"/>, a multiple of 16.</param>
/// <param name="TransformOffsetBytes">The byte offset in <paramref name="Source"/> of the 3x4 row-major float transform
/// that places a bottom level's vertices in its geometry's frame, a multiple of 16; its first three columns must form an
/// invertible matrix, as Vulkan requires of <c>VkTransformMatrixKHR</c>.</param>
public readonly record struct GpuAccelerationStructureInputs(
    GpuAccelerationStructureLevel Level,
    IGpuBuffer Source,
    uint Count,
    ulong VertexOffsetBytes = 0UL,
    uint VertexStrideBytes = 0U,
    uint VertexCount = 0U,
    ulong IndexOffsetBytes = 0UL,
    ulong InstanceOffsetBytes = 0UL,
    ulong TransformOffsetBytes = 0UL
) {
    /// <summary>The byte alignment a bottom level's transform needs on both backends.</summary>
    public const ulong TransformAlignmentBytes = 16UL;

    /// <summary>Returns a bottom level's inputs over one triangle geometry.</summary>
    /// <param name="source">The buffer holding the vertices, indices and transform.</param>
    /// <param name="vertexOffsetBytes">The byte offset of the first vertex.</param>
    /// <param name="vertexStrideBytes">The bytes from one vertex to the next.</param>
    /// <param name="vertexCount">The vertices an index may name.</param>
    /// <param name="indexOffsetBytes">The byte offset of the first index.</param>
    /// <param name="triangleCount">The triangles, three indices each.</param>
    /// <param name="transformOffsetBytes">The byte offset of the vertices' 3x4 transform, a multiple of
    /// <see cref="TransformAlignmentBytes"/>.</param>
    /// <returns>The inputs.</returns>
    /// <exception cref="ArgumentException"><paramref name="transformOffsetBytes"/> is not a multiple of
    /// <see cref="TransformAlignmentBytes"/>.</exception>
    public static GpuAccelerationStructureInputs Triangles(IGpuBuffer source, ulong vertexOffsetBytes, uint vertexStrideBytes, uint vertexCount, ulong indexOffsetBytes, uint triangleCount, ulong transformOffsetBytes) {
        if ((transformOffsetBytes % TransformAlignmentBytes) != 0UL) {
            throw new ArgumentException(message: $"A bottom level's transform lies at a multiple of {TransformAlignmentBytes} bytes; {transformOffsetBytes} is not one.", paramName: nameof(transformOffsetBytes));
        }

        return new(Count: triangleCount, IndexOffsetBytes: indexOffsetBytes, Level: GpuAccelerationStructureLevel.Bottom, Source: source,
            TransformOffsetBytes: transformOffsetBytes, VertexCount: vertexCount, VertexOffsetBytes: vertexOffsetBytes, VertexStrideBytes: vertexStrideBytes);
    }
    /// <summary>Returns a top level's inputs over an array of instance records.</summary>
    /// <param name="source">The buffer holding the records.</param>
    /// <param name="instanceOffsetBytes">The byte offset of the first record.</param>
    /// <param name="instanceCount">The records.</param>
    /// <returns>The inputs.</returns>
    public static GpuAccelerationStructureInputs Instances(IGpuBuffer source, ulong instanceOffsetBytes, uint instanceCount) =>
        new(Count: instanceCount, InstanceOffsetBytes: instanceOffsetBytes, Level: GpuAccelerationStructureLevel.Top, Source: source);
}

/// <summary>What a build needs, as its driver reports it before the build: the structure's size and the scratch the
/// build works in.</summary>
/// <param name="StructureBytes">The bytes the built structure may occupy; a compacted copy is usually smaller.</param>
/// <param name="ScratchBytes">The bytes of scratch the build writes, with any slack the backend rounds the scratch's
/// address up within.</param>
public readonly record struct GpuAccelerationStructureSizes(ulong StructureBytes, ulong ScratchBytes);
