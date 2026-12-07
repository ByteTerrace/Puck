using System.Numerics;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.Physics;

namespace Puck.World;

/// <summary>
/// One row of <c>aims</c>: what each body's aim meets, and where a creation would rest there. A body aims along the ray
/// its seat sends with its input while an aim holds for it (through a pointer over its view, else the middle of its
/// view), so the authority reads the aim from that tick's input and the seat's own view reads it every frame along its
/// live aim: one solve on both sides (<see cref="WorldAimEvaluation"/>), so what a seat sees is what a rule commits.
/// Rules read an aim through its facts (<c>aim(&lt;id&gt;, each, &lt;field&gt;)</c>, <c>aimed(&lt;id&gt;, each)</c>) and act
/// on it through the placement effects; a seat's marks show it (<c>marks</c>).
/// </summary>
/// <param name="Id">The aim's id, unique within the section, which rules and marks name it by.</param>
/// <param name="When">The aim holds for a body while this reads positive; a binding keyed <c>$body</c> reads the body's
/// own cell. While it holds, the body's seat sends its aim with its input.</param>
/// <param name="Reach">How far along the aim it looks for a surface, in metres; positive.</param>
/// <param name="Rest">Where a creation rests where the aim lands, or <see langword="null"/> for an aim that only names
/// what it meets.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldAim(
    [property: DocumentText("an aim id")] string Id,
    BindableScalar When,
    [property: DocumentUnit("m")] float Reach,
    WorldAimRest? Rest = null
);
/// <summary>
/// Where a probe rests a creation: the first solid surface its aim meets, else a few metres ahead, snapped to a
/// lattice. On a surface it may rest on (one facing up) the creation stands on it; against a wall it steps out along
/// the wall's normal until its material stands clear. A name member is a literal id or a binding of a Text cell
/// (<c>state.&lt;row&gt;.$body</c>); a number member is a <see cref="BindableScalar"/>.
/// </summary>
/// <param name="Creation">The creation rested; an empty name rests none.</param>
/// <param name="Like">The placement the creation stands like, whose yaw, scale and solidity it takes; else
/// <paramref name="Current"/> when that shows the same creation; else the creation's first placement.</param>
/// <param name="Current">A placement the creation stands like when it shows the same creation.</param>
/// <param name="YawDegrees">Degrees added to the template's yaw, or the yaw itself while <paramref name="OwnYaw"/>
/// reads positive.</param>
/// <param name="Scale">The uniform scale; zero or less takes the template's.</param>
/// <param name="Pitch">The lattice's pitch on X, Y and Z, in metres; a component at or below zero leaves that axis free.</param>
/// <param name="Snap">Whether the position snaps to the lattice and the yaw to <paramref name="AngleStepDegrees"/>.</param>
/// <param name="AngleStepDegrees">The angle the yaw snaps to, in degrees.</param>
/// <param name="Surface">Whether the creation stands on the surface it rests on rather than on the lattice's height.</param>
/// <param name="Reference">A placement whose own frame and faces the creation snaps against in place of the world
/// lattice: its faces, flush and centre within half the finer horizontal pitch, else its lattice of the same pitch.</param>
/// <param name="OwnYaw">While this reads positive, <paramref name="YawDegrees"/> is the yaw itself, kept when the
/// placement it was taken from is gone.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldAimRest(
    [property: DocumentText("a creation id or a Text cell binding")] string Creation,
    [property: DocumentText("a placement id or a Text cell binding")] string? Like = null,
    [property: DocumentText("a placement id or a Text cell binding")] string? Current = null,
    BindableScalar? YawDegrees = null,
    BindableScalar? Scale = null,
    IReadOnlyList<BindableScalar>? Pitch = null,
    BindableScalar? Snap = null,
    BindableScalar? AngleStepDegrees = null,
    BindableScalar? Surface = null,
    [property: DocumentText("a placement id or a Text cell binding")] string? Reference = null,
    BindableScalar? OwnYaw = null
);
/// <summary>A surface a probe's ray met.</summary>
/// <param name="Point">Where the ray met it, in the world's space.</param>
/// <param name="Normal">The surface's unit normal there.</param>
/// <param name="Placement">The id of the placement whose solid the surface is, or <see langword="null"/> when it is no
/// placement's (a screen, a moving solid, a creation with no bound).</param>
public readonly record struct WorldAimHit(FixedVector3 Point, FixedVector3 Normal, string? Placement);
/// <summary>Reads one state cell by row and key: the authority's store, or a view's mirror of it.</summary>
public interface IWorldCellReader {
    /// <summary>Reads a cell.</summary>
    /// <param name="row">The row's name.</param>
    /// <param name="key">The cell's key, or <see langword="null"/> for the row's slot cell.</param>
    /// <param name="value">The cell's value.</param>
    /// <returns><see langword="true"/> when the row and cell exist.</returns>
    bool TryRead(string row, string? key, out CellValue value);
}
/// <summary>Reads cells from an authority's store, as of a tick (<see cref="WorldStateReader"/>).</summary>
/// <param name="definition">The document the store holds.</param>
/// <param name="arena">The live store.</param>
/// <param name="tick">The tick read as of.</param>
/// <param name="engineTick">The engine tick read as of.</param>
public sealed class WorldArenaCellReader(WorldDefinition definition, StateArena arena, ulong tick, ulong engineTick) : IWorldCellReader {
    /// <inheritdoc/>
    public bool TryRead(string row, string? key, out CellValue value) {
        value = default;

        if (!WorldStateReader.TryRead(arena: arena, definition: definition, engineTick: engineTick, key: key, rawValue: out var raw, row: out var declared, rowName: row, text: out var text, tick: tick)) {
            return false;
        }

        value = declared.Kind switch {
            CellKind.Text => ((text is null) ? default : CellValue.Text(value: text)),
            CellKind.Fixed when (raw is { } bits) => CellValue.Fixed(rawBits: bits),
            CellKind.Int when (raw is { } whole) => CellValue.Int(value: whole),
            CellKind.Bool when (raw is { } flag) => CellValue.Bool(value: (flag != 0L)),
            _ => default,
        };
        return true;
    }
}
/// <summary>The solid field a probe casts against: the authority's colliders or a view's query field.</summary>
public interface IWorldAimField {
    /// <summary>Casts a ray to the first solid surface facing it.</summary>
    /// <param name="origin">The ray's origin.</param>
    /// <param name="direction">The ray's unit direction.</param>
    /// <param name="reach">The ray's length, in metres.</param>
    /// <param name="hit">The surface met.</param>
    /// <returns><see langword="true"/> when the ray meets a surface within <paramref name="reach"/>.</returns>
    bool TryCast(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 reach, out WorldAimHit hit);
}
/// <summary>What a probe found for one body: what its aim met, and where its creation would rest.</summary>
/// <param name="Hit">Whether the aim met a surface.</param>
/// <param name="Surface">The surface the aim met, when <paramref name="Hit"/>.</param>
/// <param name="Landed">Whether the probe rests a creation.</param>
/// <param name="Creation">The creation rested, or <see langword="null"/>.</param>
/// <param name="Position">Where it rests.</param>
/// <param name="YawDegrees">The yaw it stands at, in degrees, in [0, 360).</param>
/// <param name="Scale">Its uniform scale.</param>
/// <param name="Template">The placement it stands like, or <see langword="null"/>.</param>
public readonly record struct WorldAimResult(bool Hit, WorldAimHit Surface, bool Landed, string? Creation, FixedVector3 Position, FixedQ4816 YawDegrees, FixedQ4816 Scale,
    WorldPlacement? Template) {
    /// <summary>Gets the placement row the probe's landing puts down under an id: the creation where it rests, with the
    /// template's solidity.</summary>
    /// <param name="id">The new row's id.</param>
    /// <returns>The row, or <see langword="null"/> when the probe rests nothing.</returns>
    public WorldPlacement? Row(string id) => ((Landed && (Creation is { } creation))
        ? new WorldPlacement(
            Id: id,
            Position: new Vector3(x: Written(value: Position.X), y: Written(value: Position.Y), z: Written(value: Position.Z)),
            PrototypeId: creation,
            Scale: Written(value: Scale),
            Solid: (Template?.Solid ?? new WorldSolid(Margin: 0f)),
            YawDegrees: Written(value: YawDegrees))
        : null);

    /// <summary>Returns the value a document row is written with: the fixed value to the nearest ten-thousandth, so a
    /// saved row reads as authored (0.1, not the fixed point's nearest 0.100006), and never a negative zero.</summary>
    /// <param name="value">The fixed value.</param>
    /// <returns>The value written.</returns>
    public static float Written(FixedQ4816 value) => (0f + MathF.Round(x: (float)value, digits: 4));
}
/// <summary>
/// The one solve a probe makes, on the authority and in a seat's view alike: the inputs are read through a
/// <see cref="Cells"/> view of state, the aim is the body's, and the field is the side's own solids. A pure function
/// of those, in fixed point.
/// </summary>
public static class WorldAimEvaluation {
    /// <summary>How far ahead a creation rests when the aim meets no surface, in metres.</summary>
    public static readonly FixedQ4816 AheadDistance = FixedQ4816.FromInteger(value: 4);

