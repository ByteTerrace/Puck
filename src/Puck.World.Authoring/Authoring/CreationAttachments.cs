using System.Text.Json.Serialization;
using Puck.Assets.Documents;

namespace Puck.World.Authoring;

/// <summary>What an attachment does to one palette slot of the creation it attaches to.</summary>
/// <param name="Slot">The base's palette slot, zero-based.</param>
/// <param name="Define">The entry the slot takes while the attachment is attached, in place of the base's own; only a
/// slot the base marks open (<see cref="PaletteEntryDocument.Open"/>) takes one. Null leaves the slot's values to the
/// base.</param>
/// <param name="Paints">The paints drawn over the slot's own: after the base's paints, or the defining entry's, and
/// after those every earlier attachment adds, in choice order. Null or empty adds none.</param>
public sealed record PaletteAttachDocument(
    int Slot,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteEntryDocument? Define = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PalettePaintDocument>? Paints = null
);

/// <summary>
/// Composes a creation from a base and the creations attached to it: the one composition every reader of an attached
/// creation shares, so the validator, the client's resolver and the offline tools compose alike.
/// </summary>
/// <remarks>
/// An attachment is a creation that rides another creation's shapes, as a placement's <c>attach</c> rides a body. It
/// carries shapes, drivers, volumes and frames, which append after the base's and after those of every earlier
/// attachment, and its shapes may parent to the base's shapes by name and name the base's drivers; it carries no
/// palette of its own, since its shapes name the base's slots, and changes those slots through
/// <see cref="CreationDocument.PaletteAttach"/>, and its <see cref="CreationDocument.Colors"/> replace the base's named
/// colours of the same names (<see cref="CreationColors"/>), so an attachment of colours alone recolours every surface and
/// paint that names them. Nothing is moved, renamed or re-posed: an attachment's shapes keep their
/// authored poses and parents. Each attachment shape that hangs from a base shape, or from the root, owns a slot that
/// follows its parent exactly (<see cref="CreationRigWriters.Attached"/>, through
/// <see cref="CreationDocument.AttachmentStarts"/>), so what an attachment adds never joins a base bone's bake group: a
/// group an attachment adds bakes in its own slot's frame exactly as authored and is the same mesh in every composition
/// and on every body that carries it, and every base group is the same mesh whatever is attached.
/// </remarks>
public static class CreationAttachments {
    /// <summary>The members an attachment may carry, by their document names.</summary>
    public static IReadOnlyList<string> Members { get; } = ["schema", "name", "shapes", "drivers", "volumes", "frames", "paletteAttach", "colors"];

    /// <summary>Returns the creation <paramref name="basis"/> composes into with <paramref name="attachments"/>, in
    /// order: their shapes, drivers, volumes and frames appended after the base's, each attachment's palette
    /// definitions applied, then their paints appended slot by slot in order, and their named colours replacing the
    /// base's of the same names. A slot an entry names past the base's palette, or a colour the base does not name, is
    /// skipped; the validator refuses one.</summary>
    /// <param name="basis">The base creation, as authored (not a rig's lowered document).</param>
    /// <param name="attachments">The attachments in choice order; a <see langword="null"/> entry attaches nothing.</param>
    /// <returns><paramref name="basis"/> itself when nothing attaches, else the composed document, which shares every
    /// member list nothing changed with its inputs.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="basis"/> is <see langword="null"/>.</exception>
    public static CreationDocument Compose(CreationDocument basis, ReadOnlySpan<CreationDocument?> attachments) {
        ArgumentNullException.ThrowIfNull(argument: basis);

        var starts = new List<int>(capacity: attachments.Length);
        var count = (basis.Shapes?.Count ?? 0);

        foreach (var attachment in attachments) {
            if (attachment is null) { continue; }
            starts.Add(item: count);
            count += (attachment.Shapes?.Count ?? 0);
        }
        if (starts.Count == 0) { return basis; }

        return (basis with {
            AttachmentStarts = starts,
            Palette = ComposePalette(basis: basis.Palette, attachments: attachments),
            Shapes = Append(attachments: attachments, basis: basis.Shapes, member: static document => document.Shapes),
            Drivers = Append(attachments: attachments, basis: basis.Drivers, member: static document => document.Drivers),
            Volumes = Append(attachments: attachments, basis: basis.Volumes, member: static document => document.Volumes),
            Frames = Append(attachments: attachments, basis: basis.Frames, member: static document => document.Frames),
            PaletteAttach = null,
            Colors = ComposeColors(basis: basis.Colors, attachments: attachments),
        });
    }
    // The base's named colours with each attachment's of the same names in their place, in order.
    private static IReadOnlyList<CreationColorDocument>? ComposeColors(IReadOnlyList<CreationColorDocument>? basis, ReadOnlySpan<CreationDocument?> attachments) {
        if (basis is not { Count: > 0 }) { return basis; }

        CreationColorDocument[]? colors = null;

        foreach (var attachment in attachments) {
            foreach (var color in (attachment?.Colors ?? [])) {
                if (color is null) { continue; }
                for (var index = 0; (index < basis.Count); index++) {
                    if (string.Equals(a: basis[index]?.Name, b: color.Name, comparisonType: StringComparison.Ordinal)) {
                        colors ??= [.. basis];
                        colors[index] = color;
                    }
                }
            }
        }

        return (colors ?? basis);
    }

