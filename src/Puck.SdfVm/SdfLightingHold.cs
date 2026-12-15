using System.Globalization;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// One residency's reservation of the lighting's device storage (<see cref="SdfResidencySelector.ReserveLighting"/>),
/// under <see cref="SdfResidencySelector.LightingOwner"/>: its irradiance table, its hit, camera-sample and batch caches
/// and its occluded-light masks at their bound,
/// and the trace words its standing static meshes need in the probe scenes.
/// <para>
/// Invariant: the pool counts the lighting's storage from the frame its volume first stages, not from the frames that
/// allocate it, so the selector's elastic budget (what the pool's limit leaves the mesh region after everything held and
/// promised) does not fall when the lighting first lights. Enforced by the reservation alone: the account counts the
/// owner's peak less what its resources hold as promised, and every resource the lighting allocates is named under the
/// owner, so an allocation moves bytes from promised to held and leaves their sum standing. The guarantee stops at the
/// estimate: the trace words are sized from each traced mesh's triangles before its hierarchy is built
/// (<see cref="SdfMeshIrradianceScene.EstimateGpuWords"/>), so the budget moves by what the built scene holds past or
/// short of it. The device charges each shared geometry once and keeps acceleration structures charged through retirement.
/// </para>
/// The volume's layouts are a ladder, finest first (<see cref="MemoryAccount.DeviceReservation.ReserveRung"/>): a pool
/// with no room for the layout the views ask for steps the lighting down to a coarser one rather than reading over its
/// limit, and only the coarsest, the residency's floor (fixed storage, never refused), reads over the limit when even it
/// has no room, rather than ending the lighting. <see cref="Reserve"/> runs on the thread that prepares the residency;
/// <see cref="Describe"/> reads from any thread, a diagnostic that may see one part's update before another's.
/// </summary>
public sealed class SdfLightingHold : IDisposable {
    private readonly MemoryAccount m_account;
    private readonly MemoryAccount.DeviceReservation m_device;
    private bool m_disposed;

    private readonly SdfLightingGeometry m_geometry;
    private SdfMeshIrradiance.TraceEstimate Trace { get; set; }
    internal void StandDown() {
        Trace.Clear();
        Trace = new SdfMeshIrradiance.TraceEstimate(m_geometry);
        _ = m_device.TryReserve(0);
        TableBytes = CacheBytes = TraceBytes = 0;
    }
    internal long TraceBytesFor(SdfFrame frame) => checked(Trace.Update(frame.DrawRows) * sizeof(uint));
    internal SdfLightingHold(MemoryAccount account, MemoryAccount.DeviceReservation device, SdfLightingGeometry geometry) {
        m_account = account;
        m_geometry = geometry;
        m_device = device;
        Trace = new SdfMeshIrradiance.TraceEstimate(geometry);
    }

    /// <summary>Gets the bytes reserved for the irradiance table.</summary>
    public long TableBytes { get; private set; }
    /// <summary>Gets the bytes reserved for the hit, camera-sample and batch caches and the occluded-light masks.</summary>
    public long CacheBytes { get; private set; }
    /// <summary>Gets the bytes reserved for the trace words the standing static meshes need.</summary>
    public long TraceBytes { get; private set; }
    /// <summary>Gets the bytes the residency reserves in all.</summary>
    public long Bytes => checked((TableBytes + CacheBytes) + TraceBytes);
    /// <summary>Gets whether the lighting reservation is standing on its floor rung
    /// (<see cref="MemoryAccount.DeviceReservation.AtFloor"/>): the coarsest layout, whose convergence work is admitted
    /// as part of the floor.</summary>
    public bool AtFloor => (!m_disposed && m_device.AtFloor);

    /// <summary>Reserves the finest of the lighting's layouts the pool has room for, each its table and caches with the
    /// trace words every layout shares, and the coarsest the floor (<see cref="MemoryAccount.DeviceReservation.ReserveRung"/>).
    /// A disposed hold reserves nothing and answers the finest layout.</summary>
    /// <param name="layouts">The layouts' table and cache bytes, finest first and the floor last, none larger than the
    /// one before it, each table naming its layout.</param>
    /// <param name="traceBytes">The bytes of the trace words the standing static meshes need.</param>
    /// <returns>The layout held: an index into <paramref name="layouts"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="layouts"/> is empty, a part is negative, or a layout is larger
    /// than the one before it.</exception>
    public int Reserve(ReadOnlySpan<(long Table, long Cache)> layouts, long traceBytes) {
        if (layouts.IsEmpty) { throw new ArgumentException(message: "The lighting holds at least its floor's layout.", paramName: nameof(layouts)); }
        ArgumentOutOfRangeException.ThrowIfNegative(value: traceBytes);
        if (m_disposed) { return 0; }

        Span<long> peaks = stackalloc long[layouts.Length];
        // A layout is named by its table, which its tier and levels alone size: the trace words every layout shares move
        // each rung's peak, never which layout it is.
        Span<long> keys = stackalloc long[layouts.Length];

        for (var at = 0; (at < layouts.Length); at++) {
            if ((layouts[at].Table < 0L) || (layouts[at].Cache < 0L)) { throw new ArgumentException(message: "A layout's parts are at least zero.", paramName: nameof(layouts)); }
            peaks[at] = checked((layouts[at].Table + layouts[at].Cache) + traceBytes);
            keys[at] = layouts[at].Table;
        }

        var held = m_device.ReserveRung(keys: keys, peaks: peaks);

        TableBytes = layouts[held].Table;
        CacheBytes = layouts[held].Cache;
        TraceBytes = traceBytes;
        return held;
    }
    /// <summary>Describes the reservation for <c>world.residency</c>: the residency's parts, and the owner's reservation
    /// over every residency (its peak, what its resources hold and the part still promised).</summary>
    /// <returns>One line of <c>key=value</c> fields.</returns>
    public string Describe() {
        var owner = default(MemoryReservationReading);

        foreach (var reading in m_account.ReadReservations()) {
            if ((reading.Pool == m_device.Pool) && string.Equals(a: reading.Owner, b: m_device.Owner, comparisonType: StringComparison.Ordinal)) { owner = reading; break; }
        }
        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"lighting reserved={Bytes}B table={TableBytes}B caches={CacheBytes}B trace={TraceBytes}B rung={m_device.Rung} | owner {m_device.Owner} peak={owner.Peak}B held={owner.Held}B promised={owner.Promised}B stepped={owner.Stepped} step-downs={owner.StepDowns}");
    }
    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        Trace.Clear();
        m_device.Dispose();
    }
}
