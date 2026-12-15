using System.Globalization;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// A residency nothing observes gives its tables back on a live device and builds them again when it is read: the door a
// device loss uses (the residency keeps its bake, its lighting's measured words for Parking.ForgetLightingSeconds, its
// exposures and its frame, and its next preparation builds tables from its pipeline set, which it keeps leased), opened
// by the presentation (SdfWorldPasses.BeginFrame) for a world no view has shown for a while.
//
// Invariant: no submission recorded after a park reads the parked tables, no recording reads a residency that stands
// parked, and the tables are disposed only after every submission recorded before it completed. The first holds because
// m_tables is the one reference every recording, upload and background pump reaches the tables through, and parking
// clears it on the frame thread between frames, before any residency is staged. The second holds because every render
// reaches its residency through a staging (Stage, BeginStage, StageLate through Stage), which claims the wake
// (ClaimWake) before it prepares, and a preparation that finds the residency standing parked settles nothing for the
// frame (BeginPack), so whichever door prepared it first that frame, the staging builds new tables; a read that renders
// nothing finds no tables and stands on its views' last images (StandsParked, which SdfWorldPasses.IsUnchanged and the
// readers' preparation honour). The third holds because the parked tables go to the device's one retirement
// (GpuDeviceRetirement), which disposes them once the checkpoint queued after the frame's batch completes; nothing waits
// for the device. Where it stops: a woken residency whose tables' build is refused or still waits on its pipeline set has
// no tables, and SdfWorldResidency.Staged refuses its recording by name.
public sealed partial class SdfWorldResidency {
    // The active residency-parking timings: synced from the presenting host's live frame settings (so a quality table
    // change updates already-parked residencies too), falling back to this residency's own frame settings, else None.
    private SdfResidencyParking? m_parking;
    private bool m_hasHostParking;

    /// <summary>Gets the active parking timings for this residency: the presenting session's device quality row when
    /// supplied, else this residency's own frame setting, else <see cref="SdfResidencyParking.None"/>.</summary>
    internal SdfResidencyParking Parking => (m_hasHostParking
        ? (m_parking ?? SdfResidencyParking.None)
        : (m_frame?.Settings.Parking ?? SdfResidencyParking.None));

    /// <summary>Applies the presenting session's active parking timings from the host frame, so a device-table change
    /// reaches already-parked residencies on the next frame.</summary>
    /// <param name="parking">The active parking timings, or <see langword="null"/> for none.</param>
    internal void ApplyParking(SdfResidencyParking? parking) {
        m_parking = parking;
        m_hasHostParking = true;
    }

    // The clock the residency's observation and wake are timed by (its selector's), taken when its tables are first built.
    private TimeProvider? m_clock;
    // When a reader last asked for the residency (Observe), on m_clock; zero before the first. Which instance asked.
    private long m_observedAt;
    private string? m_observedBy;
    private bool m_parked;
    private long m_parks;
    // The tables given back because their background service failed (RenewFaultedTables), and the failure last written
    // whole (EngineDiagnostics.Destination.WriteFailure).
    private long m_renewals;
    private string? m_renewedFor;
    private long m_wakes;
    // When the residency last woke, on m_clock, while its views wait for what parking took (Waking); zero otherwise.
    private long m_wokenAt;
    // When it last parked, on m_clock, and how many times over the pressed wait it must go unobserved before it parks
    // again: doubled by a wake within Parking.IdleSeconds of its park, so a world read now and then (a sky layer, a
    // window at the edge of sight) stops rebuilding its tables and lighting every few seconds, and reset by a park that
    // lasts.
    private long m_parkedAt;
    private int m_parkBackoff = 1;
    // Whether the current park has given back the lighting (ForgetParkedLighting), and how many parks have.
    private bool m_lightingForgotten;
    private long m_lightingDrops;

    /// <summary>Gets the seconds the residency must go unobserved before it parks while the device's pool stands past
    /// its limit or the sight has let it go: <see cref="SdfResidencyParking.PressedSeconds"/>, longer for a residency
    /// that woke soon after its recent parks, and never past <see cref="SdfResidencyParking.IdleSeconds"/> when idle
    /// parking is enabled; zero when pressed parking is disabled.</summary>
    internal double PressedParkAfter {
        get {
            var pressed = Parking.PressedSeconds;

            if (pressed <= 0d) { return 0d; }
            var idle = Parking.IdleSeconds;
            var after = (pressed * m_parkBackoff);

            return ((idle > 0d) ? Math.Min(val1: after, val2: idle) : after);
        }
    }
    // One more for every tables the residency builds, so a view that bound the earlier tables' objects knows to bind again.
    private long m_tablesGeneration;

