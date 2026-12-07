using System.Numerics;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;

namespace Puck.World;

/// <summary>One named mounting frame on a creation (<see cref="WorldPrototype.Sockets"/>): a point and a heading in the
/// creation's own frame where another creation's socket mates with it. A socket plugs in as its <see cref="Kind"/>, takes
/// the kinds it <see cref="Accepts"/>, and with <see cref="Cells"/> is a lattice of mounting points, which is what a
/// building grid is. A mounted placement (<see cref="WorldPlacementMount"/>) names one socket of its parent's creation
/// and one of its own, and its pose is derived from the two (<see cref="WorldSocketMount"/>).</summary>
/// <remarks>Every default refuses nothing and accepts nothing: a socket with no <see cref="Accepts"/> is a plug that
/// nothing mounts on, one with no <see cref="Kind"/> mounts on nothing, one turn admits no rotation, and
/// <see cref="Clear"/> off asks the authority to judge nothing about the bodies and modules about it.</remarks>
/// <param name="Name">The socket's name, unique within its creation.</param>
/// <param name="Position">The socket's point in the creation's frame, in creation units.</param>
/// <param name="YawDegrees">The socket's heading about the creation's +Y, in degrees.</param>
/// <param name="Kind">What the socket plugs in as, an author's label matched against another socket's
/// <see cref="Accepts"/>; <see langword="null"/> for a socket that mounts on nothing.</param>
/// <param name="Accepts">The kinds of plug the socket takes; <see langword="null"/> or empty takes none.</param>
/// <param name="Turns">How many evenly spaced headings a module may take in the socket about +Y (4 is quarter turns);
/// <see langword="null"/> is one, no turning.</param>
/// <param name="Cells">The socket's lattice of mounting points, or <see langword="null"/> for the one point.</param>
/// <param name="Clear">Whether the authority refuses a module mounted here that would meet a body or another mounted
/// module other than its parent and its own children.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSocket(
    [property: DocumentText("a socket name")] string Name,
    Vector3 Position,
    float YawDegrees = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), DocumentText("a socket kind")] string? Kind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), DocumentText("a socket kind")] IReadOnlyList<string>? Accepts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Turns = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSocketCells? Cells = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Clear = false
) {
    /// <summary>The most turns a socket may declare.</summary>
    public const int MaxTurns = 360;

    /// <summary>Gets how many headings a module may take in the socket.</summary>
    [JsonIgnore]
    public int TurnCount => (Turns ?? 1);

    /// <summary>Returns whether the socket takes a plug: the plug has a kind and the socket accepts it.</summary>
    /// <param name="plug">The plug socket.</param>
    /// <returns><see langword="true"/> when the plug mounts here.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="plug"/> is <see langword="null"/>.</exception>
    public bool Takes(WorldSocket plug) {
        ArgumentNullException.ThrowIfNull(argument: plug);

        return ((plug.Kind is { } kind) && (Accepts?.Contains(value: kind, comparer: StringComparer.Ordinal) == true));
    }
    /// <summary>Returns whether <paramref name="cell"/> names one of the socket's mounting points: inside the lattice's
    /// counts, or the origin of a socket with no lattice.</summary>
    /// <param name="cell">The cell, three indices.</param>
    /// <returns><see langword="true"/> when the cell exists.</returns>
    public bool HasCell(WorldSocketCell cell) => ((Cells is { } cells)
        ? ((cell.X >= 0) && (cell.Y >= 0) && (cell.Z >= 0) && (cell.X < cells.Count[0]) && (cell.Y < cells.Count[1]) && (cell.Z < cells.Count[2]))
        : (cell == default));
}
/// <summary>A socket's lattice of mounting points (<see cref="WorldSocket.Cells"/>): <see cref="Count"/> points along the
/// socket's own X, Y and Z, <see cref="Step"/> apart, cell (0, 0, 0) at the socket's point.</summary>
/// <param name="Count">The points along each axis, three counts of at least one.</param>
/// <param name="Step">The distance between neighbouring points along each axis, in creation units.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSocketCells(IReadOnlyList<int> Count, Vector3 Step) {
    /// <summary>The most mounting points one lattice may hold.</summary>
    public const int MaxPoints = 65536;
}
/// <summary>One mounting point of a socket's lattice: three indices along the socket's own axes.</summary>
/// <param name="X">The index along the socket's X.</param>
/// <param name="Y">The index along the socket's Y.</param>
/// <param name="Z">The index along the socket's Z.</param>
public readonly record struct WorldSocketCell(int X, int Y, int Z) {
    /// <summary>Returns the cell an authored index list names: three indices, or the origin for none.</summary>
    /// <param name="indices">The authored indices, or <see langword="null"/>.</param>
    /// <param name="cell">The cell.</param>
    /// <returns><see langword="false"/> when the list does not hold exactly three indices.</returns>
    public static bool TryOf(IReadOnlyList<int>? indices, out WorldSocketCell cell) {
        cell = default;
        if (indices is null) { return true; }
        if (indices.Count != 3) { return false; }
        cell = new WorldSocketCell(X: indices[0], Y: indices[1], Z: indices[2]);
        return true;
    }
    /// <inheritdoc/>
    public override string ToString() => FormattableString.Invariant($"[{X}, {Y}, {Z}]");
}
/// <summary>A placement's mount facet: the row is a module attached to a socket of its parent's creation by a socket of
/// its own (its plug), at one of the parent socket's cells and one of its turns. The row's pose is the mount's, derived in
/// fixed point by <see cref="WorldSocketMount.TryDerive"/>: a submission names the attachment and never a pose, and the
/// validator refuses a mounted row whose stored pose is not its mount's.</summary>
/// <param name="Socket">The parent creation's socket the row mounts on.</param>
/// <param name="Plug">The row's own creation's socket that mates with it.</param>
/// <param name="Cell">The socket's mounting point, three indices; <see langword="null"/> for the origin.</param>
/// <param name="Turn">Which of the socket's evenly spaced headings the row takes, from zero.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldPlacementMount(
    [property: DocumentText("a socket name")] string Socket,
    [property: DocumentText("a socket name")] string Plug,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Cell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Turn = 0
);
/// <summary>Derives and judges mounted placements (<see cref="WorldPlacementMount"/>): the one function the authority's
/// compose, the validator and a seat's preview read, so a module lands where its preview stood.</summary>
/// <remarks>The pose: the parent socket's point at the cell, <c>a = s + R(σ)·(cell ⊙ step)</c>, and the heading the
/// module takes, <c>θ = σ + turn·360/turns − π</c>, where <c>σ</c> is the socket's heading and <c>π</c> the plug's; the
/// row stands at <c>a − R(θ)·p</c> in its parent's frame, so its plug point <c>p</c> lands on <c>a</c>. Positions are
/// fixed point throughout, through the rotation every placement frame composes with
/// (<see cref="CompiledPlacementFrame.FixedRotation"/>).</remarks>
public static class WorldSocketMount {
    // One socket cell of one parent, and the first two mounted rows that claim it: a second claim is the conflict the
    // validator names, from either row's side.
    private readonly record struct HeldCell(string? Parent, string Socket, WorldSocketCell Cell);
    private readonly record struct Holders(string First, string? Second);

