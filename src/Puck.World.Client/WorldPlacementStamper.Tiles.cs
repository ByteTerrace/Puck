using System.Numerics;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World.Client;

public static partial class WorldPlacementStamper {
    // A static scoped creation (a terrain's relief, a tree's smooth-blended wood) whose one bake at its finest tier would
    // hold more workspace than one job may bake bakes as source tiles: one static instance per cell of a world-axis grid,
    // each the creation's field cut by the cell's box grown on every face by the overlap, so each is its own bake group
    // with its own tier ladder, demand box and identity, and a tile near the eye refines while a far one stays coarse. A
    // tile is closed on its own: its box closes the cut with a face that lies inside its neighbour's solid, so two
    // neighbours at any two tiers draw overlapping closed solids and no ray from outside passes between them.
    //
    // The tile's edge is the longest of the ladder's (whole powers of two of a metre) at which no tile's estimated
    // crossings at its finest tier pass the crossings one job's workspace holds (MostTileCrossings): the contour's
    // workspace is its crossings times SdfSampledLattice.ContourBytesPerCrossing, the bake's largest stage. A tile's
    // crossings are estimated by box counting over the surface descent's fine cells (SurfaceOf, an eighth of the edge
    // apart): a surface the fine cells of side h cross n times crosses about n (h / c)^2 lattice edges of a contour cell c,
    // since both counts are the surface's area over the cell's square times the same factor of its turning. c is the
    // finest cell a part reaching the fine cell bakes it at (CellOf): the cell of its declared detail's finest tier
    // (SdfMeshTier.Finest), or else the tile's floor lattice's. The descent's sign test admits a box the surface may cross,
    // so the count holds every crossed fine cell; a surface folded finer than h within one is undercounted by the folding.

    // The crossings a tile's contour may hold at its finest tier: the workspace the account always leaves one runnable
    // job (MemoryAccount.ProgressReserveBytes) over what the contour holds a crossing.
    private const long MostTileCrossings = (Puck.Hosting.Jobs.MemoryAccount.ProgressReserveBytes / SdfSampledLattice.ContourBytesPerCrossing);
    // The least tile edge, in metres: past it a creation finer than its bound bakes in tiles that still pass it, rather
    // than ask ever more groups. Only tiles that can hold surface are emitted (SurfaceOf), so a tile costs a group along
    // the surface alone, never through the solid under it or the air over it.
    private const float MinimumTileEdge = 0.5f;
    // How far, as a share of its edge, a tile's box reaches into each neighbour: the cut face of one tile lies this far
    // inside its neighbour's solid, so it must exceed the error of the coarsest tier either neighbour draws while the seam
    // is in view. The strip both draw is kept narrow, since the two tiers' surfaces coincide there.
    private const int TileOverlapShare = 32;

    /// <summary>One source tile of a static scoped creation: its box (the grid cell grown by the overlap, held to the
    /// creation's surface box), the shapes it leaves out because their boxes cannot reach it, its parts clipped to its
    /// box, and the material its closing face takes.</summary>
    /// <param name="Low">The box's low corner, in world axes.</param>
    /// <param name="High">The box's high corner, in world axes.</param>
    /// <param name="Hidden">The shapes the tile emits nothing of, indexed like <see cref="CreationDocument.Shapes"/>.</param>
    /// <param name="Parts">The tile's parts (<see cref="SdfInstanceRange.Parts"/>), each held to the tile's box.</param>
    /// <param name="Material">The palette slot of the first shape that adds solid to the tile.</param>
    internal readonly record struct SourceTile(Vector3 Low, Vector3 High, bool[] Hidden, List<SdfInstancePart> Parts, int Material) {
        public ReadOnlyMemory<(Vector3 Low, Vector3 High)> SiblingFaces { get; init; }
    }