    /// <summary>Gets whether the residency has given its tables back (<see cref="Park"/>) and not been read since.</summary>
    public bool IsParked => m_parked;
    /// <summary>Gets one more for every tables the residency builds, a park's wake and a device loss's rebuild among
    /// them.</summary>
    public long TablesGeneration => m_tablesGeneration;

    // Whether the presentation's sight has ever judged the world (Want): a world behind glass, observed by whether a view
    // that renders sees or nears its glass, and not by being read, since the glass's image is read every frame a consumer
    // binds it. When the sight last wanted it, on m_clock. Whether a park is to end at the residency's next preparation.
    private bool m_sighted;
    private long m_wantedAt;
    // When the current tables first held a frame the views can render (NoteFrameShown), or zero while they have not: the
    // sight's wait to let the world go starts no earlier, so a world slow to arrive is not let go before it was ever shown.
    private long m_shownAt;
    private bool m_wakeOwed;
    private bool m_observed;
    private bool m_displayed;
    private float m_packedReach = float.PositiveInfinity;

    // Preserve every root's claim through the next pressure decision,
    // even if a window also wants this residency later in the sight walk.
    internal bool Occupied { get; private set; }
    internal bool Observed { get; private set; }
    internal long RestoreBytes { get; set; }
    internal float DisplayArea => m_frame?.DisplayAreaShare ?? 0f;
    /// <summary>While pressure holds this residency parked, consumers show their authored fallback.</summary>
    public bool PressureFallback { get; private set; }

    private void BeginObservation() {
        // A held or rate-limited window is still sighted each turn. Only a
        // departure from observation interrupts its exposure history.
        if (Observed && !m_observed && m_sighted) { Exposures.Suspend(); }
        Occupied = m_displayed;
        Observed = m_observed;
        m_displayed = m_observed = false;
    }

    internal void RestorePressure() {
        if (m_tables is { } tables) { tables.Grant.ResidentReach = float.PositiveInfinity; }
        RestoreBytes = 0L;
        PressureFallback = false;
        if (Observed || m_observed) { ClaimWake(); }
    }

    internal bool CanParkForPressure => !Occupied && !PickPending && !MeshPathBake.HasSharedDemand &&
        !(KernelReloadOwed && m_kernelPublisher is null);

    internal bool ParkForPressure() {
        if (!CanParkForPressure || m_tables is not { } tables) { return false; }
        var price = ParkableBytes + (long)tables.MeshRegionNamedBytes;
        if (!Park()) { return false; }
        PressureFallback = true;
        RestoreBytes = Math.Max(1L, price);
        return true;
    }
    // Who last wanted the world and why (Want), which world.residency prints.
    private string? m_wantedBy;
    private string? m_wantedWhy;
    private long m_upkeepTrims;
    private long m_quietPolls;
    private long m_deferredReloads;
    private float m_wantedMetres = float.NaN;

    /// <summary>Gets whether the presentation's sight judges the residency (<see cref="Want"/>): its views' images may be
    /// read while it is parked, standing on the images they last rendered, and only a render or the sight wakes it.</summary>
    public bool Sighted => m_sighted;
    /// <summary>Gets whether the presentation's sight judges the residency and has not wanted it for
    /// <see cref="SdfResidencyParking.PressedSeconds"/> (when positive): no rendering view sees its glass or is led to
    /// it. A window kept rendering only so the world's meshes arrive is not kept for such a world, whose render would
    /// otherwise observe it every frame and keep it from ever parking. The wait counts from the later of the last want and
    /// the first frame the tables showed (<see cref="OwesFirstFrame"/>), and never runs while that frame is owed.</summary>
    public bool SightLetGo {
        get {
            var pressed = Parking.PressedSeconds;
            var shown = Volatile.Read(location: ref m_shownAt);

            return ((pressed > 0d) && m_sighted && (shown != 0L) && (m_clock is { } clock) && (clock.GetElapsedTime(startingTimestamp: Math.Max(val1: m_wantedAt, val2: shown)).TotalSeconds >= pressed));
        }
    }
    /// <summary>Gets whether a captured frame still needs its first renderable tables. Preparation continues through
    /// table and pipeline builds until the frame stands or the build is refused.</summary>
    public bool OwesFirstFrame => Volatile.Read(ref m_shownAt) == 0L && m_frame is not null &&
        m_pipelines.Refusal is null && m_pipelineWaiting?.Refusal is null;
    // Records the first frame the current tables hold that the views can render (SightLetGo counts from it). Called where
    // the tables become ready.
    private void NoteFrameShown() {
        if ((Volatile.Read(location: ref m_shownAt) == 0L) && (m_clock is { } clock)) { Volatile.Write(location: ref m_shownAt, value: clock.GetTimestamp()); }
    }
    /// <summary>Gets whether the residency is parked and stands only on its views' last images: no reader has asked to
    /// render it, and the sight has not wanted it, since it parked. A preparation builds no tables for it.</summary>
    public bool StandsParked => (m_parked && !m_wakeOwed);