    // A document's held cells, derived once per document instance: a placement edit is a new document.
    private static readonly WorldDocumentDerivedTable<Dictionary<HeldCell, Holders>> HeldCells = new();
    // How far one module may sink into another and still only touch it: 64 raws, 1/1024 m. Derived poses round each
    // rotation once, so faces that meet read a few raws apart either way.
    private static readonly FixedQ4816 TouchingSlack = FixedQ4816.FromRawBits(value: 64L);

    private static Dictionary<HeldCell, Holders> IndexHeldCells(IReadOnlyList<WorldPlacement> placements) {
        var held = new Dictionary<HeldCell, Holders>();

        foreach (var row in placements) {
            if ((row?.Mount is not { } mount) || !WorldSocketCell.TryOf(indices: mount.Cell, cell: out var cell)) { continue; }

            var key = new HeldCell(Cell: cell, Parent: row.Parent, Socket: mount.Socket);

            if (!held.TryGetValue(key: key, value: out var holders)) {
                held.Add(key: key, value: new Holders(First: row.Id, Second: null));
            } else if (holders.Second is null) {
                held[key] = (holders with { Second = row.Id });
            }
        }
        return held;
    }
    // A shape adds material when it joins the field before it (no blend, or a union of any profile); a cut, an
    // intersection or a seam takes material away or keeps it within what is already there.
    private static bool AddsMaterial(SdfBlendOp? blend) => ((blend is not { } op) || op.ToString().EndsWith(value: "Union", comparisonType: StringComparison.Ordinal));

