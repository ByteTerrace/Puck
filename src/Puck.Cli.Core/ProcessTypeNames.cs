using System.Globalization;
using System.Text;

namespace Puck.Cli;

/// <summary>Type names shared by diagnostic sessions on the same live runtime. EventPipe can
/// omit type rows it has already supplied to an earlier session, including one from another CLI.</summary>
public static class ProcessTypeNames {
    /// <summary>Fills missing live type names from a previous dump and saves this dump's live names.
    /// A current name always wins. Type IDs, unlike names, are specific to one process lifetime.</summary>
    public static int Complete(string directory, int processId, long startTicks, HashSet<ulong> live, Dictionary<ulong, string> names) {
        var reused = 0;
        try {
            var marks = ProcessMarks.Among(directory, new Dictionary<int, long> { [processId] = startTicks }, prune: true);
            if (marks.TryGetValue((processId, startTicks), out var file)) {
                foreach (var line in File.ReadLines(file)) {
                    var tab = line.IndexOf('\t');
                    if (tab <= 0 || tab == line.Length - 1 ||
                        !ulong.TryParse(line.AsSpan(0, tab), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) ||
                        !live.Contains(id) || names.ContainsKey(id)) { continue; }
                    var name = line[(tab + 1)..];
                    if (!string.IsNullOrWhiteSpace(name) && name != "?") { names.Add(id, name); reused++; }
                }
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            // A failed read must not replace a complete dictionary with a partial one.
            return reused;
        }
        var text = new StringBuilder();
        foreach (var (id, name) in names) {
            if (!live.Contains(id) || name.AsSpan().ContainsAny('\n', '\r')) { continue; }
            text.Append(CultureInfo.InvariantCulture, $"{id:x}\t{name}\n");
        }
        if (text.Length != 0) { ProcessMarks.Write(directory, processId, startTicks, text.ToString()); }
        return reused;
    }
}
