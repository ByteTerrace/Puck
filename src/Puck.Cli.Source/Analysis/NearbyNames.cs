using System.Collections.Concurrent;
using System.Text;

namespace Puck.Cli.Analysis;

/// <summary>The declared names nearest one that matched nothing.</summary>
internal static class NearbyNames {
    private const int Offered = 3;
    private const int Tried = 40;

    /// <summary>Finds them.</summary>
    /// <param name="name">The name that matched nothing.</param>
    /// <param name="files">The C# files to look in.</param>
    /// <param name="relativeTo">The directory paths are shown relative to.</param>
    /// <returns>Up to three declared names, nearest first, each with where it is declared.</returns>
    public static IReadOnlyList<(string Name, string Where)> To(string name, IReadOnlyList<CodeFile> files, string relativeTo) {
        if (name.Length == 0) { return []; }
        // Any word of any file is a candidate; only a declared one is offered.
        var words = new ConcurrentDictionary<string, (int Distance, ConcurrentBag<CodeFile> Files)>(comparer: StringComparer.Ordinal);

        _ = Parallel.ForEach(body: file => {
            foreach (var word in WordsOf(content: file.Content)) {
                if (Distance(left: name, right: word) is { } distance) { words.GetOrAdd(key: word, valueFactory: _ => (distance, [])).Files.Add(item: file); }
            }
        }, source: files);

        var offered = new List<(string, string)>();

        foreach (var (word, (_, holders)) in words.OrderBy(keySelector: static pair => pair.Value.Distance).ThenBy(comparer: StringComparer.Ordinal, keySelector: static pair => pair.Key).Take(count: Tried)) {
            var declared = holders.OrderBy(comparer: StringComparer.Ordinal, keySelector: static file => file.Path)
                .Select(selector: file => (File: file, Declaration: DeclarationsSearch.Of(file: file).FirstOrDefault(predicate: declaration => (declaration.SimpleName == word))))
                .FirstOrDefault(predicate: static pair => (pair.Declaration is not null));

            if (declared.Declaration is { } declaration) { offered.Add(item: (word, $"{declaration.Kind} {declaration.Name}, {CliPaths.ToDisplay(fullPath: declared.File.Path, relativeTo: relativeTo)}:{declaration.Line}")); }
            if (offered.Count == Offered) { break; }
        }
        return offered;
    }
    /// <summary>Every word of a file that could be a name, in code, comments and strings alike.</summary>
    public static HashSet<string> WordsOf(byte[] content) {
        var words = new HashSet<string>(comparer: StringComparer.Ordinal);
        var lookup = words.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<char> buffer = stackalloc char[128];

        for (var start = 0; (start < content.Length); start++) {
            if (!IsWord(value: content[start])) { continue; }
            var end = start;

            while ((end < content.Length) && IsWord(value: content[end])) { end++; }
            if (((end - start) <= buffer.Length) && !char.IsAsciiDigit(c: ((char)content[start])) && Ascii.IsValid(value: content.AsSpan(length: (end - start), start: start))) {
                var length = Encoding.ASCII.GetChars(bytes: content.AsSpan(length: (end - start), start: start), chars: buffer);

                _ = lookup.Add(item: buffer[..length]);
            }
            start = end;
        }
        return words;
    }

    private static bool IsWord(byte value) => (char.IsAsciiLetterOrDigit(c: ((char)value)) || (value is ((byte)'_') or >= 0x80));
    // How far a word is from the name: nothing but case, then a few edits (one for each three letters, and one more), then a
    // word holding the name or held in it. Null when it is none of these.
    private static int? Distance(string left, string right) {
        if (left.Equals(comparisonType: StringComparison.Ordinal, value: right)) { return null; }
        if (left.Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: right)) { return 0; }
        var allowed = Math.Max(val1: 1, val2: (left.Length / 3));

        if (Math.Abs(value: (left.Length - right.Length)) <= allowed) {
            var edits = Edits(allowed: allowed, left: left, right: right);

            if (edits <= allowed) { return edits; }
        }
        return (((left.Length >= 4) && (right.Length >= 4) && (right.Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: left) || left.Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: right)))
            ? (allowed + Math.Abs(value: (left.Length - right.Length)))
            : null);
    }
    private static int Edits(string left, string right, int allowed) {
        Span<int> previous = stackalloc int[(right.Length + 1)];
        Span<int> current = stackalloc int[(right.Length + 1)];

        for (var column = 0; (column <= right.Length); column++) { previous[column] = column; }
        for (var row = 1; (row <= left.Length); row++) {
            var least = (current[0] = row);

            for (var column = 1; (column <= right.Length); column++) {
                var replaced = (previous[(column - 1)] + ((char.ToLowerInvariant(c: left[(row - 1)]) == char.ToLowerInvariant(c: right[(column - 1)])) ? 0 : 1));

                current[column] = Math.Min(val1: replaced, val2: (Math.Min(val1: previous[column], val2: current[(column - 1)]) + 1));
                least = Math.Min(val1: least, val2: current[column]);
            }
            if (least > allowed) { return (allowed + 1); }
            var swap = previous; previous = current; current = swap;
        }
        return previous[right.Length];
    }
}
