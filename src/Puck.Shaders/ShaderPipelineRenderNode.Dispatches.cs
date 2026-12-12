using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.Shaders;

public sealed partial class ShaderPipelineRenderNode {
    // A pass owns one list per frame slot and table turn. Only WaitSlot lets a recording
    // back into the slot. Barriers and query commands stay in the surrounding lists.
    // A longer table ring can alias turns, never commands. DecidePackage bounds the cache
    // by the number of frame slots and Append compares every argument on a collision.
    private DispatchList Dispatches(RuntimePass pass, int slot, int turn) {
        var turns = pass.DispatchLists ?? [];
        ArrayCapacity.EnsureLength(ref turns, turn + 1);
        pass.DispatchLists = turns;
        var slots = turns[turn] ??= new DispatchList?[m_slots.Length];
        return slots[slot] ??= new DispatchList(this, pass, slot);
    }

    internal bool HasDispatchList { get; private set; }

    private void QueueDispatch(in PassEmission emission, IGpuBuffer? arguments, int turn) {
        HasDispatchList = true;
        var slot = m_open.Job.Slot;
        var pass = m_passes[emission.Pass];
        var dispatch = Dispatches(pass, slot, turn);
        var before = SerialList(slot);
        if (emission.ClearsCounters) {
            m_passes[0].KernelCounters!.RecordClear(commandBuffer: before, recorder: m_gpu.Recorder, slot: slot);
        }
        WriteOps(before, emission.PreStart, emission.PreCount);
        BeginTiming(before, slot, emission.Pass);
        EndRecordedList(before);
        m_serialList = 0;

        var stage = m_emissions.Count;
        ArrayCapacity.EnsureLength(ref m_emitArguments, stage + 1);
        m_emitArguments[stage] = arguments;
        m_emissions.Add(emission);
        m_segments.Add(new FrameSegment(dispatch.Handle, -1, 0, 0));
        AddLane(first: stage, count: 1, list: dispatch.Handle, extra: -1, begins: false, members: null, memberCount: 1);
        m_lanes[m_laneCount - 1].Dispatch = dispatch;

        var after = SerialList(slot);
        EndTiming(after, slot, emission.Pass, mark: false);
        WriteOps(after, emission.PostStart, emission.PostCount);
    }

    private void EmitDispatch(int stage, DispatchList dispatch) {
        var emission = m_emissions[stage];
        var pass = m_passes[emission.Pass];
        var arguments = m_emitArguments[stage];
        var slot = m_open.Job.Slot;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        m_work.EnterLane(emission.Pass);
        try {
            dispatch.Begin(arguments);
            ((IRenderGraphPackageEmitter)pass.Package!).Emit(RecordingOf(
                arguments: arguments, command: dispatch.Handle, emission: in emission,
                passBlock: m_emitBlocks.AsSpan(emission.BlockStart, emission.BlockLength),
                reads: null, slot: slot, recorder: dispatch.Counted));
            dispatch.End();
        } catch {
            // No list from a failed emission can have reached the queue.
            pass.DispatchLists![emission.DispatchTurn!.Value][slot] = null;
            dispatch.Dispose();
            throw;
        } finally {
            m_work.LeaveLane();
        }
        m_passEmitTicks[emission.Pass] = System.Diagnostics.Stopwatch.GetTimestamp() - started;
    }

    // Compare the calls under GpuWorkCounting. The package still decides, renews leases,
    // binds its descriptors and counts every dispatch. Only the native calls can stand.
    private sealed class DispatchList : IGpuRecorder, IDisposable {
        private enum Op : byte { Pipeline, Set, Index, Direct, Indirect }
        private readonly record struct Command(Op Op, nint Handle, nint Layout = 0, uint X = 0, uint Y = 0,
            uint Z = 0, ulong Offset = 0, ReferenceRevision Publication = default);

        private readonly IGpuCommandPool m_pool;
        private readonly IGpuRecorder m_native;
        private readonly IGpuBindings m_bindings;
        private readonly string m_label;
        private Command[] m_commands = [];
        private int m_count;
        private int m_length;
        private bool m_closed;
        private bool m_same;
        private bool m_proven;
        private bool m_live;
        private IGpuBuffer? m_arguments;
        private nint m_layout;

        public DispatchList(ShaderPipelineRenderNode node, RuntimePass pass, int slot) {
            m_label = pass.Label;
            m_native = node.m_device.Services.Recorder;
            m_bindings = node.m_gpu.Bindings;
            Counted = GpuWorkCounting.Wrap(recorder: this, ledger: node.m_work);
            m_pool = node.m_gpu.CommandPoolFactory.Create(name: new GpuObjectName(owner: node.m_name, part: pass.Name, index: slot, detail: "dispatches"));
        }

        public IGpuRecorder Counted { get; }
        public nint Handle => m_pool.CommandBufferHandle;
        public void Dispose() => m_pool.Dispose();

