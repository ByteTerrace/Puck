namespace Puck.SdfVm;

/// <summary>
/// Which input moved the frames whose render inputs differ from the frame before (<see cref="SdfWorldTables"/>' tables
/// signature and each view's pass block): a count for each named input over the process, and the inputs that moved in each
/// of the latest frames, so a still scene that renders when it should stand names what keeps it rendering. A tables input
/// is a revision or region the signature folds (the irradiance publication, the lights, the sky, the transforms); a block
/// input is a value of the view's pass block (its exposure, the metered light, the camera). The bookkeeping is a compare per
/// input per frame, and a frame in which nothing moved allocates nothing. Presentation only: nothing here reaches
/// simulation state.
/// </summary>
public static class SdfCadenceMoves {
    private const int Frames = 48;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, long> Counts = new(comparer: StringComparer.Ordinal);
    // The inputs that moved in each of the latest frames, the one being signed included, each list reused by the frame
    // that comes a ring later.
    private static readonly List<string>[] Recent = [.. Enumerable.Range(start: 0, count: Frames).Select(selector: static _ => new List<string>())];
    private static long Counted;

    // Notes an input moved in the frame being signed.
    internal static void Note(string input) {
        lock (Gate) {
            Counts[input] = (Counts.GetValueOrDefault(key: input) + 1L);

            var open = Recent[(int)(Counted % Frames)];

            if (!open.Contains(item: input)) { open.Add(item: input); }
        }
    }
    // Closes the frame being signed and opens the next.
    internal static void EndFrame() {
        lock (Gate) {
            Counted++;
            Recent[(int)(Counted % Frames)].Clear();
        }
    }

    /// <summary>Describes the inputs that moved, as <c>world.cadence</c> reports them.</summary>
    /// <returns>The counts, most often moved first, and the latest frames' inputs, newest last; a frame in which nothing
    /// moved reads <c>-</c>.</returns>
    public static string Describe() {
        lock (Gate) {
            var text = new System.Text.StringBuilder(value: $"[world.cadence moved: frames={Counted}");

            foreach (var (input, count) in Counts.OrderByDescending(keySelector: static pair => pair.Value).Take(count: 24)) {
                _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"\n  {input}={count}");
            }
            _ = text.Append(value: "\n  latest frames (oldest first):");

            var closed = (int)Math.Min(val1: Counted, val2: (Frames - 1));

            for (var index = 0; (index <= closed); index++) {
                var frame = (Counted - closed + index);
                var moved = Recent[(int)(frame % Frames)];

                _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"\n    {frame}{((index == closed) ? " (open)" : "")}: {((moved.Count == 0) ? "-" : string.Join(separator: ' ', values: moved))}");
            }
            return text.Append(value: ']').ToString();
        }
    }
}
