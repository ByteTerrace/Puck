using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
using Puck.World.Authoring;

namespace Puck.World.Client;

public static partial class WorldPlacementStamper {
    // A static relieved creation (terrain) larger than one tile bakes as source tiles: one static instance per cell of a
    // world-axis grid, each the creation's field cut
    // by the cell's box grown on every face by TileOverlap, so each is its own bake group with its own tier ladder, demand
    // box and identity, and a tile near the eye refines while a far one stays coarse. A tile is closed on its own: its box
    // closes the cut with a face that lies inside its neighbour's solid, so two neighbours at any two tiers draw
    // overlapping closed solids and no ray from outside passes between them.

    // A tile's edge in relief spacings. A tile's union lattice holds about a hundred samples along the cube its bound
    // plans (about 1.7 edges), so its relief part reaches the relief's spacing with a refinement of three or four, well
    // inside one lattice's fine-sample budget (SdfSampledLattice.MaxFineSamples), where a whole sector in one lattice
    // could not.
    private const int TileReliefCells = 128;
    // The least tile edge, in metres: a relief finer than this over a large creation would otherwise ask thousands of groups.
    // Only tiles that can hold surface are emitted (SurfaceCells), so a tile costs a group along the surface alone, never
    // through the solid under it or the air over it.
    private const float MinimumTileEdge = 32f;
    // How far, as a share of its edge, a tile's box reaches into each neighbour: the cut face of one tile lies this far
    // inside its neighbour's solid, so it must exceed the error of the coarsest tier either neighbour draws while the seam
    // is in view. The strip both draw is kept narrow, since the two tiers' surfaces coincide there.
    private const int TileOverlapShare = 32;

    /// <summary>One source tile of a static relieved creation: its box (the grid cell grown by the overlap, held to the
    /// relieved surface's box), the shapes it leaves out because their boxes cannot reach it, its parts clipped to its
    /// box, and the material its closing face takes.</summary>
    /// <param name="Low">The box's low corner, in world axes.</param>
    /// <param name="High">The box's high corner, in world axes.</param>
    /// <param name="Hidden">The shapes the tile emits nothing of, indexed like <see cref="CreationDocument.Shapes"/>.</param>
    /// <param name="Parts">The tile's parts (<see cref="SdfInstanceRange.Parts"/>), each held to the tile's box.</param>
    /// <param name="Material">The palette slot of the first shape that adds solid to the tile.</param>
    internal readonly record struct SourceTile(Vector3 Low, Vector3 High, bool[] Hidden, List<SdfInstancePart> Parts, int Material);

    /// <summary>Returns the source tiles a static relieved creation bakes as, or <see langword="null"/> when it bakes as
    /// one instance: no relief, or a relieved surface no larger than one tile.</summary>
    /// <param name="document">The creation document.</param>
    /// <param name="hidden">The shapes left out of the opaque emission; <see langword="null"/> for none.</param>
    /// <param name="transform">The stamp transform of the copy.</param>
    /// <returns>The tiles holding surface, in grid order, or <see langword="null"/>.</returns>
    /// <remarks>A shape is left out of a tile only where it cannot change the sign of the tile's field: a shape that adds
    /// solid (a union-family blend) or carves (a subtraction) whose box, grown by its blend's radius and the relief's
    /// amplitude, misses the tile's box. An intersection-family shape reaches everything accumulated before it, so it is
    /// never left out. A tile no solid-adding shape reaches holds no surface and is not emitted.</remarks>
    internal static List<SourceTile>? SourceTilesOf(CreationDocument document, bool[]? hidden, CreationStampTransform transform) {
        if ((document.Noise is null) || (document.Shapes is not { Count: > 0 })) { return null; }

        // Every emission of the scene asks again, and the surface test walks the field over thousands of boxes, so each
        // document keeps the tiles of the copies it was asked for; an edit is a new document.
        var memo = TileMemos.GetValue(key: document, derive: static _ => new TileMemo());

        lock (memo) {
            foreach (var held in memo.Entries) {
                if ((held.Transform == transform) && HiddenEqual(a: held.Hidden, b: hidden)) { return held.Tiles; }
            }
        }

        var tiles = DeriveSourceTiles(document: document, hidden: hidden, transform: transform);

        lock (memo) {
            if (memo.Entries.Count >= TileMemoCopies) { memo.Entries.RemoveAt(index: 0); }
            memo.Entries.Add(item: (transform, ((hidden is null) ? null : (bool[])hidden.Clone()), tiles));
        }
        return tiles;
    }
    // The copies whose tiles one document keeps: a terrain stands once or a few times.
    private const int TileMemoCopies = 8;
    private sealed class TileMemo {
        public readonly List<(CreationStampTransform Transform, bool[]? Hidden, List<SourceTile>? Tiles)> Entries = [];
    }
    private static readonly Puck.Abstractions.CodeDerivedTable<CreationDocument, TileMemo> TileMemos = new();

    private static bool HiddenEqual(bool[]? a, bool[]? b) =>
        ((a is null) ? ((b is null) || (Array.IndexOf(array: b, value: true) < 0)) : ((b is null) ? (Array.IndexOf(array: a, value: true) < 0) : a.AsSpan().SequenceEqual(other: b)));

