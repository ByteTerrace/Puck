namespace Puck.Abstractions.Gpu;

/// <summary>
/// Where a kernel-class probe's registers land in SPIR-V. A kernel names its resources by Direct3D register
/// (<c>puck.probe.manifest.v1</c>: <c>b0</c> the kind's config, <c>b1</c> the frame constants, <c>t0…</c> its sockets,
/// <c>u0</c> the accumulators, <c>u1</c> the channels, <c>u2</c> the output), so the SPIR-V compile shifts each register
/// class into its own range of set 0 (DXC's <c>-fvk-b-shift</c>, <c>-fvk-t-shift</c> and <c>-fvk-u-shift</c>) and leaves
/// a storage image's format unknown (<c>-fspv-use-unknown-image-format</c>), which the device's
/// <c>shaderStorageImageWriteWithoutFormat</c> feature admits. The compiler adds <see cref="SpirvOptions"/> to a kernel's
/// SPIR-V step, and a host on a Vulkan device lays out its descriptor set from the same numbers.
/// </summary>
public static class ProbeKernelBindings {
    /// <summary>The binding of constant register <c>b0</c>; <c>bN</c> is at <c>N</c>.</summary>
    public const uint ConstantBase = 0;
    /// <summary>The binding of shader-resource register <c>t0</c>; <c>tN</c> is at <c>16 + N</c>, room for
    /// <c>ProbeKernelInputLimits.MaxRegisters</c>.</summary>
    public const uint InputBase = 16;
    /// <summary>The binding of unordered-access register <c>u0</c>; <c>uN</c> is at <c>32 + N</c>.</summary>
    public const uint WritableBase = 32;

    /// <summary>The DXC options a kernel's SPIR-V step adds to the common ones, derived from the bases above.</summary>
    public static IReadOnlyList<string> SpirvOptions { get; } = [
        "-fvk-b-shift", ConstantBase.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "0",
        "-fvk-t-shift", InputBase.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "0",
        "-fvk-u-shift", WritableBase.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "0",
        "-fspv-use-unknown-image-format",
    ];
}
