using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interfaces;
using Puck.Vulkan.Interop;
using Puck.Vulkan.Messages;

namespace Puck.Vulkan;

/// <summary>Submits Vulkan command buffers to a graphics queue. Every queue it is handed was read through
/// <see cref="VulkanLogicalDevice.GraphicsQueue"/>, whose read hands the device's open batch to the queue first, so each
/// submission follows every one made before it.</summary>
public sealed unsafe class VulkanQueueSubmitter(IVulkanFrameSynchronizationApi? synchronization = null) {
    private const uint StructureTypeSubmitInfo = 4;

    private readonly IVulkanFrameSynchronizationApi m_synchronization = (synchronization ?? new VulkanNativeFrameSynchronizationApi());

    // Submits behind everything already on a queue (the command buffers it is given, or none), arming a fence that signals
    // once all of it has completed, and waits on that fence through the shared sliced wait (VulkanFenceWait), which writes
    // a stall line and ends on a reported removal; every drain goes through here, so no raw queue or device idle exists.
    // The fence must be unsignaled and idle, and is reset once signaled; a failed wait leaves it for its owner to destroy
    // (the device was lost, since nothing else ends the wait).
    internal static void Drain(IVulkanFrameSynchronizationApi synchronization, VulkanDeviceCommands device, VkQueue queue, nint fence, ReadOnlySpan<nint> commandBufferHandles = default, ReadOnlySpan<nint> waitSemaphores = default, ReadOnlySpan<ulong> waitValues = default) {
        SubmitCore(
            cause: GpuQueueCause.Drain,
            commandBufferHandles: commandBufferHandles,
            device: device,
            fenceHandle: fence,
            graphicsQueue: queue,
            waitSemaphores: waitSemaphores,
            waitValues: waitValues
        );
        VulkanFenceWait.Wait(api: synchronization, device: device, fenceHandle: fence).ThrowIfFailed(device: device, operation: "vkWaitForFences");
        synchronization.ResetFence(device: device, fenceHandle: fence).ThrowIfFailed(device: device, operation: "vkResetFences");
    }

    // Only VulkanLogicalDevice's timeline transaction calls this. It joins the graphics queue to the signal
    // before returning, so no consumer can omit the graphics-side dependency. A nonzero join is a binary semaphore the
    // bind signals beside the timeline value, for the graphics queue's join to wait on (VulkanQueueTimeline.BindSparse).
    internal void BindSparse(VulkanDeviceCommands device, VkQueue queue, nint buffer, ReadOnlySpan<VkSparseMemoryBind> bindings,
        nint semaphore, ulong waitValue, ulong signalValue, nint join) {
        if (device.QueueBindSparse == null) { throw new InvalidOperationException(message: "vkQueueBindSparse is unavailable on a sparse-enabled device."); }
        // A binary semaphore's value is ignored, but the timeline info lists one for every signal.
        var signals = stackalloc nint[2] { semaphore, join };
        var signalValues = stackalloc ulong[2] { signalValue, 0UL };
        var signalCount = ((join == 0) ? 1U : 2U);

        fixed (VkSparseMemoryBind* ranges = bindings) {
            var buffers = new VkSparseBufferMemoryBindInfo { BindCount = ((uint)bindings.Length), Buffer = buffer, PBinds = ((nint)ranges) };
            var timeline = new VkTimelineSemaphoreSubmitInfo {
                PSignalSemaphoreValues = ((nint)signalValues),
                PWaitSemaphoreValues = ((nint)(&waitValue)),
                SType = VkTimelineSemaphoreSubmitInfo.StructureType,
                SignalSemaphoreValueCount = signalCount,
                WaitSemaphoreValueCount = 1,
            };
            var info = new VkBindSparseInfo {
                BufferBindCount = 1,
                PBufferBinds = ((nint)(&buffers)),
                PNext = ((nint)(&timeline)),
                PSignalSemaphores = ((nint)signals),
                PWaitSemaphores = ((nint)(&semaphore)),
                SType = VkBindSparseInfo.StructureType,
                SignalSemaphoreCount = signalCount,
                WaitSemaphoreCount = 1,
            };

            device.QueueBindSparse(queue.Handle, 1, in info, 0).ThrowIfFailed(device: device, operation: "vkQueueBindSparse");
            GpuQueueWork.Process.Signal();
        }
    }

