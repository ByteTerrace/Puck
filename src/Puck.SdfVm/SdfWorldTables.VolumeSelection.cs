using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// Which of a frame's bounded media the volume table holds. A frame carries any number of media (SdfFrame.Volumes, the
// candidates); a medium whose lane gain is zero or below is not there (shade-volumes.hlsli's sdfVolumeIntensityScale) and
// takes no entry, and of the live ones the table holds every one while they fit, else the MaxVolumes the views see
// nearest by the residency's demand (SdfMeshDemand.Priority, the screen slots' rule), a holder ranked as though nearer
// (SdfMeshDemand.HeldShare) so a crowd at the boundary keeps its holders. What the table cannot hold is dropped and
// counted (DroppedVolumes), never refused.
//
// Invariant: entry i of the volume table holds m_heldFrame.Volumes[m_heldVolumes[i]] for i below m_heldCount, in
// ascending candidate order. SelectVolumes is the only writer, run first in Pack, before the readers it serves (the
// motion scopes' readers, PackVolumes); every reader outside Pack takes the indices through HeldVolumesOf, which answers
// none for a frame the selection was not made for, so no reader pairs one frame's entries with another's list.
public sealed partial class SdfWorldTables {
    private readonly int[] m_heldVolumes = new int[MaxVolumes];
    private int m_heldCount;
    private SdfFrame? m_heldFrame;
    // The held media's identities (VolumeKeyOf), ascending, which the next selection ranks as holders.
    private readonly ulong[] m_heldVolumeKeys = new ulong[MaxVolumes];
    private int m_heldVolumeKeyCount;
    // The live candidates of a selection, and their rank order where they overflow the table.
    private int[] m_liveVolumes = [];
    private (float Rank, int Index)[] m_volumeOrder = [];

    /// <summary>Gets the bounded media the latest packed frame's volume table holds, at most <see cref="MaxVolumes"/>.</summary>
    public int HeldVolumes => m_heldCount;
    /// <summary>Gets the latest packed frame's media whose lane gain was zero or below, which are not there and take no
    /// entry.</summary>
    public int IdleVolumes { get; private set; }
    /// <summary>Gets the latest packed frame's live media the volume table had no entry for: the ones past
    /// <see cref="MaxVolumes"/> the views see farthest, which the frame does not draw.</summary>
    public int DroppedVolumes { get; private set; }

    /// <summary>Returns which of a frame's media the volume table holds: entry <c>i</c> holds
    /// <c>frame.Volumes[held[i]]</c>, in ascending order of the frame's list.</summary>
    /// <param name="frame">The frame the tables packed.</param>
    /// <returns>The indices into <see cref="SdfFrame.Volumes"/>, valid until the next pack; empty for a frame the latest
    /// pack did not take.</returns>
    public ReadOnlySpan<int> HeldVolumesOf(SdfFrame frame) =>
        (ReferenceEquals(objA: frame, objB: m_heldFrame) ? m_heldVolumes.AsSpan(start: 0, length: m_heldCount) : default);

    // The gain a medium's lane gives it in the frame, as shade-volumes.hlsli reads it (sdfVolumeIntensityScale): one for a
    // medium with no lane, else the lane's value, never below zero. A slot lane reads the riding slot's lanes, and zero
    // for a medium that rides none; a world lane reads the frame's world lanes.
    private static float VolumeGainOf(SdfFrame frame, in SdfVolume volume) {
        if (volume.IntensityLane is not { } lane) { return 1f; }
        if (lane >= SdfLanes.FirstWorld) { return MathF.Max(x: frame.WorldLanes[(lane - SdfLanes.FirstWorld)], y: 0f); }
        if (((uint)volume.DynamicSlot) >= ((uint)frame.DynamicTransforms.Count)) { return 0f; }

        return MathF.Max(x: frame.DynamicTransforms[volume.DynamicSlot].Lanes[lane], y: 0f);
    }
    // A medium's identity across frames, for the hysteresis alone: the slot it rides, its seed, kind and place in that
    // slot's frame. The candidate list is rebuilt whenever its producers change, so an index names nothing across frames.
    private static ulong VolumeKeyOf(in SdfVolume volume) {
        var position = volume.Position;
        var key = InvertibleBitMix.Mix64(value: ((((ulong)(uint)volume.DynamicSlot) << 32) | volume.Seed));

        key = InvertibleBitMix.Mix64(value: (key ^ ((ulong)BitConverter.SingleToUInt32Bits(value: position.X) | (((ulong)BitConverter.SingleToUInt32Bits(value: position.Y)) << 32))));
        return InvertibleBitMix.Mix64(value: (key ^ ((ulong)BitConverter.SingleToUInt32Bits(value: position.Z) | (((ulong)(uint)volume.Kind) << 32))));
    }
    // Selects the media the volume table holds this frame (the invariant above). Reads each candidate's gain every
    // frame, so a lane crossing zero moves a medium in or out on the frame it crosses with no producer rebuilding its
    // list; ranks by demand only when the live media overflow the table.
    private void SelectVolumes(SdfFrame frame) {
        var volumes = frame.Volumes;
        var live = 0;

        Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_liveVolumes, required: volumes.Count);
        for (var index = 0; (index < volumes.Count); index++) {
            if (VolumeGainOf(frame: frame, volume: volumes[index]) > 0f) { m_liveVolumes[live++] = index; }
        }
        IdleVolumes = (volumes.Count - live);
        if (live <= MaxVolumes) {
            m_liveVolumes.AsSpan(start: 0, length: live).CopyTo(destination: m_heldVolumes);
            m_heldCount = live;
            DroppedVolumes = 0;
        } else {
            Puck.Abstractions.Memory.ArrayCapacity.EnsureLength(array: ref m_volumeOrder, required: live);
            var held = m_heldVolumeKeys.AsSpan(start: 0, length: m_heldVolumeKeyCount);

            for (var at = 0; (at < live); at++) {
                var index = m_liveVolumes[at];
                var volume = volumes[index];
                var rank = 0f;

                if ((MeshDemand is { Count: > 0 } demand) && (volume.PosedBy(transforms: frame.DynamicTransforms) is { } posed)) {
                    var box = SdfMeshBox.Turned(center: Vector3.Zero, half: volume.HalfExtent, offset: posed.Center, turn: posed.Rotation);

                    rank = demand.Priority(center: box.Center, half: box.AxisHalf, held: (held.BinarySearch(comparable: VolumeKeyOf(volume: in volume)) >= 0));
                }
                // Most wanted first, and the list's order among equals.
                m_volumeOrder[at] = (-rank, index);
            }

            var order = m_volumeOrder.AsSpan(start: 0, length: live);

            // The table's worth of the most wanted, by selection: the order among them is the candidates', set below.
            _ = OrderStatistics.Select(rank: (MaxVolumes - 1), values: order);
            for (var at = 0; (at < MaxVolumes); at++) { m_heldVolumes[at] = order[at].Index; }
            m_heldVolumes.AsSpan().Sort();
            m_heldCount = MaxVolumes;
            DroppedVolumes = (live - MaxVolumes);
        }
        for (var at = 0; (at < m_heldCount); at++) { m_heldVolumeKeys[at] = VolumeKeyOf(volume: volumes[m_heldVolumes[at]]); }
        m_heldVolumeKeyCount = m_heldCount;
        m_heldVolumeKeys.AsSpan(start: 0, length: m_heldCount).Sort();
        m_heldFrame = frame;
        SdfCadenceWork.ProcessWork.Add(kind: SdfCadenceWork.VolumesDropped, amount: DroppedVolumes);
    }
}