    // One member list: the base's, then each attachment's, reusing the base's list when nothing appends.
    private static IReadOnlyList<T>? Append<T>(IReadOnlyList<T>? basis, ReadOnlySpan<CreationDocument?> attachments, Func<CreationDocument, IReadOnlyList<T>?> member) {
        var count = (basis?.Count ?? 0);
        var appended = 0;

        foreach (var attachment in attachments) {
            if (attachment is not null) { appended += (member(arg: attachment)?.Count ?? 0); }
        }
        if (appended == 0) { return basis; }

        var list = new List<T>(capacity: (count + appended));

        if (basis is not null) { list.AddRange(collection: basis); }
        foreach (var attachment in attachments) {
            if ((attachment is not null) && (member(arg: attachment) is { } items)) { list.AddRange(collection: items); }
        }

        return list;
    }
    // The base's palette with every definition applied, then every attachment's paints appended in order.
    private static IReadOnlyList<PaletteEntryDocument>? ComposePalette(IReadOnlyList<PaletteEntryDocument>? basis, ReadOnlySpan<CreationDocument?> attachments) {
        if (basis is not { Count: > 0 }) { return basis; }

        PaletteEntryDocument[]? palette = null;

        foreach (var attachment in attachments) {
            foreach (var entry in (attachment?.PaletteAttach ?? [])) {
                if ((entry?.Define is not { } define) || (((uint)entry.Slot) >= ((uint)basis.Count))) { continue; }
                palette ??= [.. basis];
                palette[entry.Slot] = define;
            }
        }
        foreach (var attachment in attachments) {
            foreach (var entry in (attachment?.PaletteAttach ?? [])) {
                if ((entry?.Paints is not { Count: > 0 } paints) || (((uint)entry.Slot) >= ((uint)basis.Count))) { continue; }
                palette ??= [.. basis];

                var slot = palette[entry.Slot];

                palette[entry.Slot] = (slot with { Paints = [.. (slot.Paints ?? []), .. paints] });
            }
        }

        return (palette ?? basis);
    }

    /// <summary>Reports every member an attachment carries that belongs to its base, by name, and each malformed palette
    /// entry: a negative slot, a slot named twice, or an entry that neither defines nor paints.</summary>
    /// <param name="document">The attachment.</param>
    /// <param name="errors">The list each violation is added to, its path relative to the attachment's document.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="errors"/> is
    /// <see langword="null"/>.</exception>
    public static void ValidateForm(CreationDocument document, List<DocumentValidationError> errors) {
        ArgumentNullException.ThrowIfNull(argument: document);
        ArgumentNullException.ThrowIfNull(argument: errors);

        Refuse(errors: errors, member: "palette", present: (document.Palette is not null), why: "an attachment's shapes name its base's palette slots; set a slot through paletteAttach");
        Refuse(errors: errors, member: "chains", present: (document.Chains is not null));
        Refuse(errors: errors, member: "cameras", present: (document.Cameras is not null));
        Refuse(errors: errors, member: "behavior", present: (document.Behavior is not null));
        Refuse(errors: errors, member: "textRuns", present: (document.TextRuns is not null));
        Refuse(errors: errors, member: "parts", present: (document.Parts is not null));
        Refuse(errors: errors, member: "noise", present: (document.Noise is not null));
        Refuse(errors: errors, member: "effectors", present: (document.Effectors is not null));
        Refuse(errors: errors, member: "clips", present: (document.Clips is not null));
        Refuse(errors: errors, member: "sizeBy", present: (document.SizeBy is not null));
        Refuse(errors: errors, member: "sizeAbout", present: (document.SizeAbout is not null));
        Refuse(errors: errors, member: "contact", present: (document.Contact is not null));
        if (document.Extensions is { Count: > 0 } extensions) {
            foreach (var name in extensions.Keys) { Refuse(errors: errors, member: name, present: true); }
        }

        var slots = new HashSet<int>();
        var entries = (document.PaletteAttach ?? []);

        for (var index = 0; (index < entries.Count); index++) {
            var path = $"paletteAttach[{index}]";

            if (entries[index] is not { } entry) {
                errors.Add(item: new(Message: "is required.", Path: path));
                continue;
            }
            if (entry.Slot < 0) {
                errors.Add(item: new(Message: $"slot {entry.Slot} is negative; name a palette slot of the base.", Path: $"{path}.slot"));
            } else if (!slots.Add(item: entry.Slot)) {
                errors.Add(item: new(Message: $"slot {entry.Slot} is named by an earlier entry; one entry both defines and paints a slot.", Path: $"{path}.slot"));
            }
            if ((entry.Define is null) && (entry.Paints is not { Count: > 0 })) {
                errors.Add(item: new(Message: "neither defines the slot nor paints it.", Path: path));
            }
        }
    }
    private static void Refuse(List<DocumentValidationError> errors, string member, bool present, string? why = null) {
        if (!present) { return; }
        errors.Add(item: new(Message: $"an attachment carries only {string.Join(separator: ", ", values: Members)}; {why ?? $"'{member}' belongs to the creation it attaches to"}.", Path: member));
    }
}
