using System.Globalization;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using GeometryKey = Puck.SdfVm.SdfMeshIrradianceScene.GeometryKey;

namespace Puck.SdfVm;

// One device owns the union of the geometry estimates of all its lighting holds.
// Instance prefixes stay with their own worlds. Native structures include both sides
// of compaction until the GPU retires the old allocation.
internal sealed class SdfLightingGeometry(MemoryAccount account, PhysicalMemory pool) {
    private readonly Lock m_gate = new();
    private readonly Dictionary<GeometryKey, (int Count, long Bytes)> m_claims = [];
    private MemoryAccount.DeviceReservation? m_reservation;
    private long m_geometry;
    private long m_structures;
    private long m_covered;

    internal void Add(GeometryKey key, long bytes) {
        lock (m_gate) {
            var entry = m_claims.GetValueOrDefault(key);
            if (entry.Count == 0) { entry.Bytes = bytes; m_geometry += bytes; }
            m_claims[key] = (entry.Count + 1, entry.Bytes);
        }
    }

    internal void Remove(GeometryKey key) {
        lock (m_gate) {
            var entry = m_claims[key];
            if (entry.Count > 1) { m_claims[key] = (entry.Count - 1, entry.Bytes); return; }
            m_geometry -= entry.Bytes;
            _ = m_claims.Remove(key);
        }
    }

    internal void Structures(long change) {
        lock (m_gate) { m_structures = checked(m_structures + change); }
    }

    // Publish once per stage or drain, independent of the number of draws edited.
    internal void Cover() {
        lock (m_gate) {
            var bytes = m_geometry + m_structures;
            if (bytes == m_covered) { return; }
            if (bytes == 0) {
                m_reservation?.Dispose();
                m_reservation = null;
            } else {
                m_reservation ??= account.ReserveDevice(SdfResidencySelector.LightingOwner, pool, MemoryClass.Fixed);
                if (!m_reservation.TryReserve(bytes, bytes)) { return; }
            }
            m_covered = bytes;
        }
    }

    internal string Describe() {
        lock (m_gate) {
            return string.Create(CultureInfo.InvariantCulture,
                $" trace-geometries={m_claims.Count} trace-geometry-bytes={m_geometry} trace-structure-device-bytes={m_structures}");
        }
    }
}
