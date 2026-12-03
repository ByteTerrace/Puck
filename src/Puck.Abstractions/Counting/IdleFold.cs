using System.Globalization;
using System.Text;

namespace Puck.Abstractions.Counting;

/// <summary>
/// Collects the entries a per-node or per-source console readout leaves out because they did nothing (stale,
/// unmeasured, unavailable, skipped or all-zero), and writes them as one count line, so the readings a person needs are
/// not buried under a line for every idle machine screen or unrendered nested view. An entry has a reason and the name
/// of the node or source it belongs to; the count line groups them by reason, then by the name's family (the leading
/// letters of the name, <c>session</c> for <c>session$65$70</c>). A readout that offers the full listing names it
/// <see cref="AllWord"/>.
/// </summary>
public sealed class IdleFold {
    /// <summary>The word a readout takes to list every entry, idle ones included.</summary>
    public const string AllWord = "all";

    private readonly List<(string Reason, string Family)> m_entries = [];

    /// <summary>Gets the number of entries folded so far.</summary>
    public int Count => m_entries.Count;

    /// <summary>Folds one idle entry.</summary>
    /// <param name="reason">Why the entry is idle, such as <c>stale</c> or <c>unavailable</c>.</param>
    /// <param name="name">The name of the node or source the entry belongs to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    public void Add(string reason, string name) {
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(name);
        m_entries.Add(item: (reason, FamilyOf(name: name)));
    }

    /// <summary>Takes a position to <see cref="Rewind"/> to, for a caller that folds an entry's parts as it writes them and
    /// then finds the whole entry idle.</summary>
    /// <returns>The position.</returns>
    public int Mark() => m_entries.Count;

    /// <summary>Drops every entry folded after <paramref name="mark"/>.</summary>
    /// <param name="mark">A position <see cref="Mark"/> returned.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mark"/> is negative or past <see cref="Count"/>.</exception>
    public void Rewind(int mark) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: mark);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: mark, other: m_entries.Count);
        m_entries.RemoveRange(
            count: (m_entries.Count - mark),
            index: mark
        );
    }

    /// <summary>Gets a node or source name's family: its leading run of letters, or <c>node</c> when it has none.</summary>
    /// <param name="name">The name, such as <c>source$machine$1f</c> or <c>view:main</c>.</param>
    /// <returns>The family, such as <c>source</c> or <c>view</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static string FamilyOf(string name) {
        ArgumentNullException.ThrowIfNull(name);

        var length = 0;

        while ((length < name.Length) && char.IsAsciiLetter(c: name[length])) {
            length++;
        }

        return ((length == 0) ? "node" : name[..length]);
    }

    /// <summary>Writes the folded entries as <c>idle: &lt;reason&gt; &lt;n&gt; &lt;family&gt;, …; &lt;reason&gt; …</c> followed
    /// by how to list them, without a trailing line feed.</summary>
    /// <returns>The line, or <see langword="null"/> when nothing was folded.</returns>
    public string? Describe() {
        if (m_entries.Count == 0) {
            return null;
        }

        var groups = new List<(string Reason, List<(string Family, int Count)> Families)>();

        foreach (var (reason, family) in m_entries) {
            var group = groups.FindIndex(match: entry => (entry.Reason == reason));

            if (group < 0) {
                groups.Add(item: (reason, []));
                group = (groups.Count - 1);
            }

            var families = groups[group].Families;
            var index = families.FindIndex(match: entry => (entry.Family == family));

            if (index < 0) {
                families.Add(item: (family, 1));
            } else {
                families[index] = (family, (families[index].Count + 1));
            }
        }

        var text = new StringBuilder(value: "idle: ");

        for (var group = 0; (group < groups.Count); group++) {
            _ = text.Append(value: ((group == 0) ? string.Empty : "; ")).Append(value: groups[group].Reason);
            for (var family = 0; (family < groups[group].Families.Count); family++) {
                var (name, count) = groups[group].Families[family];

                _ = text.Append(value: ((family == 0) ? " " : ", ")).Append(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"{count} {name}{((count == 1) ? string.Empty : "s")}"
                );
            }
        }

        return text.Append(value: " (… use '").Append(value: AllWord).Append(value: "' to list)").ToString();
    }
}