    /// <summary>Returns the source tiles a static scoped creation bakes as, or <see langword="null"/> when it bakes as
    /// one instance: its one bake's estimated crossings at its finest tier fit one job's workspace.</summary>
    /// <param name="document">The creation document.</param>
    /// <param name="hidden">The shapes left out of the opaque emission; <see langword="null"/> for none.</param>
    /// <param name="transform">The stamp transform of the copy.</param>
    /// <param name="jobs">The pool the emitting frame forks the surface's tests across at the frame's class, or
    /// <see langword="null"/>: on a pool's worker they fork on that pool at its work's class, and elsewhere across the
    /// runtime's pool (<see cref="ForkTiles"/>).</param>
    /// <param name="cancellation">Stops a derivation that has not finished, which then keeps nothing: a preparation's
    /// (<see cref="PrepareTemplate"/>) as its job is cancelled.</param>
    /// <returns>The tiles holding surface, in grid order, and the copy's solid core, or <see langword="null"/>.</returns>
    /// <remarks>A shape is left out of a tile only where it cannot change the sign of the tile's field: a shape that adds
    /// solid (a union-family blend) or carves (a subtraction) whose box, grown by its blend's radius and the relief's
    /// amplitude, misses the tile's box. An intersection-family shape reaches everything accumulated before it, so it is
    /// never left out. A tile no solid-adding shape reaches holds no surface and is not emitted.</remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> stopped the derivation.</exception>
    internal static SourceTiling? SourceTilesOf(CreationDocument document, bool[]? hidden, CreationStampTransform transform, Puck.Hosting.Jobs.JobPool? jobs = null, CancellationToken cancellation = default) {
        if (!MayTile(document: document)) { return null; }

        // Every emission of the scene asks again, and the surface test walks the field over thousands of boxes, so each
        // document keeps the tiles of the copies it was asked for; an edit is a new document.
        var memo = TileMemos.GetValue(key: document, derive: static _ => new TileMemo());

        lock (memo) {
            foreach (var held in memo.Entries) {
                if ((held.Transform == transform) && HiddenEqual(a: held.Hidden, b: hidden)) { return held.Tiles; }
            }
        }

        var tiles = DeriveSourceTiles(cancellation: cancellation, document: document, hidden: hidden, jobs: jobs, transform: transform);

        lock (memo) {
            if (memo.Entries.Count >= TileMemoCopies) { memo.Entries.RemoveAt(index: 0); }
            memo.Entries.Add(item: (transform, ((hidden is null) ? null : (bool[])hidden.Clone()), tiles));
        }
        return tiles;
    }
    // The copies whose tiles one document keeps: a terrain stands once or a few times.
    private const int TileMemoCopies = 8;

    /// <summary>Returns whether an emission of a creation may derive source tiles (<see cref="SourceTilesOf"/>): it
    /// emits as one scoped instance (<see cref="CreationStampEmitter.RequiresScope"/>), whose field a tile's box cuts.</summary>
    /// <param name="document">The creation document.</param>
    /// <returns>Whether its emission may derive them.</returns>
    internal static bool MayTile(CreationDocument document) => ((document.Shapes is { Count: > 0 }) && CreationStampEmitter.RequiresScope(document: document));
    /// <summary>Emits a static template of a creation, as a catalogue of rigid copies holds it (<see cref="WorldRigidAssets"/>):
    /// the creation at the origin, unturned, at its own scale, which each copy places.</summary>
    /// <param name="builder">The program builder.</param>
    /// <param name="creation">The creation row.</param>
    /// <param name="definition">The definition the template's rows belong to.</param>
    /// <param name="palette">The palette ids the template's shapes shade with.</param>
    /// <param name="hidden">The shapes the template leaves out, or <see langword="null"/> for none.</param>
    /// <param name="text">The packed font catalog its lettering is emitted from, or <see langword="null"/> for none.</param>
    /// <param name="seed">The world seed its lattices are placed by.</param>
    /// <param name="cancellation">Stops a derivation the emission makes (<see cref="SourceTilesOf"/>).</param>
    internal static void EmitTemplate(SdfProgramBuilder builder, WorldPrototype creation, WorldDefinition definition, int[] palette, bool[]? hidden, Puck.Text.PackedFontAtlasCatalog? text, ulong seed, CancellationToken cancellation = default) =>
        EmitPlacement(builder, creation.EngineDocument, definition, palette, new WorldPlacement(string.Empty, creation.Id, Vector3.Zero, 0f, 1f),
            textCatalog: text, worldSeed: seed, volumes: null, mesh: null, meshMaterial: 0, meshDraws: null, meshScope: null, firstMesh: 0, hidden: hidden,
            frameOverride: new CompiledPlacementFrame(Vector3.Zero, 0f), cancellation: cancellation);
    /// <summary>Emits a static template (<see cref="EmitTemplate"/>) into a builder of its own that nothing renders, so
    /// what its emission derives on its own thread (its source tiles) is held before an emission on a presenting thread
    /// asks for it. Safe on any thread: it reads its arguments and writes only its own builder and the shared derived
    /// caches.</summary>
    /// <param name="creation">The creation row.</param>
    /// <param name="definition">The definition the template's rows belong to.</param>
    /// <param name="hidden">The shapes the template leaves out, or <see langword="null"/> for none.</param>
    /// <param name="text">The packed font catalog its lettering is emitted from, or <see langword="null"/> for none.</param>
    /// <param name="seed">The world seed its lattices are placed by.</param>
    /// <param name="cancellation">Stops the preparation, which then keeps nothing it had not finished.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> stopped the preparation.</exception>
    internal static void PrepareTemplate(WorldPrototype creation, WorldDefinition definition, bool[]? hidden, Puck.Text.PackedFontAtlasCatalog? text, ulong seed, CancellationToken cancellation) {
        var builder = new SdfProgramBuilder();
        var palette = new int[Math.Max(val1: 1, val2: PaletteLength(document: creation.EngineDocument))];

        for (var index = 0; (index < palette.Length); index++) {
            palette[index] = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        }
        EmitTemplate(builder: builder, cancellation: cancellation, creation: creation, definition: definition, hidden: hidden, palette: palette, seed: seed, text: text);
    }
    // The fewest boxes a run of the surface's forks tests: each test bounds the field over a box, so a few of them pay
    // for a partition.
    private const int TileForkRun = 4;

