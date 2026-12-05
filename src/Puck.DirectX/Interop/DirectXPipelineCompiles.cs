using System.Runtime.Versioning;
using Puck.Abstractions.Jobs;
using Windows.Win32.Graphics.Direct3D12;

namespace Puck.DirectX.Interop;

/// <summary>
/// Creates a pipeline state object on a thread whose stack the driver's shader compiler cannot overflow. A Direct3D 12
/// driver translates a pipeline's shaders on the thread that creates it, and its recursion grows with the shader:
/// WARP's compiler takes about 1.9 MB of stack for the largest SDF kernel, past the 1.5 MB a .NET thread-pool thread
/// has, and a stack overflow ends the process. Every creation that reaches the driver runs here; one the pipeline library
/// answers never does, so only a translation pays the thread.
/// </summary>
[SupportedOSPlatform("windows10.0.10240")]
internal static unsafe class DirectXPipelineCompiles {
    // Address space reserved, not committed: the host commits only the pages the compiler touches.
    private const int StackBytes = (64 << 20);

    /// <summary>Creates a compute pipeline state object.</summary>
    /// <param name="device">The device.</param>
    /// <param name="description">The pipeline's description, which outlives the call.</param>
    /// <param name="iid">The interface to return.</param>
    /// <param name="pipeline">Receives the pipeline, owned by the caller.</param>
    public static void CreateCompute(ID3D12Device* device, D3D12_COMPUTE_PIPELINE_STATE_DESC* description, Guid* iid, void** pipeline) =>
        Run(call: new Call(
            Description: ((nint)description),
            Device: ((nint)device),
            Graphics: false,
            Iid: ((nint)iid),
            Pipeline: ((nint)pipeline)
        ));
    /// <summary>Creates a graphics pipeline state object.</summary>
    /// <param name="device">The device.</param>
    /// <param name="description">The pipeline's description, which outlives the call.</param>
    /// <param name="iid">The interface to return.</param>
    /// <param name="pipeline">Receives the pipeline, owned by the caller.</param>
    public static void CreateGraphics(ID3D12Device* device, D3D12_GRAPHICS_PIPELINE_STATE_DESC* description, Guid* iid, void** pipeline) =>
        Run(call: new Call(
            Description: ((nint)description),
            Device: ((nint)device),
            Graphics: true,
            Iid: ((nint)iid),
            Pipeline: ((nint)pipeline)
        ));

    // The creating thread waits on the compiling one, so every pointer stays valid for the call.
    private static void Run(Call call) =>
        _ = HostThreads.RunOnStack(
            name: "Puck D3D12 Pipeline Compile",
            stackBytes: StackBytes,
            state: call,
            work: static call => {
                var device = ((ID3D12Device*)call.Device);

                if (call.Graphics) {
                    device->CreateGraphicsPipelineState(
                        pDesc: ((D3D12_GRAPHICS_PIPELINE_STATE_DESC*)call.Description),
                        ppPipelineState: ((void**)call.Pipeline),
                        riid: ((Guid*)call.Iid)
                    );
                } else {
                    device->CreateComputePipelineState(
                        pDesc: ((D3D12_COMPUTE_PIPELINE_STATE_DESC*)call.Description),
                        ppPipelineState: ((void**)call.Pipeline),
                        riid: ((Guid*)call.Iid)
                    );
                }

                return true;
            }
        );

    private readonly record struct Call(nint Device, nint Description, nint Iid, nint Pipeline, bool Graphics);
}