    /// <summary>Returns a creation's socket by name.</summary>
    /// <param name="prototype">The creation row, or <see langword="null"/>.</param>
    /// <param name="name">The socket's name.</param>
    /// <returns>The socket, or <see langword="null"/> when the creation declares none by that name.</returns>
    public static WorldSocket? SocketOf(WorldPrototype? prototype, string? name) {
        if ((prototype?.Sockets is not { } sockets) || (name is null)) { return null; }
        foreach (var socket in sockets) {
            if (string.Equals(a: socket?.Name, b: name, comparisonType: StringComparison.Ordinal)) { return socket; }
        }
        return null;
    }
    /// <summary>Returns the pose a plug takes mounted on a socket at a cell and a turn, in the socket owner's frame.</summary>
    /// <param name="socket">The socket mounted on.</param>
    /// <param name="cell">The socket's mounting point.</param>
    /// <param name="turn">The heading index, from zero.</param>
    /// <param name="plug">The mounted creation's socket that mates with it.</param>
    /// <returns>The mounted row's position and heading in its parent's frame.</returns>
    /// <exception cref="OverflowException">The pose exceeds the fixed-point range.</exception>
    public static (FixedVector3 Position, float YawDegrees) Pose(WorldSocket socket, WorldSocketCell cell, int turn, WorldSocket plug) {
        ArgumentNullException.ThrowIfNull(argument: socket);
        ArgumentNullException.ThrowIfNull(argument: plug);

        var heading = (((socket.YawDegrees + (turn * (360f / socket.TurnCount))) - plug.YawDegrees) % 360f);

        if (heading < 0f) { heading += 360f; }

        var offset = FixedVector3.Zero;

        if (socket.Cells is { } cells) {
            var step = FixedVector3.FromVector3(value: cells.Step);

            offset = new FixedVector3(
                X: checked((FixedQ4816.FromInteger(value: cell.X) * step.X)),
                Y: checked((FixedQ4816.FromInteger(value: cell.Y) * step.Y)),
                Z: checked((FixedQ4816.FromInteger(value: cell.Z) * step.Z))
            );
        }

        var at = checked((FixedVector3.FromVector3(value: socket.Position) + new CompiledPlacementFrame(Position: Vector3.Zero, YawDegrees: socket.YawDegrees).FixedRotation.Rotate(vector: offset)));
        var turned = new CompiledPlacementFrame(Position: Vector3.Zero, YawDegrees: heading).FixedRotation;

        return (checked((at - turned.Rotate(vector: FixedVector3.FromVector3(value: plug.Position)))), heading);
    }
    /// <summary>Derives a mounted row's pose from its mount, its parent row and the two creations, refusing by name a
    /// mount the document cannot stand behind.</summary>
    /// <param name="row">The mounted row.</param>
    /// <param name="parent">The row's parent, or <see langword="null"/> when it names none the document holds.</param>
    /// <param name="creations">Finds a creation row by id.</param>
    /// <param name="position">The derived position in the parent's frame.</param>
    /// <param name="yawDegrees">The derived heading.</param>
    /// <param name="reason">Why the mount was refused; empty on success.</param>
    /// <returns><see langword="true"/> when the mount derives a pose.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> or <paramref name="creations"/> is <see langword="null"/>.</exception>
    public static bool TryDerive(WorldPlacement row, WorldPlacement? parent, Func<string, WorldPrototype?> creations, out FixedVector3 position, out float yawDegrees, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: creations);