    // Runs `body` for every item below `count`, in contiguous runs: on the job pool whose worker emits, at that work's
    // class; else on the pool the emitting frame handed, at the frame's class, the emitting thread taking runs too; else,
    // a tool's thread, across the runtime's pool (PoolFork). Each item writes only its own slot, so the result is the same
    // however the runs fall.
    private static void ForkTiles(int count, Puck.Hosting.Jobs.JobPool? jobs, Action<int> body) {
        var (partitions, run) = Puck.Abstractions.Jobs.PoolFork.Runs(count: count, least: TileForkRun);
        var runs = new Puck.Abstractions.Jobs.DelegatedPartitions(body: partition => {
            var end = (int)Math.Min(val1: count, val2: (((long)partition * run) + run));

            for (var item = (partition * run); (item < end); item++) { body(obj: item); }
        });

        if ((Puck.Abstractions.Jobs.PoolFork.Pool is null) && (jobs is { } frame)) {
            frame.Fork(body: runs, jobClass: Puck.Abstractions.Jobs.JobClass.Frame, partitions: partitions);
        } else {
            Puck.Abstractions.Jobs.PoolFork.Run(body: runs, partitions: partitions);
        }
    }
    private sealed class TileMemo {
        public readonly List<(CreationStampTransform Transform, bool[]? Hidden, SourceTiling? Tiles)> Entries = [];
    }
    private static readonly Puck.Abstractions.CodeDerivedTable<CreationDocument, TileMemo> TileMemos = new();

    // Whether two hidden masks leave out the same shapes, null and an all-false mask alike.
    internal static bool HiddenEqual(bool[]? a, bool[]? b) =>
        ((a is null) ? ((b is null) || (Array.IndexOf(array: b, value: true) < 0)) : ((b is null) ? (Array.IndexOf(array: a, value: true) < 0) : a.AsSpan().SequenceEqual(other: b)));

