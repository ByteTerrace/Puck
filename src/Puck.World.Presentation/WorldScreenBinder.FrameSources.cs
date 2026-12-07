using Puck.Hosting;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // The source instance each (source, enclosing seat) a HUD frame names reads, while the HUD's structure names it: a
    // producer or probe source reads the instance a screen showing it reads (WorldSourceInstances.InstanceOf), which the
    // render graph runs and the overlay samples by name. A view has none; it is a view instance of its own.
    private readonly Dictionary<(WorldFrameSource Source, int Seat), (RenderGraphInstance Instance, int Names)> m_frameInstances = new();
    // How many named (source, seat) pairs read each frame instance, by name, and the instances in the order first named.
    private readonly Dictionary<string, int> m_frameInstanceNames = new(comparer: StringComparer.Ordinal);
    private readonly List<RenderGraphInstance> m_frameInstanceOrder = [];
    // HUD frame sources are generation-owned. Exact (source, enclosing-seat) references preserve the seat fallback
    // identity, while resource-specific release below folds aliases that resolve the same capture, camera, or view.
    // Counts make the binder safe for more than one overlay owner without coupling either owner to the other's
    // generation cadence.
    private readonly Dictionary<(WorldFrameSource Source, int Seat), int> m_frameSourceReferences = new();
    // Probe camera inputs have their own persistent lane. A HUD generation can therefore narrow or remove only its
    // contribution without weakening a kernel graph that still consumes the same sensor.
    private readonly Dictionary<(int Seat, WorldCameraSensor Sensor), List<WorldFeedProfile>> m_probeCameraDemand = new();

    /// <summary>Names a <see cref="WorldFrameSource"/> a HUD <c>Frame</c> element's structure holds. A producer or probe
    /// source joins the source instances the render graph runs (<see cref="WorldScreenMappingSet.ReconcileFrames"/>):
    /// the same instance a screen showing that source reads, so the two show one image, opened by the same producers
    /// (a capture's window, a probe's kernel, an uploaded image), and sampled by the overlay by its name. A camera source
    /// whose seat is unnamed films the enclosing seat's device. A view source is a view instance of its own, registered
    /// while a visible panel retains it (<see cref="RetainFrameSource"/>). Each name is paired with one
    /// <see cref="ForgetFrameSource"/>.</summary>
    /// <param name="source">The frame source a HUD element names.</param>
    /// <param name="seat">The 1-based enclosing seat scope a camera source with no authored seat resolves against.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void NameFrameSource(WorldFrameSource source, int seat) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if (m_disposed) {
            return;
        }
        if (m_frameInstances.TryGetValue(key: (source, seat), value: out var named)) {
            m_frameInstances[(source, seat)] = (named.Instance, (named.Names + 1));

            return;
        }
        if (WorldSourceInstances.InstanceOf(source: WorldSourceInstances.InSeat(seat: seat, source: source), world: Mappings.World) is not { } instance) {
            return;
        }

        m_frameInstances[(source, seat)] = (instance, 1);
        if (m_frameInstanceNames.TryGetValue(key: instance.Name, value: out var names)) {
            m_frameInstanceNames[instance.Name] = (names + 1);

            return;
        }
        m_frameInstanceNames[instance.Name] = 1;
        m_frameInstanceOrder.Add(item: instance);
        Mappings.ReconcileFrames(frames: [.. m_frameInstanceOrder]);
    }
    /// <summary>Retains one non-screen consumer's use of a frame source. The first reference starts or registers its
    /// producer; later references share it.</summary>
    /// <param name="source">The source to retain.</param>
    /// <param name="seat">The enclosing 1-based seat fallback.</param>
    public void RetainFrameSource(WorldFrameSource source, int seat) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if (m_disposed) {
            return;
        }

        var key = (source, seat);

        if (m_frameSourceReferences.TryGetValue(
            key: key,
            value: out var references
        )) {
            m_frameSourceReferences[key] = checked((references + 1));

            return;
        }

        m_frameSourceReferences[key] = 1;

        // A camera's demand is this table's membership, which ReconcileCameraDemand reads at the next publish; a producer
        // or probe source runs as its source instance from the moment it is named. A view registers the view a visible
        // panel shows.
        if ((source is WorldScreenSource.View view) && (ResolveCamera(name: view.CameraName) is { } camera)) {
            RegisterCameraView(
                camera: camera,
                seat: seat
            );
        }
    }
    /// <summary>Releases one retained non-screen source. Its producer is torn down when this was the final reference
    /// and no screen or probe consumer still owns the same underlying resource.</summary>
    /// <param name="source">The source to release.</param>
    /// <param name="seat">The enclosing 1-based seat fallback used when retained.</param>
    public void ReleaseFrameSource(WorldFrameSource source, int seat) {
        ArgumentNullException.ThrowIfNull(argument: source);

        var key = (source, seat);

        if (!m_frameSourceReferences.TryGetValue(
            key: key,
            value: out var references
        )) {
            return;
        }

        if (references > 1) {
            m_frameSourceReferences[key] = (references - 1);

            return;
        }

        _ = m_frameSourceReferences.Remove(key: key);

        switch (source) {
            case WorldScreenSource.Producer { Id: WorldImageProducerSettings.CameraId }:
                // This table's membership drops out of ReconcileCameraDemand's next recompute — nothing to release
                // imperatively here.
                break;
            case WorldScreenSource.View view:
                // Parked, not torn down: the structure still names this source, so it may draw again any frame.
                // Teardown waits for ForgetFrameSource, when the structure itself lets go.
                ParkCameraView(name: ViewRegistrationName(
                    cameraName: view.CameraName,
                    seat: seat
                ));

                break;
        }
    }
    /// <summary>Forgets one source the HUD structure no longer names (<see cref="NameFrameSource"/>): its source instance
    /// leaves the set once no other name reads it, and a view a release only parked is released once no panel retains
    /// it.</summary>
    /// <param name="source">The source.</param>
    /// <param name="seat">The enclosing 1-based seat it was named for.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void ForgetFrameSource(WorldFrameSource source, int seat) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if (m_frameInstances.TryGetValue(key: (source, seat), value: out var named) && (named.Names > 1)) {
            m_frameInstances[(source, seat)] = (named.Instance, (named.Names - 1));
        } else if (m_frameInstances.Remove(key: (source, seat), value: out var removed)) {
            var instance = removed.Instance;
            var names = (m_frameInstanceNames[instance.Name] - 1);

            if (names > 0) {
                m_frameInstanceNames[instance.Name] = names;
            } else {
                _ = m_frameInstanceNames.Remove(key: instance.Name);
                _ = m_frameInstanceOrder.RemoveAll(match: held => string.Equals(a: held.Name, b: instance.Name, comparisonType: StringComparison.Ordinal));
                Mappings.ReconcileFrames(frames: [.. m_frameInstanceOrder]);
            }
        }

        if ((source is WorldScreenSource.View view) && !m_frameSourceReferences.ContainsKey(key: (source, seat))) {
            ReleaseOrphanedCameraView(name: ViewRegistrationName(
                cameraName: view.CameraName,
                seat: seat
            ));
        }
    }

    // The name of the source instance a named HUD frame source reads, or null for a view or a source not named.
    private string? FrameInstanceOf(WorldFrameSource source, int seat) => (m_frameInstances.TryGetValue(key: (source, seat), value: out var named)
        ? named.Instance.Name
        : null);
    // Parks a camera view no frame source retains: it keeps its instance and its last image, and renders only while a
    // screen or export still shows it.
    private void ParkCameraView(string name) {
        if (!m_cameraViews.TryGetValue(
            key: name,
            value: out var registration
        )) {
            return;
        }

        var exported = ((registration.Seat == DefaultViewSeat) && HasViewExportReferences(cameraName: registration.Row.Name));

        if (
            (WiredScreensFor(name: name).Count == 0) &&
            !exported
        ) {
            _ = m_parkedViews.Add(item: name);
            ReconcileViews();
        }
    }
    private static WorldFeedProfile RichestProfile(WorldFeedProfile left, WorldFeedProfile right) => new(
        Width: Math.Max(
            val1: left.Width,
            val2: right.Width
        ),
        Height: Math.Max(
            val1: left.Height,
            val2: right.Height
        ),
        RefreshRateHz: Math.Max(
            val1: left.RefreshRateHz,
            val2: right.RefreshRateHz
        )
    );
    private void RetainProbeCameraDemandCore(WorldCameraSettings camera, int contextSeat) {
        var key = ((camera.Seat ?? contextSeat), camera.Sensor);
        var requested = (camera.Profile ?? WorldFeedProfile.Default);

        if (!m_probeCameraDemand.TryGetValue(
            key: key,
            value: out var demands
        )) {
            demands = [];
            m_probeCameraDemand.Add(
                key: key,
                value: demands
            );
        }

        demands.Add(item: requested);
    }
    private void ReleaseProbeCameraDemandCore(WorldCameraSettings camera, int contextSeat) {
        var key = ((camera.Seat ?? contextSeat), camera.Sensor);

        if (!m_probeCameraDemand.TryGetValue(
            key: key,
            value: out var demands
        )) {
            return;
        }

        var requested = (camera.Profile ?? WorldFeedProfile.Default);
        var index = demands.FindIndex(match: profile => Equals(
            objA: profile,
            objB: requested
        ));

        if (index < 0) {
            return;
        }

        demands.RemoveAt(index: index);

        if (demands.Count == 0) {
            _ = m_probeCameraDemand.Remove(key: key);
        }
    }
    // Whether any retained HUD source names this view registration — a seat-relative camera's retains count only
    // for the seat whose registration is asked about.
    private bool HasRetainedView(string registrationName) {
        foreach (var entry in m_frameSourceReferences.Keys) {
            if (
                (entry.Source is WorldScreenSource.View view) &&
                string.Equals(
                a: ViewRegistrationName(
                    cameraName: view.CameraName,
                    seat: entry.Seat
                ),
                b: registrationName,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                return true;
            }
        }

        return false;
    }
    // The registration a View source resolves to in a seat scope: seat-qualified for a seat-relative camera, the
    // bare camera name otherwise (and for an undeclared camera, so a fault still names what was asked for).
    private string ViewRegistrationName(string cameraName, int seat) =>
        ((ResolveCamera(name: cameraName) is { } camera)
            ? m_registrationNames.Of(
                camera: camera,
                seat: seat
            )
            : cameraName
        );
    private static void MergeCameraDemand(
        Dictionary<(int Seat, WorldCameraSensor Sensor), WorldFeedProfile> demands,
        WorldCameraSettings camera,
        int fallbackSeat
    ) {
        var key = ((camera.Seat ?? fallbackSeat), camera.Sensor);
        var requested = (camera.Profile ?? WorldFeedProfile.Default);

        demands[key] = (demands.TryGetValue(
            key: key,
            value: out var existing
        )
            ? RichestProfile(
                left: existing,
                right: requested
            )
            : requested
        );
    }
    // Recomputes webcam demand from the live consumers — the screen slots whose current source is a camera, the
    // persistent probe declarations, and the actively retained HUD frame sources (m_frameSourceReferences) — then
    // syncs every device's open feeds to the result. Called once per publish (WorldScreenBinder.Device.Camera.cs's
    // CaptureCamera) rather than only on a membership change: a seat's DEMANDED (sensor, profile) can stay fixed
    // while its RESOLVED device changes underneath it (player.assign moving a camera to a different seat), and only
    // ReconcileCameraFeedsToDemand's per-device pass (driven by the roster's current seating) observes that — so it
    // always runs, even when this method's rebuilt m_cameraDemand is byte-for-byte the same as last frame's. A
    // screen/probe/HUD change and a roster reassignment therefore both resolve within one produced frame with no
    // imperative "declare"/"undeclare" bookkeeping to keep in step (the one-publish seam). Zero-alloc: m_cameraDemand
    // itself is the reused buffer (cleared and refilled in place; it holds at most a handful of (seat, sensor) pairs).
    private void ReconcileCameraDemand() {
        m_cameraDemand.Clear();

        foreach (var slot in m_slots.Values) {
            // A screen showing a camera reads its source instance, whose feed resolves the seat's shared feed this demand
            // opens.
            if (!WorldImageProducerSettings.TryCamera(
                camera: out var shown,
                source: ShownOf(screen: slot.Index)
            )) {
                continue;
            }

            var requested = (shown.Profile ?? WorldFeedProfile.Default);
            var key = ((shown.Seat ?? DefaultViewSeat), shown.Sensor);

            m_cameraDemand[key] = (m_cameraDemand.TryGetValue(
                key: key,
                value: out var existing
            )
                ? RichestProfile(
                    left: existing,
                    right: requested
                )
                : requested
            );
        }

        foreach (var entry in m_probeCameraDemand) {
            foreach (var requested in entry.Value) {
                m_cameraDemand[entry.Key] = (m_cameraDemand.TryGetValue(
                    key: entry.Key,
                    value: out var existing
                )
                    ? RichestProfile(
                        left: existing,
                        right: requested
                    )
                    : requested
                );
            }
        }

        foreach (var entry in m_frameSourceReferences.Keys) {
            if (WorldImageProducerSettings.TryCamera(
                camera: out var camera,
                source: entry.Source
            )) {
                MergeCameraDemand(
                    camera: camera,
                    demands: m_cameraDemand,
                    fallbackSeat: entry.Seat
                );
            }
        }

        ReconcileCameraFeedsToDemand();
    }
    // Syncs every known device's open feeds to m_cameraDemand under the roster's CURRENT seating: a device's feed
    // whose (resolved seat, sensor) is no longer demanded is dropped (the device's graph then closes on the next
    // ServiceCameraDeviceGraph pass once it carries no feeds); a feed whose demanded profile changed is replaced;
    // every demand entry is then ensured against whichever device the roster resolves it to.
    private void ReconcileCameraFeedsToDemand() {
        RetireUndemandedCameraFeeds();

        foreach (var (seat, sensor) in m_cameraDemand.Keys) {
            _ = TryFulfillCameraDemand(
                seat: seat,
                sensor: sensor
            );
        }
    }
}
