namespace Puck.Abstractions.Gpu;

/// <summary>Whether a device's memory reading holds figures.</summary>
public enum GpuMemoryReadingState {
    /// <summary>No device is brought up, or the host has no real device: nothing was read.</summary>
    Absent,
    /// <summary>The device was lost and is being recreated: the reading it had no longer describes a device.</summary>
    Lost,
    /// <summary>The figures were read from the device's API.</summary>
    Read,
}

/// <summary>One segment's figures as its API last reported them, in bytes.</summary>
/// <param name="Segment">The segment.</param>
/// <param name="Budget">What the API says the process may use in the segment: <c>DXGI_QUERY_VIDEO_MEMORY_INFO.Budget</c>
/// or <c>VkPhysicalDeviceMemoryBudgetPropertiesEXT.heapBudget</c>, or the heap's size where the API reports no budget
/// (<see cref="GpuMemoryReading.Estimated"/>).</param>
/// <param name="Usage">What the API says the process uses in the segment, which includes driver and presentation
/// memory no counted allocation holds: <c>CurrentUsage</c> or <c>heapUsage</c>; <see langword="null"/> where the API
/// reports none.</param>
/// <param name="AvailableForReservation">What the process may reserve in the segment
/// (<c>AvailableForReservation</c>); <see langword="null"/> where the API has no reservation (Vulkan).</param>
/// <param name="CurrentReservation">What the process has reserved in the segment (<c>CurrentReservation</c>);
/// <see langword="null"/> where the API has no reservation (Vulkan).</param>
public readonly record struct GpuSegmentReading(GpuMemorySegment Segment, ulong Budget, ulong? Usage, ulong? AvailableForReservation, ulong? CurrentReservation);

/// <summary>
/// A device's memory budget reading: for each segment the device budgets, what the API says the process may use and
/// is using. A device that is absent, lost or being recreated reads as such (<see cref="State"/>), never as zeros. A
/// reading is immutable; its device publishes a new one at each refresh (<see cref="GpuMemoryReadingRefresh"/>), and
/// <see cref="Serial"/> moves when a budget changes.
/// </summary>
public sealed class GpuMemoryReading {
    private GpuMemoryReading(GpuMemoryReadingState state, ulong serial, bool estimated, GpuMemorySegments? segments, GpuSegmentReading[] readings) {
        State = state;
        Serial = serial;
        Estimated = estimated;
        Layout = segments;
        m_rows = readings;
    }

    /// <summary>Gets the reading of a host with no device brought up.</summary>
    public static GpuMemoryReading Absent { get; } = new(estimated: false, readings: [], segments: null, serial: 0UL, state: GpuMemoryReadingState.Absent);

    /// <summary>Gets whether the reading holds figures, or why it holds none.</summary>
    public GpuMemoryReadingState State { get; }
    /// <summary>Gets the count of budget changes the device has published (<see cref="GpuMemoryReadingRefresh"/>): it
    /// moves when a budget, the segments or the estimate change, not for usage; zero when nothing was read.</summary>
    public ulong Serial { get; }
    /// <summary>Gets whether the figures are estimates: Vulkan without <c>VK_EXT_memory_budget</c>, where each budget is
    /// the heap's size and no usage is reported.</summary>
    public bool Estimated { get; }
    /// <summary>Gets the device's segments and their pools, or <see langword="null"/> when nothing was read.</summary>
    public GpuMemorySegments? Layout { get; }
    /// <summary>Gets each segment's figures, in index order; empty when nothing was read.</summary>
    public IReadOnlyList<GpuSegmentReading> Segments => m_rows;
    private readonly GpuSegmentReading[] m_rows;

    /// <summary>Returns a frame view backed by this immutable reading.</summary>
    /// <returns>The same figures, without another copy.</returns>
    public GpuMemoryReadingView Borrow() => new(this, m_rows);