    private static SourceTiling? DeriveSourceTiles(CreationDocument document, bool[]? hidden, CreationStampTransform transform, Puck.Hosting.Jobs.JobPool? jobs, CancellationToken cancellation) {
        if (document.Shapes is not { Count: > 0 } shapes) { return null; }

        // The parts of every shown shape in shape order, then the relief's over the relieved surface's box.
        var parts = WorldShapeDetail.PartsOf(document: document, hidden: hidden, relief: document.Noise, slot: SdfInstancePart.StaticSlot, transform: transform);
        var shown = 0;

        for (var index = 0; (index < shapes.Count); index++) {
            if ((hidden is null) || !hidden[index]) { shown++; }
        }
        if (shown == 0) { return null; }
        // The surface lies in the relief's box where there is one, else in the hull of the shown shapes' boxes.
        var region = ((parts.Count > shown) ? (parts[shown].Low, parts[shown].High) : HullOf(parts: parts, count: shown));

        if (!((region.Low.X < region.High.X) && (region.Low.Y < region.High.Y) && (region.Low.Z < region.High.Z))) { return null; }
        if (BoxCrossings(parts: parts, region: region) <= MostTileCrossings) { return null; }

        var extent = VectorFunctions.MaxComponent(value: (region.High - region.Low));
        // The ladder's longest edge under the region's extent: one tile as wide as the creation would tile nothing.
        var edge = MathF.Max(x: MinimumTileEdge, y: MathF.Pow(x: 2f, y: (MathF.Ceiling(x: MathF.Log2(x: extent)) - 1f)));
        var surface = default((List<((int X, int Y, int Z) Cell, Vector3 Low, Vector3 High, double Crossings)> Boxes, SdfSolidCore? Core));

        while (true) {
            surface = SurfaceOf(cancellation: cancellation, document: document, hidden: hidden, jobs: jobs, transform: transform, region: region, edge: edge, overlap: (edge / TileOverlapShare), parts: parts, shown: shown);
            if ((edge <= MinimumTileEdge) || surface.Boxes.TrueForAll(match: static box => (box.Crossings <= MostTileCrossings))) { break; }
            edge = MathF.Max(x: MinimumTileEdge, y: (edge * 0.5f));
        }

        var tiles = new List<SourceTile>();
        var cells = new Dictionary<(int X, int Y, int Z), int>();

        foreach (var (cell, low, high, _) in surface.Boxes) {
            if (SourceTileOf(document: document, hidden: hidden, low: low, high: high, parts: parts, shown: shown) is { } tile) {
                cells.Add(cell, tiles.Count);
                tiles.Add(item: tile);
            }
        }

        if (tiles.Count < 2) { return null; }
        // Only mark the overlap inside the clipped neighbour. This describes the layout once,
        // independent of the neighbours' visibility, bake order, selected tiers and contents.
        var faces = new (Vector3 Low, Vector3 High)[6];
        foreach (var ((x, y, z), index) in cells) {
            var tile = tiles[index];
            var count = 0;
            for (var axis = 0; axis < 3; axis++) {
                for (var side = -1; side <= 1; side += 2) {
                    var adjacent = axis switch { 0 => (x + side, y, z), 1 => (x, y + side, z), _ => (x, y, z + side) };
                    if (!cells.TryGetValue(adjacent, out var sibling)) { continue; }
                    var other = tiles[sibling];
                    var plane = (side < 0 ? tile.Low : tile.High)[axis];
                    if (!(other.Low[axis] < plane && plane < other.High[axis])) { continue; }
                    var low = Vector3.Max(tile.Low, other.Low);
                    var high = Vector3.Min(tile.High, other.High);
                    if (!(low.X < high.X && low.Y < high.Y && low.Z < high.Z)) { continue; }
                    low[axis] = high[axis] = plane;
                    faces[count++] = (low, high);
                }
            }
            if (count > 0) { tiles[index] = tile with { SiblingFaces = faces[..count] }; }
        }
        return new SourceTiling(Tiles: tiles, Core: surface.Core);
    }

    /// <summary>The source tiles a static relieved creation bakes as, and the solid core its copy holds about its origin,
    /// which the first tile carries (<see cref="SdfInstanceRange.Core"/>) so the bake leaves the tiles it hides to their
    /// floors.</summary>
    /// <param name="Tiles">The tiles holding surface, in grid order.</param>
    /// <param name="Core">The ball about the copy's origin certified solid, or <see langword="null"/> for none wider than a
    /// tile.</param>
    internal sealed record SourceTiling(List<SourceTile> Tiles, SdfSolidCore? Core);

    // The fine cells one tile's edge splits into along each axis, as a shift: a tile's box is the hull of the fine cells
    // that may hold its surface, and the core's search starts from those cells.
    private const int FineShift = 3;

