using System.Runtime.InteropServices;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>
/// Implements <see cref="IGpuRecorder"/> for Vulkan by forwarding to <see cref="IVulkanCommandBufferRecordingApi"/>
/// against the current logical device of its device context, mapping the neutral <see cref="GpuImageLayout"/>,
/// <see cref="GpuStage"/>, and <see cref="GpuAccess"/> values to their Vulkan flags. Graphics pipelines
/// take their viewport and scissor dynamically: a render pass sets both to its area, with a negative-height viewport
/// that points clip-space +y at the top of the area, as Direct3D 12 does.
/// </summary>
/// <param name="deviceContext">The device context whose current logical device every command is recorded against; a
/// device recreated after a loss is picked up by the next command.</param>
/// <param name="recordingApi">The native recording API.</param>
/// <param name="labels">Whether <see cref="BeginDebugGroup"/> records a debug label: on for a device that names its
/// objects (<c>GpuDeviceOptions.NameObjects</c>), off otherwise.</param>
/// <param name="breadcrumbBuffers">The buffer API that creates the queue's breadcrumb buffer
/// (<see cref="VulkanLogicalDevice.OpenQueueBreadcrumbs"/>) on a device created with
/// <see cref="VulkanBufferMarkers.ExtensionName"/>, or <see langword="null"/> to record no breadcrumbs.</param>
public sealed class VulkanGpuRecorder(IVulkanDeviceContext deviceContext, IVulkanCommandBufferRecordingApi recordingApi, bool labels = false, IVulkanBufferApi? breadcrumbBuffers = null) : IGpuRecorder {
    private VulkanDeviceCommands Device => deviceContext.LogicalDevice.Commands;
    private GpuQueueBreadcrumbs? Breadcrumbs => ((breadcrumbBuffers is null)
        ? null
        : deviceContext.LogicalDevice.OpenQueueBreadcrumbs(bufferApi: breadcrumbBuffers, deviceContext: deviceContext));
    // The name of the compute pipeline last bound on each command buffer (VulkanLogicalDevice.PipelineLabels), which a
    // dispatch's step is named for; kept only while the device records steps.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, string> m_bound = [];
    // Whether a dispatch, copy or clear records a step: the device keeps queue breadcrumbs or labels its scopes.
    private bool RecordsSteps => (labels || (Breadcrumbs is not null));
    // This thread's open runs of barriers (BeginBarriers), by command buffer, and its closed runs, emptied and kept for
    // the next BeginBarriers so recording a frame allocates no run. A run opens and closes on one thread, inside one call
    // of whatever records it, and a command buffer records on one thread at a time, so each thread keeps its own runs and
    // the threads recording a frame's lists side by side share nothing here.
    [ThreadStatic]
    private static BarrierRuns? ThreadRuns;

    private sealed class BarrierRuns {
        public readonly List<(nint CommandBuffer, BarrierBatch Batch)> Open = [];
        public readonly Stack<BarrierBatch> Free = [];

        public int IndexOf(nint commandBuffer) {
            for (var index = 0; (index < Open.Count); index++) {
                if (Open[index].CommandBuffer == commandBuffer) { return index; }
            }
            return -1;
        }
    }

