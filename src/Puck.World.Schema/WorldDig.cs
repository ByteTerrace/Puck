using System.Numerics;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>A creation row's dig facet (<see cref="WorldPrototype.Dig"/>): the creation can be cut into and filled in
/// play, one quantized stroke at a time (<see cref="WorldStroke"/>). A stroke is a brush centred on a cell of the
/// <see cref="Quantum"/> lattice in the creation's own frame, inside <see cref="Bounds"/>; the authority appends it to the
/// creation's shapes after the authored ones (<see cref="WorldDig.TryStroke"/>), a subtraction for a cut and a union for
/// a fill, so the authored shapes stay as they were and undoing a stroke removes exactly it. Absent, the engine's
/// default, a creation takes no stroke.</summary>
/// <param name="Quantum">The lattice a stroke's centre stands on, in creation units.</param>
/// <param name="Bounds">The box every stroke stays inside, brush and all, in the creation's frame.</param>
/// <param name="Brushes">The brushes a stroke may take, by index.</param>
/// <param name="Material">The palette slot a cut's faces and a fill show.</param>
/// <param name="Strokes">The most strokes the creation holds; a stroke past it is refused.</param>
/// <param name="Clear">Whether the authority refuses material a stroke would close onto a body (a fill, or the undo of a
/// cut).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldPrototypeDig(
    float Quantum,
    WorldDigBounds Bounds,
    IReadOnlyList<WorldDigBrush> Brushes,
    int Material,
    int Strokes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Clear = false
) {
    /// <summary>The most strokes one creation may hold.</summary>
    public const int MaxStrokes = 1024;
}
/// <summary>An axis-aligned box in a creation's frame (<see cref="WorldPrototypeDig.Bounds"/>).</summary>
/// <param name="Min">The box's least corner, in creation units.</param>
/// <param name="Max">The box's greatest corner, in creation units.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldDigBounds(Vector3 Min, Vector3 Max);
/// <summary>One brush a stroke may take (<see cref="WorldPrototypeDig.Brushes"/>): a sphere or a box of the creation
/// vocabulary's own primitives.</summary>
/// <param name="Name">The brush's name, which a seat's tool selects it by.</param>
/// <param name="Type">The primitive: <see cref="SdfSolidPrimitive.Sphere"/> (its radius every component of
/// <paramref name="Scale"/>) or <see cref="SdfSolidPrimitive.Box"/> (half extents).</param>
/// <param name="Scale">The primitive's scale, in creation units.</param>
/// <param name="Depth">How far past the aimed surface, along the aim, a seat's tool centres the brush, in creation units;
/// negative stands it out of the surface. The authority reads only the cell a stroke names.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldDigBrush(
    [property: DocumentText("a brush name")] string Name,
    SdfSolidPrimitive Type,
    Vector3 Scale,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float Depth = 0f
) {
    /// <summary>Gets the brush's half extent along each axis of the creation's frame, in creation units.</summary>
    [JsonIgnore]
    public Vector3 HalfExtent => Scale;
}
/// <summary>One quantized stroke a seat submits (<c>WorldMutation.Stroke</c>): a cut or a fill of one brush at one cell of
/// the creation's quantum lattice. It names no shape and no position; the authority derives both.</summary>
/// <param name="Fill">Whether the stroke adds material (a fill) rather than removes it (a cut).</param>
/// <param name="Cell">The lattice cell the brush is centred on, three indices along the creation's X, Y and Z.</param>
/// <param name="Brush">The brush's index in <see cref="WorldPrototypeDig.Brushes"/>.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldStroke(bool Fill, IReadOnlyList<int> Cell, int Brush);
/// <summary>Derives and judges strokes (<see cref="WorldStroke"/>) against a creation's dig facet.</summary>
public static class WorldDig {
    /// <summary>The head of every stroke shape's generated name (<c>stroke$&lt;n&gt;</c>).</summary>
    public const string StrokeHead = "stroke";

