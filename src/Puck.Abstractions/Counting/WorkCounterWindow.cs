namespace Puck.Abstractions.Counting;

/// <summary>
/// A window over work counter sources: <see cref="Open"/> records every kind's value and clears every peak, and
/// <see cref="Moved"/> lists each kind that recorded work since, so a reader learns what moved without diffing two whole
/// readouts. A total moved when its value differs from the one recorded at the open; a peak moved when it reads above zero,
/// since the open cleared it, and the value it held just before the open is kept beside it as the reference a reader
/// judges it against (the largest step the work took before the window).
/// </summary>
/// <remarks>Sources are told apart by reference, so a source that appears after the open (a render node built later) has
/// no value recorded and is listed with every kind above zero. Not thread-safe: one reader owns a window.</remarks>
public sealed class WorkCounterWindow {
    private readonly Dictionary<IWorkCounterSource, long[]> m_begin = new(comparer: ReferenceEqualityComparer.Instance);

    /// <summary>Gets whether <see cref="Open"/> has run.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Opens the window: records the value of every kind of every source, then clears each source's peaks
    /// (<see cref="IWorkCounterSource.ClearPeaks"/>). An open window is replaced.</summary>
    /// <param name="sources">The sources the window covers.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sources"/> is <see langword="null"/>.</exception>
    public void Open(IEnumerable<IWorkCounterSource> sources) {
        ArgumentNullException.ThrowIfNull(sources);
        m_begin.Clear();

        foreach (var source in sources) {
            var kinds = source.WorkKinds;
            var values = new long[kinds.Length];

            for (var index = 0; (index < kinds.Length); index++) {
                _ = source.TryRead(kind: kinds[index], value: out values[index]);
            }

            m_begin[source] = values;
            source.ClearPeaks();
        }

        IsOpen = true;
    }

    /// <summary>Returns the values <see cref="Open"/> recorded for a source, in the order of its kinds: a total's value
    /// and a peak's value just before the open cleared it.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The recorded values, or an empty span for a source the open did not see.</returns>
    public ReadOnlySpan<long> Recorded(IWorkCounterSource source) =>
        (m_begin.TryGetValue(key: source, value: out var values) ? values : []);

    /// <summary>Appends every kind of the given sources that recorded work since <see cref="Open"/>.</summary>
    /// <param name="sources">The sources to read; a source the open did not see is read as starting from nothing.</param>
    /// <param name="moves">Receives one entry per moved kind, in source order and then the source's kind order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sources"/> or <paramref name="moves"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The window was never opened.</exception>
    public void Moved(IEnumerable<IWorkCounterSource> sources, List<WorkCounterMove> moves) {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(moves);

        if (!IsOpen) {
            throw new InvalidOperationException(message: "The window was never opened.");
        }

        foreach (var source in sources) {
            var kinds = source.WorkKinds;
            var begin = m_begin.GetValueOrDefault(key: source);

            for (var index = 0; (index < kinds.Length); index++) {
                var kind = kinds[index];

                if (!source.TryRead(kind: kind, value: out var end)) {
                    continue;
                }

                long? start = ((begin is null) ? null : begin[index]);
                var moved = ((kind.IsPeak || (start is null)) ? (end > 0) : (end != start));

                if (moved) {
                    moves.Add(item: new WorkCounterMove(Source: source, Kind: kind, Begin: start, End: end));
                }
            }
        }
    }
}

/// <summary>One kind that recorded work inside a <see cref="WorkCounterWindow"/>.</summary>
/// <param name="Source">The source that counts it.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Begin">For a total, its value when the window opened; for a peak, the peak it held just before the open
/// cleared it; <see langword="null"/> for a source the open did not see.</param>
/// <param name="End">The value read now: a total's running total, or the peak raised since the open.</param>
public readonly record struct WorkCounterMove(IWorkCounterSource Source, WorkKind Kind, long? Begin, long End) {
    /// <summary>Gets the work the window recorded: a total's change, or a peak's value.</summary>
    public long Change => (Kind.IsPeak ? End : (End - (Begin ?? 0L)));
}