    // A surface whose normal's vertical part is at most this is a wall, which a creation does not stand on.
    private static readonly FixedQ4816 RestingNormalY = FixedQ4816.FromDouble(value: 0.5);
    // How far a creation's material may stand inside the wall its aim met, in metres.
    private static readonly FixedQ4816 ClearTolerance = FixedQ4816.FromDouble(value: 0.001);
    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.5);
    private static readonly FixedQ4816 FullTurn = FixedQ4816.FromInteger(value: 360);
    // The most steps a landing takes out of a wall; each moves at least half the finest pitch.
    private const int ClearAttempts = 16;

    // Each name member's binding, parsed once: a view reads its aims' names every frame.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, StateBinding?> NameBindings = new(comparer: StringComparer.Ordinal);

    /// <summary>A view of state an aim's bindings read for one body.</summary>
    /// <param name="Definition">The document.</param>
    /// <param name="Body">The body's 0-based index, which a key of <c>$body</c> names.</param>
    /// <param name="Reader">The side's own state: the authority's store, or a view's mirror.</param>
    public readonly record struct Cells(WorldDefinition Definition, int Body, IWorldCellReader Reader) {
        /// <summary>Reads a number member.</summary>
        /// <param name="value">The member, or <see langword="null"/>.</param>
        /// <param name="fallback">The value an absent or unreadable member reads as.</param>
        /// <returns>The value.</returns>
        public FixedQ4816 Number(BindableScalar? value, FixedQ4816 fallback) {
            if (value is not { } member) { return fallback; }
            if (member.Literal is { } literal) { return (float.IsFinite(f: literal) ? FixedQ4816.FromDouble(value: literal) : fallback); }
            if ((member.State is not { } binding) || !StateBinding.TryResolveBodyKey(bodyIndex: Body, key: binding.Key, resolved: out var key) ||
                !Reader.TryRead(key: key, row: binding.Row, value: out var cell) || !cell.HasValue) {
                return fallback;
            }

            return cell.Kind switch {
                CellKind.Fixed => FixedQ4816.FromRawBits(value: cell.AsFixed),
                CellKind.Int => FixedQ4816.FromInteger(value: cell.AsInt),
                CellKind.Bool => (cell.AsBool ? FixedQ4816.One : FixedQ4816.Zero),
                _ => fallback,
            };
        }
        /// <summary>Reads a name member: a literal id, or a binding's Text cell.</summary>
        /// <param name="value">The member, or <see langword="null"/>.</param>
        /// <returns>The name, or <see langword="null"/> when it is absent or empty.</returns>
        public string? Name(string? value) {
            if (string.IsNullOrEmpty(value: value)) { return null; }
            if (NameBindings.GetOrAdd(key: value, valueFactory: static token => StateBinding.Parse(token: token)) is not { } binding) { return value; }

            return ((StateBinding.TryResolveBodyKey(bodyIndex: Body, key: binding.Key, resolved: out var key) &&
                Reader.TryRead(key: key, row: binding.Row, value: out var cell) && cell.HasValue && (cell.Kind == CellKind.Text) &&
                !string.IsNullOrEmpty(value: cell.AsText))
                    ? cell.AsText
                    : null);
        }
    }

    /// <summary>Returns whether an aim holds for a body.</summary>
    /// <param name="probe">The aim.</param>
    /// <param name="cells">The body's view of state.</param>
    /// <returns><see langword="true"/> when its condition reads positive.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="probe"/> is <see langword="null"/>.</exception>
    public static bool Holds(WorldAim probe, in Cells cells) {
        ArgumentNullException.ThrowIfNull(argument: probe);

        return (cells.Number(fallback: FixedQ4816.Zero, value: probe.When) > FixedQ4816.Zero);
    }
    /// <summary>Solves an aim for one body along its ray.</summary>
    /// <param name="probe">The aim.</param>
    /// <param name="cells">The body's view of state.</param>
    /// <param name="field">The solids the aim meets.</param>
    /// <param name="origin">The aim's origin.</param>
    /// <param name="direction">The aim's direction; need not be unit length.</param>
    /// <param name="creation">A creation to rest in place of the one the rest names, or <see langword="null"/>.</param>
    /// <returns>What the probe found.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="probe"/> or <paramref name="field"/> is <see langword="null"/>.</exception>
    public static WorldAimResult Solve(WorldAim probe, in Cells cells, IWorldAimField field, in FixedVector3 origin, in FixedVector3 direction, string? creation = null) {
        ArgumentNullException.ThrowIfNull(argument: probe);
        ArgumentNullException.ThrowIfNull(argument: field);

        var unit = ((direction.LengthSquared > FixedQ4816.Zero) ? direction.Normalize() : -FixedVector3.UnitZ);
        var reach = FixedQ4816.FromDouble(value: probe.Reach);
        var hit = field.TryCast(direction: in unit, hit: out var surface, origin: in origin, reach: reach);

        if ((probe.Rest is not { } rest) || ((creation ?? cells.Name(value: rest.Creation)) is not { } rested) ||
            (WorldDefinitionRows.FindCreation(creations: cells.Definition.Creations, id: rested) is null)) {
            return new WorldAimResult(Creation: null, Hit: hit, Landed: false, Position: default, Scale: FixedQ4816.One, Surface: surface, Template: null, YawDegrees: FixedQ4816.Zero);
        }

        var definition = cells.Definition;
        var template = TemplateOf(creation: rested, current: cells.Name(value: rest.Current), definition: definition, like: cells.Name(value: rest.Like));
        var snap = (cells.Number(fallback: FixedQ4816.Zero, value: rest.Snap) > FixedQ4816.Zero);
        var angle = cells.Number(fallback: FixedQ4816.Zero, value: rest.AngleStepDegrees);
        var own = (cells.Number(fallback: FixedQ4816.Zero, value: rest.OwnYaw) > FixedQ4816.Zero);
        var turned = ((own ? FixedQ4816.Zero : FixedQ4816.FromDouble(value: (template?.YawDegrees ?? 0f))) + cells.Number(fallback: FixedQ4816.Zero, value: rest.YawDegrees));
        var yaw = (((snap && (angle > FixedQ4816.Zero)) ? (FixedQ4816.Round(value: (turned / angle)) * angle) : turned) % FullTurn);

        if (yaw < FixedQ4816.Zero) { yaw += FullTurn; }

        var held = cells.Number(fallback: FixedQ4816.Zero, value: rest.Scale);
        var scale = ((held > FixedQ4816.Zero) ? held : FixedQ4816.FromDouble(value: (template?.Scale ?? 1f)));
        var pitch = new FixedVector3(
            X: cells.Number(fallback: FixedQ4816.Zero, value: PitchAt(pitch: rest.Pitch, axis: 0)),
            Y: cells.Number(fallback: FixedQ4816.Zero, value: PitchAt(pitch: rest.Pitch, axis: 1)),
            Z: cells.Number(fallback: FixedQ4816.Zero, value: PitchAt(pitch: rest.Pitch, axis: 2)));
        var reference = ((cells.Name(value: rest.Reference) is { } referenced) && (WorldDefinitionRows.FindPlacement(id: referenced, placements: definition.Placements) is { } row))
            ? ReferenceOf(definition: definition, pitch: pitch, placement: row)
            : (WorldAimReference?)null;
        var position = Land(
            creation: rested,
            definition: definition,
            direction: in unit,
            field: field,
            hit: (hit ? surface : null),
            origin: in origin,
            pitch: pitch,
            reference: reference,
            scale: scale,
            snap: snap,
            surface: (cells.Number(fallback: FixedQ4816.Zero, value: rest.Surface) > FixedQ4816.Zero),
            yawDegrees: yaw);

        return new WorldAimResult(Creation: rested, Hit: hit, Landed: true, Position: position, Scale: scale, Surface: surface, Template: template, YawDegrees: yaw);
    }

    private static BindableScalar? PitchAt(IReadOnlyList<BindableScalar>? pitch, int axis) => (((pitch is not null) && (axis < pitch.Count)) ? pitch[axis] : null);

    /// <summary>Returns the placement a creation stands like: the one named <paramref name="like"/>, else
    /// <paramref name="current"/> when it shows the same creation, else the creation's first placement.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="creation">The creation.</param>
    /// <param name="like">A placement id, or <see langword="null"/>.</param>
    /// <param name="current">A placement id, or <see langword="null"/>.</param>
    /// <returns>The placement, or <see langword="null"/> when the document places none of the creation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldPlacement? TemplateOf(WorldDefinition definition, string creation, string? like, string? current) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if ((like is not null) && (WorldDefinitionRows.FindPlacement(id: like, placements: definition.Placements) is { } liked)) { return liked; }
        if ((current is not null) && (WorldDefinitionRows.FindPlacement(id: current, placements: definition.Placements) is { } held) &&
            string.Equals(a: held.PrototypeId, b: creation, comparisonType: StringComparison.Ordinal)) {
            return held;
        }
        var placements = definition.Placements;

        for (var index = 0; (index < placements.Count); index++) {
            if (string.Equals(a: placements[index]?.PrototypeId, b: creation, comparisonType: StringComparison.Ordinal)) { return placements[index]; }
        }
        return null;
    }
    /// <summary>Returns the lattice a placement offers as a reference: its own frame and faces, at a pitch.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="placement">The placement.</param>
    /// <param name="pitch">The lattice's pitch, in metres.</param>
    /// <returns>The reference.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="placement"/> is <see langword="null"/>.</exception>
    public static WorldAimReference ReferenceOf(WorldDefinition definition, WorldPlacement placement, FixedVector3 pitch) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: placement);

        var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement);

        return new WorldAimReference(
            FaceRadius: (Half * FixedQ4816.Min(x: pitch.X, y: pitch.Z)),
            Frame: frame.FixedRotation,
            LocalHalfExtents: Splat(value: (Half * frame.FixedScale)),
            Origin: frame.FixedPosition,
            Pitch: pitch);
    }
    /// <summary>Snaps a position to a lattice: the world's of a pitch, or a reference's own, where each axis takes the
    /// nearest of the reference's faces, flush and centre within its capture radius and else its nearest lattice node.
    /// An axis whose pitch is at or below zero stays free.</summary>
    /// <param name="intent">The position.</param>
    /// <param name="pitch">The world lattice's pitch.</param>
    /// <param name="reference">The reference, or <see langword="null"/> for the world lattice.</param>
    /// <param name="halfExtents">The snapped shape's half extents along the reference's axes.</param>
    /// <returns>The snapped position.</returns>
    public static FixedVector3 Snap(FixedVector3 intent, FixedVector3 pitch, WorldAimReference? reference, FixedVector3 halfExtents) {
        if (reference is not { } frame) {
            return new FixedVector3(X: Node(pitch: pitch.X, value: intent.X), Y: Node(pitch: pitch.Y, value: intent.Y), Z: Node(pitch: pitch.Z, value: intent.Z));
        }

        var local = frame.Frame.RotateInverse(vector: (intent - frame.Origin));
        var snapped = new FixedVector3(
            X: Combined(candidateHalf: halfExtents.X, half: frame.LocalHalfExtents.X, pitch: frame.Pitch.X, radius: frame.FaceRadius, value: local.X),
            Y: Combined(candidateHalf: halfExtents.Y, half: frame.LocalHalfExtents.Y, pitch: frame.Pitch.Y, radius: frame.FaceRadius, value: local.Y),
            Z: Combined(candidateHalf: halfExtents.Z, half: frame.LocalHalfExtents.Z, pitch: frame.Pitch.Z, radius: frame.FaceRadius, value: local.Z));

        return (frame.Origin + frame.Frame.Rotate(vector: snapped));
    }

    private static FixedVector3 Splat(FixedQ4816 value) => new(X: value, Y: value, Z: value);
    private static FixedQ4816 Node(FixedQ4816 value, FixedQ4816 pitch) => ((pitch > FixedQ4816.Zero) ? (FixedQ4816.Round(value: (value / pitch)) * pitch) : value);
    // One axis against a reference: the nearest of its outer faces, inner flush and centre wins inside the capture
    // radius, else the nearest node of its lattice.
    private static FixedQ4816 Combined(FixedQ4816 value, FixedQ4816 pitch, FixedQ4816 half, FixedQ4816 candidateHalf, FixedQ4816 radius) {
        ReadOnlySpan<FixedQ4816> faces = [-(half + candidateHalf), -(half - candidateHalf), FixedQ4816.Zero, (half - candidateHalf), (half + candidateHalf)];
        var best = faces[0];

        foreach (var face in faces) {
            if (FixedQ4816.Abs(value: (value - face)) < FixedQ4816.Abs(value: (value - best))) { best = face; }
        }

        return ((FixedQ4816.Abs(value: (value - best)) <= radius) ? best : Node(pitch: pitch, value: value));
    }

    // The latest creation pose whose material was gathered, and its boxes about an origin at zero: a view asks for the
    // same one every frame.
    [ThreadStatic]
    private static (WorldDefinition? Definition, string? Creation, FixedQ4816 YawDegrees, FixedQ4816 Scale) MaterialKey;
    [ThreadStatic]
    private static List<FixedOrientedBox>? MaterialScratch;

    private static List<FixedOrientedBox> MaterialOf(WorldDefinition definition, string creation, FixedQ4816 yawDegrees, FixedQ4816 scale) {
        var material = (MaterialScratch ??= []);

        if (!ReferenceEquals(objA: MaterialKey.Definition, objB: definition) || !string.Equals(a: MaterialKey.Creation, b: creation, comparisonType: StringComparison.Ordinal) ||
            (MaterialKey.YawDegrees != yawDegrees) || (MaterialKey.Scale != scale)) {
            material.Clear();
            WorldSocketMount.AddMaterial(
                boxes: material,
                definition: definition,
                row: new WorldPlacement(Id: string.Empty, Position: Vector3.Zero, PrototypeId: creation, Scale: (float)scale, YawDegrees: (float)yawDegrees));
            MaterialKey = (definition, creation, yawDegrees, scale);
        }

        return material;
    }
    // How far the material reaches from its origin along a unit direction; zero when none reaches that way.
    private static FixedQ4816 ReachOf(List<FixedOrientedBox> material, FixedVector3 toward) {
        var reach = FixedQ4816.Zero;

        foreach (var box in material) {
            var half = box.HalfExtents;

            reach = FixedQ4816.Max(
                x: reach,
                y: (((FixedVector3.Dot(left: box.Center, right: toward) + (FixedQ4816.Abs(value: FixedVector3.Dot(left: box.AxisX, right: toward)) * half.X)) +
                    (FixedQ4816.Abs(value: FixedVector3.Dot(left: box.AxisY, right: toward)) * half.Y)) + (FixedQ4816.Abs(value: FixedVector3.Dot(left: box.AxisZ, right: toward)) * half.Z)));
        }

        return reach;
    }
    // Where a creation lands along the aim: the surface it met, else ahead, snapped. On a surface it stands on, the
    // vertical axis is the surface's and the snapped column drops back onto what stands beneath it; against a wall the
    // landing steps out along the wall's normal, by whole lattice steps while snapping, until its material stands clear,
    // and then drops onto what stands beneath when it stands on surfaces.
    private static FixedVector3 Land(WorldDefinition definition, IWorldAimField field, in FixedVector3 origin, in FixedVector3 direction, WorldAimHit? hit, string creation,
        FixedQ4816 yawDegrees, FixedQ4816 scale, FixedVector3 pitch, bool snap, bool surface, WorldAimReference? reference) {
        var point = (hit?.Point ?? (origin + (direction * AheadDistance)));
        var rest = (surface && (hit is { } floor) && (floor.Normal.Y > RestingNormalY));
        var halfExtents = Splat(value: (Half * scale));
        var lattice = (rest ? pitch.With(axis: 1, value: FixedQ4816.Zero) : pitch);
        var captured = ((rest && (reference is { } frame)) ? (frame with { Pitch = frame.Pitch.With(axis: 1, value: FixedQ4816.Zero) }) : reference);
        var snapped = (snap ? Snap(halfExtents: halfExtents, intent: point, pitch: lattice, reference: captured) : point);

        if (!rest && (hit is { } wall)) {
            var normal = wall.Normal;
            var reach = ReachOf(material: MaterialOf(creation: creation, definition: definition, scale: scale, yawDegrees: yawDegrees), toward: -normal);
            var finest = (snap ? FixedQ4816.Min(x: FixedQ4816.Min(x: pitch.X, y: pitch.Y), y: pitch.Z) : FixedQ4816.Zero);
            var depth = (reach - FixedVector3.Dot(left: (snapped - wall.Point), right: normal));
            var stepped = FixedQ4816.Zero;

            for (var attempt = 0; ((attempt < ClearAttempts) && (depth > ClearTolerance)); attempt++) {
                stepped += FixedQ4816.Max(x: depth, y: (Half * finest));

                var intent = (point + (normal * stepped));

                snapped = (snap ? Snap(halfExtents: halfExtents, intent: intent, pitch: lattice, reference: captured) : intent);
                depth = (reach - FixedVector3.Dot(left: (snapped - wall.Point), right: normal));
            }

            if (depth > ClearTolerance) { snapped += (normal * depth); }
            if (!surface) { return snapped; }
        } else if (!rest || ((snapped.X == point.X) && (snapped.Z == point.Z))) {
            return snapped;
        }

        // The column the landing moved to rests on what stands beneath it; with nothing there, a landing off a wall keeps
        // its own height and one off a floor keeps the aimed surface's.
        var lift = (FixedQ4816.FromInteger(value: 2) * FixedVector3.MaxComponent(value: pitch));
        var below = (field.TryCast(direction: -FixedVector3.UnitY, hit: out var ground, origin: new FixedVector3(X: snapped.X, Y: (point.Y + lift), Z: snapped.Z), reach: (FixedQ4816.FromInteger(value: 2) * lift)) &&
            (ground.Normal.Y > RestingNormalY));

        return snapped.With(axis: 1, value: (below ? ground.Point.Y : (rest ? point.Y : snapped.Y)));
    }
}
/// <summary>A lattice a placement offers as a snap reference, in fixed point.</summary>
/// <param name="Origin">The reference's origin.</param>
/// <param name="Frame">The reference's orientation.</param>
/// <param name="Pitch">Its lattice's pitch along its own axes; a component at or below zero leaves that axis to its faces.</param>
/// <param name="LocalHalfExtents">Its half extents along its own axes, where its faces stand.</param>
/// <param name="FaceRadius">How near a face, flush or centre candidate must be to win over the lattice.</param>
public readonly record struct WorldAimReference(FixedVector3 Origin, FixedQuaternion Frame, FixedVector3 Pitch, FixedVector3 LocalHalfExtents, FixedQ4816 FaceRadius);