        public void Begin(IGpuBuffer? arguments) {
            m_same = m_closed;
            m_closed = false;
            m_count = 0;
            m_layout = 0;
            m_proven = true;
            m_arguments = arguments;
        }

        private void Append(Command command) {
            if (m_live) {
                Write(in command);
                return;
            }
            if (m_same && (m_count >= m_length || command != m_commands[m_count])) { m_same = false; }
            if (!m_same) {
                ArrayCapacity.EnsureLength(ref m_commands, m_count + 1);
                m_commands[m_count] = command;
            }
            m_count++;
        }

        public void End() {
            m_arguments = null;
            var kept = m_proven && m_same && m_count == m_length;
            if (!kept) {
                _ = Live();
                m_native.EndDebugGroup(Handle);
                m_native.EndCommandBuffer(Handle);
                m_live = false;
            }
            if (m_length > m_count) { Array.Clear(m_commands, m_count, m_length - m_count); }
            m_length = m_count;
            m_closed = m_proven;
            RenderRecordWork.Process.DispatchList(kept: kept, proven: m_proven);
        }

        private IGpuRecorder Live() {
            if (!m_live) {
                m_native.BeginCommandBuffer(Handle);
                m_live = true;
                m_native.BeginDebugGroup(Handle, m_label);
                foreach (ref readonly var command in m_commands.AsSpan(0, m_count)) { Write(in command); }
            }
            return m_native;
        }

        private void Write(in Command command) {
            switch (command.Op) {
                case Op.Pipeline: m_native.BindPipeline(Handle, GpuBindPoint.Compute, command.Handle); break;
                case Op.Set: m_native.BindDescriptorSet(Handle, GpuBindPoint.Compute, command.Layout, command.X, command.Handle); break;
                case Op.Index: m_native.PushIndex(Handle, GpuBindPoint.Compute, command.Layout, GpuShaderStage.Compute, command.X); break;
                case Op.Direct: m_native.Dispatch(Handle, command.X, command.Y, command.Z); break;
                case Op.Indirect: m_native.DispatchIndirect(Handle, command.Handle, command.Offset); break;
            }
        }

        public void BindComputePipeline(nint commandBufferHandle, IGpuComputePipeline pipeline) {
            m_layout = pipeline.LayoutHandle;
            Append(new(Op.Pipeline, pipeline.Handle, m_layout, Publication: new(new(pipeline), 0)));
        }
        public void BindDescriptorSet(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, uint group, nint descriptorSetHandle) {
            if (bindPoint != GpuBindPoint.Compute || m_layout == 0 || pipelineLayoutHandle != m_layout) {
                Forward().BindDescriptorSet(commandBufferHandle, bindPoint, pipelineLayoutHandle, group, descriptorSetHandle);
                return;
            }
            var publication = m_bindings.CommandPublication(descriptorSetHandle);
            m_proven &= publication.Owner.Value is not null;
            Append(new(Op.Set, descriptorSetHandle, m_layout, group, Publication: publication));
        }
        public void PushIndex(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint index) {
            if (bindPoint != GpuBindPoint.Compute || stageFlags != GpuShaderStage.Compute || m_layout == 0 || pipelineLayoutHandle != m_layout) {
                Forward().PushIndex(commandBufferHandle, bindPoint, pipelineLayoutHandle, stageFlags, index);
                return;
            }
            Append(new(Op.Index, 0, m_layout, index));
        }
        public void Dispatch(nint commandBufferHandle, uint groupCountX, uint groupCountY, uint groupCountZ) =>
            Append(new(Op.Direct, 0, X: groupCountX, Y: groupCountY, Z: groupCountZ));

        public void DispatchIndirect(nint commandBufferHandle, nint argumentBufferHandle, ulong argumentBufferOffset) {
            m_proven &= m_arguments?.BufferHandle == argumentBufferHandle;
            Append(new(Op.Indirect, argumentBufferHandle, Offset: argumentBufferOffset, Publication: new(new(m_arguments), 0)));
        }

        // An operation outside the comparable subset streams the prefix and continues on the same list.
        private IGpuRecorder Forward() {
            m_proven = false;
            return Live();
        }

