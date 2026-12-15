using System.Globalization;
using System.Text;
using Puck.Abstractions;
using Puck.Shaders;

namespace Puck.SdfVm;

public sealed partial class SdfResidencySelector {
    // Run only between frames. Never call a residency while holding the
    // selector gate: a packing worker enters the selector from inside a bake.
    private int m_pressureFrames;
    private int m_recoveryFrames;
    private int m_rung;
    private long m_shortfall;
    // A region can still have address space and backed ranges when fixed allocations
    // and the visible floors alone exceed the device limit. Reusing those ranges for
    // finer meshes would immediately put their predecessors back in the eviction queue.
    private bool BelowMinimum => Volatile.Read(ref m_shortfall) > 0;
    private long m_releasedWorlds;
    private long m_droppedWindows;
    private long m_reachCuts;
    private long m_minimumMisses;
    private long m_pressedLimit = long.MaxValue;
    private long m_recoveryRevision;
    internal long RecoveryRevision => Volatile.Read(ref m_recoveryRevision);

    internal bool RelievePressure(Dictionary<SdfWorldResidency, int>.KeyCollection worlds, long retiring) {
        var bounded = m_account.TryReadTotals(Pool, out var limit, out var held, out var promised);
        var room = bounded ? limit - held - promised : long.MaxValue;
        if (room < 0) {
            lock (m_gate) { room += retiring + (m_region?.Retiring ?? 0L); }
            // Already queued for release. Do not spend those bytes again or
            // advance recovery before the last reader actually leaves.
            if (room >= 0) { return true; }
        }
        return RespondToPressure(worlds, room, bounded ? limit : long.MaxValue);
    }

    private bool RespondToPressure(Dictionary<SdfWorldResidency, int>.KeyCollection worlds, long room, long limit) {
        if (room >= 0) {
            if (HasOffers && HostShortfall == 0 && SpeculativeShortfall == 0) { EndPressure(); }
            m_pressureFrames = 0;
            Volatile.Write(ref m_shortfall, 0L);
            m_rung = 0;
            if (m_pressedLimit == long.MaxValue || ++m_recoveryFrames < SdfMeshTier.BiasQuietFrames) { return false; }
            // Admit one return at a time. First restore occupied reach, then
            // the largest displayed window that fits. An unseen world can
            // leave fallback without paying to rebuild until sight returns.
            SdfWorldResidency? restore = null;
            var outstanding = false;
            foreach (var world in worlds) {
                if (world.IsReleased || world.RestoreBytes == 0L) { continue; }
                outstanding = true;
                if (room < world.RestoreBytes && limit <= m_pressedLimit) { continue; }
                if (restore is null || (world.Occupied != restore.Occupied ? world.Occupied :
                    world.DisplayArea > restore.DisplayArea)) { restore = world; }
            }
            m_recoveryFrames = 0;
            if (restore is not null) {
                restore.RestorePressure();
            } else if (!outstanding && limit > m_pressedLimit) {
                m_pressedLimit = long.MaxValue;
                Interlocked.Increment(ref m_recoveryRevision);
            }
            return false;
        }

        m_pressedLimit = limit;
        m_recoveryFrames = 0;
        // A submitted eviction changes next frame's names. Let the demand
        // sweep and the device retirement see the result before going lower.
        if (HasOffers || ++m_pressureFrames < SdfMeshTier.MeasureFrames) {
            if (HasOffers) { m_pressureFrames = 0; }
            return true;
        }
        m_pressureFrames = 0;
        SdfWorldResidency? release = null;
        SdfWorldResidency? occupied = null;
        var farthest = 0f;
        foreach (var world in worlds) {
            if (world.IsReleased || world.Tables is not { } tables || world.HoldsFrame) { continue; }
            if (world.Occupied) {
                if (world.Frame is not { } frame) { continue; }
                var reach = MathF.Min(frame.FarDistance, tables.Grant.ResidentReach);
                if (reach > farthest && reach > MinimumReach(frame)) {
                    farthest = reach;
                    occupied = world;
                }
                continue;
            }
            if (!world.CanParkForPressure) { continue; }
            if (release is null || (world.Observed != release.Observed ? !world.Observed :
                world.Observed ? world.DisplayArea < release.DisplayArea : world.UnobservedSeconds() > release.UnobservedSeconds())) {
                release = world;
            }
        }

        if (release is not null) {
            if (!release.ParkForPressure()) { return true; }
            if (release.Observed) { m_droppedWindows++; m_rung = 5; }
            else { m_releasedWorlds++; m_rung = 4; }
        } else if (occupied?.Tables is { } target) {
            // One radius for all rendered eyes. Outer shells leave first.
            // Reaching the last shell still leaves the whole interaction
            // range unobscured, plus a transition from geometry into sky.
            target.Grant.ResidentReach = MathF.Max(MinimumReach(occupied.Frame!), farthest * 0.5f);
            occupied.RestoreBytes = Math.Max(1L, Math.Max(occupied.RestoreBytes, (long)target.MeshRegionNamedBytes));
            m_reachCuts++;
            m_rung = 6;
        } else {
            Volatile.Write(ref m_shortfall, -room);
            if (m_rung == 7) { return true; }
            m_minimumMisses++;
            m_rung = 7;
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(CultureInfo.InvariantCulture,
                $"[sdf.residency] below device minimum pool={Pool} limit={limit}B shortfall={m_shortfall}B"));
            return true;
        }
        Volatile.Write(ref m_shortfall, 0L);
        return true;
    }

    private static float MinimumReach(SdfFrame frame) {
        var clear = MathF.Max(SdfWorldPackage.MinimumNear, frame.Settings.InteractionReach);
        foreach (var view in frame.Views) { clear = MathF.Max(clear, view.Camera.Near); }
        return clear * 1.25f;
    }

    private void DescribePressure(StringBuilder line) {
        _ = line.Append(CultureInfo.InvariantCulture,
            $" pressure-rung={m_rung} worlds-released={m_releasedWorlds} windows-fallback={m_droppedWindows} reach-cuts={m_reachCuts} minimum-misses={m_minimumMisses} minimum-shortfall={m_shortfall}B");
    }
}
