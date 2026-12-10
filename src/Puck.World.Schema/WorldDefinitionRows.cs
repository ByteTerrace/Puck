using Puck.Physics.Motion;
using static Puck.Abstractions.NamedRows;

namespace Puck.World;

/// <summary>Resolves stable row names in world-definition collections.</summary>
public static class WorldDefinitionRows {
    /// <summary>Resolves one mounted addon declaration by its stable name without a per-read closure.</summary>
    public static WorldAddonRow? FindAddon(IReadOnlyList<WorldAddonRow>? rows, string name) => WorldRowKeys.Addons.Find(key: name, rows: rows);
    /// <summary>Enumerates every declared reference to a <c>curves</c> row across the document: a camera's own rig and
    /// the world's <c>views.seatRig</c> <c>path</c> op (<c>Section</c> <c>"cameras"</c>), plus
    /// whatever a body-motion program's <c>curve</c> target source contributes (<c>"follows"</c>) — the one walk both
    /// a <c>world.curves</c> census and a dangling-reference check can share. Yields nothing for a reference that is
    /// absent; never yields a section/row pairing that names no curves row.</summary>
    /// <param name="definition">The document to walk.</param>
    /// <returns>One entry per declared reference, in authored order: <c>Section</c> is the referencing area,
    /// <c>Path</c> locates the specific reference within it, and <c>RowName</c> is the <c>curves</c> row name it
    /// names.</returns>
    public static IEnumerable<(string Section, string Path, string RowName)> EnumerateCurveReferences(WorldDefinition definition) {
        foreach (var (path, program) in WorldCameraPrograms.Declared(definition: definition)) {
            if (program.PathOp is { } pathOp) {
                yield return ("cameras", path, pathOp.Curve);
            }
        }

        foreach (var program in definition.BodyMotionPrograms) {
            if (
                (program is not null) &&
                (program.Target is BodyTargetSource.CurveFollow curve)
            ) {
                yield return ("follows", $"bodyMotionPrograms.{program.Name}", curve.Curve);
            }
        }
    }
    /// <summary>Enumerates every declared reference to a <c>prototypes</c> (creation) row across the document: a
    /// placement's authored <c>prototypeId</c>, each of its <c>respond</c> entries, its contribution slot's
    /// <c>slotCreationId</c>, and each creation its deal's variant map deals (<c>Section</c> <c>"placements"</c>), a
    /// look's creation source and each case of its attachment choices (<c>"looks"</c>), a kit's <c>fromCreation</c>
    /// collider (<c>"kits"</c>), and the base each attachment row attaches to (<c>"prototypes"</c>) — the one walk
    /// every "is this creation still named" question shares: a creation removal's refusal, a retraction deciding
    /// whether a contributed creation may go, and the decompiler deciding whether a door's copied prototype is the
    /// door's alone.</summary>
    /// <param name="definition">The document to walk.</param>
    /// <returns>One entry per declared reference, in authored order: <c>Section</c> is the referencing area,
    /// <c>Path</c> locates the specific reference within it, and <c>RowName</c> is the creation id it names.</returns>
    public static IEnumerable<(string Section, string Path, string RowName)> EnumerateCreationReferences(WorldDefinition definition) {
        foreach (var placement in definition.Placements) {
            if (placement is null) {
                continue;
            }

            yield return ("placements", $"placements.{placement.Id}.prototypeId", placement.PrototypeId);

            var responses = (placement.Respond ?? []);

            for (var index = 0; (index < responses.Count); index++) {
                if (responses[index] is { } response) {
                    yield return ("placements", $"placements.{placement.Id}.respond[{index}].prototypeId", response.PrototypeId);
                }
            }

            if (placement.Contribution is { } contribution) {
                yield return ("placements", $"placements.{placement.Id}.contribution.slotCreationId", contribution.SlotCreationId);
            }

            if (placement.Deal?.Variants?.Map is { } variants) {
                foreach (var (cell, prototype) in variants) {
                    yield return ("placements", $"placements.{placement.Id}.deal.variants.map['{cell}']", prototype);
                }
            }

            if (placement.Scatter?.Variants is { } scatterVariants) {
                for (var index = 0; (index < scatterVariants.Count); index++) {
                    if (scatterVariants[index] is { } variant) {
                        yield return ("placements", $"placements.{placement.Id}.scatter.variants[{index}].prototypeId", variant.PrototypeId);
                    }
                }
            }
        }

        foreach (var look in definition.Looks) {
            if (look?.Source is WorldLookSource.Creation creation) {
                yield return ("looks", $"looks.{look.Name}.source.prototypeId", creation.PrototypeId.Value);
            }

            var choices = (look?.Attachments ?? []);

            for (var choice = 0; (choice < choices.Count); choice++) {
                var cases = (choices[choice]?.Cases ?? []);

                for (var index = 0; (index < cases.Count); index++) {
                    if (cases[index] is { } attachment) {
                        yield return ("looks", $"looks.{look!.Name}.attachments[{choice}].cases[{index}].prototypeId", attachment.PrototypeId);
                    }
                }
            }
        }

        foreach (var prototype in definition.Creations) {
            if (prototype?.AttachesTo is { } basis) {
                yield return ("prototypes", $"prototypes.{prototype.Id}.attachesTo", basis);
            }
        }

        foreach (var kit in definition.Kits) {
            if (kit?.Collider is WorldCollider.FromCreation collider) {
                yield return ("kits", $"kits.{kit.Name}.collider.prototypeId", collider.PrototypeId);
            }
        }
    }
    /// <summary>Returns where a document still names one creation — the first entry
    /// <see cref="EnumerateCreationReferences"/> yields for it.</summary>
    /// <param name="definition">The document to walk.</param>
    /// <param name="creationId">The creation id.</param>
    /// <returns>The referencing path, or <see langword="null"/> when nothing in the document names the creation.</returns>
    public static string? FindCreationReference(WorldDefinition definition, string creationId) {
        foreach (var (_, path, name) in EnumerateCreationReferences(definition: definition)) {
            if (string.Equals(
                a: name,
                b: creationId,
                comparisonType: StringComparison.Ordinal
            )) {
                return path;
            }
        }

        return null;
    }
    /// <summary>Enumerates every declared reference to a <c>dynamics</c> row across the document: a camera's own rig
    /// and the world's <c>views.seatRig</c> (<c>Section</c> <c>"cameras"</c>), a look's root
    /// follower (<c>"looks"</c>) and per-part followers (<c>"parts"</c>), a kit's planar shaping (<c>"kits"</c>), and
    /// a state row's or cell's own eased trait (<c>"state"</c>) — the one walk both the <c>world.dynamics</c> census
    /// and a dangling-reference check can share. Yields nothing for a reference that is absent; never yields a
    /// section/row pairing that names no dynamics row.</summary>
    /// <param name="definition">The document to walk.</param>
    /// <returns>One entry per declared reference, in authored order: <c>Section</c> is the referencing area,
    /// <c>Path</c> locates the specific reference within it, and <c>RowName</c> is the <c>dynamics</c> row name it
    /// names.</returns>
    public static IEnumerable<(string Section, string Path, string RowName)> EnumerateDynamicsReferences(WorldDefinition definition) {
        foreach (var (path, program) in WorldCameraPrograms.Declared(definition: definition)) {
            if (program.DynamicsOp is { } dynamicsOp) {
                yield return ("cameras", path, dynamicsOp.Row);
            }
        }

        foreach (var look in definition.Looks) {
            if (look is null) {
                continue;
            }

            if (look.Motion.Dynamics is { } lookDynamics) {
                yield return ("looks", $"looks.{look.Name}", lookDynamics);
            }

            if (look.Motion.PartDynamics is { } partDynamics) {
                foreach (var (part, partRow) in partDynamics) {
                    yield return ("parts", $"looks.{look.Name}.parts.{part}", partRow);
                }
            }
        }

        foreach (var kit in definition.Kits) {
            if (kit is null) {
                continue;
            }

            var shapingRows = (kit.Motion.Shaping ?? []);

            for (var index = 0; (index < shapingRows.Count); index++) {
                if (shapingRows[index]?.Dynamics is { } shapingDynamics) {
                    yield return ("kits", $"kits.{kit.Name}.shaping[{index}]", shapingDynamics);
                }
            }
        }

        foreach (var row in definition.State) {
            if (row is null) {
                continue;
            }

            if (row.Dynamics?.Row is { } rowDynamics) {
                yield return ("state", $"state.{row.Name}", rowDynamics);
            }

            foreach (var cell in (row.Cells ?? [])) {
                if (cell is null) {
                    continue;
                }

                if (cell.Dynamics?.Row is { } cellDynamics) {
                    yield return ("state", $"state.{row.Name}.{cell.Key}", cellDynamics);
                }
            }
        }
    }
    /// <summary>Finds an adjacency row by stable name.</summary>
    public static WorldAdjacency? FindAdjacency(IReadOnlyList<WorldAdjacency>? adjacencies, string name) => Find(
        rows: adjacencies,
        name: name,
        selector: static adjacency => adjacency.Name.Value
    );
    /// <summary>Finds a creation by stable id.</summary>
    /// <param name="creations">The section's creations.</param>
    /// <param name="id">The creation id to find.</param>
    /// <returns>The creation, or <see langword="null"/> when the section declares none by that id.</returns>
    public static WorldPrototype? FindCreation(IReadOnlyList<WorldPrototype>? creations, string id) => WorldRowKeys.Creations.Find(key: id, rows: creations);
    /// <summary>Finds a curves row by stable name.</summary>
    /// <param name="curves">The section's curve rows.</param>
    /// <param name="name">The curve row name to find.</param>
    /// <returns>The row, or <see langword="null"/> when the section declares none by that name.</returns>
    public static WorldCurveRow? FindCurve(IReadOnlyList<WorldCurveRow>? curves, string name) => WorldRowKeys.Curves.Find(key: name, rows: curves);
    /// <summary>Finds a destinations row by stable name — the primitive a portal facet's <c>destination</c> resolves
    /// against (see <see cref="WorldPlacementPortal.Destination"/>).</summary>
    /// <param name="destinations">The section's destinations, or <see langword="null"/> for a document declaring none.</param>
    /// <param name="name">The destination name to find.</param>
    /// <returns>The destination, or <see langword="null"/> when the section declares none by that name.</returns>
    public static WorldDestination? FindDestination(IReadOnlyList<WorldDestination>? destinations, string name) => Find(
        rows: destinations,
        name: name,
        selector: static destination => destination.Name.Value
    );
    /// <summary>Finds a kit by stable name.</summary>
    /// <param name="kits">The section's kits.</param>
    /// <param name="name">The kit name to find.</param>
    /// <returns>The kit, or <see langword="null"/> when the section declares none by that name.</returns>
    public static WorldKit? FindKit(IReadOnlyList<WorldKit>? kits, string name) => WorldRowKeys.Kits.Find(key: name, rows: kits);
    /// <summary>Finds a <c>machines</c> row by stable name.</summary>
    /// <param name="machines">The section's machines.</param>
    /// <param name="name">The machine name to find.</param>
    /// <returns>The machine, or <see langword="null"/> when the section declares none by that name.</returns>
    public static WorldMachine? FindMachine(IReadOnlyList<WorldMachine>? machines, string name) => WorldRowKeys.Machines.Find(key: name, rows: machines);
    /// <summary>Finds a <c>views.graphs</c> row by stable name.</summary>
    /// <param name="graphs">The section's graph rows.</param>
    /// <param name="name">The graph row name to find.</param>
    /// <returns>The row, or <see langword="null"/> when the section declares none by that name.</returns>
    public static WorldViewGraph? FindGraph(IReadOnlyList<WorldViewGraph>? graphs, string name) => WorldRowKeys.ViewGraphs.Find(key: name, rows: graphs);
    /// <summary>Finds a placement by stable id.</summary>
    /// <param name="placements">The section's placements.</param>
    /// <param name="id">The placement id to find.</param>
    /// <returns>The placement, or <see langword="null"/> when the section declares none by that id.</returns>
    public static WorldPlacement? FindPlacement(IReadOnlyList<WorldPlacement>? placements, string id) => WorldRowKeys.Placements.Find(key: id, rows: placements);
    /// <summary>Returns the first id spelled as a prefix and a number from 1 that is not taken: the one spelling every
    /// verb that mints a new row's id (a placed creation, an attached module) uses.</summary>
    /// <param name="prefix">The id's head, such as a creation's id.</param>
    /// <param name="taken">Whether an id is already held (by the document, or by an edit in flight).</param>
    /// <returns>The id.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="taken"/> is <see langword="null"/>.</exception>
    public static string FirstFreeId(string prefix, Func<string, bool> taken) {
        ArgumentNullException.ThrowIfNull(argument: taken);

        for (var number = 1L; ; number++) {
            var id = string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{prefix}{number}");

            if (!taken(arg: id)) { return id; }
        }
    }
    /// <summary>Finds a placement's declared face by name — the primitive a
    /// <see cref="WorldPlacementPortal.Counterpart"/> resolves its face half against (see
    /// <see cref="WorldPortalCounterpart"/>), and every other placement/face reader (<c>world.portals</c>,
    /// <c>world.faces</c>) already walks by hand.</summary>
    /// <param name="placement">The placement to search.</param>
    /// <param name="face">The face name to find.</param>
    /// <returns>The face row, or <see langword="null"/> when the placement declares no <c>faceSources</c> row by
    /// that name.</returns>
    public static WorldPlacementFace? FindPlacementFace(WorldPlacement placement, string face) => Find(
        rows: placement.FaceSources,
        name: face,
        selector: static row => row.Face
    );
    /// <summary>Finds a references row by stable name — the primitive a <see cref="WorldDestination.Reference"/>
    /// resolves against.</summary>
    /// <param name="references">The section's references, or <see langword="null"/> for a document declaring none.</param>
    /// <param name="name">The reference name to find.</param>
    /// <returns>The reference, or <see langword="null"/> when the section declares none by that name.</returns>
    public static WorldReference? FindReference(IReadOnlyList<WorldReference>? references, string name) => Find(
        rows: references,
        name: name,
        selector: static reference => reference.Name.Value
    );
    /// <summary>Finds a spawn point by stable id.</summary>
    /// <param name="spawnPoints">The section's spawn points.</param>
    /// <param name="id">The spawn point id to find.</param>
    /// <returns>The spawn point, or <see langword="null"/> when the section declares none by that id.</returns>
    public static WorldSpawnPoint? FindSpawnPoint(IReadOnlyList<WorldSpawnPoint>? spawnPoints, string id) {
        if (spawnPoints is null) {
            return null;
        }

        for (var index = 0; (index < spawnPoints.Count); index++) {
            if (string.Equals(
                a: spawnPoints[index].Id,
                b: id,
                comparisonType: StringComparison.Ordinal
            )) {
                return spawnPoints[index];
            }
        }

        return null;
    }
    /// <summary>Finds a state row by stable name — the ONE row-find every reader of the <c>state</c> section shares
    /// (the rule compiler's operand walk, the mutation compose arms, the console read-backs, the HUD binding
    /// resolver, and an owned identity document's own durable slots).</summary>
    /// <param name="rows">The section's rows.</param>
    /// <param name="name">The row name to find.</param>
    /// <returns>The row, or <see langword="null"/> when the section declares none by that name.</returns>
    /// <remarks>Allocation-free and ordinal, like its siblings: the HUD path runs this per frame. The whole-document
    /// validator deliberately does NOT route here — it builds a name-keyed map once per walk and asks it O(1), which
    /// a linear scan per lookup would turn quadratic.</remarks>
    public static WorldStateRow? FindStateRow(IReadOnlyList<WorldStateRow>? rows, string name) => StateRows.FindStateRow(
        name: name,
        rows: rows
    );