        public uint CopyRowAlignment => m_native.CopyRowAlignment;
        public void BeginCommandBuffer(nint commandBufferHandle) =>
            Forward().BeginCommandBuffer(commandBufferHandle);
        public void EndCommandBuffer(nint commandBufferHandle) =>
            Forward().EndCommandBuffer(commandBufferHandle);
        public void BeginDebugGroup(nint commandBufferHandle, string label) =>
            Forward().BeginDebugGroup(commandBufferHandle, label);
        public void EndDebugGroup(nint commandBufferHandle) =>
            Forward().EndDebugGroup(commandBufferHandle);
        public void BeginRenderPass(nint commandBufferHandle, IGpuFramebuffer framebuffer, GpuPixelRect? area) =>
            Forward().BeginRenderPass(commandBufferHandle, framebuffer, area);
        public void EndRenderPass(nint commandBufferHandle) =>
            Forward().EndRenderPass(commandBufferHandle);
        public void BindPipeline(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineHandle) =>
            Forward().BindPipeline(commandBufferHandle, bindPoint, pipelineHandle);
        public void PushConstants(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint offset, ReadOnlySpan<byte> data) =>
            Forward().PushConstants(commandBufferHandle, bindPoint, pipelineLayoutHandle, stageFlags, offset, data);
        public void BindVertexBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, uint strideBytes) =>
            Forward().BindVertexBuffer(commandBufferHandle, bufferHandle, sizeBytes, strideBytes);
        public void BindIndexBuffer(nint commandBufferHandle, nint bufferHandle, ulong offsetBytes, ulong sizeBytes, GpuIndexFormat format) =>
            Forward().BindIndexBuffer(commandBufferHandle, bufferHandle, offsetBytes, sizeBytes, format);
        public void SetScissor(nint commandBufferHandle, GpuPixelRect rect) =>
            Forward().SetScissor(commandBufferHandle, rect);
        public void Draw(nint commandBufferHandle, in GpuDrawParameters parameters) =>
            Forward().Draw(commandBufferHandle, in parameters);
        public void DrawIndexed(nint commandBufferHandle, uint indexCount) =>
            Forward().DrawIndexed(commandBufferHandle, indexCount);
        public void DrawIndirectCount(nint commandBufferHandle, nint pipelineLayoutHandle, nint argumentBufferHandle, ulong argumentBufferOffset, nint countBufferHandle, ulong countBufferOffset, uint maxDrawCount) =>
            Forward().DrawIndirectCount(commandBufferHandle, pipelineLayoutHandle, argumentBufferHandle, argumentBufferOffset, countBufferHandle, countBufferOffset, maxDrawCount);
        public void ClearStorageImage(nint commandBufferHandle, nint imageHandle, GpuPixelFormat format) =>
            Forward().ClearStorageImage(commandBufferHandle, imageHandle, format);
        public void CopyImage(nint commandBufferHandle, nint sourceImageHandle, nint destinationImageHandle, uint width, uint height) =>
            Forward().CopyImage(commandBufferHandle, sourceImageHandle, destinationImageHandle, width, height);
        public void CopyBufferToImage(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint) =>
            Forward().CopyBufferToImage(commandBufferHandle, bufferHandle, imageHandle, in footprint);
        public void CopyImageToBuffer(nint commandBufferHandle, nint imageHandle, nint bufferHandle, in GpuCopyFootprint footprint) =>
            Forward().CopyImageToBuffer(commandBufferHandle, imageHandle, bufferHandle, in footprint);
        public void CopyBuffer(nint commandBufferHandle, nint sourceBufferHandle, nint destinationBufferHandle, ulong sizeBytes, ulong sourceOffsetBytes, ulong destinationOffsetBytes) =>
            Forward().CopyBuffer(commandBufferHandle, sourceBufferHandle, destinationBufferHandle, sizeBytes, sourceOffsetBytes, destinationOffsetBytes);
        public void ClearStorageBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes) =>
            Forward().ClearStorageBuffer(commandBufferHandle, bufferHandle, sizeBytes, offsetBytes);
        public void TransitionImageLayout(nint commandBufferHandle, nint imageHandle, GpuImageLayout oldLayout, GpuImageLayout newLayout, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) =>
            Forward().TransitionImageLayout(commandBufferHandle, imageHandle, oldLayout, newLayout, sourceAccessMask, destinationAccessMask, sourceStageMask, destinationStageMask);
        public void MemoryBarrier(nint commandBufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) =>
            Forward().MemoryBarrier(commandBufferHandle, sourceAccessMask, destinationAccessMask, sourceStageMask, destinationStageMask);
        public void TransitionBuffer(nint commandBufferHandle, nint bufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) =>
            Forward().TransitionBuffer(commandBufferHandle, bufferHandle, sourceAccessMask, destinationAccessMask, sourceStageMask, destinationStageMask);
        public void BuildAccelerationStructure(nint commandBufferHandle, in GpuAccelerationStructureInputs inputs, IGpuAccelerationStructure destination, IGpuBuffer scratch) =>
            Forward().BuildAccelerationStructure(commandBufferHandle, in inputs, destination, scratch);
        public void WriteCompactedSize(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuBuffer destination, ulong destinationOffsetBytes) =>
            Forward().WriteCompactedSize(commandBufferHandle, source, destination, destinationOffsetBytes);
        public void CompactAccelerationStructure(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuAccelerationStructure destination) =>
            Forward().CompactAccelerationStructure(commandBufferHandle, source, destination);
        public void BeginBarriers(nint commandBufferHandle) =>
            Forward().BeginBarriers(commandBufferHandle);
        public void EndBarriers(nint commandBufferHandle) =>
            Forward().EndBarriers(commandBufferHandle);
    }
}