    private static uint ToVulkanAccess(GpuAccess access) {
        var result = 0U;

        if (0 != (access & GpuAccess.ShaderRead)) {
            result |= VulkanAccessFlags.ShaderRead;
        }

        if (0 != (access & GpuAccess.ShaderWrite)) {
            result |= VulkanAccessFlags.ShaderWrite;
        }

        if (0 != (access & GpuAccess.IndirectCommandRead)) {
            result |= VulkanAccessFlags.IndirectCommandRead;
        }

        if (0 != (access & (GpuAccess.TransferWrite | GpuAccess.CopyWrite))) {
            result |= VulkanAccessFlags.TransferWrite;
        }

        if (0 != (access & GpuAccess.TransferRead)) {
            result |= VulkanAccessFlags.TransferRead;
        }

        if (0 != (access & GpuAccess.ColorAttachmentWrite)) {
            result |= VulkanAccessFlags.ColorAttachmentWrite;
        }

        if (0 != (access & GpuAccess.ColorAttachmentRead)) {
            result |= VulkanAccessFlags.ColorAttachmentRead;
        }

        if (0 != (access & GpuAccess.DepthAttachmentRead)) {
            result |= VulkanAccessFlags.DepthStencilAttachmentRead;
        }

        if (0 != (access & GpuAccess.DepthAttachmentWrite)) {
            result |= VulkanAccessFlags.DepthStencilAttachmentWrite;
        }

        if (0 != (access & GpuAccess.HostRead)) {
            result |= VulkanAccessFlags.HostRead;
        }

        if (0 != (access & GpuAccess.IndexRead)) {
            result |= VulkanAccessFlags.IndexRead;
        }

        return result;
    }
    private static uint ToVulkanLayout(GpuImageLayout layout) {
        return layout switch {
            GpuImageLayout.General => VulkanImageLayout.General,
            GpuImageLayout.ShaderReadOnly => VulkanImageLayout.ShaderReadOnlyOptimal,
            GpuImageLayout.RenderTarget => VulkanImageLayout.ColorAttachmentOptimal,
            GpuImageLayout.DepthAttachment => VulkanImageLayout.DepthStencilAttachmentOptimal,
            GpuImageLayout.TransferSource => VulkanImageLayout.TransferSourceOptimal,
            GpuImageLayout.TransferDestination => VulkanImageLayout.TransferDestinationOptimal,
            // The cross-Vulkan external handoff layout an importing instance re-transitions from.
            GpuImageLayout.External => VulkanImageLayout.General,
            _ => VulkanImageLayout.Undefined,
        };
    }
    private static uint ToVulkanStage(GpuStage stage) {
        var result = 0U;

        if (0 != (stage & GpuStage.TopOfPipe)) {
            result |= VulkanPipelineStageFlags.TopOfPipe;
        }

        if (0 != (stage & GpuStage.ComputeShader)) {
            result |= VulkanPipelineStageFlags.ComputeShader;
        }

        if (0 != (stage & GpuStage.FragmentShader)) {
            result |= VulkanPipelineStageFlags.FragmentShader;
        }

        if (0 != (stage & GpuStage.DrawIndirect)) {
            result |= VulkanPipelineStageFlags.DrawIndirect;
        }

        if (0 != (stage & GpuStage.Transfer)) {
            result |= VulkanPipelineStageFlags.Transfer;
        }

        if (0 != (stage & GpuStage.ColorAttachmentOutput)) {
            result |= VulkanPipelineStageFlags.ColorAttachmentOutput;
        }

        if (0 != (stage & GpuStage.FragmentTests)) {
            result |= VulkanPipelineStageFlags.EarlyFragmentTests | VulkanPipelineStageFlags.LateFragmentTests;
        }

        if (0 != (stage & GpuStage.VertexShader)) {
            result |= VulkanPipelineStageFlags.VertexShader;
        }

        if (0 != (stage & GpuStage.Host)) {
            result |= VulkanPipelineStageFlags.Host;
        }

        if (0 != (stage & GpuStage.VertexInput)) {
            result |= VulkanPipelineStageFlags.VertexInput;
        }

        return result;
    }

