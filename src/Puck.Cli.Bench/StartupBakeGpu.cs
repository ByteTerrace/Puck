using System.Globalization;

namespace Puck.Cli.Bench;

// Kernel readings are per completion, including worlds retired by the final census.
// Lighting counters are cumulative for the host. A stalled census must never add to them.
internal sealed class StartupBakeGpu {
    private readonly SortedDictionary<string, double> m_times = new(StringComparer.Ordinal);
    private bool m_complete = true;
    private int m_kernels;

    public IReadOnlyDictionary<string, double>? Readings => m_times.Count == 0 ? null : m_times;

    public void ReadLighting(string line) {
        const string Prefix = "sdf.mesh-gi.gpu-";
        const string Suffix = "-nanoseconds";
        var text = line.AsSpan().Trim();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) { return; }
        var end = text.IndexOf(' ');
        if (end <= Prefix.Length + Suffix.Length || !text[..end].EndsWith(Suffix, StringComparison.Ordinal)) { return; }
        var operation = text[Prefix.Length..(end - Suffix.Length)];
        // Query work is already included in trace and relight. Wait, price and flight are not GPU spans.
        if (operation is not ("trace" or "relight" or "select" or "camera-sample" or "structure")) { return; }
        if (long.TryParse(text[(end + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ns)) {
            m_times[$"gi.{operation}"] = ns / 1e6;
        }
    }

    public void ReadKernels(string done) {
        if (!m_complete) { return; }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kernels = CliLineFields.Field(done, "kernels");
        if (kernels is not null && kernels.StartsWith('[')) {
            foreach (var entry in kernels[1..].TrimEnd(']').Split(';')) {
                const string Marker = ":gpu=";
                var nameEnd = entry.IndexOf(Marker, StringComparison.Ordinal);
                var end = entry.IndexOf("ms/", StringComparison.Ordinal);
                if (nameEnd <= 0 || end <= nameEnd + Marker.Length ||
                    !double.TryParse(entry.AsSpan()[(nameEnd + Marker.Length)..end], NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out var ms) || !double.IsFinite(ms)) { Invalidate(); return; }
                var key = $"kernel.{entry[..nameEnd]}";
                if (!seen.Add(key) || (m_kernels > 0 && !m_times.ContainsKey(key))) { Invalidate(); return; }
                m_times[key] = m_times.GetValueOrDefault(key) + ms;
            }
        }
        if (seen.Count == 0 || (m_kernels > 0 && seen.Count != m_kernels)) { Invalidate(); }
        m_kernels = seen.Count;
    }

    // A partial sum would reward a missing residency. Lighting is sampled independently.
    private void Invalidate() {
        m_complete = false;
        foreach (var key in m_times.Keys.Where(name => name.StartsWith("kernel.", StringComparison.Ordinal)).ToArray()) {
            m_times.Remove(key);
        }
    }
}