    /// <summary>Returns the reading of a device that was lost and is being recreated.</summary>
    /// <param name="serial">The serial of the last reading the lost device published.</param>
    /// <returns>The reading.</returns>
    public static GpuMemoryReading Lost(ulong serial) => new(estimated: false, readings: [], segments: null, serial: serial, state: GpuMemoryReadingState.Lost);
    /// <summary>Returns a reading of figures read from a device's API.</summary>
    /// <param name="segments">The device's segments.</param>
    /// <param name="readings">One reading for each of <paramref name="segments"/>, in its order.</param>
    /// <param name="estimated">Whether the figures are estimates.</param>
    /// <param name="serial">The reading's serial; positive.</param>
    /// <returns>The reading.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="segments"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="readings"/> does not hold one reading per segment, in order.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="serial"/> is zero.</exception>
    public static GpuMemoryReading Read(GpuMemorySegments segments, ReadOnlySpan<GpuSegmentReading> readings, bool estimated, ulong serial) {
        ArgumentOutOfRangeException.ThrowIfZero(value: serial);
        Validate(segments: segments, readings: readings);
        return new(estimated: estimated, readings: readings.ToArray(), segments: segments, serial: serial, state: GpuMemoryReadingState.Read);
    }

    internal static void Validate(GpuMemorySegments segments, ReadOnlySpan<GpuSegmentReading> readings) {
        ArgumentNullException.ThrowIfNull(argument: segments);

        if (readings.Length != segments.Segments.Count) {
            throw new ArgumentException(message: $"A reading holds one figure set per segment: {segments.Segments.Count} segments, {readings.Length} readings.", paramName: nameof(readings));
        }
        for (var index = 0; (index < readings.Length); index++) {
            if (readings[index].Segment != segments.Segments[index]) {
                throw new ArgumentException(message: $"Reading {index} names segment {readings[index].Segment.Name}, not {segments.Segments[index].Name}.", paramName: nameof(readings));
            }
        }
    }
}

/// <summary>One synchronous read on the device's frame thread. The producer owns the rows until the next
/// refresh, loss or teardown. Copy before that boundary. Cross-thread and retained readers use
/// <see cref="IGpuDeviceContext.MemoryReading"/>.</summary>
public readonly ref struct GpuMemoryReadingView {
    internal GpuMemoryReadingView(GpuMemoryReading snapshot, ReadOnlySpan<GpuSegmentReading> rows) {
        Snapshot = snapshot;
        Segments = rows;
        Layout = snapshot.Layout;
        Estimated = snapshot.Estimated;
        Serial = snapshot.Serial;
        Publication = (snapshot, 0UL);
    }

    internal GpuMemoryReadingView(GpuMemorySegments layout, ReadOnlySpan<GpuSegmentReading> rows, bool estimated, ulong serial, object source, ulong revision) {
        Layout = layout;
        Segments = rows;
        Estimated = estimated;
        Serial = serial;
        Publication = (source, revision);
    }

    /// <summary>Gets the immutable backing reading of a fixed view. Live rows have no snapshot.</summary>
    public GpuMemoryReading? Snapshot { get; }
    /// <summary>Gets the device's segments, absent on device loss or before the first refresh.</summary>
    public GpuMemorySegments? Layout { get; }
    /// <summary>Gets the published values in layout order.</summary>
    public ReadOnlySpan<GpuSegmentReading> Segments { get; }
    /// <summary>Gets whether the values are estimates.</summary>
    public bool Estimated { get; }
    /// <summary>Gets the budget serial. It stands through a usage-only change.</summary>
    public ulong Serial { get; }
    /// <summary>Gets the identity of this publication. A new device has a distinct source and any changed
    /// figure advances the revision, even when its budget stands.</summary>
    public (object Source, ulong Revision) Publication { get; }
}