    // Counts its vkQueueSubmit in GpuQueueWork: an execute when it carries command buffers, a signal when it carries a
    // fence or semaphore, under the calling thread's category.
    private static void SubmitCore(VulkanDeviceCommands device, VkQueue graphicsQueue, ReadOnlySpan<nint> commandBufferHandles, nint fenceHandle, ReadOnlySpan<nint> waitSemaphores, ReadOnlySpan<ulong> waitValues, ReadOnlySpan<nint> signalSemaphores = default, ReadOnlySpan<ulong> signalValues = default, GpuQueueCause cause = GpuQueueCause.Unbatched, uint waitStage = VulkanPipelineStageFlags.AllCommands) {
        if (waitSemaphores.Length != waitValues.Length) {
            throw new ArgumentException(
                message: $"{waitSemaphores.Length} wait semaphores need as many values, not {waitValues.Length}.",
                paramName: nameof(waitValues)
            );
        }
        if (signalSemaphores.Length != signalValues.Length) {
            throw new ArgumentException(
                message: $"{signalSemaphores.Length} signal semaphores need as many values, not {signalValues.Length}.",
                paramName: nameof(signalValues)
            );
        }

        if (!commandBufferHandles.IsEmpty) { GpuQueueWork.Process.Execute(cause: cause, lists: commandBufferHandles.Length); }
        if ((fenceHandle != 0) || !signalSemaphores.IsEmpty) { GpuQueueWork.Process.Signal(); }

        var waitStages = stackalloc uint[waitSemaphores.Length];

        // An external wait holds every stage. Internal sparse joins cover the
        // first stage accessing each of the newly mapped pages.
        for (var index = 0; (index < waitSemaphores.Length); index++) {
            waitStages[index] = waitStage;
        }

        fixed (nint* commandBuffersPointer = commandBufferHandles)
        fixed (nint* waitSemaphoresPointer = waitSemaphores)
        fixed (ulong* waitValuesPointer = waitValues)
        fixed (nint* signalSemaphoresPointer = signalSemaphores)
        fixed (ulong* signalValuesPointer = signalValues) {
            var timelineInfo = new VkTimelineSemaphoreSubmitInfo {
                PSignalSemaphoreValues = ((nint)signalValuesPointer),
                PWaitSemaphoreValues = ((nint)waitValuesPointer),
                SType = VkTimelineSemaphoreSubmitInfo.StructureType,
                SignalSemaphoreValueCount = ((uint)signalValues.Length),
                WaitSemaphoreValueCount = ((uint)waitValues.Length),
            };
            var submitInfo = new VkSubmitInfo {
                CommandBufferCount = ((uint)commandBufferHandles.Length),
                PCommandBuffers = ((nint)commandBuffersPointer),
                PNext = ((waitSemaphores.IsEmpty && signalSemaphores.IsEmpty)
                    ? 0
                    : ((nint)(&timelineInfo))),
                PSignalSemaphores = ((nint)signalSemaphoresPointer),
                PWaitDstStageMask = ((nint)waitStages),
                PWaitSemaphores = ((nint)waitSemaphoresPointer),
                SType = StructureTypeSubmitInfo,
                SignalSemaphoreCount = ((uint)signalSemaphores.Length),
                WaitSemaphoreCount = ((uint)waitSemaphores.Length),
            };

            device.QueueSubmit(
                graphicsQueue.Handle,
                1,
                in submitInfo,
                fenceHandle
            ).ThrowIfFailed(device: device, operation: "vkQueueSubmit");
        }
    }

    internal void JoinSparse(VulkanDeviceCommands device, VkQueue queue, nint joined, GpuStage firstAccess) {
        var stages = 0u;
        if ((firstAccess & GpuStage.ComputeShader) != 0) { stages |= VulkanPipelineStageFlags.ComputeShader; }
        if ((firstAccess & GpuStage.Transfer) != 0) { stages |= VulkanPipelineStageFlags.Transfer; }
        SubmitCore(device, queue, [], 0, [joined], [0UL], waitStage: stages == 0 ? VulkanPipelineStageFlags.Transfer : stages);
    }

