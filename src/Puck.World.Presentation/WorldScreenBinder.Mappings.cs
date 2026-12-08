using Puck.Abstractions.Machines;
using Puck.Hosting;
using Puck.World.Client;

namespace Puck.World;

public sealed partial class WorldScreenBinder : IWorldScreenImages {
    // The source a live presentation verb shows over a screen's row, by screen index; a row's next reconcile clears its
    // screen's entry.
    private readonly Dictionary<int, WorldScreenSource> m_live = [];
    // The rows ReconcileScreens last applied, and the first of them at each screen index (RowOf), which the frame asks
    // once a resident screen.
    private IReadOnlyList<WorldScreen> m_rows = [];
    private readonly Dictionary<int, WorldScreen> m_rowAt = [];
    // Bumped whenever a screen image's extent may have changed (machine swap/boot/eject, render-graph instance change,
    // probe ring provisioning/release, or active camera feed).
    private long m_extentRevision;
    private RenderGraphInstanceSet? m_lastRuntimeInstances;

    /// <summary>Gets the mapping every screen publishes for the source it shows, keyed by its source instance's handle and
    /// rebuilt from the rows <see cref="ReconcileScreens"/> last applied and the live binds over them;
    /// <see cref="Publish"/> publishes it each frame. Its <see cref="WorldScreenMappingSet.Sources"/> are the source
    /// instances the render graph runs for the screens.</summary>
    public WorldScreenMappingSet Mappings { get; } = new(world: WorldDefinitionLoader.BootInstanceName);

    /// <inheritdoc/>
    long? IWorldScreenImages.ExtentRevision => m_extentRevision;

    // Follows the boot world's machine instance map as the published table shows it: a move re-reads every machine
    // screen's extent and raises MachinesChanged. Called on the frame, as it publishes.
    private void FollowMachines() {
        var revision = (MachinesOf(world: WorldDefinitionLoader.BootInstanceName)?.InstanceRevision ?? 0UL);

        if (revision == m_machineRevision) {
            return;
        }
        m_machineRevision = revision;
        m_extentRevision++;
        MachinesChanged?.Invoke();
    }

    /// <inheritdoc/>
    /// <remarks>A machine output's extent is its framebuffer's, and a producer's or a probe output's its feed's descriptor's
    /// (the feed its source instance opened: a probe's states its provisioned ring's).</remarks>
    public bool TryExtent(int screen, out int width, out int height) {
        (width, height) = ((ShownOf(screen: screen) is WorldScreenSource.Machine machine)
            ? ExtentOf(output: MachinesOf(world: WorldDefinitionLoader.BootInstanceName)?.VideoOutput(
                instance: machine.Instance,
                output: machine.Output
            ))
            : FeedExtentOf(instance: InstanceOf(screen: screen)));

        return ((width > 0) && (height > 0));
    }
    // The extent of a machine output's framebuffer, or nothing for no output.
    private static (int Width, int Height) ExtentOf(IMachineVideoOutput? output) => ((output is { } video)
        ? (video.Width, video.Height)
        : (0, 0));
    // The extent of the image a running source instance's feed describes, or nothing for an instance that runs none.
    private (int Width, int Height) FeedExtentOf(string? instance) => (((instance is not null) && (FeedOf(instance: instance) is { } source))
        ? (((int)source.Descriptor.Width), ((int)source.Descriptor.Height))
        : (0, 0));

