using System.Diagnostics;
using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Hosting.Jobs;

namespace Puck.Launcher;

/// <summary>
/// The frame thread's service of the process account. Each GPU host calls <see cref="Refresh"/> once a frame, at the
/// top of the frame: the published device refreshes its memory reading when its API marked it stale
/// (<see cref="IGpuDeviceContext.RefreshMemoryReading"/>) and the account records it
/// (<see cref="MemoryAccount.Record"/>), which moves the device pool's limit; the floors the presentation's selector
/// recorded in the account are passed to the device's own reservation (<see cref="IGpuDeviceContext.ReserveMemory"/>);
/// the sampled owners are read again (<see cref="MemoryAccount.ServiceSampledOwners"/>); and a pressure the account read since the last frame fires its trim (<see cref="MemoryAccount.ServicePressure"/>)
/// here, outside every admission. A device not brought up is not brought up, and reads as absent.
/// </summary>
public static class DeviceMemoryReadings {
    /// <summary>Services <see cref="MemoryAccount.Shared"/> for the frame: the reading of the device the host context
    /// publishes, if any, the device's reservation of the floors, and a pending pressure trim.</summary>
    /// <param name="rootHostContext">The root host context whose published device is read.</param>
    /// <returns>The time each part of the service took on the calling thread, which a frame timeline charges to the
    /// frame's start (<see cref="HostFrameTimeline.NoteMemoryService"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rootHostContext"/> is <see langword="null"/>.</exception>
    public static DeviceMemoryService Refresh(IHostContext rootHostContext) {
        ArgumentNullException.ThrowIfNull(argument: rootHostContext);

        var account = MemoryAccount.Shared;
        var start = Stopwatch.GetTimestamp();
        var read = start;
        var reserved = start;

        if (rootHostContext.TryResolveCapability<IGpuDeviceContext>(capability: out var device)) {
            device.RefreshMemoryReading();
            account.RecordCurrent(reading: device.BorrowMemoryReading());
            read = Stopwatch.GetTimestamp();
            _ = device.ReserveMemory(bytes: ((ulong)account.FloorOf(pool: GpuMemorySegments.ExpectedPool(role: GpuMemoryRole.DeviceLocal, unifiedMemory: device.MemoryProfile.UnifiedMemory))));
            reserved = Stopwatch.GetTimestamp();
        }
        account.ServiceSampledOwners();

        var sampled = Stopwatch.GetTimestamp();

        _ = account.ServicePressure();

        return new DeviceMemoryService(Read: (read - start), Reserve: (reserved - read), Owners: (sampled - reserved), Trim: (Stopwatch.GetTimestamp() - sampled));
    }
}

/// <summary>The time one frame's service of the process account took on the frame thread (<see cref="DeviceMemoryReadings.Refresh"/>),
/// by part, in <see cref="Stopwatch"/> timestamp ticks.</summary>
/// <param name="Read">The device's memory reading and the account's record of it.</param>
/// <param name="Reserve">The floors passed to the device's own reservation (<see cref="IGpuDeviceContext.ReserveMemory"/>).</param>
/// <param name="Owners">The sampled owners read again (<see cref="MemoryAccount.ServiceSampledOwners"/>).</param>
/// <param name="Trim">A pending pressure's trim (<see cref="MemoryAccount.ServicePressure"/>).</param>
public readonly record struct DeviceMemoryService(long Read, long Reserve, long Owners, long Trim);