    // Submits a batch's deferred submissions in one vkQueueSubmit, a submit info each with its own waits, arming one
    // fence for the whole batch (VulkanSubmissionBatch). Each entry names its ranges in the batch's command buffers,
    // waits and stages (every stage holds AllCommands: an external wait holds its whole submission, as a single
    // submission's does); the caller sizes the timeline and submit structures to the entries.
    internal static void SubmitBatch(VulkanDeviceCommands device, VkQueue graphicsQueue, ReadOnlySpan<VulkanBatchedSubmission> entries, ReadOnlySpan<nint> commandBuffers,
        ReadOnlySpan<nint> waitSemaphores, ReadOnlySpan<ulong> waitValues, ReadOnlySpan<uint> stages, Span<VkTimelineSemaphoreSubmitInfo> timelines,
        Span<VkSubmitInfo> submits, nint fenceHandle) {
        if (fenceHandle != 0) { GpuQueueWork.Process.Signal(); }

        fixed (nint* commandBuffersPointer = commandBuffers)
        fixed (nint* waitsPointer = waitSemaphores)
        fixed (ulong* valuesPointer = waitValues)
        fixed (uint* stagesPointer = stages)
        fixed (VkTimelineSemaphoreSubmitInfo* timelinesPointer = timelines)
        fixed (VkSubmitInfo* submitsPointer = submits) {
            for (var index = 0; (index < entries.Length); index++) {
                var entry = entries[index];

                timelinesPointer[index] = new VkTimelineSemaphoreSubmitInfo {
                    PWaitSemaphoreValues = ((nint)(valuesPointer + entry.WaitStart)),
                    SType = VkTimelineSemaphoreSubmitInfo.StructureType,
                    WaitSemaphoreValueCount = ((uint)entry.WaitCount),
                };
                submitsPointer[index] = new VkSubmitInfo {
                    CommandBufferCount = ((uint)entry.CommandBufferCount),
                    PCommandBuffers = ((nint)(commandBuffersPointer + entry.CommandBufferStart)),
                    PNext = ((entry.WaitCount == 0) ? 0 : ((nint)(timelinesPointer + index))),
                    PWaitDstStageMask = ((nint)(stagesPointer + entry.WaitStart)),
                    PWaitSemaphores = ((nint)(waitsPointer + entry.WaitStart)),
                    SType = StructureTypeSubmitInfo,
                    WaitSemaphoreCount = ((uint)entry.WaitCount),
                };
            }

            device.QueueSubmit(
                graphicsQueue.Handle,
                ((uint)entries.Length),
                in submitsPointer[0],
                fenceHandle
            ).ThrowIfFailed(device: device, operation: "vkQueueSubmit");
        }
    }

