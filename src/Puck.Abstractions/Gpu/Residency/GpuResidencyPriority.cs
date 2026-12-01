namespace Puck.Abstractions.Gpu;

/// <summary>
/// How strongly a device's memory manager keeps an owner's objects resident when the device is full
/// (<see cref="IGpuDeviceContext.PrioritizeMemory"/>). An owner's objects are created at the priority its name holds
/// when each memory block is made, so a block holds objects of one priority.
/// </summary>
public enum GpuResidencyPriority : byte {
    /// <summary>The device's default: Direct3D 12's <c>NORMAL</c> residency priority, Vulkan's allocation priority of one
    /// half.</summary>
    Normal = 0,
    /// <summary>Memory the frame reads every frame, which the memory manager demotes last: Direct3D 12's <c>HIGH</c>
    /// residency priority, Vulkan's allocation priority of one.</summary>
    High = 1,
}
