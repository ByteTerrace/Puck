using Puck.Abstractions.Sources;
using Puck.Commands;
using Puck.Shaders;
using Puck.Hosting;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // Drops every known device's feed whose resolved seat and sensor is no longer demanded, and replaces one whose
    // demanded profile changed.
    private void RetireUndemandedCameraFeeds() {
        foreach (var device in m_cameraDeviceOrder) {
            var seat = ((m_roster.DeviceSlot(device: device.DeviceId) is { } slot)
                ? PlayerRoster.DisplayNumber(slot: slot)
                : 0
            );
            // A slot can carry more than one camera at once (TryGetSeatDevice's own most-recently-assigned
            // tie-break exists precisely because PlayerRoster allows this) — so mapping to a demanding seat is not
            // enough to keep a feed open. Only the seat's RESOLVED device (the one TryFulfillCameraDemand/
            // TryResolveCamera would themselves pick) may hold one; a co-habiting camera that lost the tie-break
            // (the previous winner, after a player.assign seats a newer device on the same slot) is pruned here
            // exactly like a camera the seat no longer demands at all.
            var isResolvedDevice = (
                (seat != 0) &&
                m_roster.TryGetSeatDevice(
                slot: PlayerRoster.SlotFromDisplay(number: seat),
                kind: InputDeviceKind.Camera,
                device: out var resolvedDeviceId
            ) &&
                (resolvedDeviceId == device.DeviceId)
            );

            for (var index = (device.Feeds.Count - 1); (index >= 0); index--) {
                var feed = device.Feeds[index];
                var key = (device.DeviceId, feed.Sensor);

                if (
                    !isResolvedDevice ||
                    !m_cameraDemand.TryGetValue(
                    key: (seat, feed.Sensor),
                    value: out var requested
                )
                ) {
                    _ = m_cameraFeeds.Remove(key: key);
                    device.Feeds.RemoveAt(index: index);
                    feed.Dispose();
                    device.SensorsChanged = true;

                    continue;
                }

                if (requested == feed.Profile) {
                    continue;
                }

                var replacement = NewCameraFeed(
                    profile: requested,
                    sensor: feed.Sensor
                );

                feed.Dispose();
                device.Feeds[index] = replacement;
                m_cameraFeeds[key] = replacement;
                device.SensorsChanged = true;
            }
        }
    }

    /// <summary>Acquires this frame's image of a HUD frame source (<see cref="NameFrameSource"/>), on the render thread:
    /// a view's image, or the latest image of the source instance a producer or probe source reads, the one a screen
    /// showing the same source samples, both among the overlay's reads. An external source (a camera, a capture, a probe
    /// of either) resolves through the same capture gate a screen does.</summary>
    /// <param name="source">The frame source to sample.</param>
    /// <param name="seat">The 1-based enclosing seat scope it was named in.</param>
    /// <param name="samples">The named images acquired for this recording.</param>
    /// <param name="frame">The acquired frame, set only when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the source has an image this frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public bool TryAcquireFrame(WorldFrameSource source, int seat, in RenderGraphFrameSamples samples, out GpuImageLease frame) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if (
            FillsExternal &&
            ShowsExternal(source: source)
        ) {
            frame = m_fills.Acquire(rgba: ImageSourceDescriptor.DefaultCaptureFill);

            return (0 != frame.ImageViewHandle);
        }

        var name = ((source is WorldScreenSource.View view)
            ? ViewRegistrationName(cameraName: view.CameraName, seat: seat)
            : FrameInstanceOf(seat: seat, source: source));

        if ((name is not null) && samples.TrySample(producer: name, view: out var image)) {
            frame = image;

            return true;
        }

        frame = default;

        return false;
    }
}
