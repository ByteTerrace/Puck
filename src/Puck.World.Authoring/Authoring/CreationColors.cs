using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World.Authoring;

/// <summary>One named colour of a creation (<see cref="CreationDocument.Colors"/>).</summary>
/// <param name="Name">The name a colour field writes as <c>@&lt;name&gt;</c>: letters, digits, <c>-</c> and <c>_</c>.</param>
/// <param name="Color">The colour: <c>#RRGGBB</c> or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding.</param>
public sealed record CreationColorDocument(
    [property: DocumentText("a colour name")] string Name,
    [property: DocumentText("a color literal")] string Color
);

/// <summary>
/// A creation's named colours (<see cref="CreationDocument.Colors"/>): every colour field of its palette written
/// <c>@&lt;name&gt;</c> (a slot's colour, fill and bleed, its glass scatter, its flow and weathering surfaces, its inset's
/// radial stops, and each paint's colour and repeat tone) takes the named colour when the creation is normalized, so the
/// engine document holds literals and bindings alone. An attachment's colours replace its base's of the same names
/// (<see cref="CreationAttachments.Compose"/>), so a colour-only attachment recolours a body at runtime.
/// </summary>
public static class CreationColors {
    /// <summary>The character a colour field begins with to name a colour.</summary>
    public const char Prefix = '@';

    /// <summary>Returns whether a colour field names a colour (<c>@&lt;name&gt;</c>).</summary>
    /// <param name="value">The field's text.</param>
    /// <returns><see langword="true"/> for a reference.</returns>
    public static bool IsReference(string? value) => ((value is { Length: > 1 }) && (value[0] == Prefix));

    /// <summary>Returns a creation with every colour reference in its palette replaced by the colour it names, or the
    /// creation itself when its palette names none. A reference to a name the creation does not declare is left as
    /// written, which <see cref="Validate"/> refuses.</summary>
    /// <param name="document">The creation.</param>
    /// <returns>The creation with literal colours.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public static CreationDocument Resolve(CreationDocument document) {
        ArgumentNullException.ThrowIfNull(argument: document);

        if ((document.Palette is not { Count: > 0 } palette) || !palette.Any(predicate: static entry => (entry is not null) && Names(entry: entry))) {
            return document;
        }