    /// <summary>Submits command buffers without a fence or an idle wait.</summary>
    /// <param name="device">The command table of the logical device that owns the queue.</param>
    /// <param name="graphicsQueue">The queue that receives the submission.</param>
    /// <param name="commandBufferHandles">The native command-buffer handles to submit.</param>
    /// <param name="waitSemaphores">The timeline semaphores the batch waits on before any of its stages run, or empty.</param>
    /// <param name="waitValues">The value each of <paramref name="waitSemaphores"/> must reach, in the same order.</param>
    /// <exception cref="ArgumentException"><paramref name="waitSemaphores"/> and <paramref name="waitValues"/> differ in
    /// length.</exception>
    public void Submit(VulkanDeviceCommands device, VkQueue graphicsQueue, ReadOnlySpan<nint> commandBufferHandles, ReadOnlySpan<nint> waitSemaphores = default, ReadOnlySpan<ulong> waitValues = default) {
        if (commandBufferHandles.IsEmpty) {
            return;
        }
        SubmitCore(
            commandBufferHandles: commandBufferHandles,
            device: device,
            fenceHandle: 0,
            graphicsQueue: graphicsQueue,
            waitSemaphores: waitSemaphores,
            waitValues: waitValues
        );
    }
    /// <summary>Submits command buffers and signals a fence once they, and every submission made to the queue before
    /// them, have completed; with no command buffers the fence still signals behind the earlier work.</summary>
    /// <param name="device">The command table of the logical device that owns the queue and fence.</param>
    /// <param name="graphicsQueue">The queue that receives the submission.</param>
    /// <param name="commandBufferHandles">The native command-buffer handles to submit, or empty.</param>
    /// <param name="fenceHandle">The native fence to signal.</param>
    /// <param name="waitSemaphores">The timeline semaphores the batch waits on before any of its stages run, or empty.</param>
    /// <param name="waitValues">The value each of <paramref name="waitSemaphores"/> must reach, in the same order.</param>
    /// <exception cref="ArgumentException"><paramref name="waitSemaphores"/> and <paramref name="waitValues"/> differ in
    /// length.</exception>
    public void Submit(VulkanDeviceCommands device, VkQueue graphicsQueue, ReadOnlySpan<nint> commandBufferHandles, nint fenceHandle, ReadOnlySpan<nint> waitSemaphores = default, ReadOnlySpan<ulong> waitValues = default) {
        SubmitCore(
            commandBufferHandles: commandBufferHandles,
            device: device,
            fenceHandle: fenceHandle,
            graphicsQueue: graphicsQueue,
            waitSemaphores: waitSemaphores,
            waitValues: waitValues
        );
    }
    /// <summary>Submits command buffers and sets a timeline semaphore to a value once they, and every submission made to
    /// the queue before them, have completed. Nothing waits.</summary>
    /// <param name="device">The command table of the logical device that owns the queue and semaphore.</param>
    /// <param name="graphicsQueue">The queue that signals.</param>
    /// <param name="commandBufferHandles">The native command-buffer handles the batch runs before it signals, or
    /// empty.</param>
    /// <param name="semaphore">The native timeline <c>VkSemaphore</c>.</param>
    /// <param name="value">The value the semaphore is set to; greater than every value it was set to before.</param>
    public void Signal(VulkanDeviceCommands device, VkQueue graphicsQueue, ReadOnlySpan<nint> commandBufferHandles, nint semaphore, ulong value) {
        Span<nint> semaphores = [semaphore];
        Span<ulong> values = [value];

        SubmitCore(
            commandBufferHandles: commandBufferHandles,
            device: device,
            fenceHandle: 0,
            graphicsQueue: graphicsQueue,
            signalSemaphores: semaphores,
            signalValues: values,
            waitSemaphores: [],
            waitValues: []
        );
    }
    /// <summary>Submits command buffers and waits for them, and everything submitted to the queue before them, to complete,
    /// through a fence the sliced wait watches (<see cref="VulkanFenceWait"/>).</summary>
    /// <param name="device">The command table of the logical device that owns the queue.</param>
    /// <param name="graphicsQueue">The queue that receives the submission.</param>
    /// <param name="commandBufferHandles">The native command-buffer handles to submit; with none the wait drains the
    /// queue.</param>
    /// <param name="waitSemaphores">The timeline semaphores the batch waits on before any of its stages run, or empty.</param>
    /// <param name="waitValues">The value each of <paramref name="waitSemaphores"/> must reach, in the same order.</param>
    /// <exception cref="ArgumentException"><paramref name="waitSemaphores"/> and <paramref name="waitValues"/> differ in
    /// length.</exception>
    public void SubmitAndWait(VulkanDeviceCommands device, VkQueue graphicsQueue, ReadOnlySpan<nint> commandBufferHandles, ReadOnlySpan<nint> waitSemaphores = default, ReadOnlySpan<ulong> waitValues = default) {
        m_synchronization.CreateFence(
            fenceHandle: out var fence,
            request: new VulkanFrameSynchronizationCreateRequest(
                Device: device,
                StartSignaled: false
            )
        ).ThrowIfFailed(device: device, operation: "vkCreateFence");
        try {
            Drain(
                commandBufferHandles: commandBufferHandles,
                device: device,
                fence: fence,
                queue: graphicsQueue,
                synchronization: m_synchronization,
                waitSemaphores: (commandBufferHandles.IsEmpty ? [] : waitSemaphores),
                waitValues: (commandBufferHandles.IsEmpty ? [] : waitValues)
            );
        } finally {
            m_synchronization.DestroyFence(device: device, fenceHandle: fence);
        }
    }
}
