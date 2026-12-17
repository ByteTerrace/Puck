using System.Globalization;

namespace Puck.Cli.Analysis;

/// <summary>Which test methods of one suite reached which edits of a schema, read from the records every process of a
/// reach run wrote: one <c>id</c>, tab, <c>Namespace.Class.Method</c> line for the first time each method reached each
/// edit, and <see cref="MutationSchema.Unattributed"/> for a check reached outside any test.</summary>
public sealed class MutationReach {
    private readonly Dictionary<int, HashSet<string>> m_methods;

    private MutationReach(Dictionary<int, HashSet<string>> methods) {
        m_methods = methods;
    }

    /// <summary>Reads every record file in <paramref name="directory"/>. A torn last line, as a killed process leaves,
    /// is ignored.</summary>
    public static MutationReach Read(string directory) => Parse(lines: Directory.EnumerateFiles(path: directory, searchPattern: "*.hits").Order(comparer: StringComparer.Ordinal).SelectMany(selector: File.ReadLines));
    /// <summary>Reads reach records.</summary>
    public static MutationReach Parse(IEnumerable<string> lines) {
        var methods = new Dictionary<int, HashSet<string>>();

        foreach (var line in lines) {
            var tab = line.IndexOf(value: '\t', comparisonType: StringComparison.Ordinal);

            if ((tab <= 0) || (tab == (line.Length - 1)) || !int.TryParse(provider: CultureInfo.InvariantCulture, result: out var id, s: line.AsSpan(length: tab, start: 0), style: NumberStyles.None)) {
                continue;
            }
            if (!methods.TryGetValue(key: id, value: out var set)) {
                methods[id] = set = new HashSet<string>(comparer: StringComparer.Ordinal);
            }
            _ = set.Add(item: line[(tab + 1)..]);
        }
        return new MutationReach(methods: methods);
    }

    /// <summary>Whether anything in the run reached the edit.</summary>
    public bool Reaches(int id) => m_methods.ContainsKey(key: id);
    /// <summary>Whether the edit was reached outside any test, where no method can be blamed or excused.</summary>
    public bool Unattributed(int id) => (m_methods.TryGetValue(key: id, value: out var set) && set.Contains(item: MutationSchema.Unattributed));
    /// <summary>Whether <paramref name="method"/> reached the edit.</summary>
    public bool Covers(int id, string method) => (m_methods.TryGetValue(key: id, value: out var set) && set.Contains(item: method));
    /// <summary>The test methods that reached the edit.</summary>
    public IReadOnlySet<string> Methods(int id) => (m_methods.TryGetValue(key: id, value: out var set) ? set : []);
}