    private static List<SourceTile>? DeriveSourceTiles(CreationDocument document, bool[]? hidden, CreationStampTransform transform) {
        if ((document.Noise is not { } relief) || (document.Shapes is not { Count: > 0 } shapes)) { return null; }

        var spacing = (relief.DetailSpacing() * transform.Scale);

        if (!(spacing > 0f)) { return null; }

        // The parts of every shown shape in shape order, then the relief's over the relieved surface's box.
        var parts = WorldShapeDetail.PartsOf(document: document, hidden: hidden, relief: relief, slot: SdfInstancePart.StaticSlot, transform: transform);
        var shown = 0;

        for (var index = 0; (index < shapes.Count); index++) {
            if ((hidden is null) || !hidden[index]) { shown++; }
        }
        if (parts.Count <= shown) { return null; }

        var region = parts[shown];
        var edge = MathF.Max(x: MinimumTileEdge, y: (spacing * TileReliefCells));

        if (VectorFunctions.MaxComponent(value: (region.High - region.Low)) <= edge) { return null; }

        var overlap = new Vector3(value: (edge / TileOverlapShare));
        var tiles = new List<SourceTile>();

        foreach (var (low, high) in SurfaceCells(document: document, hidden: hidden, transform: transform, region: (region.Low, region.High), edge: edge, overlap: overlap)) {
            if (SourceTileOf(document: document, hidden: hidden, low: low, high: high, parts: parts, shown: shown) is { } tile) {
                tiles.Add(item: tile);
            }
        }

        return ((tiles.Count > 1) ? tiles : null);
    }
    // The tile boxes of the grid (each cell grown by the overlap and held to the region) whose field can hold surface, in
    // grid order (z, then y, then x). The grid is anchored at the world origin, so an edit that moves the surface's box
    // keeps every cell it still covers. A box whose field encloses no zero (SdfFieldEvaluator.TryDistanceBounds over the
    // copy's drawn field) is wholly solid or wholly air: it draws nothing and its neighbours' closed tiles meet over it, so
    // it is left out. The test descends an octree of cells whose edges are the tile edge's powers of two, so a box proved
    // empty drops every tile under it at once and the walk costs about the surface's tiles, not the region's volume.
    private static List<(Vector3 Low, Vector3 High)> SurfaceCells(CreationDocument document, bool[]? hidden, CreationStampTransform transform, (Vector3 Low, Vector3 High) region, float edge, Vector3 overlap) {
        var field = DrawnField(document: document, hidden: hidden, transform: transform);
        var cells = new List<(int X, int Y, int Z)>();
        var extent = VectorFunctions.MaxComponent(value: (region.High - region.Low));
        var level = 0;

        while (((edge * (1 << level)) < extent) && (level < 20)) { level++; }

        var size = (1 << level);
        var first = new Vector3(x: MathF.Floor(x: (region.Low.X / (edge * size))), y: MathF.Floor(x: (region.Low.Y / (edge * size))), z: MathF.Floor(x: (region.Low.Z / (edge * size))));
        var last = new Vector3(x: MathF.Floor(x: (region.High.X / (edge * size))), y: MathF.Floor(x: (region.High.Y / (edge * size))), z: MathF.Floor(x: (region.High.Z / (edge * size))));

        for (var z = (int)first.Z; (z <= (int)last.Z); z++) {
            for (var y = (int)first.Y; (y <= (int)last.Y); y++) {
                for (var x = (int)first.X; (x <= (int)last.X); x++) {
                    Descend(x: (x * size), y: (y * size), z: (z * size), size: size);
                }
            }
        }

        cells.Sort(comparison: static (a, b) => ((a.Z != b.Z) ? a.Z.CompareTo(value: b.Z) : ((a.Y != b.Y) ? a.Y.CompareTo(value: b.Y) : a.X.CompareTo(value: b.X))));

        var boxes = new List<(Vector3 Low, Vector3 High)>(capacity: cells.Count);

        foreach (var (x, y, z) in cells) {
            var (low, high) = Box(x: x, y: y, z: z, size: 1);

            boxes.Add(item: (low, high));
        }

        return boxes;

        // The box of the cell at grid coordinates (x, y, z) spanning `size` tiles along each axis.
        (Vector3 Low, Vector3 High) Box(int x, int y, int z, int size) {
            var cell = new Vector3(x: x, y: y, z: z);

            return (Vector3.Max(value1: region.Low, value2: ((cell * edge) - overlap)), Vector3.Min(value1: region.High, value2: (((cell + new Vector3(value: size)) * edge) + overlap)));
        }
        void Descend(int x, int y, int z, int size) {
            var (low, high) = Box(x: x, y: y, z: z, size: size);

            if ((low.X > high.X) || (low.Y > high.Y) || (low.Z > high.Z) || !MayHoldSurface(field: field, low: low, high: high)) { return; }
            if (size == 1) {
                cells.Add(item: (x, y, z));
                return;
            }

            var half = (size / 2);

            for (var dz = 0; (dz < 2); dz++) {
                for (var dy = 0; (dy < 2); dy++) {
                    for (var dx = 0; (dx < 2); dx++) {
                        Descend(x: (x + (dx * half)), y: (y + (dy * half)), z: (z + (dz * half)), size: half);
                    }
                }
            }
        }
    }
    // Whether the field's enclosure over a box admits a zero; a box the field cannot enclose (a corner past its frame)
    // may.
    private static bool MayHoldSurface(SdfFieldEvaluator field, Vector3 low, Vector3 high) =>
        (!field.TryDistanceBounds(lower: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: low)), upper: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: high)), distance: out var distance) ||
        ((distance.Lower <= FixedQ4816.Zero) && (distance.Upper >= FixedQ4816.Zero)));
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

        var relief = parts[shown];

        if (SdfBoundAlgebra.BoxesMeet(low: low, high: high, otherLow: relief.Low, otherHigh: relief.High)) {
            tileParts.Add(item: relief with { Low = Vector3.Max(value1: low, value2: relief.Low), High = Vector3.Min(value1: high, value2: relief.High) });
        }

        return new SourceTile(Low: low, High: high, Hidden: tileHidden, Parts: tileParts, Material: material);
    }
}
