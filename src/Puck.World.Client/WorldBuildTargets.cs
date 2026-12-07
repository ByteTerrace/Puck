using System.Numerics;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>Where a seat's held module would mount: the parent placement and its socket, the cell, the module's plug and
/// its turn, with the mounting point's world point, frame and lattice pitch for the seat's preview.</summary>
/// <param name="Parent">The placement whose socket the module mounts on.</param>
/// <param name="Socket">The parent creation's socket.</param>
/// <param name="Cell">The socket's mounting point.</param>
/// <param name="Plug">The module's socket that mates with it.</param>
/// <param name="Turn">The heading index within the socket's turns.</param>
/// <param name="Point">The mounting point, in world space.</param>
/// <param name="Frame">The socket's orientation in world space.</param>
/// <param name="Pitch">The socket lattice's step along its own axes, in world units; one unit along an axis with no
/// lattice.</param>
public readonly record struct WorldBuildTarget(WorldPlacement Parent, WorldSocket Socket, WorldSocketCell Cell, WorldSocket Plug, int Turn, Vector3 Point, Quaternion Frame, Vector3 Pitch);
/// <summary>Where a seat's stroke would land: the diggable placement aimed at, its creation, the quantum cell the brush
/// centres on and the brush, with the centre's world point for the seat's preview.</summary>
/// <param name="Placement">The placement of the diggable creation aimed at.</param>
/// <param name="Creation">The diggable creation.</param>
/// <param name="Cell">The quantum cell the brush centres on, in the creation's frame.</param>
/// <param name="Brush">The brush's index in the creation's dig.</param>
/// <param name="Point">The brush's centre, in world space.</param>
/// <param name="Frame">The placement's orientation in world space.</param>
public readonly record struct WorldStrokeTarget(WorldPlacement Placement, WorldPrototype Creation, WorldSocketCell Cell, int Brush, Vector3 Point, Quaternion Frame);
/// <summary>The construction tool's verbs, by name: the host registers them and a seat's view reads a page that binds one
/// as the seat holding the tool.</summary>
public static class WorldBuildVerbs {
    /// <summary>The verb that attaches the held module where the seat aims.</summary>
    public const string Place = "build.place";
    /// <summary>The verb that cuts a stroke where the seat aims.</summary>
    public const string Cut = "build.cut";
    /// <summary>The verb that fills a stroke where the seat aims.</summary>
    public const string Fill = "build.fill";
    /// <summary>The verb that chooses the module the seat holds.</summary>
    public const string Module = "build.module";
    /// <summary>The verb that turns the held module.</summary>
    public const string Turn = "build.turn";
    /// <summary>The verb that chooses the brush the seat digs with.</summary>
    public const string Brush = "build.brush";
    /// <summary>The verb that reports where the seat's next edit would land.</summary>
    public const string Aim = "build.aim";
}
/// <summary>The construction tool's targeting: which socket cell a held module would mount on and which quantum cell a
/// stroke would land on, for a point a seat aims at. It reads floats from the delivered document and only chooses what
/// to name; the authority derives the pose and the shape in fixed point and judges the edit.</summary>
/// <remarks>A module is a creation one of whose sockets has a kind (a plug). What each seat holds is
/// <see cref="WorldEditorSeats"/>'s.</remarks>
public static class WorldBuildTargets {
    // A document's modules, derived once per document instance: the preview asks every frame the tool is held.
    private static readonly WorldDocumentDerivedTable<WorldPrototype[]> ModuleLists = new();

    /// <summary>Returns the mounted row a target makes of a module: the row <c>build.place</c> submits, and the row a
    /// seat's preview is judged by (<see cref="WorldSocketMount.Meets"/>). Its pose is the authority's to derive.</summary>
    /// <param name="id">The row's id.</param>
    /// <param name="module">The module's creation id.</param>
    /// <param name="solid">The row's solidity, or <see langword="null"/> for a solid of margin 0.</param>
    /// <param name="target">Where the module mounts.</param>
    /// <returns>The row.</returns>
    public static WorldPlacement RowOf(string id, string module, WorldSolid? solid, in WorldBuildTarget target) => new(
        Id: id,
        PrototypeId: module,
        Position: Vector3.Zero,
        YawDegrees: 0f,
        Scale: 1f,
        Solid: (solid ?? new WorldSolid(Margin: 0f)),
        Parent: target.Parent.Id,
        Mount: new WorldPlacementMount(
            Socket: target.Socket.Name,
            Plug: target.Plug.Name,
            Cell: ((target.Socket.Cells is null) ? null : [target.Cell.X, target.Cell.Y, target.Cell.Z]),
            Turn: target.Turn
        )
    );