    /// <summary>Records that the presentation's sight wants the world this frame: a view that renders sees the glass it
    /// shows on, or the glass stands near enough out of sight to be shown soon. The residency counts as observed, and a
    /// parked one builds its tables at its next preparation, which <see cref="SdfWorldPasses.BeginFrame"/> serves
    /// whether or not anything reads it, so its world and lighting stand before its glass is seen. Called on the frame
    /// thread.</summary>
    /// <param name="consumer">The instance whose sight wants the world, which <c>world.residency</c> names.</param>
    /// <param name="why">Why it is wanted, a constant word (the glass is seen, small, of unknown sight, or leads), which
    /// <c>world.residency</c> names.</param>
    /// <param name="metres">The distance the glass leads by, or <see cref="float.NaN"/> where the sight wants it.</param>
    /// <param name="displayed">The view occupies a display root.</param>
    public void Want(string consumer, string why, float metres = float.NaN, bool displayed = false) {
        m_observed |= float.IsNaN(metres);
        m_displayed |= displayed;
        if (displayed && PressureFallback) { RestorePressure(); }
        m_sighted = true;
        m_wantedBy = consumer;
        m_wantedWhy = why;
        m_wantedMetres = metres;
        if (m_clock is { } clock) { m_wantedAt = clock.GetTimestamp(); }
        ClaimWake();
    }
    /// <summary>Marks the residency as judged by the presentation's sight before anything has wanted it, so a residency
    /// nothing ever renders or wants lets go on the pressed wait (<see cref="SightLetGo"/>), counted from its first shown
    /// frame, rather than waiting on a first want that never comes, and a reader that binds its image no longer keeps it
    /// observed. A pass
    /// package judges its host so from creation (<see cref="SdfWorldPasses"/>). Called on the frame thread.</summary>
    public void JudgeBySight() => m_sighted = true;
    /// <summary>Records that a reader of the frame asked for the residency: a view the frame renders, or for a residency
    /// the sight does not judge (<see cref="Sighted"/>), a view the frame reads. A parked residency wakes at its next
    /// preparation.</summary>
    /// <param name="reader">The instance whose read or render asked, which <c>world.residency</c> names.</param>
    internal void Observe(string reader) {
        if (!m_sighted) { m_observed = true; }
        m_observedBy = reader;
        if (m_clock is { } clock) { m_observedAt = clock.GetTimestamp(); }
        ClaimWake();
    }
    // A render's, a reader's or the sight's claim on a parked residency: its next preparation builds tables. A preparation
    // that found it standing parked earlier in the frame settled nothing (BeginPack), so the claim is served this frame.
    private void ClaimWake() {
        if (m_parked && !PressureFallback) { m_wakeOwed = true; }
    }
    /// <summary>Returns the seconds since a reader last asked for the residency (<see cref="Observe"/>) or the sight last
    /// wanted it (<see cref="Want"/>), or since its tables were built when neither has, or zero before it has a
    /// clock.</summary>
    /// <returns>The seconds.</returns>
    internal double UnobservedSeconds() => ((m_clock is { } clock) && (m_observedAt != 0L))
        ? clock.GetElapsedTime(startingTimestamp: Math.Max(val1: m_observedAt, val2: m_wantedAt)).TotalSeconds
        : 0d;
    // The seconds since a timestamp on the residency's clock, or -1 for none.
    private double SecondsSince(long at) => ((m_clock is { } clock) && (at != 0L)) ? clock.GetElapsedTime(startingTimestamp: at).TotalSeconds : -1d;
    /// <summary>Gets the device bytes parking would give back: the tables' regions and buffers and their background
    /// work's slots and clients (the lighting's stores and caches among them); zero without tables.</summary>
    internal long ParkableBytes => ((m_tables is { } tables)
        ? ((long)(tables.TableBytes.DeviceLocal + tables.GpuWork.OwnedBytes.DeviceLocal))
        : 0L);
    /// <summary>Gets why a woken residency's views keep the image they last rendered, or <see langword="null"/>: for
    /// <see cref="SdfResidencyParking.WakeHoldSeconds"/> at most after a wake (when positive), until its lighting
    /// republishes the measured volume into its new tables and the meshes its draws name have landed.</summary>
    public string? Waking {
        get {
            if ((m_wokenAt == 0L) || (m_clock is not { } clock)) { return null; }
            var hold = Parking.WakeHoldSeconds;

            if ((hold <= 0d) || (clock.GetElapsedTime(startingTimestamp: m_wokenAt).TotalSeconds >= hold) || !(MeshIrradiance.Republishing || (m_tables?.MeshesArriving ?? false))) {
                m_wokenAt = 0L;
                return null;
            }
            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"its tables were built again after a park and {(MeshIrradiance.Republishing ? "its lighting republishes" : "its meshes land")}");
        }
    }

    /// <summary>Gives the residency's tables back on a live device: the tables, their regions and draw records, their
    /// shadows and their background work (the lighting's trace scene, hit cache and feedback among it) go to the device's
    /// retirement, which disposes them once every submission recorded before now has completed, and the residency's names
    /// leave the presentation's mesh region with them. It returns unfinished bake workspace after the last reader,
    /// keeps completed products for the wake, and retains its lighting's measured volume (for
    /// <see cref="SdfResidencyParking.ForgetLightingSeconds"/>), its exposures, its frame and its pipeline set, and
    /// builds its tables again when it is next read (<see cref="Prepare"/>). Called on the frame thread between frames,
    /// before any residency is staged.</summary>
    /// <returns><see langword="true"/> when the tables were given back; <see langword="false"/> when the residency has
    /// none, is released, holds its frame for a capture or has begun the frame's preparation.</returns>
    internal bool Park() {
        if (m_disposed || MeshPathBake.HasSharedDemand || (KernelReloadOwed && m_kernelPublisher is null) ||
            (m_tables is not { } tables) || (m_deviceContext is not { } device) || HoldsFrame || (m_pack != PackStage.None) || m_submitted) {
            return false;
        }

        m_parked = true;
        m_heldArrivals = false;
        m_arrivals.Clear();
        m_wakeOwed = false;
        m_wokenAt = 0L;
        m_parkedAt = (m_clock?.GetTimestamp() ?? 0L);
        m_lightingForgotten = false;
        m_parks++;
        GiveBack(tables: tables, device: device);
        MeshPathBake.ParkWorkspace();
        Exposures.Suspend();
        ParkDemand();

        return true;
    }
    // A parked residency shows nothing, so its readers leave its mesh demand; the capture that wakes it publishes them
    // again (PublishCaptured). The snapshot it held stays the base the next one is captured against, so the woken readers
    // keep their camera revisions.
    private void ParkDemand() {
        if (DisplayDemand.Observers.IsEmpty) { return; }
        MeshDemand.Observe(demand: SdfDisplayDemand.Empty);
    }
    // Gives back tables whose background service failed (SdfGpuWork.Faulted). The service refuses every later pump, and
    // only its disposal drains the failed submission, so the tables go to the retirement as a park's do and the next
    // preparation builds new ones with a fresh service. Every renewal names the failure (SdfGpuWork.Failure), written whole
    // the first time, since one a step inside the host's wait kept was thrown by no pump and reaches the log nowhere else.
    // Called on the frame thread between frames, before any residency prepares (Upkeep).
    private void RenewFaultedTables(SdfWorldTables tables) {
        if (m_deviceContext is not { } device) { return; }
        var diagnostics = Puck.Abstractions.EngineDiagnostics.For(source: "Puck.SdfVm");

        m_renewals++;
        if (diagnostics is { } output) {
            var line = string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.residency] renew residency={Name} why=background-work-failed renewals={m_renewals}");

            if (tables.GpuWork.Failure is { } failure) { output.WriteFailure(failure: failure, line: line, written: ref m_renewedFor); } else { output.WriteLine(value: line); }
        }
        GiveBack(tables: tables, device: device);
    }
    // Hands the tables, their regions, their shadows and their background work to the device's retirement, which disposes
    // them once every submission recorded before now has completed; the residency builds tables again when it is next
    // prepared (EnsureTables).
    private void GiveBack(SdfWorldTables tables, IGpuDeviceContext device) {
        var bytes = ParkableBytes;
        tables.Grant.Selector.ForgetLighting(tables.Grant);
        // The signals reset before the tables go, so a build that finds no tables behind a completed signal knows another
        // is coming (WaitTablesAsync, WaitReadyTablesAsync).
        ResetReady();
        Reset(source: ref m_tablesBuilt);
        Volatile.Write(location: ref m_tables, value: null);
        MeshPathBake.ForgetTables(tables: tables);
        m_probeTables = null;
        m_probeWork = null;
        m_drainingLight = false;
        ForgetContent();
        // The clients unwind now, so the lighting's worker waiting on a job the given-back tables will never pump lets go
        // before the retirement disposes them.
        tables.GpuWork.StopClients();
        // Its service leaves the host's waits now: the given-back tables are never pumped again, and the registration
        // would keep them reachable until the retirement disposes them.
        tables.GpuWork.Unregister();
        device.Services.Retirement.Retire(item: tables, deviceBytes: bytes);
    }
    // Gives back the measured lighting of a residency parked for Parking.ForgetLightingSeconds (when positive): its
    // irradiance volume (the probe cache's blocks and tables, the volume's words and the trace scene's hierarchies, all
    // host memory) is disposed and a fresh one stands in its place, which the next tables bind (EnsureTables hands the
    // volume to the new probe client) and which lights the world from nothing when it wakes. Only a parked residency
    // drops it: no tables, so no client or recording reads the old volume, and the parked tables' client was stopped at
    // the park and retired long before.
    private void ForgetParkedLighting() {
        var forget = UnusedPrediction ? 1d : Parking.ForgetLightingSeconds;

        if (!m_parked || m_lightingForgotten || (forget <= 0d) || (m_clock is not { } clock) || (clock.GetElapsedTime(startingTimestamp: m_parkedAt).TotalSeconds < forget)) {
            return;
        }

        var forgotten = MeshIrradiance;

        MeshIrradiance = CreateIrradiance();
        m_lightingForgotten = true;
        m_lightingDrops++;
        forgotten.Dispose();
    }
    // Leaves the parked state as new tables are built for a reader (EnsureTables).
    private void Wake() {
        m_tablesGeneration++;
        if (!m_parked) { return; }
        m_parked = false;
        m_speculative = m_arrivals.Count != 0;
        m_wakeOwed = false;
        m_wakes++;
        m_wokenAt = (m_clock?.GetTimestamp() ?? 0L);
        var idle = Parking.IdleSeconds;
        var pressed = Parking.PressedSeconds;

        m_parkBackoff = (((idle > 0d) && (pressed > 0d) && (m_clock is { } clock) && (clock.GetElapsedTime(startingTimestamp: m_parkedAt).TotalSeconds < idle))
            ? Math.Min(val1: (2 * m_parkBackoff), val2: Math.Max(val1: 1, val2: ((int)Math.Ceiling(a: (idle / pressed)))))
            : 1);
    }
    /// <summary>Describes the residency's parking for <c>world.residency</c>.</summary>
    /// <returns>One line.</returns>
    public string DescribeParking() => string.Create(provider: CultureInfo.InvariantCulture, handler: $"parking predictions={m_approaches} predicting={m_arrivals.Count} cancellations={m_cancellations} upkeep-quiet={m_quietPolls} upkeep-trims={m_upkeepTrims} reload-deferred={m_deferredReloads} pressure-fallback={(PressureFallback ? "yes" : "no")} occupied={(Occupied ? "yes" : "no")} resident-reach={m_tables?.Grant.ResidentReach ?? float.PositiveInfinity:0.###}m parked={(m_parked ? "yes" : "no")} tables-generation={TablesGeneration} kernel-generation={ShaderBatchesInstalled} glyph-atlas={m_tables?.GlyphAtlasContent ?? 0UL:x16} text-grids={m_screenDecalFrames.Count(static pair => pair.Decal is not null)} text-slots={m_tables?.SurfaceTextSlots ?? 0} sighted={(m_sighted ? "yes" : "no")} wake-owed={(m_wakeOwed ? "yes" : "no")} parks={m_parks} wakes={m_wakes} renewals={m_renewals} unobserved={UnobservedSeconds():0.0}s read-ago={SecondsSince(at: m_observedAt):0.0}s read-by={m_observedBy ?? "none"} wanted={m_wantedWhy ?? "never"}{(float.IsNaN(f: m_wantedMetres) ? string.Empty : $"@{m_wantedMetres:0.0}m")} by={m_wantedBy ?? "none"} wanted-ago={SecondsSince(at: m_wantedAt):0.0}s pressed-after={PressedParkAfter:0.0}s lighting-drops={m_lightingDrops} parkable-device-bytes={ParkableBytes} waking={(Waking is null ? "no" : "yes")}");
}
