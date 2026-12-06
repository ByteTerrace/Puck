namespace Puck.Abstractions.Gpu;

/// <summary>
/// Commands composed from an <see cref="IGpuRecorder"/>'s own members. Each records only through the recorder's members,
/// so a wrapping recorder (a counting one, a backend) sees and counts the commands they make up, and none needs a member
/// of its own.
/// </summary>
public static class GpuRecorderSteps {
    /// <summary>Opens a named scope (<see cref="IGpuRecorder.BeginDebugGroup"/>) that the returned value closes when it
    /// is disposed, so a <see langword="using"/> closes the scope it opened on every path out, a throw included, and a
    /// scope nested inside another closes before it: what a queue's breadcrumbs (<see cref="GpuQueueBreadcrumbs"/>) and a
    /// capture tool's scopes need to name the step a stalled or captured submission stands at.</summary>
    /// <param name="recorder">The recorder.</param>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="label">The non-empty label: a constant, since a device numbers each label it meets once.</param>
    /// <returns>The open scope.</returns>
    public static GpuDebugScope DebugScope(this IGpuRecorder recorder, nint commandBufferHandle, string label) {
        recorder.BeginDebugGroup(commandBufferHandle: commandBufferHandle, label: label);

        return new GpuDebugScope(commandBufferHandle: commandBufferHandle, recorder: recorder);
    }
    /// <summary>Opens a named scope only when <paramref name="recorded"/> holds (<see cref="DebugScope(IGpuRecorder, nint, string)"/>),
    /// the form a backend's recorder opens the step of each dispatch, copy and clear it records with: a device that keeps
    /// neither breadcrumbs nor object names records none, and the returned value then closes nothing.</summary>
    /// <param name="recorder">The recorder.</param>
    /// <param name="recorded">Whether the device records steps.</param>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="label">The non-empty label: a constant, since a device numbers each label it meets once.</param>
    /// <returns>The open scope, or a value that closes nothing.</returns>
    public static GpuDebugScope DebugScope(this IGpuRecorder recorder, bool recorded, nint commandBufferHandle, string label) =>
        (recorded
            ? recorder.DebugScope(commandBufferHandle: commandBufferHandle, label: label)
            : default);
    /// <summary>Records one step of a compute kernel whose push index chooses its work: the index, read by the compute
    /// stage (<see cref="IGpuRecorder.PushIndex"/>), then a dispatch of the given groups (<see cref="IGpuRecorder.Dispatch"/>).</summary>
    /// <param name="recorder">The recorder.</param>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="pipelineLayoutHandle">The bound compute pipeline's layout.</param>
    /// <param name="index">The index.</param>
    /// <param name="groupCountX">The X group count.</param>
    /// <param name="groupCountY">The Y group count.</param>
    /// <param name="groupCountZ">The Z group count.</param>
    public static void DispatchStep(this IGpuRecorder recorder, nint commandBufferHandle, nint pipelineLayoutHandle, uint index, uint groupCountX, uint groupCountY = 1u, uint groupCountZ = 1u) {
        recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBufferHandle, index: index, pipelineLayoutHandle: pipelineLayoutHandle, stageFlags: GpuShaderStage.Compute);
        recorder.Dispatch(commandBufferHandle: commandBufferHandle, groupCountX: groupCountX, groupCountY: groupCountY, groupCountZ: groupCountZ);
    }
    /// <summary>Records a zero fill of a range of a buffer that compute dispatches read and write, between them: every
    /// earlier compute access of the buffer finishes before the fill (<see cref="IGpuRecorder.ClearStorageBuffer"/>), and
    /// the fill is visible to every later one.</summary>
    /// <param name="recorder">The recorder.</param>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer.</param>
    /// <param name="sizeBytes">The bytes filled; positive and a multiple of four, the range lying within the buffer.</param>
    /// <param name="offsetBytes">The first byte filled; a multiple of four.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeBytes"/> is zero or not a multiple of four, or
    /// <paramref name="offsetBytes"/> is not a multiple of four.</exception>
    public static void ClearComputeBuffer(this IGpuRecorder recorder, nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes = 0) {
        recorder.TransitionBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
        recorder.ClearStorageBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle, sizeBytes: sizeBytes, offsetBytes: offsetBytes);
        recorder.TransitionBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle,
            sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
    }
    /// <summary>Records a barrier on one buffer that orders every earlier compute dispatch's reads and writes of it before
    /// every later compute dispatch's, as the steps of one pass over the same buffer need
    /// (<see cref="IGpuRecorder.TransitionBuffer"/>).</summary>
    /// <param name="recorder">The recorder.</param>
    /// <param name="commandBufferHandle">The command buffer being recorded.</param>
    /// <param name="bufferHandle">The buffer.</param>
    public static void OrderComputeBuffer(this IGpuRecorder recorder, nint commandBufferHandle, nint bufferHandle) =>
        recorder.TransitionBuffer(commandBufferHandle: commandBufferHandle, bufferHandle: bufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
}
/// <summary>A scope a recorder opened on a command buffer (<see cref="GpuRecorderSteps.DebugScope(IGpuRecorder, nint, string)"/>), closed by
/// <see cref="Dispose"/>.</summary>
public readonly ref struct GpuDebugScope {
    private readonly IGpuRecorder? m_recorder;
    private readonly nint m_commandBufferHandle;

    internal GpuDebugScope(IGpuRecorder recorder, nint commandBufferHandle) {
        m_recorder = recorder;
        m_commandBufferHandle = commandBufferHandle;
    }

    /// <summary>Closes the scope (<see cref="IGpuRecorder.EndDebugGroup"/>); a default value closes nothing.</summary>
    public void Dispose() => m_recorder?.EndDebugGroup(commandBufferHandle: m_commandBufferHandle);
}
