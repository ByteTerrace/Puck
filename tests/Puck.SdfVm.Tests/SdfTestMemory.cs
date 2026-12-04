using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm.Tests;

// A discrete DirectX device's memory as the residency laws stand it: a 64 GiB machine whose device-local segment's budget a
// law sets, beside a host-visible segment that is never the constraint.
internal static class SdfTestMemory {
    private const long Gibibyte = (1L << 30);

    // A machine with 64 GiB installed and no reading yet.
    public static MemoryAccount Account() => new(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L * Gibibyte));
    // The segments of a discrete DirectX device.
    public static GpuMemorySegments Segments() => GpuMemorySegments.FromDirectX(profile: default);
    // Records a reading in which the device-local segment's budget is `localBudget` bytes.
    public static void Budget(MemoryAccount account, GpuMemorySegments segments, long localBudget, ulong serial = 1UL) =>
        account.Record(reading: GpuMemoryReading.Read(
            estimated: false,
            readings: [
                new GpuSegmentReading(AvailableForReservation: null, Budget: ((ulong)localBudget), CurrentReservation: null, Segment: segments[GpuMemorySegments.DirectXLocal], Usage: null),
                new GpuSegmentReading(AvailableForReservation: null, Budget: ((ulong)(64L * Gibibyte)), CurrentReservation: null, Segment: segments[GpuMemorySegments.DirectXNonLocal], Usage: null),
            ],
            segments: segments,
            serial: serial
        ));
}