    /// <summary>The most kit rows a world declares: a body carries its kit row's index in one byte, on the snapshot and
    /// in the population.</summary>
    public const int MaxKitRows = (byte.MaxValue + 1);
    /// <summary>The most look rows a world declares: a body carries its look row's index in sixteen bits, on the
    /// snapshot and in the population.</summary>
    public const int MaxLookRows = (ushort.MaxValue + 1);

    /// <summary>Resolves an entity's look row: <paramref name="rows"/> indexed at <paramref name="index"/>, or the
    /// implicit single catalog look (<see cref="WorldLook.Implicit"/>) when the world authors no <c>looks</c>
    /// section, or for an index no declared row covers.</summary>
    /// <param name="rows">The world's declared look rows (see <see cref="WorldDefinition.Looks"/>).</param>
    /// <param name="index">The entity's resolved look-row index.</param>
    public static WorldLook ResolveLook(IReadOnlyList<WorldLook> rows, int index) => (((index >= 0) && (index < rows.Count))
        ? rows[index]
        : WorldLook.Implicit
    );
    /// <summary>Resolves the world's whole look table: the declared rows, or a single-row table holding just the
    /// implicit catalog look when the world declares none — so a consumer that materializes a fixed table up front
    /// (rather than resolving per entity through <see cref="ResolveLook"/>) never holds an empty one.</summary>
    /// <param name="looks">The world's declared look rows (see <see cref="WorldDefinition.Looks"/>).</param>
    public static IReadOnlyList<WorldLook> ResolveLookRows(IReadOnlyList<WorldLook> looks) => ((looks.Count > 0)
        ? looks
        : [WorldLook.Implicit]
    );
    /// <summary>Resolves a placement's WORLD-space transform through <see cref="WorldDefinition.PlacementFrames"/> —
    /// the composed frame every consumer of a placement's transform reads. An ad hoc or edited row resolves against
    /// the same parent and surface context as declared rows, including its scale and dealt slot.</summary>
    public static CompiledPlacementFrame ResolvedFrame(WorldDefinition definition, WorldPlacement placement) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: placement);

        return WorldPlacementStamp.ResolveFrame(definition: definition, row: placement);
    }
    /// <summary>Resolves a placement's composed world position (see <see cref="ResolvedFrame"/>).</summary>
    public static System.Numerics.Vector3 ResolvedPosition(WorldDefinition definition, WorldPlacement placement) => ResolvedFrame(
        definition: definition,
        placement: placement
    ).Position;
}