    /// <inheritdoc/>
    public bool SupportsResubmission => true;
    /// <inheritdoc/>
    public void BeginCommandBuffer(nint commandBufferHandle) {
        recordingApi.BeginCommandBuffer(
            commandBufferHandle: commandBufferHandle,
            device: Device
        ).ThrowIfFailed(device: Device, operation: "vkBeginCommandBuffer");
        Breadcrumbs?.Reset(commandBuffer: commandBufferHandle);
        _ = m_bound.TryRemove(key: commandBufferHandle, value: out _);
    }
    // A dispatch's step, named for the compute pipeline bound on the command buffer (the kernel), or by the fallback when
    // none was. Each dispatch, copy and clear opens a step through the same door as a pass's scope (BeginDebugGroup), so
    // a stalled queue's breadcrumbs and a capture show the step a pass stands at, not only the pass; a device that keeps
    // neither breadcrumbs nor labels records none.
    private GpuDebugScope KernelStep(nint commandBufferHandle, string fallback) =>
        (RecordsSteps
            ? this.DebugScope(commandBufferHandle: commandBufferHandle, label: (m_bound.TryGetValue(key: commandBufferHandle, value: out var label) ? label : fallback))
            : default);
    /// <inheritdoc/>
    /// <remarks>The label is also the device's loss checkpoint (<see cref="VulkanDeviceCheckpoints"/>), marked whether or
    /// not the recorder records labels, and its queue's live breadcrumb (<see cref="VulkanLogicalDevice.QueueBreadcrumbs"/>)
    /// when it keeps them.</remarks>
    public void BeginDebugGroup(nint commandBufferHandle, string label) {
        Breadcrumbs?.Open(commandBuffer: commandBufferHandle, label: label);
        if (labels) {
            recordingApi.BeginDebugLabel(
                commandBufferHandle: commandBufferHandle,
                device: Device,
                label: label
            );
        }
        Device.Checkpoints.Mark(commandBuffer: commandBufferHandle, label: label);
    }
    /// <inheritdoc/>
    /// <remarks>The group is the set number, <c>firstSet</c>. A set's own group is the one
    /// <see cref="VulkanLogicalDevice.SetGroups"/> recorded when it was allocated.</remarks>
    public void BindDescriptorSet(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, uint group, nint descriptorSetHandle) {
        var logicalDevice = deviceContext.LogicalDevice;
        var own = logicalDevice.SetGroups.GroupOf(setHandle: descriptorSetHandle);

        if (own != group) {
            throw new InvalidOperationException(message: $"A set of group {own} is bound at group {group}; a set binds only at its own group.");
        }

        if (bindPoint == GpuBindPoint.Graphics) {
            recordingApi.BindDescriptorSet(
                commandBufferHandle: commandBufferHandle,
                descriptorSetHandle: descriptorSetHandle,
                device: logicalDevice.Commands,
                firstSet: group,
                pipelineLayoutHandle: pipelineLayoutHandle
            );

            return;
        }

        // A one-element stack span rather than a heap array: the SDF engine binds a compute set several times a frame,
        // and the native call reads the span only for its duration.
        ReadOnlySpan<nint> descriptorSetHandles = stackalloc nint[] { descriptorSetHandle };

        recordingApi.BindComputeDescriptorSets(
            commandBufferHandle: commandBufferHandle,
            descriptorSetHandles: descriptorSetHandles,
            device: logicalDevice.Commands,
            firstSet: group,
            pipelineLayoutHandle: pipelineLayoutHandle
        );
    }
    /// <inheritdoc/>
    public void BindPipeline(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineHandle) {
        if (RecordsSteps) {
            if ((bindPoint == GpuBindPoint.Compute) && deviceContext.LogicalDevice.PipelineLabels.TryGetValue(key: pipelineHandle, value: out var label)) {
                m_bound[commandBufferHandle] = label;
            } else {
                _ = m_bound.TryRemove(key: commandBufferHandle, value: out _);
            }
        }
        if (bindPoint == GpuBindPoint.Graphics) {
            recordingApi.BindGraphicsPipeline(
                commandBufferHandle: commandBufferHandle,
                device: Device,
                pipelineHandle: pipelineHandle
            );
        } else {
            recordingApi.BindComputePipeline(
                commandBufferHandle: commandBufferHandle,
                device: Device,
                pipelineHandle: pipelineHandle
            );
        }
    }
    // vkCmdPipelineBarrier scopes around acceleration-structure commands (vulkan_core.h, SDK 1.4.363): the transfer,
    // compute and build stages, and their shader, transfer and structure accesses.
    private const uint StageTransfer = 0x00001000;
    private const uint StageCompute = 0x00000800;
    private const uint StageBuild = 0x02000000;
    private const uint AccessShaderRead = 0x00000020;
    private const uint AccessShaderWrite = 0x00000040;
    private const uint AccessTransferRead = 0x00000800;
    private const uint AccessTransferWrite = 0x00001000;
    private const uint AccessStructureRead = 0x00200000;
    private const uint AccessStructureWrite = 0x00400000;

