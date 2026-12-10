using Puck.Physics.Motion;
using Puck.World.Authoring;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // An attachment row's base: the row it attaches to, which must be a creation of its own; an attachment carries none
    // of the prototype facets a base carries. Returns false when the row cannot be judged composed onto a base.
    private static bool TryAttachmentBase(WorldDefinition definition, WorldPrototype creation, string path, List<string> errors, out WorldPrototype? basis) {
        basis = null;
        if (creation.AttachesTo is not { } baseId) {
            return true;
        }

        RefuseAttachmentFacet(errors: errors, facet: "mesh", path: path, present: (creation.Mesh is not null));
        RefuseAttachmentFacet(errors: errors, facet: "lights", path: path, present: (creation.Lights is not null));
        RefuseAttachmentFacet(errors: errors, facet: "occlusion", path: path, present: (creation.Occlusion is not null));
        RefuseAttachmentFacet(errors: errors, facet: "sockets", path: path, present: (creation.Sockets is not null));
        RefuseAttachmentFacet(errors: errors, facet: "dig", path: path, present: (creation.Dig is not null));
        RefuseAttachmentFacet(errors: errors, facet: "localMaterials", path: path, present: creation.LocalMaterials);
        if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: baseId) is not { Document: not null } found) {
            errors.Add(item: $"{path}.attachesTo '{baseId}' names no creation row.");

            return false;
        }
        if (string.Equals(a: found.Id.Value, b: creation.Id.Value, comparisonType: StringComparison.Ordinal)) {
            errors.Add(item: $"{path}.attachesTo names the row itself; an attachment rides another creation.");

            return false;
        }
        if (found.AttachesTo is { } further) {
            errors.Add(item: $"{path}.attachesTo '{baseId}' is itself an attachment (of '{further}'); an attachment attaches to a creation of its own.");

            return false;
        }

        basis = found;

        return true;
    }
    private static void RefuseAttachmentFacet(List<string> errors, string path, string facet, bool present) {
        if (present) {
            errors.Add(item: $"{path}.{facet} belongs to the creation an attachment attaches to; an attachment carries only its document.");
        }
    }
    // Refuses a reference that would place or wear an attachment row on its own: an attachment is worn only composed onto
    // its base, through a look's attachment choice.
    private static void RefuseAttachmentRow(WorldDefinition definition, string? id, string path, List<string> errors) {
        if ((id is not null) && (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: id) is { AttachesTo: { } basis })) {
            errors.Add(item: $"{path} '{id}' names an attachment of '{basis}', which is never placed or worn on its own; a look wears it through its attachments.");
        }
    }

    // A look's attachment choices, proven at compile time so no register write can compose a creation the engine
    // refuses: each case is an attachment of the look's creation, which composes onto it alone (its row's validation);
    // the choices' names are unique and each reads a declared state.body counter; what different choices attach (and the
    // base) is disjoint in shape names, shape ids, bake groups, driver names, frame names, the palette slots they define and
    // the named colours they redefine, while the cases of one choice, being exclusive, may share them; and every
    // combination's worst case stays
    // within a palette slot's paints and a creation's volumes.
    private static void ValidateLookAttachments(WorldDefinition definition, WorldLook look, WorldPrototype? basis, string path, List<string> errors) {
        if (look.Attachments is not { } choices) {
            return;
        }
        if ((look.Source is not WorldLookSource.Creation { PrototypeId.Reference: null }) || (look.Name.Reference is not null)) {
            errors.Add(item: $"{path}.attachments ride only a look whose name and creation source are literal: the creation is the base every case attaches to.");

            return;
        }
        if (basis?.Document is not { } baseDocument) {
            return;
        }
        if (baseDocument.Noise is not null) {
            errors.Add(item: $"{path}.attachments cannot attach to '{basis.Id}', whose noise relief spans one field riding the root; what an attachment adds rides slots of its own.");

            return;
        }

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        // What the base and each earlier choice hold, by kind, each value with the owner that holds it.
        var held = new Dictionary<(string Kind, string Value), string>();
        var defined = new Dictionary<int, string>();
        // The named colours each choice redefines, by the choice that does.
        var recoloured = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var palette = (baseDocument.Palette ?? []);
        var worstPaints = new int[palette.Count];
        var worstVolumes = (baseDocument.Volumes?.Count ?? 0);

        for (var slot = 0; (slot < palette.Count); slot++) {
            worstPaints[slot] = (palette[slot]?.Paints?.Count ?? 0);
        }
        foreach (var (kind, value) in Holdings(document: baseDocument)) {
            _ = held.TryAdd(key: (kind, value), value: $"the look's creation '{basis.Id}'");
        }

        if (choices.Count > WorldLookAttachments.MaxChoices) {
            errors.Add(item: $"{path}.attachments carries {choices.Count} choices, past the {WorldLookAttachments.MaxChoices} a body's snapshot delivers.");
        }
        for (var choiceIndex = 0; (choiceIndex < choices.Count); choiceIndex++) {
            var choicePath = $"{path}.attachments[{choiceIndex}]";

            if (choices[choiceIndex] is not { } choice) {
                errors.Add(item: $"{choicePath} is required.");

                continue;
            }
            if ((choice.Cases?.Count ?? 0) > WorldLookAttachments.MaxCases) {
                errors.Add(item: $"{choicePath}.cases names {choice.Cases!.Count} cases, past the {WorldLookAttachments.MaxCases} a choice delivers.");
            }
            if (string.IsNullOrWhiteSpace(value: choice.Name)) {
                errors.Add(item: $"{choicePath}.name is required.");
            } else if (!names.Add(item: choice.Name)) {
                errors.Add(item: $"{choicePath}.name '{choice.Name}' repeats an earlier choice's name.");
            }
            if (string.IsNullOrEmpty(value: choice.BodyState)) {
                errors.Add(item: $"{choicePath}.bodyState is required.");
            } else if (definition.BodyState.FirstOrDefault(predicate: slot => string.Equals(a: slot.Name, b: choice.BodyState, comparisonType: StringComparison.Ordinal)) is not { } register) {
                errors.Add(item: $"{choicePath}.bodyState names register '{choice.BodyState}', which state.body does not declare.");
            } else if (register.Kind != ActionStateKind.Counter) {
                errors.Add(item: $"{choicePath}.bodyState names register '{choice.BodyState}', a {register.Kind}; an attachment choice reads a Counter.");
            }
            if (choice.Cases is not { Count: > 0 } cases) {
                errors.Add(item: $"{choicePath}.cases must name at least one value.");

                continue;
            }

            var owner = $"choice '{choice.Name}'";
            var values = new HashSet<long>();
            var holdings = new HashSet<(string Kind, string Value)>();
            var paints = new int[palette.Count];
            var volumes = 0;

            for (var caseIndex = 0; (caseIndex < cases.Count); caseIndex++) {
                var casePath = $"{choicePath}.cases[{caseIndex}]";

                if (cases[caseIndex] is not { } attachmentCase) {
                    errors.Add(item: $"{casePath} is required.");

                    continue;
                }
                if (!values.Add(item: attachmentCase.Value)) {
                    errors.Add(item: $"{casePath} repeats value {attachmentCase.Value}.");
                }
                if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: attachmentCase.PrototypeId) is not { Document: { } document } attachment) {
                    errors.Add(item: $"{casePath}.prototypeId '{attachmentCase.PrototypeId}' names no creation row.");

                    continue;
                }
                if (!string.Equals(a: attachment.AttachesTo, b: basis.Id.Value, comparisonType: StringComparison.Ordinal)) {
                    errors.Add(item: $"{casePath}.prototypeId '{attachmentCase.PrototypeId}' is not an attachment of the look's creation '{basis.Id}' (its attachesTo names {((attachment.AttachesTo is { } other) ? $"'{other}'" : "nothing")}).");

                    continue;
                }
                foreach (var holding in Holdings(document: document).Distinct()) {
                    if (held.TryGetValue(key: holding, value: out var holder)) {
                        errors.Add(item: $"{casePath} attachment '{attachment.Id}' {holding.Kind} '{holding.Value}' is also held by {holder}; what different choices attach must not collide, since a body can wear them together.");
                    }
                    _ = holdings.Add(item: holding);
                }
                foreach (var entry in (document.PaletteAttach ?? [])) {
                    if ((entry is null) || (((uint)entry.Slot) >= ((uint)palette.Count))) { continue; }
                    if (entry.Define is { } define) {
                        if (defined.TryGetValue(key: entry.Slot, value: out var definer) && !string.Equals(a: definer, b: owner, comparisonType: StringComparison.Ordinal)) {
                            errors.Add(item: $"{casePath} attachment '{attachment.Id}' defines palette slot {entry.Slot}, which {definer} defines too; one choice defines a slot.");
                        }
                        defined[entry.Slot] = owner;
                        worstPaints[entry.Slot] = Math.Max(val1: worstPaints[entry.Slot], val2: (define.Paints?.Count ?? 0));
                    }
                    paints[entry.Slot] = Math.Max(val1: paints[entry.Slot], val2: (entry.Paints?.Count ?? 0));
                }
                foreach (var color in (document.Colors ?? [])) {
                    if (color is null) { continue; }
                    if (recoloured.TryGetValue(key: color.Name, value: out var recolourer) && !string.Equals(a: recolourer, b: owner, comparisonType: StringComparison.Ordinal)) {
                        errors.Add(item: $"{casePath} attachment '{attachment.Id}' redefines colour '{color.Name}', which {recolourer} redefines too; one choice redefines a colour.");
                    }
                    recoloured[color.Name] = owner;
                }
                volumes = Math.Max(val1: volumes, val2: (document.Volumes?.Count ?? 0));
            }
            foreach (var holding in holdings) {
                _ = held.TryAdd(key: holding, value: owner);
            }
            for (var slot = 0; (slot < palette.Count); slot++) {
                worstPaints[slot] += paints[slot];
            }
            worstVolumes += volumes;
        }

        for (var slot = 0; (slot < palette.Count); slot++) {
            if (worstPaints[slot] > CreationDocument.MaxPalettePaints) {
                errors.Add(item: $"{path}.attachments can draw {worstPaints[slot]} paints on palette slot {slot} together, past the {CreationDocument.MaxPalettePaints} a slot draws.");
            }
        }
        if (worstVolumes > Puck.SignedDistance.SdfProgramBuilder.MaxVolumes) {
            errors.Add(item: $"{path}.attachments can carry {worstVolumes} volumes with the look's creation together, past the {Puck.SignedDistance.SdfProgramBuilder.MaxVolumes} a creation carries.");
        }
    }
    // The timeline frames a look's cues and poses may name: its creation's, and those any case of its attachment choices
    // adds, a frame of an attachment holding only while that attachment is attached.
    private static IReadOnlyList<FrameDocument>? LookFrames(WorldDefinition definition, WorldLook look) {
        if ((look.Source is not WorldLookSource.Creation source) || (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: source.PrototypeId) is not { } creation)) {
            return null;
        }
        if (look.Attachments is not { Count: > 0 } choices) {
            return creation.Document?.Frames;
        }

        var frames = new List<FrameDocument>(collection: (creation.Document?.Frames ?? []));

        foreach (var choice in choices) {
            foreach (var attachmentCase in (choice?.Cases ?? [])) {
                if ((attachmentCase is not null) && (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: attachmentCase.PrototypeId)?.Document?.Frames is { } added)) {
                    frames.AddRange(collection: added);
                }
            }
        }

        return frames;
    }
    // The names and identities a creation holds that one composed with it must not repeat: shape names and ids, bake
    // groups (a nonzero group composes its shapes into one field), driver names and frame names.
    private static IEnumerable<(string Kind, string Value)> Holdings(CreationDocument document) {
        foreach (var shape in (document.Shapes ?? [])) {
            if (shape is null) { continue; }
            yield return ("shape id", shape.Id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));
            if (shape.Name?.Value is { Length: > 0 } name) { yield return ("shape name", name); }
            if ((shape.Group ?? 0) > 0) { yield return ("bake group", shape.Group!.Value.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)); }
        }
        foreach (var driver in (document.Drivers ?? [])) {
            if (driver?.Name is { Length: > 0 } name) { yield return ("driver", name); }
        }
        foreach (var frame in (document.Frames ?? [])) {
            if (frame?.Name is { Length: > 0 } name) { yield return ("frame", name); }
        }
    }
}