    // Reconciles the mappings, and the source and view instances they name, with the rows and the live binds over them.
    // Rows, cameras, live binds and nesting depth equal to the ones they were last reconciled with leave the mappings and
    // their source instances standing, so a delivery that changed no screen (a placement's response swap) composes no
    // new render-graph set.
    private void ReconcileMappings() {
        m_darkMoved = false;
        DarkSessionScreens(into: m_dark);
        if (MappingsStand()) {
            ReconcileViews();

            return;
        }

        Mappings.Reconcile(
            cameras: m_cameras,
            fallbacks: m_dark,
            live: m_live,
            screens: m_rows,
            sessionsPastDepth: (m_nestingDepth == 0)
        );
        m_mappedRows = m_rows;
        m_mappedCameras = m_cameras;
        m_mappedDepth = m_nestingDepth;
        m_mappedDark.Clear();
        m_mappedDark.UnionWith(other: m_dark);
        m_mappedLive.Clear();

        foreach (var (index, source) in m_live) {
            m_mappedLive[index] = source;
        }

        ReconcileViews();
    }
    // Reconciles the mappings with the rows a screen mutation delivered.
    private void ReconcileMappings(IReadOnlyList<WorldScreen> screens) {
        m_rows = screens;
        m_rowAt.Clear();
        for (var position = 0; (position < screens.Count); position++) {
            if (screens[position].Index >= 0) { _ = m_rowAt.TryAdd(key: screens[position].Index, value: screens[position]); }
        }
        ReconcileMappings();
    }
    // Whether the mappings were reconciled with the rows, cameras, live binds and nesting depth that stand now.
    private bool MappingsStand() {
        if (
            (m_mappedRows is not { } rows) ||
            !(m_mappedCameras ?? []).SequenceEqual(second: m_cameras) ||
            (m_mappedDepth != m_nestingDepth) ||
            !m_mappedDark.SetEquals(other: m_dark) ||
            (m_mappedLive.Count != m_live.Count) ||
            !(ReferenceEquals(objA: rows, objB: m_rows) || rows.SequenceEqual(second: m_rows))
        ) {
            return false;
        }

        foreach (var (index, source) in m_live) {
            if (!m_mappedLive.TryGetValue(key: index, value: out var mapped) || !Equals(objA: mapped, objB: source)) {
                return false;
            }
        }

        return true;
    }
    // The rows, cameras, live binds and nesting depth the mappings were last reconciled with.
    private IReadOnlyList<WorldScreen>? m_mappedRows;
    private IReadOnlyList<WorldCamera>? m_mappedCameras;
    private readonly Dictionary<int, WorldScreenSource> m_mappedLive = [];
    private int m_mappedDepth = -1;
    // The session screens whose authority refused their session, which show their fallback colour (DarkSessionScreens):
    // as they stand now, and as the mappings were last reconciled with. A slot's refusal moving sets m_darkMoved, which
    // the frame's session reconcile answers by reconciling the mappings.
    private readonly HashSet<int> m_dark = [];
    private readonly HashSet<int> m_mappedDark = [];
    private bool m_darkMoved;

    // Collects the session screens that show nothing because their authority refused the session: no feed of their own,
    // and a refusal standing. A slot that keeps a previous feed across a refused re-point still shows that feed.
    private void DarkSessionScreens(HashSet<int> into) {
        into.Clear();
        foreach (var (index, slot) in m_slots) {
            if ((slot.Session is null) && (slot.RefusedSession is not null)) {
                _ = into.Add(item: index);
            }
        }
    }
    // The source a screen shows: the one a live presentation verb bound over its row, or its row's.
    private WorldScreenSource? ShownOf(int screen) {
        if (m_live.TryGetValue(
            key: screen,
            value: out var live
        )) {
            return live;
        }

        return (m_slots.TryGetValue(
            key: screen,
            value: out var slot
        )
            ? slot.DeclaredSource
            : null
        );
    }
    // Shows a source a live presentation verb bound over a screen's row, which the render graph runs from its next frame.
    private void ShowLive(int index, WorldScreenSource source) {
        m_live[index] = source;
        ReconcileMappings();
    }

    /// <summary>Gives a screen back the source its row authors, dropping the live bind a presentation verb made over it:
    /// the <c>screen.source &lt;index&gt; row</c> path. A camera view the live bind registered is released; a row that
    /// authors a camera view binds it again, as the view self-heal does. A machine the row's screen displays is not a
    /// live bind and is left alone. Fails for an undeclared screen, or one already showing its row's source.</summary>
    /// <param name="index">The engine screen-surface index.</param>
    /// <returns>Whether the screen returned to its row's source, and a message describing the outcome.</returns>
    public (bool Ok, string Message) TryShowRow(int index) {
        if (!m_slots.TryGetValue(
            key: index,
            value: out var slot
        )) {
            return (Ok: false, Message: $"no screen {index} declared");
        }
        if (!m_live.ContainsKey(key: index)) {
            return (Ok: false, Message: $"screen {index} already shows its row's source");
        }

        Rebind(live: null, slot: slot);
        if (
            (slot.DeclaredSource is WorldScreenSource.View declared) &&
            (ResolveCamera(name: declared.CameraName) is not null) &&
            (m_viewPipelines is not null)
        ) {
            _ = TryView(
                cameraName: declared.CameraName,
                index: index
            );
        }
        ShowRow(index: index);

        return (Ok: true, Message: $"screen {index} showing its row's source");
    }

    // The one path a live retarget takes: the slot stops filming the camera view it held, releasing the registration
    // when nothing else shows it, and the screen then shows the live source, or its row's when there is none.
    private void Rebind(ScreenSlot slot, WorldScreenSource? live) {
        ReleaseSlotView(slot: slot);
        if (live is null) {
            ShowRow(index: slot.Index);
        } else {
            ShowLive(
                index: slot.Index,
                source: live
            );
        }
    }
    // Gives a screen back its row's source.
    private void ShowRow(int index) {
        if (m_live.Remove(key: index)) {
            ReconcileMappings();
        }
    }
}