    // The tiles' boxes and the copy's solid core. The grid is anchored at the world origin, so an edit that moves the
    // surface's box keeps every cell it still covers. A box whose field encloses no zero (SdfFieldEvaluator.TryDistanceBounds
    // over the copy's drawn field) is wholly solid or wholly air; the descent prunes it, so its cost follows the surface,
    // not the region's volume. A tile is emitted where its own cell may hold surface, its box the hull of its fine cells that
    // may, grown by the overlap and held to its cell grown by the overlap: its faces stand an overlap past every face the
    // surface crosses, as the seam rule asks, and an overlap past the surface elsewhere, so the faces that close it inside
    // the solid are no larger than the surface's own span in the cell. The core is the ball about the copy's origin that
    // reaches no cell that may hold surface or is air (nor past the region): every point of it lies in a cell proved solid.
    // A cancelled derivation stops at its next cell, its forks' items skipping what is left, and throws once they join.
    private static (List<((int X, int Y, int Z) Cell, Vector3 Low, Vector3 High, double Crossings)> Boxes, SdfSolidCore? Core) SurfaceOf(CreationDocument document, bool[]? hidden, CreationStampTransform transform, (Vector3 Low, Vector3 High) region, float edge, float overlap, List<SdfInstancePart> parts, int shown, Puck.Hosting.Jobs.JobPool? jobs, CancellationToken cancellation) {
        var field = DrawnField(document: document, hidden: hidden, transform: transform);
        // The cell a tile whose parts declare no detail contours at: its floor lattice's (SdfMeshTier.Floor).
        var floorCell = SdfMeshTier.Cell(tier: SdfMeshTier.Floor(longestExtent: (edge + (2f * overlap)), metre: 1f));
        var origin = transform.Origin;
        var fine = (edge / (1 << FineShift));
        var extent = VectorFunctions.MaxComponent(value: (region.High - region.Low));
        var level = FineShift;

        while (((fine * (1 << level)) < extent) && (level < 24)) { level++; }

        var size = (1 << level);
        var first = CellOf(value: (region.Low / (fine * size)));
        var last = CellOf(value: (region.High / (fine * size)));
        // The tiles that may hold surface, from the coarse descent; then each tile's fine cells, apart.
        var tileCells = new List<(int X, int Y, int Z)>();
        var near = new Nearest();

        // Past the region everything is air.
        near.Air(distance: Inside(point: origin, low: region.Low, high: region.High));
        for (var z = first.Z; (z <= last.Z); z++) {
            for (var y = first.Y; (y <= last.Y); y++) {
                for (var x = first.X; (x <= last.X); x++) {
                    Coarse(x: (x * size), y: (y * size), z: (z * size), size: size);
                }
            }
        }

        var hulls = new ((int X, int Y, int Z) Low, (int X, int Y, int Z) High)?[tileCells.Count];
        var crossings = new double[tileCells.Count];
        var nearest = new Nearest[tileCells.Count];

        ForkTiles(count: tileCells.Count, jobs: jobs, body: index => {
            var local = new Nearest();

            nearest[index] = local;
            if (cancellation.IsCancellationRequested) { return; }

            var (tx, ty, tz) = tileCells[index];
            ((int X, int Y, int Z) Low, (int X, int Y, int Z) High)? hull = null;

            var estimate = 0d;

            Fine(x: (tx << FineShift), y: (ty << FineShift), z: (tz << FineShift), size: (1 << FineShift), hull: ref hull, near: local, crossings: ref estimate);
            hulls[index] = hull;
            crossings[index] = estimate;
        });
        cancellation.ThrowIfCancellationRequested();
        foreach (var local in nearest) { near.Join(other: local); }

        var boxes = new List<((int X, int Y, int Z) Cell, Vector3 Low, Vector3 High, double Crossings)>(capacity: tileCells.Count);

        for (var index = 0; (index < tileCells.Count); index++) {
            if (hulls[index] is not { } hull) { continue; }

            var (tx, ty, tz) = tileCells[index];
            var cellLow = (new Vector3(x: tx, y: ty, z: tz) * edge);
            var low = Vector3.Max(value1: (cellLow - new Vector3(value: overlap)), value2: ((new Vector3(x: hull.Low.X, y: hull.Low.Y, z: hull.Low.Z) * fine) - new Vector3(value: overlap)));
            var high = Vector3.Min(value1: ((cellLow + new Vector3(value: edge)) + new Vector3(value: overlap)), value2: ((new Vector3(x: (hull.High.X + 1), y: (hull.High.Y + 1), z: (hull.High.Z + 1)) * fine) + new Vector3(value: overlap)));

            low = Vector3.Max(value1: region.Low, value2: low);
            high = Vector3.Min(value1: region.High, value2: high);
            if ((low.X <= high.X) && (low.Y <= high.Y) && (low.Z <= high.Z)) { boxes.Add(item: (tileCells[index], low, high, crossings[index])); }
        }

        return (boxes, Core(cancellation: cancellation, edge: edge, field: field, jobs: jobs, near: near, origin: origin));

        // The tiles under a cell `size` fine cells wide: a pruned cell offers its distance to the core when it is air, and
        // a tile that may hold surface is kept for the fine pass.
        void Coarse(int x, int y, int z, int size) {
            cancellation.ThrowIfCancellationRequested();

            var (low, high) = CellBox(x: x, y: y, z: z, size: size);

            if ((low.X > high.X) || (low.Y > high.Y) || (low.Z > high.Z)) { return; }

            var sign = SignOver(field: field, low: low, high: high);

            if (sign != 0) {
                if (sign > 0) { near.Air(distance: Outside(point: origin, low: low, high: high)); }
                return;
            }
            if (size == (1 << FineShift)) {
                tileCells.Add(item: ((x >> FineShift), (y >> FineShift), (z >> FineShift)));
                return;
            }

            var half = (size / 2);

            for (var octant = 0; (octant < 8); octant++) {
                Coarse(x: (x + (((octant & 1) != 0) ? half : 0)), y: (y + (((octant & 2) != 0) ? half : 0)), z: (z + (((octant & 4) != 0) ? half : 0)), size: half);
            }
        }
        // One tile's fine cells: the hull of those that may hold surface, the crossings they hold at the tile's finest tier
        // (the box count's n (h / c)^2), and the core distances of those and of air.
        void Fine(int x, int y, int z, int size, ref ((int X, int Y, int Z) Low, (int X, int Y, int Z) High)? hull, Nearest near, ref double crossings) {
            var (low, high) = CellBox(x: x, y: y, z: z, size: size);

            if ((low.X > high.X) || (low.Y > high.Y) || (low.Z > high.Z)) { return; }

            var sign = SignOver(field: field, low: low, high: high);

            if (sign != 0) {
                if (sign > 0) { near.Air(distance: Outside(point: origin, low: low, high: high)); }
                return;
            }
            if (size == 1) {
                hull = ((hull is { } held)
                    ? ((Math.Min(val1: held.Low.X, val2: x), Math.Min(val1: held.Low.Y, val2: y), Math.Min(val1: held.Low.Z, val2: z)), (Math.Max(val1: held.High.X, val2: x), Math.Max(val1: held.High.Y, val2: y), Math.Max(val1: held.High.Z, val2: z)))
                    : ((x, y, z), (x, y, z)));
                near.Surface(distance: Outside(point: origin, low: low, high: high), high: high, low: low);

                var share = (fine / ContourCellAt(parts: parts, shown: shown, low: low, high: high, floor: floorCell));

                crossings += (share * share);
                return;
            }

            var half = (size / 2);

            for (var octant = 0; (octant < 8); octant++) {
                Fine(x: (x + (((octant & 1) != 0) ? half : 0)), y: (y + (((octant & 2) != 0) ? half : 0)), z: (z + (((octant & 4) != 0) ? half : 0)), size: half, hull: ref hull, near: near, crossings: ref crossings);
            }
        }
        (Vector3 Low, Vector3 High) CellBox(int x, int y, int z, int size) =>
            (Vector3.Max(value1: region.Low, value2: (new Vector3(x: x, y: y, z: z) * fine)), Vector3.Min(value1: region.High, value2: (new Vector3(x: (x + size), y: (y + size), z: (z + size)) * fine)));
    }
    // The core about the origin: the ball that reaches no cell left as possible surface or as air (nor past the region),
    // found best first: the nearest cell not proved solid is halved, each half proved solid dropping out, until the
    // nearest is air, no wider than CoreCell, or the search has spent CoreTests; its distance is the core's radius, since
    // every cell nearer was proved solid. Null when the core is no wider than a tile's edge, which hides nothing a tile's
    // own distance would not.
    private static SdfSolidCore? Core(SdfFieldEvaluator field, Nearest near, Vector3 origin, float edge, Puck.Hosting.Jobs.JobPool? jobs, CancellationToken cancellation) {
        var frontier = near.Frontier;
        var tests = 0;
        var radius = near.Floor;
        var batch = new List<(Vector3 Low, Vector3 High)>(capacity: CoreBatch);
        var halves = new (Vector3 Low, Vector3 High, int Sign)[(CoreBatch * 8)];

        // Each round halves the nearest cells together, the halves tested in parallel: a round may halve a cell the
        // sequential search would have stopped short of, which costs tests and never certifies less.
        while (frontier.TryPeek(element: out var nearest, priority: out var distance) && (distance < radius)) {
            cancellation.ThrowIfCancellationRequested();
            if ((VectorFunctions.MaxComponent(value: (nearest.High - nearest.Low)) <= CoreCell) || (tests >= CoreTests)) {
                radius = distance;
                break;
            }
            batch.Clear();
            while ((batch.Count < CoreBatch) && frontier.TryPeek(element: out var cell, priority: out var reach) && (reach < radius) && (VectorFunctions.MaxComponent(value: (cell.High - cell.Low)) > CoreCell)) {
                batch.Add(item: frontier.Dequeue());
            }

            var count = (batch.Count * 8);

            ForkTiles(count: count, jobs: jobs, body: index => {
                var cell = batch[(index >> 3)];
                var octant = (index & 7);
                var half = (0.5f * (cell.High - cell.Low));
                var low = (cell.Low + new Vector3(x: (((octant & 1) != 0) ? half.X : 0f), y: (((octant & 2) != 0) ? half.Y : 0f), z: (((octant & 4) != 0) ? half.Z : 0f)));
                var high = (low + half);

                halves[index] = (low, high, SignOver(field: field, low: low, high: high));
            });
            tests += count;
            for (var index = 0; (index < count); index++) {
                var (low, high, sign) = halves[index];

                if (sign < 0) { continue; }

                var reach = Outside(point: origin, low: low, high: high);

                // Air holds a point outside the solid at its distance: no halving brings it nearer.
                if (sign > 0) {
                    radius = MathF.Min(x: radius, y: reach);
                } else {
                    frontier.Enqueue(element: (low, high), priority: reach);
                }
            }
        }

        radius *= 0.999f;
        return ((radius > edge) && float.IsFinite(f: radius)) ? new SdfSolidCore(Center: origin, Radius: radius) : null;
    }
    // The widest cell the core's search stops at, in metres, the most boxes it tests, and the cells one round halves.
    private const float CoreCell = 4f;
    private const int CoreTests = 65_536;
    private const int CoreBatch = 32;
    // What the descent leaves of the copy for its core: the least distance from the origin to air or past the region, and
    // the cells that may hold surface, nearest first, which the core's search halves.
    private sealed class Nearest {
        public float Floor { get; private set; } = float.PositiveInfinity;
        public PriorityQueue<(Vector3 Low, Vector3 High), float> Frontier { get; } = new();