    /// <inheritdoc/>
    public void BuildAccelerationStructure(nint commandBufferHandle, in GpuAccelerationStructureInputs inputs, IGpuAccelerationStructure destination, IGpuBuffer scratch) {
        recordingApi.PipelineMemoryBarrier(commandBufferHandle: commandBufferHandle, device: Device,
            destinationAccessMask: (AccessShaderRead | AccessStructureRead | AccessStructureWrite), destinationStageMask: StageBuild,
            sourceAccessMask: (AccessTransferWrite | AccessShaderWrite | AccessStructureWrite), sourceStageMask: (StageTransfer | StageCompute | StageBuild));
        VulkanGpuAccelerationStructures.RecordBuild(commandBufferHandle: commandBufferHandle, destination: destination, device: Device, inputs: in inputs, scratch: scratch);
        StructureWritten(commandBufferHandle: commandBufferHandle);
    }
    /// <inheritdoc/>
    public void WriteCompactedSize(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuBuffer destination, ulong destinationOffsetBytes) {
        // The structure's query pool is created by the first recording that asks its compacted size, on that thread.
        using var hold = deviceContext.HoldDevice();

        recordingApi.PipelineMemoryBarrier(commandBufferHandle: commandBufferHandle, device: Device,
            destinationAccessMask: AccessTransferWrite, destinationStageMask: StageTransfer,
            sourceAccessMask: 0U, sourceStageMask: StageTransfer);
        VulkanGpuAccelerationStructures.RecordCompactedSize(commandBufferHandle: commandBufferHandle, destination: destination, destinationOffsetBytes: destinationOffsetBytes, device: Device, source: source);
        recordingApi.PipelineMemoryBarrier(commandBufferHandle: commandBufferHandle, device: Device,
            destinationAccessMask: AccessTransferRead, destinationStageMask: StageTransfer,
            sourceAccessMask: AccessTransferWrite, sourceStageMask: StageTransfer);
    }
    /// <inheritdoc/>
    public void CompactAccelerationStructure(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuAccelerationStructure destination) {
        VulkanGpuAccelerationStructures.RecordCompact(commandBufferHandle: commandBufferHandle, destination: destination, device: Device, source: source);
        StructureWritten(commandBufferHandle: commandBufferHandle);
    }
    // Makes a build's or copy's structure write, and its scratch write, visible to every later build, copy and kernel.
    private void StructureWritten(nint commandBufferHandle) =>
        recordingApi.PipelineMemoryBarrier(commandBufferHandle: commandBufferHandle, device: Device,
            destinationAccessMask: (AccessStructureRead | AccessStructureWrite), destinationStageMask: (StageBuild | StageCompute),
            sourceAccessMask: AccessStructureWrite, sourceStageMask: StageBuild);
    /// <inheritdoc/>
    public void ClearStorageBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes = 0) {
        ArgumentOutOfRangeException.ThrowIfZero(commandBufferHandle);
        ArgumentOutOfRangeException.ThrowIfZero(bufferHandle);
        if (
            (sizeBytes == 0) ||
            ((sizeBytes & 3) != 0)
        ) {
            throw new ArgumentOutOfRangeException(
                nameof(sizeBytes),
                sizeBytes,
                "Vulkan buffer fills require a positive size divisible by four."
            );
        }

        using var step = this.DebugScope(recorded: RecordsSteps, commandBufferHandle: commandBufferHandle, label: "clear storage buffer");

        recordingApi.FillBuffer(
            bufferHandle: bufferHandle,
            commandBufferHandle: commandBufferHandle,
            device: Device,
            offsetBytes: offsetBytes,
            sizeBytes: sizeBytes
        );
        // vkCmdFillBuffer writes in the transfer stage. The neutral compute barrier vocabulary has no transfer
        // stage, so make this backend handoff explicit before the first compute shader access.
        recordingApi.PipelineMemoryBarrier(
            commandBufferHandle: commandBufferHandle,
            destinationAccessMask: VulkanAccessFlags.ShaderRead | VulkanAccessFlags.ShaderWrite,
            destinationStageMask: VulkanPipelineStageFlags.ComputeShader,
            device: Device,
            sourceAccessMask: VulkanAccessFlags.TransferWrite,
            sourceStageMask: VulkanPipelineStageFlags.Transfer
        );
    }
    /// <inheritdoc/>
    public void CopyBuffer(nint commandBufferHandle, nint sourceBufferHandle, nint destinationBufferHandle, ulong sizeBytes, ulong sourceOffsetBytes = 0, ulong destinationOffsetBytes = 0) {
        using var step = this.DebugScope(recorded: RecordsSteps, commandBufferHandle: commandBufferHandle, label: "copy buffer");

        recordingApi.CopyBuffer(
            commandBufferHandle: commandBufferHandle,
            destinationBufferHandle: destinationBufferHandle,
            device: Device,
            sizeBytes: sizeBytes,
            sourceBufferHandle: sourceBufferHandle,
            sourceOffsetBytes: sourceOffsetBytes,
            destinationOffsetBytes: destinationOffsetBytes
        );
    }
    /// <inheritdoc/>
    public void ClearStorageImage(nint commandBufferHandle, nint imageHandle, GpuPixelFormat format) {
        if (format is not (GpuPixelFormat.R8G8B8A8Unorm or GpuPixelFormat.B8G8R8A8Unorm or GpuPixelFormat.R16G16B16A16Float or GpuPixelFormat.R32G32B32A32Float)) {
            throw new ArgumentOutOfRangeException(
                nameof(format),
                format,
                "Storage-image clear requires a supported color format."
            );
        }
        using var step = this.DebugScope(recorded: RecordsSteps, commandBufferHandle: commandBufferHandle, label: "clear storage image");

        recordingApi.ClearColorImage(
            device: Device,
            commandBufferHandle: commandBufferHandle,
            imageHandle: imageHandle,
            imageLayout: ToVulkanLayout(layout: GpuImageLayout.General),
            red: 0f,
            green: 0f,
            blue: 0f,
            alpha: 0f
        );
    }
    /// <inheritdoc/>
    public void CopyImage(nint commandBufferHandle, nint sourceImageHandle, nint destinationImageHandle, uint width, uint height) {
        using var step = this.DebugScope(recorded: RecordsSteps, commandBufferHandle: commandBufferHandle, label: "copy image");

        recordingApi.CopyImageToImage(
            commandBufferHandle: commandBufferHandle,
            destinationImageHandle: destinationImageHandle,
            destinationImageLayout: ToVulkanLayout(layout: GpuImageLayout.TransferDestination),
            device: Device,
            height: height,
            sourceImageHandle: sourceImageHandle,
            sourceImageLayout: ToVulkanLayout(layout: GpuImageLayout.TransferSource),
            width: width,
            aspectMask: (VulkanGpuImage.IsDepth(imageHandle: sourceImageHandle) ? VulkanGpuFormats.DepthAspect : VulkanGpuFormats.ColorAspect)
        );
    }
    /// <inheritdoc/>
    public uint CopyRowAlignment => 1U;
    /// <inheritdoc/>
    public void CopyBufferToImage(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint) {
        using var step = this.DebugScope(recorded: RecordsSteps, commandBufferHandle: commandBufferHandle, label: "copy buffer to image");

        recordingApi.CopyBufferToImage(
            bufferHandle: bufferHandle,
            bufferRowLength: RowLengthOf(
                bufferHandle: bufferHandle,
                commandBufferHandle: commandBufferHandle,
                footprint: in footprint,
                imageHandle: imageHandle
            ),
            commandBufferHandle: commandBufferHandle,
            device: Device,
            height: footprint.Height,
            imageHandle: imageHandle,
            imageLayout: ToVulkanLayout(layout: GpuImageLayout.TransferDestination),
            width: footprint.Width
        );
    }
    /// <inheritdoc/>
    public void CopyImageToBuffer(nint commandBufferHandle, nint imageHandle, nint bufferHandle, in GpuCopyFootprint footprint) {
        using var step = this.DebugScope(recorded: RecordsSteps, commandBufferHandle: commandBufferHandle, label: "copy image to buffer");

        recordingApi.CopyImageToBuffer(
            bufferHandle: bufferHandle,
            bufferRowLength: RowLengthOf(
                bufferHandle: bufferHandle,
                commandBufferHandle: commandBufferHandle,
                footprint: in footprint,
                imageHandle: imageHandle
            ),
            commandBufferHandle: commandBufferHandle,
            device: Device,
            height: footprint.Height,
            imageHandle: imageHandle,
            imageLayout: ToVulkanLayout(layout: GpuImageLayout.TransferSource),
            width: footprint.Width
        );
    }
    // A buffer-image copy's bufferRowLength: the footprint's pitch in whole texels, which GpuCopyFootprint.Of keeps it.
    private uint RowLengthOf(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint) {
        ArgumentOutOfRangeException.ThrowIfZero(commandBufferHandle);
        ArgumentOutOfRangeException.ThrowIfZero(bufferHandle);
        ArgumentOutOfRangeException.ThrowIfZero(imageHandle);
        footprint.RequireAdmitted(rowAlignment: CopyRowAlignment);

        return (footprint.RowPitch / GpuPixelFormats.TexelBytes(format: footprint.Format));
    }
    /// <inheritdoc/>
    public void Dispatch(nint commandBufferHandle, uint groupCountX, uint groupCountY, uint groupCountZ) {
        using var step = KernelStep(commandBufferHandle: commandBufferHandle, fallback: "dispatch");

        recordingApi.Dispatch(
            commandBufferHandle: commandBufferHandle,
            device: Device,
            groupCountX: groupCountX,
            groupCountY: groupCountY,
            groupCountZ: groupCountZ
        );
    }
    /// <summary>Gets whether the device enabled <c>VK_KHR_draw_indirect_count</c>, so <see cref="DrawIndirectCount"/>
    /// records one native counted call. Otherwise it issues fixed records from the same GPU-written argument buffer,
    /// in one <c>vkCmdDrawIndexedIndirect</c> when <c>multiDrawIndirect</c> is enabled and one per record when not;
    /// rejected records have zero index and instance counts.</summary>
    public unsafe bool CanDrawIndirectCount => (Device.CmdDrawIndexedIndirectCountKhr is not null);
    /// <inheritdoc/>
    /// <remarks>Vulkan reads each record from its index count on (<see cref="GpuDrawIndirectCommand.IndexCountWord"/>).
    /// Vertex pulling reads its identity from the same buffer through the pushed record base plus DrawIndex.</remarks>
    public void DrawIndirectCount(nint commandBufferHandle, nint pipelineLayoutHandle, nint argumentBufferHandle, ulong argumentBufferOffset, nint countBufferHandle, ulong countBufferOffset, uint maxDrawCount) {
        // DrawIndex starts at zero for each native call. The pushed base names the first argument record, so vertex
        // pulling reads that record's identity without drawIndirectFirstInstance, including on the fallback.
        Span<byte> pushed = stackalloc byte[sizeof(uint)];
        var batch = CanDrawIndirectCount || Device.MultiDrawIndirectEnabled;
        var calls = batch ? Math.Min(maxDrawCount, 1u) : maxDrawCount;
        for (var index = 0u; index < calls; index++) {
            var offset = argumentBufferOffset + ((ulong)index * GpuDrawIndirectCommand.StrideBytes);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(pushed, (uint)(offset / sizeof(uint)));
            PushConstants(commandBufferHandle: commandBufferHandle, bindPoint: GpuBindPoint.Graphics,
                pipelineLayoutHandle: pipelineLayoutHandle, stageFlags: GpuShaderStage.Vertex | GpuShaderStage.Fragment, offset: 0, data: pushed);
            recordingApi.DrawIndirectCount(
                bufferHandle: argumentBufferHandle, commandBufferHandle: commandBufferHandle,
                countBufferHandle: countBufferHandle, countBufferOffset: countBufferOffset, device: Device,
                maxDrawCount: batch ? maxDrawCount : 1u,
                offset: offset + (GpuDrawIndirectCommand.IndexCountWord * sizeof(uint)), stride: GpuDrawIndirectCommand.StrideBytes);
        }
    }
    /// <inheritdoc/>
    public void DispatchIndirect(nint commandBufferHandle, nint argumentBufferHandle, ulong argumentBufferOffset) {
        using var step = KernelStep(commandBufferHandle: commandBufferHandle, fallback: "dispatch indirect");

        recordingApi.DispatchIndirect(
            bufferHandle: argumentBufferHandle,
            commandBufferHandle: commandBufferHandle,
            device: Device,
            offset: argumentBufferOffset
        );
    }
    /// <inheritdoc/>
    public void EndCommandBuffer(nint commandBufferHandle) =>
        recordingApi.EndCommandBuffer(
            commandBufferHandle: commandBufferHandle,
            device: Device
        ).ThrowIfFailed(device: Device, operation: "vkEndCommandBuffer");
    /// <inheritdoc/>
    public void EndDebugGroup(nint commandBufferHandle) {
        if (labels) {
            recordingApi.EndDebugLabel(
                commandBufferHandle: commandBufferHandle,
                device: Device
            );
        }
        Breadcrumbs?.Close(commandBuffer: commandBufferHandle);
    }
    /// <inheritdoc/>
    public void MemoryBarrier(nint commandBufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        if (BatchOf(commandBufferHandle: commandBufferHandle) is { } batch) {
            batch.Memory(destination: ToVulkanAccess(access: destinationAccessMask), destinationStages: ToVulkanStage(stage: destinationStageMask), source: ToVulkanAccess(access: sourceAccessMask), sourceStages: ToVulkanStage(stage: sourceStageMask));
            return;
        }
        recordingApi.PipelineMemoryBarrier(
            commandBufferHandle: commandBufferHandle,
            destinationAccessMask: ToVulkanAccess(access: destinationAccessMask),
            destinationStageMask: ToVulkanStage(stage: destinationStageMask),
            device: Device,
            sourceAccessMask: ToVulkanAccess(access: sourceAccessMask),
            sourceStageMask: ToVulkanStage(stage: sourceStageMask)
        );
    }
    /// <inheritdoc/>
    public void PushConstants(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint offset, ReadOnlySpan<byte> data) {
        GpuPushConstantBinding.ValidateRange(
            stageFlags: stageFlags,
            offset: offset,
            dataLength: data.Length
        );
        recordingApi.PushConstants(
            commandBufferHandle: commandBufferHandle,
            data: data,
            device: Device,
            offset: offset,
            pipelineLayoutHandle: pipelineLayoutHandle,
            stageFlags: ((uint)stageFlags)
        );
    }
    /// <inheritdoc/>
    /// <remarks>Records a buffer memory barrier over the whole buffer; Vulkan buffers carry no layout, so the accesses
    /// and stages are the whole transition.</remarks>
    public void TransitionBuffer(nint commandBufferHandle, nint bufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        if (BatchOf(commandBufferHandle: commandBufferHandle) is { } batch) {
            batch.Buffer(barrier: new VulkanBufferBarrier(Buffer: bufferHandle, DestinationAccessMask: ToVulkanAccess(access: destinationAccessMask), SourceAccessMask: ToVulkanAccess(access: sourceAccessMask)), destinationStages: ToVulkanStage(stage: destinationStageMask), sourceStages: ToVulkanStage(stage: sourceStageMask));
            return;
        }
        recordingApi.PipelineBufferBarrier(
            bufferHandle: bufferHandle,
            commandBufferHandle: commandBufferHandle,
            destinationAccessMask: ToVulkanAccess(access: destinationAccessMask),
            destinationStageMask: ToVulkanStage(stage: destinationStageMask),
            device: Device,
            sourceAccessMask: ToVulkanAccess(access: sourceAccessMask),
            sourceStageMask: ToVulkanStage(stage: sourceStageMask)
        );
    }
    /// <inheritdoc/>
    /// <remarks>A transition of a depth image covers the depth aspect: one into or out of
    /// <see cref="GpuImageLayout.DepthAttachment"/>, which only a depth image takes, or of any image
    /// <see cref="VulkanGpuImage.IsDepth"/> names, such as a sampled depth moving between reads; every other transition
    /// covers the color aspect.</remarks>
    public void TransitionImageLayout(nint commandBufferHandle, nint imageHandle, GpuImageLayout oldLayout, GpuImageLayout newLayout, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        var aspect = (((oldLayout == GpuImageLayout.DepthAttachment) || (newLayout == GpuImageLayout.DepthAttachment) || VulkanGpuImage.IsDepth(imageHandle: imageHandle))
            ? VulkanGpuFormats.DepthAspect
            : VulkanGpuFormats.ColorAspect);

        if (BatchOf(commandBufferHandle: commandBufferHandle) is { } batch) {
            // One call must not move an image twice: a second transition of it records the run so far first.
            if (batch.Holds(image: imageHandle)) {
                Flush(batch: batch, commandBufferHandle: commandBufferHandle);
            }
            batch.Image(barrier: new VulkanImageBarrier(AspectMask: aspect, DestinationAccessMask: ToVulkanAccess(access: destinationAccessMask), Image: imageHandle, NewLayout: ToVulkanLayout(layout: newLayout), OldLayout: ToVulkanLayout(layout: oldLayout), SourceAccessMask: ToVulkanAccess(access: sourceAccessMask)), destinationStages: ToVulkanStage(stage: destinationStageMask), sourceStages: ToVulkanStage(stage: sourceStageMask));
            return;
        }
        recordingApi.TransitionImageLayout(
            aspectMask: aspect,
            commandBufferHandle: commandBufferHandle,
            destinationAccessMask: ToVulkanAccess(access: destinationAccessMask),
            destinationStageMask: ToVulkanStage(stage: destinationStageMask),
            device: Device,
            imageHandle: imageHandle,
            newLayout: ToVulkanLayout(layout: newLayout),
            oldLayout: ToVulkanLayout(layout: oldLayout),
            sourceAccessMask: ToVulkanAccess(access: sourceAccessMask),
            sourceStageMask: ToVulkanStage(stage: sourceStageMask)
        );
    }
    /// <inheritdoc/>
    /// <remarks>The run's barriers record as one <c>vkCmdPipelineBarrier</c> scoped to the union of their stages, which
    /// orders every barrier at least as strongly as its own stages would.</remarks>
    public void BeginBarriers(nint commandBufferHandle) {
        var runs = (ThreadRuns ??= new BarrierRuns());
        var open = runs.IndexOf(commandBuffer: commandBufferHandle);

        if (open >= 0) {
            runs.Open[open].Batch.Depth++;
            return;
        }

        var batch = (runs.Free.TryPop(result: out var free) ? free : new BarrierBatch());

        batch.Depth = 1;
        runs.Open.Add(item: (commandBufferHandle, batch));
    }
    /// <inheritdoc/>
    public void EndBarriers(nint commandBufferHandle) {
        if ((ThreadRuns is not { } runs) || (runs.IndexOf(commandBuffer: commandBufferHandle) is not (>= 0 and var open))) {
            return;
        }

        var closed = runs.Open[open].Batch;

        if (--closed.Depth != 0) {
            return;
        }
        runs.Open.RemoveAt(index: open);
        try {
            Flush(batch: closed, commandBufferHandle: commandBufferHandle);
        } finally {
            // A run whose recording failed still returns empty, so the next one never inherits its barriers.
            closed.Clear();
            runs.Free.Push(item: closed);
        }
    }
    // The run of barriers this thread has open on a command buffer, or null.
    private static BarrierBatch? BatchOf(nint commandBufferHandle) =>
        (((ThreadRuns is { Open.Count: > 0 } runs) && (runs.IndexOf(commandBuffer: commandBufferHandle) is >= 0 and var open))
            ? runs.Open[open].Batch
            : null);
    // Records a run's barriers as one call and empties it.
    private void Flush(BarrierBatch batch, nint commandBufferHandle) {
        if (batch.IsEmpty) {
            return;
        }

        recordingApi.PipelineBarriers(
            buffers: CollectionsMarshal.AsSpan(list: batch.Buffers),
            commandBufferHandle: commandBufferHandle,
            destinationStageMask: batch.DestinationStages,
            device: Device,
            images: CollectionsMarshal.AsSpan(list: batch.Images),
            memory: batch.MemoryAccesses,
            sourceStageMask: batch.SourceStages
        );
        batch.Clear();
    }
    /// <inheritdoc/>
    public void BeginRenderPass(nint commandBufferHandle, IGpuFramebuffer framebuffer, GpuPixelRect? area = null) {
        var vulkanFramebuffer = ((VulkanGpuFramebuffer)framebuffer);
        var drawn = GpuFramebuffers.ResolveArea(
            area: area,
            framebuffer: framebuffer
        );
        var device = Device;

        recordingApi.StartRenderPass(request: new VulkanCommandBufferRecordRequest(
            ClearValues: vulkanFramebuffer.Pass.ClearValues,
            CommandBufferHandle: commandBufferHandle,
            Device: device,
            FramebufferHandle: vulkanFramebuffer.Handle,
            Height: drawn.Height,
            RenderPassHandle: vulkanFramebuffer.Pass.Begun(partial: ((drawn.X != 0) || (drawn.Y != 0) || (drawn.Width != framebuffer.Width) || (drawn.Height != framebuffer.Height))).Handle,
            Width: drawn.Width,
            X: drawn.X,
            Y: drawn.Y
        ));
        recordingApi.SetViewport(
            commandBufferHandle: commandBufferHandle,
            device: device,
            viewport: new VkViewport(
                height: -((float)drawn.Height),
                maxDepth: 1f,
                minDepth: 0f,
                width: drawn.Width,
                x: drawn.X,
                y: (((float)drawn.Y) + drawn.Height)
            )
        );
        recordingApi.SetScissor(
            commandBufferHandle: commandBufferHandle,
            device: device,
            height: drawn.Height,
            width: drawn.Width,
            x: drawn.X,
            y: drawn.Y
        );
    }
    /// <inheritdoc/>
    public void EndRenderPass(nint commandBufferHandle) =>
        recordingApi.EndRenderPass(
            commandBufferHandle: commandBufferHandle,
            device: Device
        );
    /// <inheritdoc/>
    /// <remarks>Vulkan takes the stride from the pipeline and the extent from the buffer, so only the handle reaches the
    /// command.</remarks>
    public void BindVertexBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, uint strideBytes) =>
        recordingApi.BindVertexBuffer(
            commandBufferHandle: commandBufferHandle,
            device: Device,
            vertexBufferBinding: new VulkanVertexBufferBinding(bufferHandle: bufferHandle)
        );
    /// <inheritdoc/>
    /// <remarks>Vulkan reads indices to the end of the buffer, so the size does not reach the command.</remarks>
    public void BindIndexBuffer(nint commandBufferHandle, nint bufferHandle, ulong offsetBytes, ulong sizeBytes, GpuIndexFormat format) =>
        recordingApi.BindIndexBuffer(
            bufferHandle: bufferHandle,
            commandBufferHandle: commandBufferHandle,
            device: Device,
            indexType: format switch {
                GpuIndexFormat.UInt16 => 0U,
                GpuIndexFormat.UInt32 => 1U,
                _ => throw new ArgumentOutOfRangeException(
                    actualValue: format,
                    message: "The index format is not defined.",
                    paramName: nameof(format)
                ),
            },
            offsetBytes: offsetBytes
        );
    /// <inheritdoc/>
    public void SetScissor(nint commandBufferHandle, GpuPixelRect rect) =>
        recordingApi.SetScissor(
            commandBufferHandle: commandBufferHandle,
            device: Device,
            height: rect.Height,
            width: rect.Width,
            x: rect.X,
            y: rect.Y
        );
    /// <inheritdoc/>
    public void Draw(nint commandBufferHandle, in GpuDrawParameters parameters) =>
        recordingApi.Draw(
            commandBufferHandle: commandBufferHandle,
            device: Device,
            firstInstance: parameters.FirstInstance,
            firstVertex: parameters.FirstVertex,
            instanceCount: parameters.InstanceCount,
            vertexCount: parameters.VertexCount
        );
    /// <inheritdoc/>
    public void DrawIndexed(nint commandBufferHandle, uint indexCount) {
        ArgumentOutOfRangeException.ThrowIfZero(value: indexCount);
        recordingApi.DrawIndexed(
            commandBufferHandle: commandBufferHandle,
            device: Device,
            firstIndex: 0,
            firstInstance: 0,
            indexCount: indexCount,
            instanceCount: 1,
            vertexOffset: 0
        );
    }

    // A run of barriers waiting for its EndBarriers: a global memory barrier whose accesses accumulate, buffer and image
    // barriers, and the union of every barrier's stages.
    private sealed class BarrierBatch {
        private readonly HashSet<nint> m_images = [];

        public int Depth;
        public uint SourceStages { get; private set; }
        public uint DestinationStages { get; private set; }
        public (uint Source, uint Destination)? MemoryAccesses { get; private set; }
        public List<VulkanBufferBarrier> Buffers { get; } = [];
        public List<VulkanImageBarrier> Images { get; } = [];
        public bool IsEmpty => ((MemoryAccesses is null) && (Buffers.Count == 0) && (Images.Count == 0));

        public bool Holds(nint image) => m_images.Contains(item: image);
        public void Memory(uint source, uint destination, uint sourceStages, uint destinationStages) {
            var accesses = (MemoryAccesses ?? (0u, 0u));

            MemoryAccesses = ((accesses.Source | source), (accesses.Destination | destination));
            Stages(destination: destinationStages, source: sourceStages);
        }
        public void Buffer(VulkanBufferBarrier barrier, uint sourceStages, uint destinationStages) {
            Buffers.Add(item: barrier);
            Stages(destination: destinationStages, source: sourceStages);
        }
        public void Image(VulkanImageBarrier barrier, uint sourceStages, uint destinationStages) {
            Images.Add(item: barrier);
            _ = m_images.Add(item: barrier.Image);
            Stages(destination: destinationStages, source: sourceStages);
        }
        public void Clear() {
            Buffers.Clear();
            Images.Clear();
            m_images.Clear();
            MemoryAccesses = null;
            SourceStages = 0u;
            DestinationStages = 0u;
        }
        private void Stages(uint source, uint destination) {
            SourceStages |= source;
            DestinationStages |= destination;
        }
    }
}
