using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;

[assembly: Xunit.AssemblyFixture(typeof(Puck.SdfVm.Tests.SdfReadbackLifetime))]

namespace Puck.SdfVm.Tests;

// A discrete DirectX device's memory as the residency laws stand it: a 64 GiB machine whose device-local segment's budget a
// law sets, beside a host-visible segment that is never the constraint.
internal static class SdfTestMemory {
    private const long Gibibyte = (1L << 30);

    // A machine with 64 GiB installed and no reading yet.
    public static MemoryAccount Account() => new(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L * Gibibyte));
    // Offline traces measure geometry and lighting. A concurrent bake cannot take their
    // workspace away between rays. Each law still pays for and releases its own storage.
    public static MemoryAccount TraceAccount() => new(availablePhysicalBytes: static () => (8L * Gibibyte),
        installedPhysicalBytes: (16L * Gibibyte), lowMemorySignaled: static () => false, reclaim: static () => { });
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

// A released residency queues its tables for device retirement. A fixture that drives a
// residency directly must finish retirement after the last residency on the device,
// just as SdfTestView does, or a submitted readback keeps its reservation.
internal readonly struct SdfTestRetirement(IGpuDeviceContext device) : IDisposable {
    public void Dispose() => device.Services.Retirement.Drain();
}

// Individual classes may share the host account while running in parallel. Once the last
// class has retired its devices, only workers finishing a read can still hold a window.
public sealed class SdfReadbackLifetime : IDisposable {
    public void Dispose() {
        static long Reserved() => MemoryAccount.Shared.ReadOwners().Owners
            .Where(owner => owner.Name == "mesh-bake-readback")
            .Sum(owner => owner.ReservationPeak);

        Puck.Testing.TestLiveness.Until(step: () => Reserved() == 0L,
            reason: () => $"Retired mesh bakes still reserve {Reserved()} bytes for readback.");
    }
}