        position = FixedVector3.Zero;
        yawDegrees = 0f;

        if (row.Mount is not { } mount) {
            reason = "names no mount";
            return false;
        }
        if (parent is null) {
            reason = ((row.Parent is { Length: > 0 } named) ? $"names parent '{named}', which is not a declared placement" : "needs the parent whose socket it mounts on");
            return false;
        }
        if (SocketOf(name: mount.Socket, prototype: creations(arg: parent.PrototypeId)) is not { } socket) {
            reason = $"socket '{mount.Socket}' is not a socket of '{parent.PrototypeId}', the creation of parent '{parent.Id}'";
            return false;
        }
        if (SocketOf(name: mount.Plug, prototype: creations(arg: row.PrototypeId)) is not { } plug) {
            reason = $"plug '{mount.Plug}' is not a socket of '{row.PrototypeId}'";
            return false;
        }
        if (!socket.Takes(plug: plug)) {
            reason = ((plug.Kind is { } kind)
                ? $"socket '{socket.Name}' does not accept plug kind '{kind}'"
                : $"plug '{plug.Name}' has no kind, so it mounts on nothing");
            return false;
        }
        if (!WorldSocketCell.TryOf(indices: mount.Cell, cell: out var cell)) {
            reason = "cell names three indices";
            return false;
        }
        if (!socket.HasCell(cell: cell)) {
            reason = $"cell {cell} is not a mounting point of socket '{socket.Name}'";
            return false;
        }
        if ((mount.Turn < 0) || (mount.Turn >= socket.TurnCount)) {
            reason = $"turn {mount.Turn} is outside socket '{socket.Name}''s turns 0..{(socket.TurnCount - 1)}";
            return false;
        }

        try {
            (position, yawDegrees) = Pose(cell: cell, plug: plug, socket: socket, turn: mount.Turn);
        } catch (OverflowException) {
            reason = "derives a pose past the fixed-point range";
            return false;
        }