    /// <summary>Returns whether a shape is a stroke the authority appended rather than one the author wrote.</summary>
    /// <param name="shape">The shape.</param>
    /// <returns><see langword="true"/> for a stroke shape.</returns>
    public static bool IsStroke(ShapeDocument shape) {
        ArgumentNullException.ThrowIfNull(argument: shape);

        return ((shape.Name?.Reference is null) && (shape.Name?.Value is { } name) && GeneratedName.IsGenerated(name: name) && name.StartsWith(value: (StrokeHead + GeneratedName.Joiner), comparisonType: StringComparison.Ordinal));
    }
    /// <summary>Counts a creation's strokes.</summary>
    /// <param name="document">The creation document.</param>
    /// <returns>The stroke shapes it holds.</returns>
    public static int StrokeCount(CreationDocument document) {
        ArgumentNullException.ThrowIfNull(argument: document);

        return (document.Shapes ?? []).Count(predicate: IsStroke);
    }
    /// <summary>Returns a stroke's centre in the creation's frame: its cell times the quantum.</summary>
    /// <param name="dig">The dig facet.</param>
    /// <param name="cell">The cell.</param>
    /// <returns>The centre, in creation units.</returns>
    public static Vector3 Centre(WorldPrototypeDig dig, WorldSocketCell cell) {
        ArgumentNullException.ThrowIfNull(argument: dig);

        return (new Vector3(x: cell.X, y: cell.Y, z: cell.Z) * dig.Quantum);
    }
    /// <summary>Returns whether a brush centred at a quantum step along one axis stays inside the dig's bounds on that
    /// axis: the one test the authority holds a stroke to, axis by axis (<see cref="Steps"/>).</summary>
    /// <param name="dig">The dig facet.</param>
    /// <param name="brush">The brush.</param>
    /// <param name="axis">The axis: 0 for x, 1 for y, 2 for z.</param>
    /// <param name="step">The step along the axis, in quanta.</param>
    /// <returns><see langword="true"/> when the brush stays inside.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dig"/> or <paramref name="brush"/> is
    /// <see langword="null"/>.</exception>
    public static bool Holds(WorldPrototypeDig dig, WorldDigBrush brush, int axis, int step) =>
        (Steps(axis: axis, brush: brush, dig: dig) is { } steps) && (steps.Low <= step) && (step <= steps.High);
    /// <summary>Returns the quantum steps along one axis at which a brush stays inside the dig's bounds, brush and all, a
    /// brush that meets a bound exactly included; a seat's targeting clamps to them and the authority refuses a step
    /// outside them (<see cref="Holds"/>).</summary>
    /// <remarks>The test reads the decimals the author wrote, not their binary floats: each authored value is taken as
    /// the decimal its float holds to seven significant digits, the float's own precision, and the bounds are found
    /// exactly in decimal arithmetic. A binary test would refuse a brush that meets a bound: a box 1.1 high centred at
    /// 1.0 reaches −0.1000000238 against a bound of −0.1000000015, since 1.1 and 0.1 round apart in binary.</remarks>
    /// <param name="dig">The dig facet.</param>
    /// <param name="brush">The brush.</param>
    /// <param name="axis">The axis: 0 for x, 1 for y, 2 for z.</param>
    /// <returns>The least and greatest step, or <see langword="null"/> when no step holds the brush, or a value is not a
    /// finite decimal.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dig"/> or <paramref name="brush"/> is
    /// <see langword="null"/>.</exception>
    public static (int Low, int High)? Steps(WorldPrototypeDig dig, WorldDigBrush brush, int axis) {
        ArgumentNullException.ThrowIfNull(argument: dig);
        ArgumentNullException.ThrowIfNull(argument: brush);

        if (
            !TryAuthored(value: dig.Quantum, exact: out var quantum) || (quantum <= 0m) ||
            !TryAuthored(value: brush.HalfExtent[axis], exact: out var half) ||
            !TryAuthored(value: dig.Bounds.Min[axis], exact: out var min) ||
            !TryAuthored(value: dig.Bounds.Max[axis], exact: out var max)
        ) {
            return null;
        }

        var low = decimal.Ceiling(d: ((min + half) / quantum));
        var high = decimal.Floor(d: ((max - half) / quantum));

        return ((low <= high) && (low >= int.MinValue) && (high <= int.MaxValue)) ? ((int)low, (int)high) : null;
    }
    // The decimal an authored float holds: the cast rounds to the float's seven significant digits, which is the decimal
    // the author wrote whenever it fits a float. Beyond decimal's range, or not finite, it is no authored length.
    private static bool TryAuthored(float value, out decimal exact) {
        exact = 0m;
        if (!float.IsFinite(f: value) || (MathF.Abs(x: value) >= 1e27f)) { return false; }

        exact = (decimal)value;
        return true;
    }
    /// <summary>Returns the creation document with a stroke appended after every shape it holds, the stroke a brush
    /// shape named <c>stroke$&lt;n&gt;</c>: a subtraction for a cut, a union for a fill, in the dig facet's material.
    /// Refuses by name a stroke on a creation that takes none, a brush or cell the facet does not hold, a brush that
    /// would leave the bounds, and a stroke past the facet's count.</summary>
    /// <param name="creation">The creation row.</param>
    /// <param name="stroke">The stroke.</param>
    /// <param name="document">The creation document with the stroke appended.</param>
    /// <param name="reason">Why the stroke was refused; empty on success.</param>
    /// <returns><see langword="true"/> when the stroke applies.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="creation"/> or <paramref name="stroke"/> is <see langword="null"/>.</exception>
    public static bool TryStroke(WorldPrototype creation, WorldStroke stroke, out CreationDocument document, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: creation);
        ArgumentNullException.ThrowIfNull(argument: stroke);

        document = creation.Document;

        if (creation.Dig is not { } dig) {
            reason = $"creation '{creation.Id.Value}' takes no stroke (it authors no dig)";
            return false;
        }
        if ((stroke.Brush < 0) || (stroke.Brush >= dig.Brushes.Count)) {
            reason = $"brush {stroke.Brush} is outside creation '{creation.Id.Value}''s brushes 0..{(dig.Brushes.Count - 1)}";
            return false;
        }
        if (!WorldSocketCell.TryOf(indices: stroke.Cell, cell: out var cell) || (stroke.Cell is null)) {
            reason = "cell names three indices";
            return false;
        }

