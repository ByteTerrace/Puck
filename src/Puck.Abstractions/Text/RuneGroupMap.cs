using System.Text;

namespace Puck.Abstractions.Text;

/// <summary>Maps case-insensitive Unicode scalars to explicitly authored groups and an optional fallback.</summary>
public sealed class RuneGroupMap<T> {
    private readonly Dictionary<Rune, T> m_values = new();
    private readonly T m_fallback = default!;
    private readonly bool m_hasFallback;

    /// <summary>Builds a map. A null group names the fallback. Empty and overlapping groups are invalid.</summary>
    public RuneGroupMap(IEnumerable<(string? Characters, T Value)> groups) {
        foreach (var (characters, value) in groups) {
            if (characters is null) {
                if (m_hasFallback) {
                    throw new ArgumentException("Only one fallback group may be declared.", nameof(groups));
                }
                m_hasFallback = true;
                m_fallback = value;
                continue;
            }
            if (characters.Length == 0) {
                throw new ArgumentException("A character group cannot be empty.", nameof(groups));
            }
            foreach (var rune in characters.EnumerateRunes()) {
                if (!m_values.TryAdd(Rune.ToLowerInvariant(rune), value)) {
                    throw new ArgumentException($"Character '{rune}' occurs more than once in the groups.", nameof(groups));
                }
            }
        }
    }

    /// <summary>Looks up a character, optionally allowing the fallback.</summary>
    public bool TryGet(Rune rune, bool allowFallback, out T value) {
        if (m_values.TryGetValue(Rune.ToLowerInvariant(rune), out value!)) {
            return true;
        }
        value = m_fallback;
        return allowFallback && m_hasFallback;
    }
}