/// <summary>
/// The one rule by which a device refreshes its memory reading, for every backend: it reads when its API signals a
/// change (Direct3D 12's budget-change event), when it has not read yet, and otherwise at most once every
/// <see cref="Interval"/>, since usage moves with every allocation and no API signals it; and a published reading's
/// <see cref="GpuMemoryReading.Serial"/> moves only when a budget, the segments or the estimate differ from the last
/// reading, never for usage alone. Refresh and borrow on one owning thread. Any thread can request an
/// immutable <see cref="Reading"/> without racing the frame thread's next publication.
/// </summary>
/// <param name="serial">The serial of the last reading the device's predecessor published, so a recreated device's
/// serial keeps moving forward; zero for none.</param>
public sealed class GpuMemoryReadingRefresh(ulong serial) {
    private readonly Lock m_gate = new();
    private readonly object m_source = new();
    private GpuMemoryReading? m_snapshot = GpuMemoryReading.Absent;
    private GpuMemorySegments? m_layout;
    private GpuSegmentReading[] m_rows = [];
    private ulong m_revision;
    private bool m_estimated;
    private long m_readAt;
    private bool m_read;

    /// <summary>Gets the longest a reading goes unrefreshed without a signal, in <see cref="System.Diagnostics.Stopwatch"/> ticks: one
    /// second.</summary>
    public static long Interval { get; } = System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Gets the serial of the last reading published, or the predecessor's before the first.</summary>
    public ulong Serial { get; private set; } = serial;

    /// <summary>Gets the latest immutable reading, shared between readers until any figure changes.</summary>
    public GpuMemoryReading Reading {
        get {
            lock (m_gate) {
                return m_snapshot ??= GpuMemoryReading.Read(m_layout!, m_rows, m_estimated, Serial);
            }
        }
    }

    /// <summary>Reads on the refresh thread, valid until this device next publishes or is lost.</summary>
    /// <returns>A view of the current publication, without making a snapshot.</returns>
    public GpuMemoryReadingView Borrow() => ((m_layout is null)
        ? m_snapshot!.Borrow()
        : new GpuMemoryReadingView(m_layout, m_rows, m_estimated, Serial, m_source, m_revision));

    /// <summary>Publishes the loss of this device, retaining its budget serial for recreation.</summary>
    public void MarkLost() {
        lock (m_gate) {
            m_layout = null;
            m_snapshot = GpuMemoryReading.Lost(serial: Serial);
        }
    }

    /// <summary>Returns whether a read is due.</summary>
    /// <param name="timestamp">The time now, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <param name="signalled">Whether the API signalled a change since the last read, or the device changed.</param>
    /// <returns>Whether to read.</returns>
    public bool Due(long timestamp, bool signalled) => (signalled || !m_read || ((timestamp - m_readAt) >= Interval));
    /// <summary>Copies the driver's latest figures. Publishes only a changed reading and advances the
    /// budget serial when its budgets, layout or estimate flag differ.</summary>
    /// <param name="segments">The device's segments.</param>
    /// <param name="readings">One reading for each of <paramref name="segments"/>, in its order.</param>
    /// <param name="estimated">Whether the figures are estimates.</param>
    /// <param name="timestamp">The time of the read, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <exception cref="ArgumentNullException"><paramref name="segments"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="readings"/> does not hold one reading per segment, in order.</exception>
    public void Publish(GpuMemorySegments segments, ReadOnlySpan<GpuSegmentReading> readings, bool estimated, long timestamp) {
        GpuMemoryReading.Validate(segments, readings);
        var budgetChanged = (!ReferenceEquals(m_layout, segments) || (m_estimated != estimated));
        var same = !budgetChanged;

        for (var index = 0; !budgetChanged && (index < readings.Length); index++) {
            budgetChanged = (m_rows[index].Budget != readings[index].Budget);
            same &= (m_rows[index] == readings[index]);
        }

        if (!same) {
            lock (m_gate) {
                if (m_rows.Length != readings.Length) { m_rows = new GpuSegmentReading[readings.Length]; }
                readings.CopyTo(m_rows);
                m_layout = segments;
                m_estimated = estimated;
                if (budgetChanged) { Serial++; }
                m_revision++;
                m_snapshot = null;
            }
        }
        m_readAt = timestamp;
        m_read = true;
    }
}
