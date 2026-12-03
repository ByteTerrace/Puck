using Puck.Hosting;
using Puck.Shaders;
using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

// What every recorder of an sdf.world pass shares: the view it records, held from its creation (the package's hold and
// the residency's retain, which its build took) until LeaveView gives them back, and followed on the frame thread to the
// view its instance resolves (SdfWorldPasses.PrepareRecord), so its recording, which may run on another thread, reads only
// its instance and the view's residency, its recording domain.
internal abstract class SdfViewRecorder(SdfWorldPasses owner, string instance, SdfWorldView view) {
    private protected SdfWorldView m_view = view;
    // Whether the instance's installed fragment reconstructs over time (SdfWorldPackage.IsTemporal), which every pass of
    // one installed graph agrees on.
    private protected readonly bool m_temporal = SdfWorldPackage.IsTemporal(fragment: owner.FragmentOf(instance: instance)!);

    public object? RecordingDomain => m_view.Residency;

    // Direct3D 12 resets the root signature at a pipeline bind. Every compute recorder therefore binds its pass and
    // World sets after the pipeline, through this shared sequence, including each program permutation.
    private protected static void BindCompute(IGpuComputePipeline pipeline, in RenderGraphPackageRecording recording,
        SdfWorldTables tables, RenderGraphPackageSets sets) {
        recording.Recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: recording.CommandBuffer, pipelineHandle: pipeline.Handle);
        sets.Bind(bindPoint: GpuBindPoint.Compute, commandBuffer: recording.CommandBuffer, pipelineLayout: pipeline.LayoutHandle, recorder: recording.Recorder, slot: recording.Slot);
        recording.Recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: recording.CommandBuffer,
            descriptorSetHandle: tables.WorldSet(slot: tables.CurrentSlot), group: (uint)ShaderInterfaceGroup.World, pipelineLayoutHandle: pipeline.LayoutHandle);
    }

    public void PrepareRecord(in FrameContext context) {
        if (owner.PrepareRecord(instance: instance, view: ref m_view, context: in context)) {
            FollowedResidency();
        }
    }

    // The fragment's names of a pass's ports: each port's resource name with the prefix the graph splices before the
    // pass's part (the pass's name less its part) taken off.
    private protected static string[] LocalNames(IReadOnlyList<ShaderPipelineResource> ports, string pass, string part) {
        var prefix = pass[..^part.Length];

        return [.. ports.Select(selector: port => (port.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: prefix) ? port.Name[prefix.Length..] : port.Name))];
    }

    // Rebinds what the recorder declared for the residency its view left.
    private protected virtual void FollowedResidency() { }
    private protected void LeaveView() => owner.Leave(instance: instance, view: m_view);
}