        reason = string.Empty;
        return true;
    }
    /// <summary>Returns the row with the pose its mount derives written into it: the authority's compose of every
    /// mounted row, so whatever pose a submission carried is replaced by the mount's.</summary>
    /// <param name="definition">The document the row is composed into.</param>
    /// <param name="row">The mounted row.</param>
    /// <param name="mounted">The row with its derived pose.</param>
    /// <param name="reason">Why the mount was refused; empty on success.</param>
    /// <returns><see langword="true"/> when the mount derives a pose.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="row"/> is <see langword="null"/>.</exception>
    public static bool TryMount(WorldDefinition definition, WorldPlacement row, out WorldPlacement mounted, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: row);

        mounted = row;

        var parent = ((row.Parent is { } parentId) ? WorldDefinitionRows.FindPlacement(id: parentId, placements: definition.Placements) : null);

        if (!TryDerive(creations: id => WorldDefinitionRows.FindCreation(creations: definition.Creations, id: id), parent: parent, position: out var position, reason: out reason, row: row, yawDegrees: out var yaw)) {
            return false;
        }
        mounted = (row with { Position = position, YawDegrees = yaw });
        return true;
    }
    /// <summary>Returns the document with every mounted row the mount can pose carrying the pose its mount derives, so an
    /// author writes a module's attachment and never its pose; a row the mount refuses is left for validation to refuse
    /// by name. A mounted row's pose is relative to its parent, so no row's derivation reads another's.</summary>
    /// <param name="definition">The document about to be admitted.</param>
    /// <returns>The posed document, or <paramref name="definition"/> itself when no row's pose changes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldDefinition PoseMounted(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var placements = definition.Placements;
        List<WorldPlacement>? posed = null;

        for (var index = 0; (index < placements.Count); index++) {
            if (
                (placements[index] is { Mount: not null } row) &&
                TryMount(definition: definition, mounted: out var mounted, reason: out _, row: row) &&
                ((mounted.Position != row.Position) || (mounted.YawDegrees != row.YawDegrees))
            ) {
                posed ??= [.. placements];
                posed[index] = mounted;
            }
        }
        return ((posed is null)
            ? definition
            : (definition with { PlacementRowsRaw = posed }));
    }
    /// <summary>Returns the id of another mounted row holding the same socket cell of the same parent, or
    /// <see langword="null"/> when the cell is free: a socket cell holds one module.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="row">The mounted row asking.</param>
    /// <returns>The holder's id, or <see langword="null"/>.</returns>
    public static string? HolderOf(WorldDefinition definition, WorldPlacement row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        return (((row.Mount is { } mount) && WorldSocketCell.TryOf(indices: mount.Cell, cell: out var cell))
            ? HolderOf(cell: cell, definition: definition, excluding: row.Id, parent: row.Parent, socket: mount.Socket)
            : null);
    }
    /// <summary>Returns the id of the mounted row holding a socket cell of a parent, or <see langword="null"/> when the
    /// cell is free. Reads one index of the document's held cells, built once per document instance, so a seat's
    /// targeting may ask every frame.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="parent">The parent placement's id.</param>
    /// <param name="socket">The parent creation's socket.</param>
    /// <param name="cell">The cell.</param>
    /// <param name="excluding">A row that does not count as holding it (the row asking), or <see langword="null"/>.</param>
    /// <returns>The holder's id, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static string? HolderOf(WorldDefinition definition, string? parent, string socket, WorldSocketCell cell, string? excluding = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (!HeldCells.GetValue(definition: definition, derive: static definition => IndexHeldCells(placements: definition.Placements)).TryGetValue(key: new HeldCell(Cell: cell, Parent: parent, Socket: socket), value: out var holders)) {
            return null;
        }
        return (string.Equals(a: holders.First, b: excluding, comparisonType: StringComparison.Ordinal) ? holders.Second : holders.First);
    }
    /// <summary>Adds the boxes a mounted module's material fills, in world space: each shape that adds to its field (a
    /// box exactly; a sphere or an ellipsoid its scale's box; any other primitive a cube twice its largest scale about
    /// its centre, which holds every primitive the creation vocabulary draws), placed by the row's resolved frame.</summary>
    /// <param name="definition">The document the row stands in.</param>
    /// <param name="row">The module's row.</param>
    /// <param name="boxes">Receives the boxes.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static void AddMaterial(WorldDefinition definition, WorldPlacement row, List<FixedOrientedBox> boxes) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: boxes);

        if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: row.PrototypeId)?.Document.Shapes is not { } shapes) { return; }

        var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: row);

        foreach (var shape in shapes) {
            if ((shape.Detail == true) || !AddsMaterial(blend: shape.Blend)) { continue; }

            var extent = FixedVector3.Abs(value: FixedVector3.FromVector3(value: shape.Scale.Value));
            var reach = (FixedVector3.MaxComponent(value: extent) * FixedQ4816.FromInteger(value: 2));
            var half = ((shape.Type is SdfSolidPrimitive.Box or SdfSolidPrimitive.Sphere or SdfSolidPrimitive.Ellipsoid)
                ? extent
                : new FixedVector3(X: reach, Y: reach, Z: reach));

            boxes.Add(item: frame.ToWorldBox(center: FixedVector3.FromVector3(value: shape.Position.Value), halfExtents: half, rotation: FixedQuaternion.FromQuaternion(value: shape.Rotation.Value)));
        }
    }
    /// <summary>Names every module mounted on a clear socket (<see cref="WorldSocket.Clear"/>) whose material meets
    /// another mounted module's, its parent and its own children apart: what a socket's mating puts together is the
    /// author's, and a clear socket keeps the rest of its module's space clear.</summary>
    /// <remarks>Material is <see cref="AddMaterial"/>'s boxes, so a rounded module is judged by its box. Two boxes meet
    /// when they interpenetrate by more than a millimetre on every axis: a mounted pose is derived through rounded
    /// rotations, so faces that meet read a few raws apart either way, and touching modules (a tile beside a tile, a
    /// post on a tile) stand. The pairs are found through one spatial index of the document's modules.</remarks>
    /// <param name="definition">The document.</param>
    /// <returns>One reason per pair that meets; empty when none does.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<string> Overlaps(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var modules = new Dictionary<string, (string? Parent, bool Clear)>(comparer: StringComparer.Ordinal);
        var volumes = new List<CompiledSpatialVolume>();
        var boxes = new List<FixedOrientedBox>();
        var anyClear = false;

        foreach (var row in definition.Placements) {
            if ((row?.Mount is not { } mount) || (row.Parent is not { } parentId) || modules.ContainsKey(key: row.Id)) { continue; }

            var parent = WorldDefinitionRows.FindPlacement(id: parentId, placements: definition.Placements);
            var clear = (SocketOf(name: mount.Socket, prototype: ((parent is null) ? null : WorldDefinitionRows.FindCreation(creations: definition.Creations, id: parent.PrototypeId))) is { Clear: true });

            boxes.Clear();
            AddMaterial(boxes: boxes, definition: definition, row: row);
            modules.Add(key: row.Id, value: (parentId, clear));
            anyClear |= (clear && (boxes.Count > 0));
            foreach (var box in boxes) {
                var shape = new FixedSpatialShape(Box: box, Kind: FixedSpatialShapeKind.Box, Radius: FixedQ4816.Zero);

                volumes.Add(item: new CompiledSpatialVolume(Bounds: shape.Bounds, Channel: null, Name: row.Id, Pinned: false, PlacementId: row.Id, Role: WorldPlacementSpatialRole.Occupation, Shape: shape));
            }
        }
        if (!anyClear) { return []; }

        var index = new WorldSpatialQueryIndex(volumes: volumes);
        var reported = new HashSet<(string, string)>();
        var reasons = new List<string>();

        foreach (var volume in volumes) {
            var (parent, clear) = modules[volume.PlacementId];

            if (!clear) { continue; }
            foreach (var other in index.Query(bounds: volume.Bounds, mask: WorldSpatialQueryMask.Occupation).Volumes) {
                if (
                    string.Equals(a: other.PlacementId, b: volume.PlacementId, comparisonType: StringComparison.Ordinal) ||
                    string.Equals(a: other.PlacementId, b: parent, comparisonType: StringComparison.Ordinal) ||
                    string.Equals(a: modules[other.PlacementId].Parent, b: volume.PlacementId, comparisonType: StringComparison.Ordinal) ||
                    !FixedOrientedBox.TrySeparation(correction: out _, left: volume.Shape.Box, padding: -TouchingSlack, right: other.Shape.Box, tieBreaker: 0)
                ) {
                    continue;
                }

                var pair = ((string.CompareOrdinal(strA: volume.PlacementId, strB: other.PlacementId) < 0) ? (volume.PlacementId, other.PlacementId) : (other.PlacementId, volume.PlacementId));

                if (reported.Add(item: pair)) {
                    reasons.Add(item: $"module '{volume.PlacementId}', mounted on a clear socket of '{parent}', meets module '{other.PlacementId}'");
                }
            }
        }
        return reasons;
    }
    // One mounted module of a document: whether its socket is clear, and the boxes its material fills.
    private sealed record MountedMaterial(string Id, string? Parent, bool Clear, FixedOrientedBox[] Boxes);

    // A document's mounted modules' material, derived once per document instance, so a seat's preview may ask every
    // time its target moves.
    private static readonly WorldDocumentDerivedTable<MountedMaterial[]> MountedMaterials = new();

    private static MountedMaterial[] IndexMaterial(WorldDefinition definition) {
        var modules = new List<MountedMaterial>();
        var boxes = new List<FixedOrientedBox>();

        foreach (var row in definition.Placements) {
            if ((row?.Mount is not { } mount) || (row.Parent is not { } parentId)) { continue; }

            var parent = WorldDefinitionRows.FindPlacement(id: parentId, placements: definition.Placements);

            boxes.Clear();
            AddMaterial(boxes: boxes, definition: definition, row: row);
            modules.Add(item: new MountedMaterial(
                Boxes: [.. boxes],
                Clear: (SocketOf(name: mount.Socket, prototype: ((parent is null) ? null : WorldDefinitionRows.FindCreation(creations: definition.Creations, id: parent.PrototypeId))) is { Clear: true }),
                Id: row.Id,
                Parent: parentId
            ));
        }
        return [.. modules];
    }
    /// <summary>Returns the id of a mounted module that a row not yet attached would meet were it attached, by the rule
    /// <see cref="Overlaps"/> judges the whole document with, or <see langword="null"/> when it would meet none or its
    /// mount derives no pose: what a seat's preview asks before the authority is.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="row">The candidate mounted row, naming its parent and mount.</param>
    /// <returns>The module's id, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="row"/> is <see langword="null"/>.</exception>
    public static string? Meets(WorldDefinition definition, WorldPlacement row) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: row);

        if ((row.Mount is not { } mount) || (row.Parent is not { } parentId) || !TryMount(definition: definition, mounted: out var mounted, reason: out _, row: row)) { return null; }

        var parent = WorldDefinitionRows.FindPlacement(id: parentId, placements: definition.Placements);
        var clear = (SocketOf(name: mount.Socket, prototype: ((parent is null) ? null : WorldDefinitionRows.FindCreation(creations: definition.Creations, id: parent.PrototypeId))) is { Clear: true });
        var boxes = new List<FixedOrientedBox>();

        AddMaterial(boxes: boxes, definition: definition, row: mounted);
        foreach (var other in MountedMaterials.GetValue(definition: definition, derive: static definition => IndexMaterial(definition: definition))) {
            if (
                !(clear || other.Clear) ||
                string.Equals(a: other.Id, b: row.Id, comparisonType: StringComparison.Ordinal) ||
                string.Equals(a: other.Id, b: parentId, comparisonType: StringComparison.Ordinal) ||
                string.Equals(a: other.Parent, b: row.Id, comparisonType: StringComparison.Ordinal)
            ) {
                continue;
            }
            foreach (var box in boxes) {
                foreach (var held in other.Boxes) {
                    if (FixedOrientedBox.TrySeparation(correction: out _, left: box, padding: -TouchingSlack, right: held, tieBreaker: 0)) { return other.Id; }
                }
            }
        }
        return null;
    }
    /// <summary>Validates a creation's sockets, naming each fault.</summary>
    /// <param name="sockets">The sockets, or <see langword="null"/>.</param>
    /// <param name="path">The creation row's path.</param>
    /// <param name="errors">Receives the faults.</param>
    public static void Validate(IReadOnlyList<WorldSocket>? sockets, string path, List<string> errors) {
        ArgumentNullException.ThrowIfNull(argument: errors);

        if (sockets is null) { return; }

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < sockets.Count); index++) {
            var socket = sockets[index];
            var at = $"{path}.sockets[{index}]";

            if (socket is null) {
                errors.Add(item: $"{at} is required.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(value: socket.Name)) {
                errors.Add(item: $"{at}.name is required.");
            } else if (!names.Add(item: socket.Name)) {
                errors.Add(item: $"{at}.name '{socket.Name}' is declared twice.");
            }
            if (!VectorFunctions.IsFinite(vector: socket.Position) || !float.IsFinite(f: socket.YawDegrees)) {
                errors.Add(item: $"{at} position and yawDegrees are finite.");
            }
            if ((socket.Kind is { } kind) && string.IsNullOrWhiteSpace(value: kind)) {
                errors.Add(item: $"{at}.kind is a non-empty label.");
            }
            if ((socket.Accepts ?? []).Any(predicate: string.IsNullOrWhiteSpace)) {
                errors.Add(item: $"{at}.accepts holds non-empty labels.");
            }
            if (socket.Turns is { } turns && ((turns < 1) || (turns > WorldSocket.MaxTurns))) {
                errors.Add(item: $"{at}.turns is within 1..{WorldSocket.MaxTurns}.");
            }
            if (socket.Cells is not { } cells) {
                continue;
            }
            if ((cells.Count is not { Count: 3 } count) || count.Any(predicate: static axis => (axis < 1))) {
                errors.Add(item: $"{at}.cells.count names three counts of at least one.");
                continue;
            }
            if ((((long)count[0]) * count[1] * count[2]) > WorldSocketCells.MaxPoints) {
                errors.Add(item: $"{at}.cells holds {(((long)count[0]) * count[1] * count[2])} points; a lattice holds at most {WorldSocketCells.MaxPoints}.");
            }
            for (var axis = 0; (axis < 3); axis++) {
                var step = cells.Step[axis];

                if (!float.IsFinite(f: step) || ((count[axis] > 1) && (step <= 0f))) {
                    errors.Add(item: $"{at}.cells.step is finite, and positive along every axis with more than one point.");
                    break;
                }
            }
        }
    }
    /// <summary>Validates one mounted row against its document: its mount derives a pose and the row stands at it, its
    /// socket cell is its own, it takes its parent's scale, and it carries no facet that would move it off its mount.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="row">The mounted row.</param>
    /// <param name="parent">The row's parent, or <see langword="null"/> when the document holds none by its name.</param>
    /// <param name="creations">Finds a creation row by id.</param>
    /// <param name="reason">Why the row was refused; empty when it stands.</param>
    /// <returns><see langword="true"/> when the row stands on its mount.</returns>
    public static bool TryValidate(WorldDefinition definition, WorldPlacement row, WorldPlacement? parent, Func<string, WorldPrototype?> creations, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: row);

        if (
            (row.Distribution is not null) || (row.Mirror is not null) || (row.Attach is not null) || (row.Inhabit is not null) ||
            (row.Deal is not null) || (row.Turn is not null) || (row.Shift is not null) || (row.Scatter is not null) || (row.Surface is not null)
        ) {
            reason = "is the whole of the row's pose, so it carries no distribution, mirror, attach, inhabit, deal, turn, shift, scatter or surface facet";
            return false;
        }
        if ((row.Scale.Reference is not null) || (row.Scale.Value != 1f)) {
            reason = "takes its parent's scale, so the row's own scale is 1";
            return false;
        }
        if (!TryDerive(creations: creations, parent: parent, position: out var position, reason: out reason, row: row, yawDegrees: out var yaw)) {
            return false;
        }
        if ((row.Position.Reference is not null) || !row.Position.Equals(other: position) || (row.YawDegrees != yaw)) {
            reason = $"derives yawDegrees {yaw.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)} and a position the row does not hold; a mounted row's pose is its mount's (the authority writes it when the row is attached)";
            return false;
        }
        if (HolderOf(definition: definition, row: row) is { } holder) {
            reason = $"cell {(WorldSocketCell.TryOf(indices: row.Mount!.Cell, cell: out var cell) ? cell : default)} of socket '{row.Mount!.Socket}' on '{row.Parent}' already holds '{holder}'";
            return false;
        }
        reason = string.Empty;
        return true;
    }
}