    /// <summary>Returns the creations a seat can hold, in document order: every creation with a socket that has a
    /// kind.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The modules.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldPrototype> Modules(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return ModuleLists.GetValue(definition: definition, derive: static definition =>
            [.. definition.Creations.Where(predicate: static creation => (creation?.Sockets ?? []).Any(predicate: static socket => (socket?.Kind is not null)))]);
    }
    /// <summary>Returns a module's position among a document's modules by creation id.</summary>
    /// <param name="modules">The document's modules (<see cref="Modules"/>).</param>
    /// <param name="id">The creation id, or <see langword="null"/>.</param>
    /// <returns>The index, or -1 when no module has that id.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modules"/> is <see langword="null"/>.</exception>
    public static int IndexOf(IReadOnlyList<WorldPrototype> modules, string? id) {
        ArgumentNullException.ThrowIfNull(argument: modules);

        for (var index = 0; (index < modules.Count); index++) {
            if (string.Equals(a: modules[index].Id.Value, b: id, comparisonType: StringComparison.Ordinal)) { return index; }
        }
        return -1;
    }
    /// <summary>Returns where a module would mount for a seat aiming at a surface point: the free mounting point nearest
    /// the point among every socket of a placement that accepts one of the module's plugs, within one lattice step (one
    /// unit for a socket with no lattice) times its parent's scale.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="module">The module.</param>
    /// <param name="turn">The seat's turn, read round the socket's turns.</param>
    /// <param name="point">The aimed surface point, in world space.</param>
    /// <param name="target">The mounting point.</param>
    /// <returns><see langword="true"/> when a socket takes the module there.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="module"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryTarget(WorldDefinition definition, WorldPrototype module, int turn, Vector3 point, out WorldBuildTarget target) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: module);

        target = default;

        var found = false;
        var nearest = float.PositiveInfinity;

        foreach (var row in definition.Placements) {
            if ((row is null) || !row.HasStaticFrame || (row.Deal is not null) || (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: row.PrototypeId)?.Sockets is not { } sockets)) { continue; }

            var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: row);

            foreach (var socket in sockets) {
                if ((socket is null) || (PlugFor(module: module, socket: socket) is not { } plug)) { continue; }

                var origin = (frame.Position + Vector3.Transform(rotation: frame.Rotation, value: (socket.Position * frame.Scale)));
                var rotation = (frame.Rotation * new CompiledPlacementFrame(Position: Vector3.Zero, YawDegrees: socket.YawDegrees).Rotation);
                var pitch = Vector3.One;
                var cell = default(WorldSocketCell);

                if (socket.Cells is { Count: { Count: 3 } count } cells) {
                    var local = (Vector3.Transform(rotation: Quaternion.Inverse(value: rotation), value: (point - origin)) / frame.Scale);

                    pitch = cells.Step;
                    cell = new WorldSocketCell(X: Index(axis: 0), Y: Index(axis: 1), Z: Index(axis: 2));

                    int Index(int axis) => (((count[axis] <= 1) || (cells.Step[axis] <= 0f)) ? 0 : Math.Clamp(value: (int)MathF.Round(x: (local[axis] / cells.Step[axis])), min: 0, max: (count[axis] - 1)));
                }

                var at = (origin + Vector3.Transform(rotation: rotation, value: (new Vector3(x: (cell.X * pitch.X), y: (cell.Y * pitch.Y), z: (cell.Z * pitch.Z)) * frame.Scale)));
                var distance = Vector3.Distance(value1: point, value2: at);
                var reach = (MathF.Max(x: 1f, y: VectorFunctions.MaxComponent(value: pitch)) * frame.Scale);

                if ((distance > reach) || (distance >= nearest) || (WorldSocketMount.HolderOf(cell: cell, definition: definition, parent: row.Id, socket: socket.Name) is not null)) { continue; }

                nearest = distance;
                found = true;
                target = new WorldBuildTarget(Cell: cell, Frame: rotation, Parent: row, Pitch: (pitch * frame.Scale), Plug: plug, Point: at, Socket: socket, Turn: turn.FloorModulo(modulus: socket.TurnCount));
            }
        }
        return found;
    }
    /// <summary>Returns where a stroke would land for a seat aiming at a surface point along a direction: the first
    /// placement of a diggable creation whose dig bounds, grown by one quantum, hold the point; the brush the seat chose
    /// (else the creation's first), centred the brush's depth along the aim past the point and rounded to the nearest
    /// quantum step at which the whole brush stays inside the bounds.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="brush">The brush name the seat chose, or <see langword="null"/> for the first.</param>
    /// <param name="point">The aimed surface point, in world space.</param>
    /// <param name="direction">The aim's direction, in world space, or zero to centre the brush on the point.</param>
    /// <param name="target">The stroke's landing.</param>
    /// <returns><see langword="true"/> when a diggable creation is aimed at.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool TryStroke(WorldDefinition definition, string? brush, Vector3 point, Vector3 direction, out WorldStrokeTarget target) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        target = default;

        foreach (var row in definition.Placements) {
            if (
                (row is null) || !row.HasStaticFrame || (row.Distribution is not null) ||
                (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: row.ShownPrototypeId) is not { Dig: { Brushes.Count: > 0 } dig } creation)
            ) {
                continue;
            }

            var index = BrushIndex(brush: brush, dig: dig);
            var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: row);
            var inverse = Quaternion.Inverse(value: frame.Rotation);
            var local = (Vector3.Transform(rotation: inverse, value: (point - frame.Position)) / frame.Scale);
            var margin = new Vector3(value: dig.Quantum);

            if (Vector3.Clamp(value1: local, min: (dig.Bounds.Min - margin), max: (dig.Bounds.Max + margin)) != local) { continue; }

            var chosen = dig.Brushes[index];
            var along = ((direction.LengthSquared() > 0f) ? Vector3.Transform(rotation: inverse, value: Vector3.Normalize(value: direction)) : Vector3.Zero);
            var centre = (local + (along * chosen.Depth));
            var cell = new WorldSocketCell(X: Step(axis: 0), Y: Step(axis: 1), Z: Step(axis: 2));

            // The quantum step nearest the centre along one axis, clamped to the steps at which the brush stays inside
            // the bounds (WorldDig.Steps, the authority's own test). A brush wider than the bounds keeps the nearest
            // step, which the authority refuses by name.
            int Step(int axis) {
                var step = (int)MathF.Round(x: (centre[axis] / dig.Quantum));

                return (WorldDig.Steps(axis: axis, brush: chosen, dig: dig) is { } steps) ? Math.Clamp(value: step, min: steps.Low, max: steps.High) : step;
            }

            target = new WorldStrokeTarget(Brush: index, Cell: cell, Creation: creation, Frame: frame.Rotation, Placement: row,
                Point: (frame.Position + Vector3.Transform(rotation: frame.Rotation, value: (WorldDig.Centre(cell: cell, dig: dig) * frame.Scale))));
            return true;
        }
        return false;
    }
    /// <summary>Returns a brush's index in a dig by name, or zero, the first brush, for a name it does not hold.</summary>
    /// <param name="dig">The dig.</param>
    /// <param name="brush">The brush name, or <see langword="null"/>.</param>
    /// <returns>The index.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="dig"/> is <see langword="null"/>.</exception>
    public static int BrushIndex(WorldPrototypeDig dig, string? brush) {
        ArgumentNullException.ThrowIfNull(argument: dig);

        for (var index = 0; (index < dig.Brushes.Count); index++) {
            if (string.Equals(a: dig.Brushes[index].Name, b: brush, comparisonType: StringComparison.Ordinal)) { return index; }
        }
        return 0;
    }
    // The first of a module's plugs a socket takes, or null when it takes none.
    private static WorldSocket? PlugFor(WorldPrototype module, WorldSocket socket) {
        foreach (var plug in (module.Sockets ?? [])) {
            if ((plug is not null) && socket.Takes(plug: plug)) { return plug; }
        }
        return null;
    }
}
