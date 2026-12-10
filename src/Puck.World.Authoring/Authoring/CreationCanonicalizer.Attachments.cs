using System.Text.RegularExpressions;
using Puck.Assets.Documents;

namespace Puck.World.Authoring;

public static partial class CreationCanonicalizer {
    /// <summary>Validates a document's schema and structural invariants in one pass, every violation collected rather
    /// than thrown on the first. An absent or foreign <see cref="CreationDocument.Schema"/> short-circuits to that one
    /// violation. A reference <see cref="Normalize"/> self-heals (a chain or face naming a shape that no longer exists) is
    /// no violation; an invariant normalization cannot repair without discarding meaning (a duplicate id, a non-finite
    /// number, a palette past <see cref="CreationDocument.PaletteSize"/>, an orphaned frame transform, a feed-name
    /// collision) is.
    /// <para>A creation that attaches to a base is validated composed onto it: the attachment's own form
    /// (<see cref="CreationAttachments.ValidateForm"/>), each palette entry against the base's slots (a slot the base
    /// has, and only an open one defined), and then every invariant above on the composed creation
    /// (<see cref="CreationAttachments.Compose"/>), so a parent, a driver or a paint parent living in the base resolves.
    /// A violation the base alone also has is the base's and is not reported again.</para></summary>
    /// <param name="document">The document to validate, as deserialized, not yet normalized.</param>
    /// <param name="onto">The base <paramref name="document"/> attaches to, or <see langword="null"/> to validate it
    /// alone.</param>
    /// <returns>Every violation found; empty when the document is a valid <c>puck.creation.v2</c> value. Composed onto a
    /// base, a path names the attachment's own member where the violation lies in what the attachment added
    /// (<c>shapes[2]</c> is its own third shape), and a path in what the base holds is prefixed <c>composed.</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<DocumentValidationError> Validate(CreationDocument document, CreationDocument? onto = null) {
        ArgumentNullException.ThrowIfNull(argument: document);

        if (onto is null) { return ValidateAlone(document: document); }
        if (DocumentCanonicalizer.SchemaViolationMessage(declared: document.Schema, recognized: CreationDocument.CurrentSchema) is { } schemaViolation) {
            return [new DocumentValidationError(Message: schemaViolation, Path: "schema")];
        }

        var errors = new List<DocumentValidationError>();
        var palette = (onto.Palette ?? []);

        CreationAttachments.ValidateForm(document: document, errors: errors);
        for (var index = 0; (index < (document.PaletteAttach?.Count ?? 0)); index++) {
            if ((document.PaletteAttach![index] is not { } entry) || (entry.Slot < 0)) { continue; }

            var path = $"paletteAttach[{index}]";

            if (entry.Slot >= palette.Count) {
                errors.Add(item: new(Message: $"slot {entry.Slot} is past the base's {palette.Count}-slot palette.", Path: $"{path}.slot"));
            } else if ((entry.Define is not null) && (palette[entry.Slot]?.Open != true)) {
                errors.Add(item: new(Message: $"defines slot {entry.Slot}, which its base does not leave open; the base marks a slot an attachment may define with open: true.", Path: $"{path}.define"));
            } else if (entry.Define is { Open: true }) {
                errors.Add(item: new(Message: "an attachment's definition is the slot's value, which no further attachment defines; leave open out of it.", Path: $"{path}.define.open"));
            }
        }

        // An attachment's colours redefine its base's: one the base does not name recolours nothing.
        var named = new HashSet<string>(collection: (onto.Colors ?? []).Where(predicate: static color => (color is not null)).Select(selector: static color => color.Name), comparer: StringComparer.Ordinal);
        var colors = (document.Colors ?? []);

        for (var index = 0; (index < colors.Count); index++) {
            if ((colors[index] is { } color) && !named.Contains(item: color.Name)) {
                errors.Add(item: new(Message: $"redefines colour '{color.Name}', which its base's colors do not name; an attachment's colours replace its base's.", Path: $"colors[{index}].name"));
            }
        }

        var known = new HashSet<(string Path, string Message)>();

        foreach (var error in ValidateAlone(document: onto)) { _ = known.Add(item: (error.Path, error.Message)); }

        var counts = new Dictionary<string, int>(comparer: StringComparer.Ordinal) {
            ["shapes"] = (onto.Shapes?.Count ?? 0),
            ["drivers"] = (onto.Drivers?.Count ?? 0),
            ["volumes"] = (onto.Volumes?.Count ?? 0),
            ["frames"] = (onto.Frames?.Count ?? 0),
        };

        foreach (var error in ValidateAlone(document: CreationAttachments.Compose(basis: onto, attachments: [document]))) {
            if (known.Contains(item: (error.Path, error.Message))) { continue; }
            errors.Add(item: (error with { Path = AttachmentPath(path: error.Path, counts: counts) }));
        }

        return errors;
    }

    // A composed creation's member list path, read back as the attachment's own when its index lies past the base's.
    private static string AttachmentPath(string path, Dictionary<string, int> counts) {
        var match = ComposedMember().Match(input: path);

        if (match.Success && counts.TryGetValue(key: match.Groups["member"].Value, value: out var baseCount) && int.TryParse(s: match.Groups["index"].ValueSpan, result: out var index) && (index >= baseCount)) {
            return $"{match.Groups["member"].Value}[{(index - baseCount)}]{path[match.Length..]}";
        }

        return (string.IsNullOrEmpty(value: path) ? "composed" : $"composed.{path}");
    }

    [GeneratedRegex(pattern: @"^(?<member>shapes|drivers|volumes|frames)\[(?<index>\d+)\]", options: RegexOptions.CultureInvariant)]
    private static partial Regex ComposedMember();
}
