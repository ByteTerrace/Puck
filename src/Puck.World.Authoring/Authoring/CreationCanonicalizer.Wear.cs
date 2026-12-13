using System.Numerics;
using Puck.Assets.Documents;
using Puck.SignedDistance;
using Puck.Maths;

namespace Puck.World.Authoring;

public static partial class CreationCanonicalizer {
    private static void ValidatePaletteLayers(PaletteEntryDocument entry, CreationShapeLookup lookup, IReadOnlyList<ShapeDocument> shapes, List<DocumentValidationError> errors, int index) {
        Vector3 Resolve(string color) {
            if (
                !HexColor.TryParse(
                color: out _,
                value: color
            ) &&
                !DocumentIdentifier.IsCellReference(value: color)
            ) {
                errors.Add(item: new(
                    Message: "Layer colors require #RRGGBB or a state binding.",
                    Path: $"palette[{index}]"
                ));
            }
            return Vector3.Zero;
        }
        // A paint's primitive takes a shape's own admission (SdfSolidGeometry.TryValidateScaledPrimitive), less a path
        // profile, and its parent names a shape whose slot carries the shape's own frame: never a domain-bearing one,
        // whose slot carries its parent's delta frame instead.
        SdfPaint? ResolvePaint(PalettePaintDocument? paint, string path) {
            if (paint is null) {
                errors.Add(item: new(Message: "paint entry is null.", Path: path));

                return null;
            }

            var refused = false;

            void Refuse(string message, string field) {
                errors.Add(item: new(Message: message, Path: $"{path}.{field}"));
                refused = true;
            }
            if (paint.Parent is { } parent) {
                var shapeIndex = lookup.Find(name: parent);

                if (shapeIndex < 0) {
                    Refuse(field: "parent", message: $"parent '{parent}' names no shape in this creation.");
                } else if (shapes[shapeIndex].Domain is { Count: > 0 }) {
                    Refuse(field: "parent", message: $"parent '{parent}' carries a domain fold, whose slot does not carry its own frame.");
                }
            }
            if (!Enum.IsDefined(value: paint.Type)) {
                Refuse(message: $"type '{paint.Type}' is not a primitive.", field: "type");

                return null;
            }
            if ((paint.Profile is { Kind: SdfPrismProfileKind.Convex, Vertices: { } vertices }) &&
                (vertices.Count > SdfPrismProfile.MaxConvexVertices)) {
                Refuse(field: "profile.vertices", message: $"paint profile has {vertices.Count} vertices; the packed convex profile cap is {SdfPrismProfile.MaxConvexVertices}.");
                return null;
            }
            if (paint.Profile is { Kind: SdfPrismProfileKind.Path }) {
                Refuse(field: "profile", message: "a paint cannot cover a path profile.");
            }
            if ((paint.Stroke is { } stroke) && (!float.IsFinite(f: stroke) || (stroke < 0f))) {
                Refuse(field: "stroke", message: "stroke must be finite and non-negative.");
            }
            if ((paint.Softness is { } softness) && (!float.IsFinite(f: softness) || (softness < 0f))) {
                Refuse(field: "softness", message: "softness must be finite and non-negative.");
            }
            if ((paint.Type == SdfSolidPrimitive.Sweep) != (paint.Curve is not null)) {
                Refuse(field: "curve", message: "a Sweep paint requires a curve, and only a Sweep paint carries one.");
            }
            if ((paint.Polyhedron is { } polyhedron) && ((paint.Type != SdfSolidPrimitive.Polyhedron) || !Enum.IsDefined(value: polyhedron))) {
                Refuse(field: "polyhedron", message: "polyhedron requires Polyhedron and a defined SdfPolyhedron value.");
            }
            if (
                (paint.Type != SdfSolidPrimitive.Sweep) &&
                !SdfSolidGeometry.TryValidateScaledPrimitive(
                    chamfer: (paint.Chamfer ?? 0f),
                    exponent: ShapeDocument.EffectiveExponent(exponent: paint.Exponent),
                    lift: (paint.Lift ?? SdfLift.Extrude),
                    polyhedron: ShapeDocument.EffectivePolyhedron(polyhedron: paint.Polyhedron),
                    profile: paint.Profile,
                    refusal: out var refusal,
                    rounding: (paint.Rounding ?? 0f),
                    scale: (paint.Scale?.Value ?? Vector3.One),
                    taper: (paint.Taper ?? 0.5f),
                    type: paint.Type
                )
            ) {
                Refuse(field: "scale", message: $"the primitive cannot be emitted: {refusal}.");
            }
            if (paint.Text is { } text) {
                if (text.Template is null) {
                    Refuse(field: "text.template", message: "a text paint requires a template.");
                }
                if (!float.IsFinite(f: text.EmHeight) || (text.EmHeight <= 0f)) {
                    Refuse(field: "text.emHeight", message: "emHeight must be finite and positive.");
                }
                if (text.Align is not (null or TextRunDocument.AlignLeft or TextRunDocument.AlignCenter or TextRunDocument.AlignRight)) {
                    Refuse(field: "text.align", message: $"align '{text.Align}' must be {TextRunDocument.AlignLeft}, {TextRunDocument.AlignCenter} or {TextRunDocument.AlignRight}.");
                }
                if ((text.Tracking is { } tracking) && (!float.IsFinite(f: tracking) || (MathF.Abs(x: tracking) > TextRunDocument.MaxTracking))) {
                    Refuse(field: "text.tracking", message: $"tracking must be finite and within {TextRunDocument.MaxTracking} em.");
                }
                if ((text.LineSpacing is { } lineSpacing) && !((lineSpacing >= TextRunDocument.MinLineSpacing) && (lineSpacing <= TextRunDocument.MaxLineSpacing))) {
                    Refuse(field: "text.lineSpacing", message: $"lineSpacing must be within [{TextRunDocument.MinLineSpacing}, {TextRunDocument.MaxLineSpacing}].");
                }
                if (TextRunDocument.AnchorOf(anchor: text.Anchor) is null) {
                    Refuse(field: "text.anchor", message: $"anchor '{text.Anchor}' must be one of {string.Join(separator: ", ", values: TextRunDocument.AnchorNames)}.");
                }
                if ((text.EffectUnit is { } unit) && (!float.IsFinite(f: unit) || (unit < 0f))) {
                    Refuse(field: "text.effectUnit", message: "effectUnit must be finite and non-negative.");
                }
                if (paint.Stroke is > 0f) {
                    Refuse(field: "stroke", message: "a text paint carries no stroke: its glyphs are its coverage.");
                }
                if (SdfSolidGeometry.IsUnbounded(type: paint.Type)) {
                    Refuse(field: "type", message: $"a text paint needs a bounded primitive to lay its text out in, not {paint.Type}.");
                }
            }
            if (paint.Inks is { } inks) {
                if ((inks.Count == 0) || (inks.Count > PalettePaintDocument.MaxInks)) {
                    Refuse(field: "inks", message: $"inks lists 1 to {PalettePaintDocument.MaxInks} inks, not {inks.Count}.");
                }
                if (!DocumentIdentifier.IsCellReference(value: paint.Color)) {
                    Refuse(field: "color", message: "a paint with inks names the whole-number cell that picks its ink: a state.<row>[.<key>] binding.");
                }
                for (var ink = 0; (ink < inks.Count); ink++) {
                    if (!HexColor.TryParse(color: out _, value: inks[ink])) {
                        Refuse(field: $"inks[{ink}]", message: $"ink '{inks[ink]}' is not a #RRGGBB colour.");
                    }
                }
            }
            if (paint.Repeat is { } repeat) {
                var cell = repeat.Cell.Value;

                if (!float.IsFinite(f: cell.X) || !float.IsFinite(f: cell.Y) || !float.IsFinite(f: cell.Z) ||
                    (cell.X < 0f) || (cell.Y < 0f) || (cell.Z < 0f) || ((cell.X <= 0f) && (cell.Y <= 0f) && (cell.Z <= 0f))) {
                    Refuse(field: "repeat.cell", message: "a repeat's cell must be finite and non-negative, with at least one axis positive.");
                }
                if (paint.Text is not null) {
                    Refuse(field: "repeat", message: "a text paint lays its text out once in its box and cannot repeat.");
                }
            }
            if (refused) {
                return null;
            }
            try {
                return paint.ToPaint(resolve: Resolve);
            } catch (ArgumentException exception) {
                errors.Add(item: new(Message: exception.Message, Path: path));

                return null;
            }
        }
        var paints = (entry.Paints ?? []);

        if (paints.Count > CreationDocument.MaxPalettePaints) {
            errors.Add(item: new(
                Message: $"{paints.Count} paints exceed the {CreationDocument.MaxPalettePaints} a palette slot draws.",
                Path: $"palette[{index}].paints"
            ));
        }
        var resolved = new List<SdfPaint>(capacity: paints.Count);

        for (var paintIndex = 0; (paintIndex < paints.Count); paintIndex++) {
            if (ResolvePaint(paint: paints[paintIndex], path: $"palette[{index}].paints[{paintIndex}]") is { } paint) {
                resolved.Add(item: paint);
            }
        }
        try {
            if (!SdfMaterialLayers.IsValid(
                inset: entry.Inset?.ToInset(resolve: Resolve),
                weathering: entry.Weathering?.ToWeathering(resolve: Resolve),
                paints: resolved,
                flow: entry.Flow?.ToFlow(resolve: Resolve)
            )) {
                errors.Add(item: new(
                    Message: "Invalid inset, weathering, paint or flow: check frames, ordered stops, surfaces, ranges, lanes in [0, 7], a nonzero paint rotation, a positive paint scale, a non-negative stroke, and a flow's positive scale, stretch of at least 1, cycle in [0.25, 4096], non-negative tilt and the surface its coverage reveals.",
                    Path: $"palette[{index}]"
                ));
            }
        } catch (Exception ex) when ((ex is NullReferenceException or ArgumentNullException)) {
            errors.Add(item: new(
                Message: "Material layers require non-null paint, stops, and surfaces.",
                Path: $"palette[{index}]"
            ));
        }
    }
    private static void ValidatePaletteShading(PaletteEntryDocument entry, List<DocumentValidationError> errors, int index) {
        Shade(entry.Shade, $"palette[{index}].shade");
        for (var choice = 0; (choice < (entry.StyleSelect?.Cases?.Count ?? 0)); choice++) {
            Shade(entry.StyleSelect!.Cases[choice]?.Shade, $"palette[{index}].styleSelect.cases[{choice}].shade");
        }
        ValidateUnitRange(
            value: entry.Wrap,
            name: "wrap",
            errors: errors,
            path: $"palette[{index}].wrap"
        );
        ValidateUnitRange(
            value: entry.Soften,
            name: "soften",
            errors: errors,
            path: $"palette[{index}].soften"
        );
        ValidateUnitRange(
            value: entry.EmissiveAdaptation,
            name: "emissiveAdaptation",
            errors: errors,
            path: $"palette[{index}].emissiveAdaptation"
        );

        if ((entry.Receive is { } receive) && (!float.IsFinite(f: receive) || (receive < 0f))) {
            errors.Add(item: new(
                Message: "receive must be finite and non-negative.",
                Path: $"palette[{index}].receive"
            ));
        }
        if (!SdfLanes.IsLane(lane: entry.EmissiveLane)) {
            errors.Add(item: new(
                Message: $"emissiveLane must be a render lane in [0, {(SdfLanes.Count - 1)}]; got {entry.EmissiveLane}.",
                Path: $"palette[{index}].emissiveLane"
            ));
        }
        Color(entry.Fill, "fill");
        Color(entry.Bleed, "bleed");
        foreach (var refusal in (entry.StyleSelect?.Refusals(path: $"palette[{index}].styleSelect") ?? [])) {
            errors.Add(item: new(Message: $"{refusal}.", Path: $"palette[{index}].styleSelect"));
        }

        void Color(string? value, string name) {
            if ((value is not null) && !HexColor.TryParse(color: out _, value: value) && !DocumentIdentifier.IsCellReference(value: value)) {
                errors.Add(item: new(Message: $"{name} must be #RRGGBB or a state.<row>[.<key>] binding.", Path: $"palette[{index}].{name}"));
            }
        }
        // A program named only by its key is the world's shades table's to admit, where the key resolves.
        void Shade(ShadeReference? shade, string path) {
            if (shade is not { IsResolved: true }) { return; }
            try { _ = SdfShadeProgram.Compile(definition: shade.Definition); } catch (SdfShadeException error) { errors.Add(item: new(Message: $"{error.Code}: {error.Message}", Path: path)); }
        }
    }
    // Per-shape lane-driven erosion: a defined lane, a finite from/to pair that differ (SdfProgramBuilder.LaneErode
    // refuses an equal pair one door later — t would divide by zero), and a finite noise scale.
    private static void ValidateShapeErode(ShapeDocument shape, List<DocumentValidationError> errors, int index) {
        if (
            (shape.Erode is { } erode) &&
            (!SdfLanes.IsSlotLane(lane: erode.Lane) || !float.IsFinite(f: erode.From) || !float.IsFinite(f: erode.To) || (erode.From == erode.To) || !float.IsFinite(f: (erode.Noise ?? 1f)))
        ) {
            errors.Add(item: new(
                Message: "erode requires a defined lane, a finite from/to that differ, and a finite noise.",
                Path: $"shapes[{index}].erode"
            ));
        }
    }
}
