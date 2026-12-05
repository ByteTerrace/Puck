namespace Puck.Abstractions.Gpu;

/// <summary>
/// Backend-neutral device-creation choices a host registers before a backend creates its device. Both backends read
/// it at device creation: the Vulkan presenter's renderer options and the Direct3D 12 device context. Absent, every
/// choice is off.
/// </summary>
public sealed class GpuDeviceOptions {
    /// <summary>Gets how much of its backend's validation the device is created with (<see cref="GpuValidation"/>). A
    /// developer and qualification diagnostic that adds per-call CPU cost, and at <see cref="GpuValidation.Full"/> GPU
    /// cost too; on some Direct3D 12 configurations the layer makes device creation fail, and it cannot be turned off
    /// once a process has enabled it. The World sets it from its <c>--debug-layers [basic|full]</c> flag.</summary>
    public GpuValidation Validation { get; init; }
    /// <summary>Gets whether the device names its objects (<see cref="GpuObjectNaming"/>) and labels the command scopes
    /// its recorder opens (<see cref="IGpuRecorder.BeginDebugGroup"/>), so a validation message, a device-removal report
    /// or a GPU capture shows each object's name and each pass's scope. The World turns it on with any validation level
    /// and with a capture tool (<c>--capture-tool</c>); off, naming formats nothing and no label is recorded.</summary>
    public bool NameObjects { get; init; }
    /// <summary>Gets whether the device's queue writes live breadcrumbs (<see cref="GpuQueueBreadcrumbs"/>): each command
    /// scope's open and close record a small buffer write, which a stalled fence wait reads to name the scope the queue
    /// last began and last completed. The World turns it on with any validation level and with the software device,
    /// where a stuck queue never becomes a removal and so never yields a removal record; off, the scopes record no GPU
    /// work. A device that cannot record the writes (no <c>WriteBufferImmediate</c> on its direct lists, no
    /// <c>VK_AMD_buffer_marker</c>) says so once and goes without.</summary>
    public bool Breadcrumbs { get; init; }
    /// <summary>Gets whether the device is created on the platform's software rasterizer rather than a hardware adapter:
    /// WARP on Direct3D 12, which runs on the CPU on a host with or without a GPU. Vulkan has no software device here and
    /// refuses the option. The World sets it from its <c>--software-gpu</c> flag.</summary>
    public bool Software { get; init; }
    /// <summary>Gets the optional capabilities the device is created without even where it reports them, so the path a
    /// capability's kernel variant replaces runs instead (<see cref="GpuDeviceCapabilities.Withheld"/> reads what was
    /// withheld). The World sets it from its <c>--withhold-gpu</c> flag.</summary>
    public GpuOptionalCapabilities Withheld { get; init; }
}
