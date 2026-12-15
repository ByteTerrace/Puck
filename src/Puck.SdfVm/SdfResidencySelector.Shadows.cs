using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Shaders;

namespace Puck.SdfVm;

public sealed partial class SdfResidencySelector {
    internal MemoryAccount.DeviceReservation ReserveShadowLayers(string owner, PhysicalMemory pool) =>
        m_account.ReserveDevice(memoryClass: MemoryClass.Fixed, owner: owner, pool: pool);

    // One ladder for all a residency's readers. Each rung preserves the same lights, reaches and caster sets.
    // The distant map is shared. Only the moving light entries have glass planes. Include the largest two
    // simultaneous redraws so a full device cannot strand a sliced update waiting for a back layer.
    internal int FitShadowLayers(MemoryAccount.DeviceReservation reservation, ReadOnlySpan<SdfMeshShadowCascades> anchors,
        int distant, bool glass, bool color) {
        Span<long> peaks = stackalloc long[3];
        for (var rung = 0; rung < peaks.Length; rung++) {
            var bytes = 0L;
            var largest = 0L;
            var next = 0L;
            if (distant > 0) { Include(ShadowSide(distant, rung), optical: false); }
            foreach (ref readonly var anchor in anchors) {
                for (var entry = 0; entry < SdfMeshShadowCascades.DistantEntry; entry++) {
                    if (anchor.Holds(entry)) { Include(ShadowSide(anchor.Texels, rung), optical: glass); }
                }
                if (anchor.CoverTexels > 0) { Include(ShadowSide(anchor.CoverTexels, rung), optical: false); }
            }
            peaks[rung] = checked(bytes + largest + next);

            void Include(int side, bool optical) {
                var pair = ShadowPairBytes(side);
                next = Math.Max(next, Math.Min(largest, pair));
                largest = Math.Max(largest, pair);
                bytes = checked(bytes + pair + (optical ? ShadowOpticalBytes(side, color) : 0L));
            }
        }
        // The resolution names the rung independently of the number of views or enabled lights.
        return reservation.ReserveRung(peaks, [0L, 1L, 2L]);
    }

    internal static int ShadowSide(int side, int rung) =>
        Math.Max(Math.Min(side, SdfWorldPackage.MeshDistantShadowMinResolution), side >> rung);

    internal static long ShadowPairBytes(int side) => checked(2L * side * side *
        GpuPixelFormats.TexelBytes(SdfWorldPackage.MeshShadowDepthAttachment.Format) + (long)SdfWorldPackage.ShadowBlockBytes((uint)side));

    internal static long ShadowOpticalBytes(int side, bool color) => checked((long)SdfWorldPackage.ShadowOpticalBytes((uint)side, color));
}
