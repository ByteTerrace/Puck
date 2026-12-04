namespace Puck.Abstractions.Gpu;

/// <summary>
/// Where a kernel-class probe's registers and bindings sit across Direct3D 11 (<c>cs_5_0</c>), Direct3D 12 (<c>cs_6_6</c>
/// DXIL) and Vulkan (SPIR-V, descriptor set 0). Each register class occupies its own non-overlapping range inside
/// <c>cs_5_0</c>'s register limits (<c>b0..b1</c>, <c>u2..u4</c>, <c>t8..</c>), so a kernel's HLSL <c>register(...)</c>
/// numbers equal the bindings of <c>GpuDeviceProbeKernelHost</c>'s grouped root layout on Direct3D 12 and Vulkan with no
/// remapping, and <c>Win32D3D11ProbeKernel</c> binds its camera-graph slots at the same offsets. For SPIR-V, DXC leaves a
/// storage image's format unknown (<c>-fspv-use-unknown-image-format</c>), which the device's
/// <c>shaderStorageImageWriteWithoutFormat</c> feature admits.
/// </summary>
public static class ProbeKernelBindings {
    /// <summary>The register and binding of <c>ProbeConfig</c> (<c>b0</c>); <c>ProbeFrame</c> is at <c>b1</c>.</summary>
    public const uint ConstantBase = 0;
    /// <summary>The first unordered-access register and binding (<c>u2</c> accumulators, <c>u3</c> channels, <c>u4</c>
    /// output), within Direct3D 11 <c>cs_5_0</c>'s <c>u0..u7</c> range and above the two constant buffers.</summary>
    public const uint WritableBase = 2;
    /// <summary>The first shader-resource register and binding (<c>t8</c>); socket register <c>N</c> sits at
    /// <c>8 + N</c>, room for <c>ProbeKernelInputLimits.MaxRegisters</c> above the writable bindings.</summary>
    public const uint InputBase = 8;

    /// <summary>The DXC options a kernel's SPIR-V step adds to the common ones.</summary>
    public static IReadOnlyList<string> SpirvOptions { get; } = [
        "-fspv-use-unknown-image-format",
    ];
}