        var names = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var color in (document.Colors ?? [])) {
            if (color is not null) { names[color.Name] = color.Color; }
        }

        return (document with { Palette = [.. palette.Select(selector: entry => ((entry is null) ? entry! : Entry(entry: entry, names: names)))] });
    }
    /// <summary>Reports each malformed named colour (an empty or repeated name, a name past its characters, a colour that
    /// is neither <c>#RRGGBB</c> nor a binding) and each palette reference to a name the creation does not declare.</summary>
    /// <param name="document">The creation, composed when it is an attachment's base with its attachments.</param>
    /// <param name="errors">The list each violation is added to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="errors"/> is
    /// <see langword="null"/>.</exception>
    public static void Validate(CreationDocument document, List<DocumentValidationError> errors) {
        ArgumentNullException.ThrowIfNull(argument: document);
        ArgumentNullException.ThrowIfNull(argument: errors);

        var declared = new HashSet<string>(comparer: StringComparer.Ordinal);
        var colors = (document.Colors ?? []);

        for (var index = 0; (index < colors.Count); index++) {
            if (colors[index] is not { } color) {
                errors.Add(item: new(Message: "is required.", Path: $"colors[{index}]"));
                continue;
            }
            if (!IsName(value: color.Name)) {
                errors.Add(item: new(Message: $"name '{color.Name}' must be letters, digits, '-' and '_'.", Path: $"colors[{index}].name"));
            } else if (!declared.Add(item: color.Name)) {
                errors.Add(item: new(Message: $"name '{color.Name}' repeats an earlier colour's name.", Path: $"colors[{index}].name"));
            }
            if (!HexColor.TryParse(color: out _, value: color.Color) && !DocumentIdentifier.IsCellReference(value: color.Color)) {
                errors.Add(item: new(Message: "color must be #RRGGBB or a state.<row>[.<key>] binding.", Path: $"colors[{index}].color"));
            }
        }

        var palette = (document.Palette ?? []);

        for (var index = 0; (index < palette.Count); index++) {
            if (palette[index] is not { } entry) { continue; }
            foreach (var reference in References(entry: entry)) {
                if (!declared.Contains(item: reference[1..])) {
                    errors.Add(item: new(Message: $"names colour '{reference[1..]}', which the creation's colors do not declare.", Path: $"palette[{index}]"));
                }
            }
        }
    }

    // Whether a name is letters, digits, '-' and '_'.
    private static bool IsName(string? value) => (!string.IsNullOrEmpty(value: value) && value.All(predicate: static c => (char.IsAsciiLetterOrDigit(c: c) || (c is '-' or '_'))));
    // Whether a palette entry names a colour anywhere.
    private static bool Names(PaletteEntryDocument entry) => References(entry: entry).Any();
    // Every colour reference a palette entry writes.
    private static IEnumerable<string> References(PaletteEntryDocument entry) {
        IEnumerable<string?> fields = [
            entry.Color, entry.Fill, entry.Bleed, entry.Glass?.Scatter, entry.Flow?.Surface?.Color, entry.Weathering?.Deposit?.Color,
            .. (entry.Weathering?.Under ?? []).Select(selector: static reveal => reveal?.Surface?.Color),
            .. (entry.Inset?.Paint.Stops ?? []).Select(selector: static stop => stop?.Color),
            .. (entry.Paints ?? []).SelectMany(selector: static paint => (IEnumerable<string?>)[paint?.Color, paint?.Repeat?.Tone, .. (paint?.Inks ?? [])]),
        ];

        return fields.Where(predicate: IsReference)!;
    }
    // One entry with each reference replaced by the colour it names.
    private static PaletteEntryDocument Entry(PaletteEntryDocument entry, Dictionary<string, string> names) {
        string? Of(string? value) => ((IsReference(value: value) && names.TryGetValue(key: value![1..], value: out var color)) ? color : value);
        PaletteSurfaceDocument? Surface(PaletteSurfaceDocument? surface) => ((surface is null) ? null : (surface with { Color = Of(value: surface.Color)! }));

        return entry with {
            Color = Of(value: entry.Color)!,
            Fill = Of(value: entry.Fill),
            Bleed = Of(value: entry.Bleed),
            Glass = ((entry.Glass is { } glass) ? (glass with { Scatter = Of(value: glass.Scatter) }) : null),
            Flow = ((entry.Flow is { } flow) ? (flow with { Surface = Surface(surface: flow.Surface) }) : null),
            Weathering = ((entry.Weathering is { } weathering) ? (weathering with {
                Deposit = Surface(surface: weathering.Deposit),
                Under = ((weathering.Under is { } under) ? [.. under.Select(selector: reveal => ((reveal is null) ? reveal! : (reveal with { Surface = Surface(surface: reveal.Surface)! })))] : null),
            }) : null),
            Inset = ((entry.Inset is { } inset) ? (inset with { Paint = inset.Paint with { Stops = [.. inset.Paint.Stops.Select(selector: stop => ((stop is null) ? stop! : (stop with { Color = Of(value: stop.Color)! })))] } }) : null),
            Paints = ((entry.Paints is { } paints) ? [.. paints.Select(selector: paint => ((paint is null) ? paint! : (paint with {
                Color = Of(value: paint.Color)!,
                Repeat = ((paint.Repeat is { } repeat) ? (repeat with { Tone = Of(value: repeat.Tone) }) : null),
                Inks = ((paint.Inks is { } inks) ? [.. inks.Select(selector: ink => Of(value: ink)!)] : null),
            })))] : null),
        };
    }
}
