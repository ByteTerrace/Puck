using Puck.Commands;

namespace Puck.World;

/// <summary>Entries every resting page carries: a world's binding layers may author a resting row whose group is
/// <see cref="Group"/>, and its entries compose beneath the resting page of every group those layers declare, so a seat
/// reaches them from wherever it rests (a toggle into a mode of play, say). The layers compose over them, so a page that
/// binds such an entry's id or one of its sources keeps its own meaning.</summary>
public static class WorldBindingEveryGroup {
    /// <summary>The group a resting row names to be carried by every group's resting page.</summary>
    public const string Group = "*";

    /// <summary>Lifts the every-group rows out of a world's layers: each layer that authors one is replaced by itself
    /// without it, and the entries they carry are returned as one layer to compose beneath them, one resting row per group
    /// the layers declare, in the order they first declare it and under the page id the last of them rests on. A later
    /// entry replaces an earlier one of the same id.</summary>
    /// <param name="layers">The world's layers, base first; <see langword="null"/> entries are skipped. Rewritten in place.</param>
    /// <returns>The layer to compose beneath, or <see langword="null"/> when no layer authors an every-group row or none
    /// declares a resting page.</returns>
    public static BindingProfileDocument? Lift(Span<BindingProfileDocument?> layers) {
        List<BindingPageEntryDefinition>? entries = null;

        for (var index = 0; (index < layers.Length); index++) {
            if (layers[index] is not { } layer) { continue; }

            var chords = layer.Chords;
            List<BindingChordDefinition>? kept = null;

            for (var row = 0; (row < chords.Count); row++) {
                var chord = chords[row];

                if (!chord.IsResting || !string.Equals(a: chord.Group.Value, b: Group, comparisonType: StringComparison.Ordinal)) {
                    kept?.Add(item: chord);
                    continue;
                }
                kept ??= [.. chords.Take(count: row)];
                foreach (var entry in (chord.Page?.Entries ?? [])) {
                    entries ??= [];
                    if (entry.Id is { } id) { _ = entries.RemoveAll(match: held => string.Equals(a: held.Id, b: id, comparisonType: StringComparison.Ordinal)); }
                    entries.Add(item: entry);
                }
            }
            if (kept is not null) { layers[index] = (layer with { Chords = kept }); }
        }
        if (entries is null) {
            return null;
        }

        var order = new List<string>();
        var resting = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var layer in layers) {
            foreach (var row in (layer?.Chords ?? [])) {
                if (!row.IsResting || (row.Page is not { } page)) { continue; }

                var group = row.Group.Value;

                if (!resting.ContainsKey(key: group)) { order.Add(item: group); }
                resting[group] = page.Id;
            }
        }
        if (order.Count == 0) {
            return null;
        }

        var lifted = new List<BindingChordDefinition>(capacity: order.Count);

        foreach (var group in order) {
            lifted.Add(item: new BindingChordDefinition(Chord: [], Group: group, Page: new BindingPageDefinition(Entries: entries, Id: resting[group])));
        }

        return new BindingProfileDocument(Chords: lifted, Contexts: [], Modifiers: [], Version: BindingProfileDocument.CurrentVersion);
    }
}
