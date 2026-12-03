namespace Puck.Abstractions.Gpu;

/// <summary>
/// Records compute and graphics commands into a command buffer of the device the recorder was obtained from. No
/// barrier is implied: the caller records every image-layout, buffer and memory barrier its accesses need, and the
/// <see cref="GpuImageLayout"/>, <see cref="GpuStage"/> and <see cref="GpuAccess"/> values map to each
/// backend's native synchronization.
/// </summary>
public interface IGpuRecorder {
    /// <summary>Begins recording into a command buffer, discarding what it recorded before.</summary>
    /// <param name="commandBufferHandle">The command buffer, from an <see cref="IGpuCommandPool"/>.</param>
    void BeginCommandBuffer(nint commandBufferHandle);
    /// <summary>Ends recording of a command buffer.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    void EndCommandBuffer(nint commandBufferHandle);
    /// <summary>Opens a named debug-marker group scoping the commands recorded until the matching
    /// <see cref="EndDebugGroup"/>, which GPU capture tools show as a labeled scope. It maps to
    /// <c>vkCmdBeginDebugUtilsLabelEXT</c> and a Direct3D 12 PIX event, recorded only on a device that names its objects
    /// (<see cref="GpuDeviceOptions.NameObjects"/>: a debug-layers or capture-tool run), is a no-op otherwise and when the
    /// backend's debug-label facility is unavailable, and records no GPU work.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="label">The non-empty capture-tool label.</param>
    void BeginDebugGroup(nint commandBufferHandle, string label);
    /// <summary>Closes the most recently opened <see cref="BeginDebugGroup"/> on the command buffer.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    void EndDebugGroup(nint commandBufferHandle);
    /// <summary>Begins a framebuffer's render pass. Each attachment is cleared, loaded or discarded as the pass
    /// declares, a depth attachment clearing to its <see cref="GpuDepthAttachment.ClearDepth"/>; a clear covers
    /// <paramref name="area"/> and leaves the pixels outside it as they were. The viewport and scissor cover
    /// <paramref name="area"/> with clip-space +y at its top edge.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="framebuffer">The framebuffer, from the same device's <see cref="IGpuRenderPassFactory"/>.</param>
    /// <param name="area">The pixels the pass draws, inside the framebuffer's extent, or <see langword="null"/> for the
    /// whole extent. A later <see cref="SetScissor"/> narrows the scissor within it.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="area"/> is empty or reaches outside the
    /// framebuffer.</exception>
    void BeginRenderPass(nint commandBufferHandle, IGpuFramebuffer framebuffer, GpuPixelRect? area = null);
    /// <summary>Ends the current render pass.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    void EndRenderPass(nint commandBufferHandle);
    /// <summary>Binds a pipeline to its bind point.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bindPoint">The bind point: <see cref="GpuBindPoint.Graphics"/> for an <see cref="IGpuPipeline"/>,
    /// <see cref="GpuBindPoint.Compute"/> for an <see cref="IGpuComputePipeline"/>.</param>
    /// <param name="pipelineHandle">The pipeline's <c>Handle</c>.</param>
    void BindPipeline(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineHandle);
    /// <summary>Binds a descriptor set at a group of a bind point. On Vulkan the group is the set number
    /// (<c>firstSet</c>); on Direct3D 12 a group's set sets the group's view table and then its sampler table, at the
    /// root parameter indices <c>DirectXRootLayout.Plan</c> gave the pipeline, and a set of any other pipeline sets its
    /// one descriptor table. A set binds only at its own group (<see cref="IGpuBindings.AllocateSet"/>): any other
    /// group is refused by name.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bindPoint">The bind point of the pipeline the set is read by.</param>
    /// <param name="pipelineLayoutHandle">That pipeline's layout.</param>
    /// <param name="group">The group the set is bound at: its ordinal for a group's set, zero for a set of a pipeline
    /// created without a layout description.</param>
    /// <param name="descriptorSetHandle">The descriptor set, allocated against that layout.</param>
    /// <exception cref="InvalidOperationException">The set belongs to another group, or the pipeline has no such
    /// group.</exception>
    void BindDescriptorSet(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, uint group, nint descriptorSetHandle);
    /// <summary>Records an update of a range of a bind point's push-constant block.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bindPoint">The bind point of the pipeline the range is read by.</param>
    /// <param name="pipelineLayoutHandle">That pipeline's layout.</param>
    /// <param name="stageFlags">The defined shader stages that read the range, as the layout declares them.</param>
    /// <param name="offset">The byte offset, a multiple of four.</param>
    /// <param name="data">The non-empty payload, a multiple of four bytes.</param>
    void PushConstants(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint offset, ReadOnlySpan<byte> data);
    /// <summary>Records an update of the push index: the one little-endian word a layout pushes at offset zero
    /// (<see cref="GpuPipelineLayoutDescription.PushIndexBytes"/>), through <see cref="PushConstants"/>.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bindPoint">The bind point of the pipeline the index is read by.</param>
    /// <param name="pipelineLayoutHandle">That pipeline's layout.</param>
    /// <param name="stageFlags">The defined shader stages that read the index, as the layout declares them.</param>
    /// <param name="index">The index.</param>
    void PushIndex(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint index) {
        Span<byte> data = stackalloc byte[sizeof(uint)];

        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination: data, value: index);
        PushConstants(bindPoint: bindPoint, commandBufferHandle: commandBufferHandle, data: data, offset: 0, pipelineLayoutHandle: pipelineLayoutHandle, stageFlags: stageFlags);
    }
    /// <summary>Records one step of a compute kernel whose push index chooses its work: the index, read by the compute
    /// stage (<see cref="PushIndex"/>), then a dispatch of the given groups (<see cref="Dispatch"/>).</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="pipelineLayoutHandle">The bound compute pipeline's layout.</param>
    /// <param name="index">The index.</param>
    /// <param name="groupCountX">The X group count.</param>
    /// <param name="groupCountY">The Y group count.</param>
    /// <param name="groupCountZ">The Z group count.</param>
    void DispatchStep(nint commandBufferHandle, nint pipelineLayoutHandle, uint index, uint groupCountX, uint groupCountY = 1u, uint groupCountZ = 1u) {
        PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBufferHandle, index: index, pipelineLayoutHandle: pipelineLayoutHandle, stageFlags: GpuShaderStage.Compute);
        Dispatch(commandBufferHandle: commandBufferHandle, groupCountX: groupCountX, groupCountY: groupCountY, groupCountZ: groupCountZ);
    }
    /// <summary>Binds a geometry buffer's vertices at vertex binding 0.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The <see cref="IGpuBuffer.BufferHandle"/> of a buffer created with
    /// <see cref="GpuBufferUsage.Vertex"/>.</param>
    /// <param name="sizeBytes">The bytes of the buffer the draw may read.</param>
    /// <param name="strideBytes">The bytes between consecutive vertices, as the pipeline's
    /// <see cref="GpuVertexInputLayout.StrideBytes"/> declares.</param>
    void BindVertexBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, uint strideBytes);
    /// <summary>Binds a range of a geometry buffer as the indices the next indexed draw reads.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The <see cref="IGpuBuffer.BufferHandle"/> of a buffer created with
    /// <see cref="GpuBufferUsage.Index"/>.</param>
    /// <param name="offsetBytes">The byte offset of the first index, a multiple of four.</param>
    /// <param name="sizeBytes">The bytes of indices from that offset.</param>
    /// <param name="format">The width of each index.</param>
    void BindIndexBuffer(nint commandBufferHandle, nint bufferHandle, ulong offsetBytes, ulong sizeBytes, GpuIndexFormat format);
    /// <summary>Narrows the scissor of the current render pass to a rectangle.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="rect">The rectangle, in the framebuffer's pixels.</param>
    void SetScissor(nint commandBufferHandle, GpuPixelRect rect);
    /// <summary>Records a non-indexed draw.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="parameters">The validated draw counts and offsets.</param>
    void Draw(nint commandBufferHandle, in GpuDrawParameters parameters);
    /// <summary>Records a draw of one instance of the triangle list the bound indices name, in index order, starting at
    /// the first bound index.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="indexCount">The number of indices drawn; positive.</param>
    void DrawIndexed(nint commandBufferHandle, uint indexCount);
    /// <summary>Records a compute dispatch.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="groupCountX">The X group count.</param>
    /// <param name="groupCountY">The Y group count.</param>
    /// <param name="groupCountZ">The Z group count.</param>
    void Dispatch(nint commandBufferHandle, uint groupCountX, uint groupCountY, uint groupCountZ);
    /// <summary>Records an indirect compute dispatch whose (x, y, z) group counts the GPU reads from three consecutive
    /// <see langword="uint"/>s of an argument buffer, the layout of both Vulkan's <c>VkDispatchIndirectCommand</c> and
    /// Direct3D 12's <c>D3D12_DISPATCH_ARGUMENTS</c>.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="argumentBufferHandle">The argument buffer, created with <see cref="GpuBufferUsage.Indirect"/>.</param>
    /// <param name="argumentBufferOffset">The byte offset of the three group counts.</param>
    void DispatchIndirect(nint commandBufferHandle, nint argumentBufferHandle, ulong argumentBufferOffset);

    /// <summary>Records a counted indirect draw: up to <paramref name="maxDrawCount"/> indexed draws whose arguments the
    /// GPU reads from consecutive <see cref="GpuDrawIndirectCommand"/> records of an argument buffer, as many as the
    /// <see langword="uint"/> at <paramref name="countBufferOffset"/> of a count buffer holds, each reading 32-bit indices
    /// from the index buffer bound last (<see cref="BindIndexBuffer"/>, <see cref="GpuIndexFormat.UInt32"/>) from its
    /// record's first index on. A vertex stage receives each index as its vertex id. Each record's identity reaches the
    /// vertex stage through root constants on Direct3D 12. Vulkan pushes the first record's index, and the vertex stage
    /// reads the argument buffer at that base plus <c>DrawIndex</c>. When native counting is unavailable, Vulkan issues
    /// every initialized record up to <paramref name="maxDrawCount"/>, one native call per record; rejected records must
    /// be empty. Arguments reach indirect-command and vertex-shader read access through the caller's
    /// <see cref="TransitionBuffer"/>; counts reach indirect-command read access; the indices reach
    /// <see cref="GpuAccess.IndexRead"/> at <see cref="GpuStage.VertexInput"/> through the barrier of whatever wrote them.
    /// No host selection or readback is involved.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded, inside a render pass.</param>
    /// <param name="pipelineLayoutHandle">The bound graphics pipeline's layout, whose pushed index the identity is
    /// written into.</param>
    /// <param name="argumentBufferHandle">The argument buffer, created with <see cref="GpuBufferUsage.Indirect"/>.</param>
    /// <param name="argumentBufferOffset">The byte offset of the first record, a multiple of four.</param>
    /// <param name="countBufferHandle">The count buffer, created with <see cref="GpuBufferUsage.Indirect"/>.</param>
    /// <param name="countBufferOffset">The byte offset of the count, a multiple of four.</param>
    /// <param name="maxDrawCount">The most records drawn, whatever the count holds.</param>
    void DrawIndirectCount(nint commandBufferHandle, nint pipelineLayoutHandle, nint argumentBufferHandle, ulong argumentBufferOffset, nint countBufferHandle, ulong countBufferOffset, uint maxDrawCount);
    /// <summary>Records a zero clear of a color image in <see cref="GpuImageLayout.General"/>.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="imageHandle">The image, created with <see cref="GpuImageUsage.Storage"/>.</param>
    /// <param name="format">The image's format: RGBA8, BGRA8, RGBA16F or RGBA32F.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is not one of those.</exception>
    void ClearStorageImage(nint commandBufferHandle, nint imageHandle, GpuPixelFormat format);
    /// <summary>Records a copy of the whole of one single-level image into another of its format and extent: two color
    /// images, or two depth images (a depth attachment, such as a shadow map's).</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="sourceImageHandle">The image copied, in <see cref="GpuImageLayout.TransferSource"/>.</param>
    /// <param name="destinationImageHandle">The image written, in <see cref="GpuImageLayout.TransferDestination"/>.</param>
    /// <param name="width">The width, in pixels, of both images.</param>
    /// <param name="height">The height, in pixels, of both images.</param>
    void CopyImage(nint commandBufferHandle, nint sourceImageHandle, nint destinationImageHandle, uint width, uint height);
    /// <summary>Gets the alignment, in bytes, a buffer row takes in a buffer-image copy on this device, which
    /// <see cref="GpuCopyFootprint.Of"/> rounds every row up to: Direct3D 12's <c>D3D12_TEXTURE_DATA_PITCH_ALIGNMENT</c>
    /// (256); one on Vulkan, which addresses rows in whole texels (<c>bufferRowLength</c>) and admits any. A positive
    /// power of two.</summary>
    uint CopyRowAlignment { get; }
    /// <summary>Records a copy of a buffer's rows into the whole of a single-level color image: a Vulkan
    /// <c>vkCmdCopyBufferToImage</c> whose <c>bufferRowLength</c> is the footprint's pitch in texels, a Direct3D 12
    /// <c>CopyTextureRegion</c> from a placed footprint at the buffer's first byte. The caller moves the image into
    /// <see cref="GpuImageLayout.TransferDestination"/> first and out of it after, and orders the buffer's host or GPU
    /// writes before the copy.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer read: a host-visible buffer (<see cref="IGpuBufferFactory.CreateHostVisible(ulong, GpuBufferUsage, in GpuObjectName)"/>)
    /// or a storage buffer in <see cref="GpuAccess.TransferRead"/>, at least <see cref="GpuCopyFootprint.ByteLength"/>
    /// long.</param>
    /// <param name="imageHandle">The image written, of the footprint's format and extent, in
    /// <see cref="GpuImageLayout.TransferDestination"/>.</param>
    /// <param name="footprint">How the image's rows lie in the buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException">A handle is zero, or the footprint's pitch is not a multiple of
    /// <see cref="CopyRowAlignment"/>.</exception>
    void CopyBufferToImage(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint);
    /// <summary>Records a copy of the whole of a single-level color image into a buffer's rows: a Vulkan
    /// <c>vkCmdCopyImageToBuffer</c> whose <c>bufferRowLength</c> is the footprint's pitch in texels, a Direct3D 12
    /// <c>CopyTextureRegion</c> into a placed footprint at the buffer's first byte. The caller moves the image into
    /// <see cref="GpuImageLayout.TransferSource"/> first and out of it after, and makes the copy's write visible to the
    /// buffer's next reader (a barrier into <see cref="GpuAccess.HostRead"/> at <see cref="GpuStage.Host"/> for a host
    /// reading a readback buffer).</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="imageHandle">The image read, of the footprint's format and extent, in
    /// <see cref="GpuImageLayout.TransferSource"/>.</param>
    /// <param name="bufferHandle">The buffer written: a readback buffer (<see cref="IGpuBufferFactory.CreateReadback"/>)
    /// or a storage buffer in <see cref="GpuAccess.CopyWrite"/>, at least <see cref="GpuCopyFootprint.ByteLength"/>
    /// long.</param>
    /// <param name="footprint">How the image's rows lie in the buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException">A handle is zero, or the footprint's pitch is not a multiple of
    /// <see cref="CopyRowAlignment"/>.</exception>
    void CopyImageToBuffer(nint commandBufferHandle, nint imageHandle, nint bufferHandle, in GpuCopyFootprint footprint);
    /// <summary>Records a byte-range copy of one buffer into a range of another: a Vulkan
    /// <c>vkCmdCopyBuffer</c>, a Direct3D 12 <c>CopyBufferRegion</c>. A barrier into <see cref="GpuAccess.TransferRead"/>
    /// at <see cref="GpuStage.Transfer"/> readies the source (<see cref="TransitionBuffer"/>); the destination is a
    /// readback buffer (<see cref="IGpuBufferFactory.CreateReadback"/>), or a storage buffer transitioned into
    /// <see cref="GpuAccess.CopyWrite"/> at <see cref="GpuStage.Transfer"/>. The caller orders both ranges; overlapping
    /// ranges of the same buffer are not supported.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="sourceBufferHandle">The buffer copied, a storage buffer.</param>
    /// <param name="destinationBufferHandle">The readback or storage buffer written.</param>
    /// <param name="sizeBytes">The bytes copied; positive and within both buffers.</param>
    /// <param name="sourceOffsetBytes">The first source byte copied; the range must fit the source buffer.</param>
    /// <param name="destinationOffsetBytes">The first destination byte written; the range must fit the destination buffer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeBytes"/> is zero.</exception>
    void CopyBuffer(nint commandBufferHandle, nint sourceBufferHandle, nint destinationBufferHandle, ulong sizeBytes, ulong sourceOffsetBytes = 0, ulong destinationOffsetBytes = 0);
    /// <summary>Records a zero fill of a range of a storage buffer, ordered before the next compute shader access.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer.</param>
    /// <param name="sizeBytes">The bytes filled; positive and a multiple of four, the range lying within the buffer.</param>
    /// <param name="offsetBytes">The first byte filled; a multiple of four.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeBytes"/> is zero or not a multiple of four, or
    /// <paramref name="offsetBytes"/> is not a multiple of four.</exception>
    void ClearStorageBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes = 0);
    /// <summary>Records a zero fill of a range of a buffer that compute dispatches read and write, between them: every
    /// earlier compute access of the buffer finishes before the fill (<see cref="ClearStorageBuffer"/>), and the fill is
    /// visible to every later one.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer.</param>
    /// <param name="sizeBytes">The bytes filled; positive and a multiple of four, the range lying within the buffer.</param>
    /// <param name="offsetBytes">The first byte filled; a multiple of four.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeBytes"/> is zero or not a multiple of four, or
    /// <paramref name="offsetBytes"/> is not a multiple of four.</exception>
    void ClearComputeBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes = 0) {
        TransitionBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
        ClearStorageBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle, sizeBytes: sizeBytes, offsetBytes: offsetBytes);
        TransitionBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle,
            sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
    }
    /// <summary>Records a barrier moving an image between layouts over the given access and stage scopes.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="imageHandle">The image.</param>
    /// <param name="oldLayout">The layout the image is in.</param>
    /// <param name="newLayout">The layout the following accesses need.</param>
    /// <param name="sourceAccessMask">The prior accesses.</param>
    /// <param name="destinationAccessMask">The following accesses.</param>
    /// <param name="sourceStageMask">The prior stages.</param>
    /// <param name="destinationStageMask">The following stages.</param>
    void TransitionImageLayout(nint commandBufferHandle, nint imageHandle, GpuImageLayout oldLayout, GpuImageLayout newLayout, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask);
    /// <summary>Records a global memory barrier over the given access and stage scopes.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="sourceAccessMask">The prior accesses.</param>
    /// <param name="destinationAccessMask">The following accesses.</param>
    /// <param name="sourceStageMask">The prior stages.</param>
    /// <param name="destinationStageMask">The following stages.</param>
    void MemoryBarrier(nint commandBufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask);
    /// <summary>Records a barrier on one buffer over the given access and stage scopes. Direct3D 12 needs it, rather
    /// than <see cref="MemoryBarrier"/>, to move a GPU-written buffer into <c>INDIRECT_ARGUMENT</c> before an indirect
    /// dispatch reads it; on Vulkan it is a buffer memory barrier over the same scopes.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer.</param>
    /// <param name="sourceAccessMask">The prior accesses.</param>
    /// <param name="destinationAccessMask">The following accesses.</param>
    /// <param name="sourceStageMask">The prior stages.</param>
    /// <param name="destinationStageMask">The following stages.</param>
    void TransitionBuffer(nint commandBufferHandle, nint bufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask);
    /// <summary>Records a barrier on one buffer that orders every earlier compute dispatch's reads and writes of it before
    /// every later compute dispatch's, as the steps of one pass over the same buffer need (<see cref="TransitionBuffer"/>).</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer.</param>
    void OrderComputeBuffer(nint commandBufferHandle, nint bufferHandle) =>
        TransitionBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
    /// <summary>Records an acceleration-structure build (<see cref="IGpuAccelerationStructures"/>) into a structure's
    /// storage, with the barriers around it: every earlier transfer, compute and build write is visible to the build's
    /// reads of its inputs and scratch, and the build's write is visible to every later build, copy and compute read.
    /// The inputs' buffers, the destination and the scratch stay alive until the submission completes.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="inputs">What the build reads.</param>
    /// <param name="destination">The structure written; of the inputs' level, at least as large as their sizes say.</param>
    /// <param name="scratch">The scratch the build writes: a device-local buffer of <see cref="GpuBufferUsage.Storage"/>
    /// and <see cref="GpuBufferUsage.AccelerationStructureInput"/>, at least as large as the inputs' sizes say.</param>
    /// <exception cref="NotSupportedException">The device was created without ray queries.</exception>
    void BuildAccelerationStructure(nint commandBufferHandle, in GpuAccelerationStructureInputs inputs, IGpuAccelerationStructure destination, IGpuBuffer scratch) =>
        throw new NotSupportedException(message: "This recorder builds no acceleration structures.");
    /// <summary>Records the write of a built bottom level's compacted size, a 64-bit byte count, into a storage buffer,
    /// after the build's barrier; the buffer is left a transfer source, ready to copy to a readback.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="source">The built bottom level.</param>
    /// <param name="destination">The storage buffer written.</param>
    /// <param name="destinationOffsetBytes">The byte offset written, a multiple of eight.</param>
    /// <exception cref="NotSupportedException">The device was created without ray queries.</exception>
    void WriteCompactedSize(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuBuffer destination, ulong destinationOffsetBytes) =>
        throw new NotSupportedException(message: "This recorder builds no acceleration structures.");
    /// <summary>Records a copy of a built bottom level into another structure's storage, compacted to the size
    /// <see cref="WriteCompactedSize"/> read, with a barrier making the copy visible to every later build and compute
    /// read.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="source">The built structure.</param>
    /// <param name="destination">The structure written, at least the compacted size.</param>
    /// <exception cref="NotSupportedException">The device was created without ray queries.</exception>
    void CompactAccelerationStructure(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuAccelerationStructure destination) =>
        throw new NotSupportedException(message: "This recorder builds no acceleration structures.");
    /// <summary>Opens a run of barriers on a command buffer that a backend may record as one call: until the matching
    /// <see cref="EndBarriers"/>, the caller records nothing on the buffer but <see cref="TransitionImageLayout"/>,
    /// <see cref="MemoryBarrier"/> and <see cref="TransitionBuffer"/>. The default records each barrier as it comes.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    void BeginBarriers(nint commandBufferHandle) {
    }
    /// <summary>Closes the run <see cref="BeginBarriers"/> opened, recording what it holds.</summary>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    void EndBarriers(nint commandBufferHandle) {
    }
}