        var brush = dig.Brushes[stroke.Brush];
        var centre = Centre(cell: cell, dig: dig);

        if (!Holds(axis: 0, brush: brush, dig: dig, step: cell.X) || !Holds(axis: 1, brush: brush, dig: dig, step: cell.Y) || !Holds(axis: 2, brush: brush, dig: dig, step: cell.Z)) {
            reason = $"brush '{brush.Name}' at cell {cell} leaves creation '{creation.Id.Value}''s dig bounds";
            return false;
        }

        var shapes = (document.Shapes ?? []);
        var count = shapes.Count(predicate: IsStroke);

        if (count >= dig.Strokes) {
            reason = $"creation '{creation.Id.Value}' holds its {dig.Strokes} strokes; undo one first";
            return false;
        }

        var id = ((shapes.Count == 0) ? 0 : (shapes.Max(selector: static shape => shape.Id) + 1));
        var shape = new ShapeDocument(
            Id: id,
            Name: new Puck.Assets.Documents.DocumentIdentifier(value: GeneratedName.Join(StrokeHead, id.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))),
            Type: brush.Type,
            Position: centre,
            Rotation: Quaternion.Identity,
            Scale: brush.Scale,
            Material: dig.Material,
            Blend: (stroke.Fill ? SdfBlendOp.Union : SdfBlendOp.Subtraction),
            Smooth: null,
            Group: null
        );

        document = (document with { Shapes = [.. shapes, shape] });
        reason = string.Empty;
        return true;
    }
    /// <summary>Validates a creation's dig facet, naming each fault.</summary>
    /// <param name="creation">The creation row.</param>
    /// <param name="path">The creation row's path.</param>
    /// <param name="errors">Receives the faults.</param>
    public static void Validate(WorldPrototype creation, string path, List<string> errors) {
        ArgumentNullException.ThrowIfNull(argument: creation);
        ArgumentNullException.ThrowIfNull(argument: errors);

        if (creation.Dig is not { } dig) { return; }

        var at = $"{path}.dig";

        if (!float.IsFinite(f: dig.Quantum) || (dig.Quantum <= 0f)) {
            errors.Add(item: $"{at}.quantum is finite and positive.");
        }
        if ((dig.Bounds is not { } bounds) || !VectorFunctions.IsFinite(vector: bounds.Min) || !VectorFunctions.IsFinite(vector: bounds.Max) ||
            (bounds.Min.X >= bounds.Max.X) || (bounds.Min.Y >= bounds.Max.Y) || (bounds.Min.Z >= bounds.Max.Z)) {
            errors.Add(item: $"{at}.bounds is a finite box whose min is below its max on every axis.");
        }
        if (dig.Brushes is not { Count: > 0 } brushes) {
            errors.Add(item: $"{at}.brushes names at least one brush.");
        } else {
            var names = new HashSet<string>(comparer: StringComparer.Ordinal);

            for (var index = 0; (index < brushes.Count); index++) {
                var brush = brushes[index];
                var brushAt = $"{at}.brushes[{index}]";

                if (brush is null) {
                    errors.Add(item: $"{brushAt} is required.");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(value: brush.Name) || !names.Add(item: brush.Name)) {
                    errors.Add(item: $"{brushAt}.name is a name no other brush carries.");
                }
                if (brush.Type is not (SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Box)) {
                    errors.Add(item: $"{brushAt}.type is Sphere or Box.");
                }
                if (!VectorFunctions.IsFinite(vector: brush.Scale) || (brush.Scale.X <= 0f) || (brush.Scale.Y <= 0f) || (brush.Scale.Z <= 0f)) {
                    errors.Add(item: $"{brushAt}.scale is finite and positive on every axis.");
                } else if ((brush.Type == SdfSolidPrimitive.Sphere) && ((brush.Scale.X != brush.Scale.Y) || (brush.Scale.X != brush.Scale.Z))) {
                    errors.Add(item: $"{brushAt}.scale of a sphere is one radius on every axis.");
                }
                if (!float.IsFinite(f: brush.Depth)) {
                    errors.Add(item: $"{brushAt}.depth is finite.");
                }
            }
        }
        if ((dig.Material < 0) || (dig.Material >= (creation.Document?.Palette?.Count ?? 0))) {
            errors.Add(item: $"{at}.material names a slot of the creation's palette.");
        }
        if ((dig.Strokes < 1) || (dig.Strokes > WorldPrototypeDig.MaxStrokes)) {
            errors.Add(item: $"{at}.strokes is within 1..{WorldPrototypeDig.MaxStrokes}.");
        }
        if ((creation.Document?.Shapes is { } shapes) && (shapes.Count(predicate: IsStroke) > dig.Strokes)) {
            errors.Add(item: $"{at}.strokes is below the {shapes.Count(predicate: IsStroke)} strokes the creation holds.");
        }
    }
}