        public void Air(float distance) => Floor = MathF.Min(x: Floor, y: distance);
        public void Surface(float distance, Vector3 low, Vector3 high) => Frontier.Enqueue(element: (low, high), priority: distance);
        public void Join(Nearest other) {
            Air(distance: other.Floor);
            foreach (var (cell, distance) in other.Frontier.UnorderedItems) { Frontier.Enqueue(element: cell, priority: distance); }
        }
    }
    // The finest contour cell a box of a tile bakes at: the finest tier's cell (SdfMeshTier.Finest) of the finest detail a
    // part reaching the box declares, else the tile's floor lattice's cell.
    private static float ContourCellAt(List<SdfInstancePart> parts, int shown, Vector3 low, Vector3 high, float floor) {
        var cell = floor;

        foreach (var part in parts) {
            if ((part.Detail > 0f) && SdfBoundAlgebra.BoxesMeet(low: low, high: high, otherLow: part.Low, otherHigh: part.High)) {
                cell = MathF.Min(x: cell, y: SdfMeshTier.Cell(tier: SdfMeshTier.Finest(spacing: part.Detail)));
            }
        }
        return cell;
    }
    // The hull of the first `count` parts' boxes.
    private static (Vector3 Low, Vector3 High) HullOf(List<SdfInstancePart> parts, int count) {
        var (low, high) = (new Vector3(value: float.PositiveInfinity), new Vector3(value: float.NegativeInfinity));

        for (var index = 0; (index < count); index++) {
            low = Vector3.Min(value1: low, value2: parts[index].Low);
            high = Vector3.Max(value1: high, value2: parts[index].High);
        }
        return (low, high);
    }
    // An estimate, before any descent, of the crossings a creation's one bake holds at its finest tier: each part's box's
    // surface at the part's finest cell, as though the part's surface were its box's (a convex shape's surface is no
    // larger than its box's), times the cubic lattice's crossings per square cell of a surface of any turn (at most the
    // square root of three; one and a half on average). A creation under the bound by this bakes as one instance without
    // a descent: most creations are a small part of one job's workspace.
    private static double BoxCrossings(List<SdfInstancePart> parts, (Vector3 Low, Vector3 High) region) {
        var floor = SdfMeshTier.Cell(tier: SdfMeshTier.Floor(longestExtent: VectorFunctions.MaxComponent(value: (region.High - region.Low)), metre: 1f));
        var crossings = 0d;

        foreach (var part in parts) {
            var size = Vector3.Max(value1: Vector3.Zero, value2: (Vector3.Min(value1: part.High, value2: region.High) - Vector3.Max(value1: part.Low, value2: region.Low)));
            var area = (2d * (((double)size.X * size.Y) + ((double)size.Y * size.Z) + ((double)size.Z * size.X)));
            var cell = ((part.Detail > 0f) ? MathF.Min(x: floor, y: SdfMeshTier.Cell(tier: SdfMeshTier.Finest(spacing: part.Detail))) : floor);

            crossings += ((1.5d * area) / ((double)cell * cell));
        }
        return crossings;
    }
    // The distance from a point to a box, zero inside it.
    private static float Outside(Vector3 point, Vector3 low, Vector3 high) => Vector3.Distance(value1: point, value2: Vector3.Clamp(value1: point, min: low, max: high));
    // The distance from a point inside a box to its nearest face, zero outside it.
    private static float Inside(Vector3 point, Vector3 low, Vector3 high) =>
        MathF.Max(x: 0f, y: MathF.Min(x: VectorFunctions.MinComponent(value: (point - low)), y: VectorFunctions.MinComponent(value: (high - point))));
    private static (int X, int Y, int Z) CellOf(Vector3 value) => ((int)MathF.Floor(x: value.X), (int)MathF.Floor(x: value.Y), (int)MathF.Floor(x: value.Z));
    // The sign of the field's enclosure over a box: one where it is air throughout, minus one where solid throughout, and
    // zero where it admits a zero or the field cannot enclose the box (a corner past its frame).
    // The affine reading holds a blend's operands' difference narrow, so a box near a surface of many smooth-blended shapes
    // reads a sign the interval reading leaves open.
    private static int SignOver(SdfFieldEvaluator field, Vector3 low, Vector3 high) {
        if (!field.TryDistanceBounds(lower: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: low)), upper: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: high)), reading: SdfBoundsReading.Affine, distance: out var distance, instructionsWalked: out _)) { return 0; }
        if (distance.Lower > FixedQ4816.Zero) { return 1; }
        return ((distance.Upper < FixedQ4816.Zero) ? -1 : 0);
    }
    // The copy's drawn field (its shown shapes in one scope, its relief over their union) read as the renderer draws it,
    // for the surface test alone: it carries no palette.
    private static SdfFieldEvaluator DrawnField(CreationDocument document, bool[]? hidden, CreationStampTransform transform) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));
        var paletteIds = new int[Math.Max(val1: 1, val2: (document.Palette?.Count ?? 0))];

        Array.Fill(array: paletteIds, value: material);
        _ = builder.PushField(compose: SdfBlendOp.Union);
        EmitPlacedShapes(builder: builder, creation: document, hidden: hidden, inScope: true, paletteIds: paletteIds, scale: transform.Scale, placementOrigin: transform.Origin, placementRotation: transform.Rotation, reflectionNormal: transform.ReflectionNormal);
        if (document.Noise is { } relief) {
            CreationStampEmitter.EmitNoise(builder: builder, noise: relief, transform: transform);
        }
        _ = builder.PopField();
        return new SdfFieldEvaluator(program: builder.Build(), reading: SdfFieldReading.Render);
    }
    // One tile of the grid: the shapes whose boxes reach its box, and its parts held to it; null when no shape that adds
    // solid reaches it.
    private static SourceTile? SourceTileOf(CreationDocument document, bool[]? hidden, Vector3 low, Vector3 high, List<SdfInstancePart> parts, int shown) {
        var shapes = document.Shapes!;
        var tileHidden = new bool[shapes.Count];
        var tileParts = new List<SdfInstancePart>(capacity: (shown + 1));
        var material = -1;
        var part = 0;

        for (var index = 0; (index < shapes.Count); index++) {
            if ((hidden is not null) && hidden[index]) {
                tileHidden[index] = true;
                continue;
            }

            var shape = shapes[index];
            var box = parts[part++];
            var blend = (shape.Blend ?? SdfBlendOp.Union);
            var reaches = SdfBoundAlgebra.BoxesMeet(low: low, high: high, otherLow: box.Low, otherHigh: box.High);

            if (!reaches && !SdfBoundAlgebra.IsIntersection(blend: blend)) {
                tileHidden[index] = true;
                continue;
            }
            if (reaches) {
                tileParts.Add(item: box with { Low = Vector3.Max(value1: low, value2: box.Low), High = Vector3.Min(value1: high, value2: box.High) });
            }
            if ((material < 0) && reaches && !SdfBoundAlgebra.Carves(blend: blend)) {
                material = (shape.Material ?? 0);
            }
        }

        if (material < 0) { return null; }
        // The relief's part, where the creation carries one, follows the shapes'.
        if ((parts.Count > shown) && (parts[shown] is var relief) && SdfBoundAlgebra.BoxesMeet(low: low, high: high, otherLow: relief.Low, otherHigh: relief.High)) {
            tileParts.Add(item: relief with { Low = Vector3.Max(value1: low, value2: relief.Low), High = Vector3.Min(value1: high, value2: relief.High) });
        }

        return new SourceTile(Low: low, High: high, Hidden: tileHidden, Parts: tileParts, Material: material);
    }
}
