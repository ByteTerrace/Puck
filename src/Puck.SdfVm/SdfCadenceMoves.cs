namespace Puck.SdfVm;

/// <summary>
/// Per-residency change ledger of which input moved the frames whose render inputs differ from the frame before
/// (<see cref="SdfWorldTables"/>' tables signature and each view's pass block): a count for each named input over the
/// residency, and the inputs that moved in each of its latest frames, so a still scene that renders when it should stand
/// names what keeps it rendering without leaking counts from other residencies or parallel laws. A tables input
/// is a revision or region the signature folds (the irradiance publication, the lights, the sky, the transforms); a block
/// input is a value of the view's pass block (its exposure, the metered light, the camera). The bookkeeping is a compare per
/// input per frame, and a frame in which nothing moved allocates nothing. Presentation only: nothing here reaches
/// simulation state.
/// </summary>
public sealed class SdfCadenceMoves {
    private const int Frames = 48;

    private readonly Lock m_gate = new();
    private readonly Dictionary<string, long> m_counts = new(comparer: StringComparer.Ordinal);
    // The inputs that moved in each of the latest frames, the one being signed included, each list reused by the frame
    // that comes a ring later.
    private readonly List<string>[] m_recent = [.. Enumerable.Range(start: 0, count: Frames).Select(selector: static _ => new List<string>())];
    private long m_counted;

    // Notes an input moved in the frame being signed.
    internal void Note(string input) {
        lock (m_gate) {
            m_counts[input] = (m_counts.GetValueOrDefault(key: input) + 1L);

            var open = m_recent[(int)(m_counted % Frames)];

            if (!open.Contains(item: input)) { open.Add(item: input); }
        }
    }
    // Closes the frame being signed and opens the next.
    internal void EndFrame() {
        lock (m_gate) {
            m_counted++;
            m_recent[(int)(m_counted % Frames)].Clear();
        }
    }

    /// <summary>Describes the inputs that moved on this residency, as <c>world.cadence</c> reports them.</summary>
    /// <returns>The counts, most often moved first, and the latest frames' inputs, newest last; a frame in which nothing
    /// moved reads <c>-</c>.</returns>
    public string Describe() {
        lock (m_gate) {
            var text = new System.Text.StringBuilder(value: $"[world.cadence moved: frames={m_counted}");

            foreach (var (input, count) in m_counts.OrderByDescending(keySelector: static pair => pair.Value).Take(count: 24)) {
                _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"\n  {input}={count}");
            }
            _ = text.Append(value: "\n  latest frames (oldest first):");

            var closed = (int)Math.Min(val1: m_counted, val2: (Frames - 1));

            for (var index = 0; (index <= closed); index++) {
                var frame = (m_counted - closed + index);
                var moved = m_recent[(int)(frame % Frames)];

                _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"\n    {frame}{((index == closed) ? " (open)" : "")}: {((moved.Count == 0) ? "-" : string.Join(separator: ' ', values: moved))}");
            }
            return text.Append(value: ']').ToString();
        }
    }
}
