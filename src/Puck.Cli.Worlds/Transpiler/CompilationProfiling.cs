using Puck.Transpiler.Lowering;
using System.Globalization;

namespace Puck.Cli.Transpiler;

// `puck compile --profile N`: the verb's compiles charge one process-wide evaluation profile, and the N declarations that
// spent the most work are reported by inclusive and by own work when the verb ends.
internal sealed class CompilationProfiling : IDisposable {
    private readonly DocumentEvaluationProfile m_profile = new();
    private readonly int m_count;

    private CompilationProfiling(int count) {
        m_count = count;
        DocumentEvaluationProfile.Active = m_profile;
    }

    public static CompilationProfiling? Start(int count) => ((count > 0) ? new CompilationProfiling(count: count) : null);

    public void Dispose() {
        DocumentEvaluationProfile.Active = null;
        var entries = m_profile.Entries;

        Report(entries: entries, order: "inclusive", sorted: entries);
        Report(entries: entries, order: "self", sorted: [.. entries.OrderByDescending(keySelector: static entry => entry.Self)]);
    }

    private void Report(IReadOnlyList<DocumentEvaluationProfileEntry> entries, string order, IReadOnlyList<DocumentEvaluationProfileEntry> sorted) {
        Console.Error.WriteLine(value: $"compile profile: by {order} work, {entries.Count} declarations expanded");
        foreach (var entry in sorted.Take(count: m_count)) {
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"compile profile:   inclusive={entry.Inclusive,10} self={entry.Self,10} calls={entry.Calls,7}  {entry.Name} (line {entry.Line})"));
        }
    }
}
