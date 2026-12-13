using System.Globalization;
using System.Numerics;

using Puck.Assets;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>A fixed camera the map draws: its name, its eye and the point it aims at, in metres, and its horizontal
/// field of view, in radians.</summary>
/// <param name="Name">The camera's name.</param>
/// <param name="Eye">The eye.</param>
/// <param name="Target">The aim point.</param>
/// <param name="FieldOfView">The horizontal field of view.</param>
public readonly record struct WorldMapCamera(string Name, Vector3 Eye, Vector3 Target, float FieldOfView);
/// <summary>A body the map draws: its label, where it stands, its heading in degrees (0 faces -Z, positive turns left)
/// and the positions it passed through, oldest first.</summary>
/// <param name="Label">The body's label.</param>
/// <param name="Position">The body's position, in metres.</param>
/// <param name="YawDegrees">The body's heading.</param>
/// <param name="Trail">The positions it passed through, oldest first.</param>
public readonly record struct WorldMapBody(string Label, Vector3 Position, float YawDegrees, IReadOnlyList<Vector3> Trail);
/// <summary>What a map covers and draws: the world rectangle from (<paramref name="MinX"/>, <paramref name="MinZ"/>) to
/// (<paramref name="MaxX"/>, <paramref name="MaxZ"/>) in metres, north (-Z) at the top, <paramref name="Pixels"/> along
/// its longer side; the height range the ground probe searches; a field lattice row to tint the ground by, or none; and
/// whether the scatter copies are drawn.</summary>
/// <param name="MinX">The west edge.</param>
/// <param name="MinZ">The north edge.</param>
/// <param name="MaxX">The east edge.</param>
/// <param name="MaxZ">The south edge.</param>
/// <param name="Pixels">The pixels along the longer side, 16 to 4096.</param>
/// <param name="Top">The height the ground probe starts from, in metres.</param>
/// <param name="Bottom">The height the ground probe gives up at, in metres.</param>
/// <param name="Field">The field lattice row to tint by, or <see langword="null"/>.</param>
/// <param name="Scatter">Whether the scatter copies are drawn.</param>
/// <param name="Workers">How many threads draw it at most off the job pool: every core for a tool, a few beside a
/// running World, so its frame keeps its cores; a drawing on a pool's worker forks within the pool's cap.</param>
/// <param name="Marks">Which of the placements, routes and spawn points are marked; every one by default, as a tool
/// reads them.</param>
/// <param name="Paint">How the ground is painted, or <see langword="null"/> for the neutral grey relief
/// (<see cref="WorldMapPaint.Neutral"/>).</param>
public sealed record WorldMapRequest(float MinX, float MinZ, float MaxX, float MaxZ, int Pixels = 512, float Top = 300f, float Bottom = -100f,
    string? Field = null, bool Scatter = true, int Workers = 2, WorldMapMarks Marks = WorldMapMarks.All, WorldMapPaint? Paint = null);
/// <summary>What a map marks over its ground besides the bodies and cameras its caller hands it.</summary>
[Flags]
public enum WorldMapMarks {
    /// <summary>No mark.</summary>
    None = 0,
    /// <summary>Each placement's origin, other than the scatter.</summary>
    Placements = 1,
    /// <summary>The routes' paths.</summary>
    Routes = 2,
    /// <summary>The spawn points, each with the way it faces.</summary>
    Spawns = 4,
    /// <summary>Every mark.</summary>
    All = Placements | Routes | Spawns,
}
/// <summary>
/// A world from above: one map product that a person, a test, an agent or the player's minimap reads. The relief is the
/// world's ground as its own ground query answers it (<see cref="IWorldQuery.TryGroundHeight"/>), shaded by height,
/// slope and a light from the north-west, with contour lines and the ground too steep to walk on greyed. Over it lie a
/// field lattice row as a blue tint, every scatter copy the world's generator places (<see cref="WorldScatterGenerator"/>,
/// at the fields' authored values) as a dot coloured by its prototype, each other placement's origin, the routes'
/// paths, the cameras' view wedges, the spawn points and any live bodies with their trails. Everything is a pure
/// function of the definition, the request and the bodies, so the same world maps to the same image on every machine.
/// </summary>
public sealed class WorldMap {
    private static readonly Vector3 Light = Vector3.Normalize(value: new Vector3(x: -1f, y: 1.6f, z: -1f));
    private static readonly uint[] Palette = [
        0xFF4FB3E8u, 0xFF3CC08Au, 0xFFE8735Au, 0xFFF4EAC8u, 0xFFB86BE0u, 0xFF6E8CF0u,
        0xFFE0C04Au, 0xFF52D6C8u, 0xFFF08CC0u, 0xFF8AD052u, 0xFFD9733Eu, 0xFFA0A0FFu,
    ];

    private WorldMap(int width, int height, float cell, WorldMapRequest request, WorldGroundHeights ground, byte[] rgba, IReadOnlyList<string> legend) {
        (Width, Height, Cell, Request, Ground, Rgba, Legend) = (width, height, cell, request, ground, rgba, legend);
    }

    /// <summary>Gets the image's width, in pixels.</summary>
    public int Width { get; }
    /// <summary>Gets the image's height, in pixels.</summary>
    public int Height { get; }
    /// <summary>Gets the edge of one pixel, in metres.</summary>
    public float Cell { get; }
    /// <summary>Gets the ground heights the map's relief was drawn from, which may have been still landing.</summary>
    public WorldGroundHeights Ground { get; }
    /// <summary>Gets the request the map answers.</summary>
    public WorldMapRequest Request { get; }
    /// <summary>Gets the pixels, four bytes each (red, green, blue, alpha), row by row from the north edge.</summary>
    public byte[] Rgba { get; }
    /// <summary>Gets one line for every mark the map draws: what it is, where it stands in the world and on the image,
    /// and its colour; then one line for each scattered prototype with its count.</summary>
    public IReadOnlyList<string> Legend { get; }

    /// <summary>Returns the image pixel a world point falls on, which may lie outside the image.</summary>
    /// <param name="point">The world point, in metres.</param>
    /// <returns>The pixel's column and row.</returns>
    public Vector2 PixelOf(Vector3 point) => new(x: ((point.X - Ground.Grid.MinX) / Cell), y: ((point.Z - Ground.Grid.MinZ) / Cell));
    /// <summary>Writes the image as a PNG.</summary>
    /// <param name="path">The file to write.</param>
    public void WritePng(string path) => PngEncoder.Write(height: Height, path: path, rgba: Rgba, width: Width);
    /// <summary>Returns a world's fixed cameras (those with no anchor), each with the eye and aim point its rig resolves
    /// to, compiled as the World compiles a camera rig (<see cref="WorldCameraRigCompiler"/>).</summary>
    /// <param name="definition">The world.</param>
    /// <param name="client">The client whose state mirror and anchors the rigs read.</param>
    /// <returns>The cameras; a rig that cannot be compiled is left out.</returns>
    public static IReadOnlyList<WorldMapCamera> FixedCameras(WorldDefinition definition, WorldClient client) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: client);
        var domains = new WorldValueDomainGuard();
        var anchors = WorldAnchorPoses.Over(source: client);
        var cameras = new List<WorldMapCamera>();

        foreach (var camera in definition.Cameras) {
            if ((camera.Anchor is not null) || (camera.Anchors is not null) || (camera.Rig is not { } program)) { continue; }
            try {
                var rig = WorldCameraRigCompiler.Compile(anchors: anchors, definition: definition, domains: domains, mirror: client.StateMirror, program: program);
                var anchor = new Puck.SdfVm.SdfAnchor(Orientation: Quaternion.Identity, Position: Vector3.Zero);

                var (eye, target, _) = rig.Resolve(anchor: in anchor);

                cameras.Add(item: new WorldMapCamera(Eye: eye, FieldOfView: 1f, Name: camera.Name, Target: target));
            } catch (ArgumentException) {
                continue;
            }
        }
        return cameras;
    }
    /// <summary>Returns the rectangle a world's places span: its spawn points and the eyes of its cameras, padded by
    /// <paramref name="margin"/> metres on every side and at least <paramref name="least"/> metres across.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="cameras">The cameras whose eyes count.</param>
    /// <param name="margin">The padding, in metres.</param>
    /// <param name="least">The least extent, in metres.</param>
    /// <returns>The west, north, east and south edges.</returns>
    public static (float MinX, float MinZ, float MaxX, float MaxZ) ExtentOf(WorldDefinition definition, IReadOnlyList<WorldMapCamera> cameras, float margin = 40f, float least = 64f) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: cameras);
        var points = definition.SpawnPoints.Select(selector: static spawn => spawn.Position.Value).Concat(second: cameras.Select(selector: static camera => camera.Eye)).ToList();

        if (points.Count == 0) { points.Add(item: Vector3.Zero); }
        var (minX, maxX) = ((points.Min(selector: static p => p.X) - margin), (points.Max(selector: static p => p.X) + margin));
        var (minZ, maxZ) = ((points.Min(selector: static p => p.Z) - margin), (points.Max(selector: static p => p.Z) + margin));
        var growX = MathF.Max(x: 0f, y: ((least - (maxX - minX)) / 2f));
        var growZ = MathF.Max(x: 0f, y: ((least - (maxZ - minZ)) / 2f));

        return ((minX - growX), (minZ - growZ), (maxX + growX), (maxZ + growZ));
    }
    /// <summary>Draws a world's map over its presentation query field (<see cref="WorldPresentationField"/>): the solid
    /// scene a camera, a probe and a pick ask, whose parts the workers query at once.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="field">The world's presentation query field.</param>
    /// <param name="request">What the map covers and draws.</param>
    /// <param name="cameras">The fixed cameras to draw.</param>
    /// <param name="bodies">The live bodies to draw, or none.</param>
    /// <returns>The map.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The request's rectangle is empty or its pixels lie outside 16 to 4096.</exception>
    public static WorldMap Draw(WorldDefinition definition, WorldQueryField field, WorldMapRequest request, IReadOnlyList<WorldMapCamera> cameras, IReadOnlyList<WorldMapBody>? bodies = null) =>
        Draw(cameras: cameras, definition: definition, ground: GroundOf(field: field), request: request, bodies: bodies);
    /// <summary>Draws a world's map over ground queries, the highest answer at each point standing.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="ground">The ground queries, which the workers query at once.</param>
    /// <param name="request">What the map covers and draws.</param>
    /// <param name="cameras">The fixed cameras to draw.</param>
    /// <param name="bodies">The live bodies to draw, or none.</param>
    /// <returns>The map.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The request's rectangle is empty or its pixels lie outside 16 to 4096.</exception>
    public static WorldMap Draw(WorldDefinition definition, IReadOnlyList<IWorldQuery> ground, WorldMapRequest request, IReadOnlyList<WorldMapCamera> cameras, IReadOnlyList<WorldMapBody>? bodies = null) =>
        Draw(cameras: cameras, definition: definition, ground: WorldGroundHeights.Derive(grid: GridOf(request: request), ground: ground, workers: Workers(request: request)), request: request, bodies: bodies);
    /// <summary>Returns the ground queries of a presentation query field: its fixed part, then its responding part.</summary>
    /// <param name="field">The field.</param>
    /// <returns>The queries.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<IWorldQuery> GroundOf(WorldQueryField field) {
        ArgumentNullException.ThrowIfNull(argument: field);

        return ((field.Responding is { } responding) ? [field.Fixed, responding] : [field.Fixed]);
    }
    /// <summary>Returns the ground lattice a map request draws: a column per pixel, the pixels square, as many along the
    /// longer side as the request asks.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The lattice.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The request's rectangle is empty or its pixels lie outside 16 to 4096.</exception>
    public static WorldGroundGrid GridOf(WorldMapRequest request) {
        ArgumentNullException.ThrowIfNull(argument: request);
        if (!((request.MaxX > request.MinX) && (request.MaxZ > request.MinZ))) { throw new ArgumentException(message: "The map's rectangle is empty.", paramName: nameof(request)); }
        if ((request.Pixels < 16) || (request.Pixels > 4096)) { throw new ArgumentException(message: "A map is 16 to 4096 pixels along its longer side.", paramName: nameof(request)); }

        return WorldGroundGrid.Aligned(
            bottom: request.Bottom,
            cell: (MathF.Max(x: (request.MaxX - request.MinX), y: (request.MaxZ - request.MinZ)) / request.Pixels),
            maxX: request.MaxX,
            maxZ: request.MaxZ,
            minX: request.MinX,
            minZ: request.MinZ,
            top: request.Top
        );
    }
    /// <summary>Draws a world's map over ground heights already derived, or still landing: the image is the heights'
    /// window, a pixel a column, and a column whose tile has not landed draws as the void.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="ground">The ground's heights.</param>
    /// <param name="request">What the map draws over the ground: its field tint, scatter and marks.</param>
    /// <param name="cameras">The fixed cameras to draw.</param>
    /// <param name="bodies">The live bodies to draw, or none.</param>
    /// <param name="ramp">The heights a paint's ramp in shares runs across, or <see langword="null"/> for the lowest
    /// and highest heights drawn.</param>
    /// <returns>The map.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static WorldMap Draw(WorldDefinition definition, WorldGroundHeights ground, WorldMapRequest request, IReadOnlyList<WorldMapCamera> cameras, IReadOnlyList<WorldMapBody>? bodies = null, (float Low, float High)? ramp = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: ground);
        ArgumentNullException.ThrowIfNull(argument: request);
        ArgumentNullException.ThrowIfNull(argument: cameras);

        var (cell, width, height) = (ground.Grid.Cell, ground.Grid.Width, ground.Grid.Height);
        // A copy, since tiles may still be landing.
        var heights = ground.Heights.ToArray();
        var canvas = new Canvas(height: height, width: width);
        var legend = new List<string>();

        Relief(canvas: canvas, cell: cell, heights: heights, palette: new GroundPaint(paint: (request.Paint ?? WorldMapPaint.Neutral)), ramp: ramp, walkableDegrees: definition.Collision.MaxSlopeDegrees);
        if (request.Field is { } field) { TintByField(canvas: canvas, definition: definition, field: field, grid: ground.Grid, heights: heights, legend: legend); }

        var map = new WorldMap(cell: cell, ground: ground, height: height, legend: legend, request: request, rgba: canvas.Pixels, width: width);

        if (request.Scatter) { DrawScatter(canvas: canvas, definition: definition, legend: legend, map: map); }
        if (request.Marks.HasFlag(flag: WorldMapMarks.Placements)) { DrawPlacements(canvas: canvas, definition: definition, map: map); }
        if (request.Marks.HasFlag(flag: WorldMapMarks.Routes)) { DrawRoutes(canvas: canvas, definition: definition, legend: legend, map: map); }
        foreach (var camera in cameras) {
            var eye = map.PixelOf(point: camera.Eye);
            var ahead = new Vector2(x: (camera.Target.X - camera.Eye.X), y: (camera.Target.Z - camera.Eye.Z));
            var reach = MathF.Max(x: (ahead.Length() / cell), y: (12f / cell));
            var turn = MathF.Atan2(x: ahead.X, y: ahead.Y);
            var half = (camera.FieldOfView / 2f);

            foreach (var side in ((ReadOnlySpan<float>)[-half, half])) {
                canvas.Line(color: 0xFFF0E04Cu, from: eye, to: (eye + (new Vector2(x: MathF.Cos(x: (turn + side)), y: MathF.Sin(x: (turn + side))) * reach)));
            }
            canvas.Disc(center: eye, color: 0xFFF0E04Cu, radius: 3f);
            legend.Add(item: Mark(kind: "camera", label: camera.Name, world: camera.Eye, pixel: eye, color: 0xFFF0E04Cu));
        }
        foreach (var spawn in (request.Marks.HasFlag(flag: WorldMapMarks.Spawns) ? definition.SpawnPoints : [])) {
            var at = map.PixelOf(point: spawn.Position.Value);
            var yaw = float.DegreesToRadians(degrees: spawn.YawDegrees);
            var facing = new Vector2(x: (0f - MathF.Sin(x: yaw)), y: (0f - MathF.Cos(x: yaw)));

            canvas.Line(color: 0xFF101010u, from: at, thick: true, to: (at + (facing * 12f)));
            canvas.Disc(center: at, color: 0xFF101010u, radius: 6.5f);
            canvas.Disc(center: at, color: 0xFFFFD34Du, radius: 5f);
            legend.Add(item: Mark(kind: "spawn", label: spawn.Id, world: spawn.Position.Value, pixel: at, color: 0xFFFFD34Du));
        }
        foreach (var body in (bodies ?? [])) {
            for (var k = 1; (k < body.Trail.Count); k++) {
                canvas.Line(color: 0xFFE040E0u, from: map.PixelOf(point: body.Trail[(k - 1)]), to: map.PixelOf(point: body.Trail[k]), thick: true);
            }
            var at = map.PixelOf(point: body.Position);
            var yaw = float.DegreesToRadians(degrees: body.YawDegrees);
            var facing = new Vector2(x: (0f - MathF.Sin(x: yaw)), y: (0f - MathF.Cos(x: yaw)));

            canvas.Line(color: 0xFFFFFFFFu, from: at, thick: true, to: (at + (facing * 14f)));
            canvas.Disc(center: at, color: 0xFFFFFFFFu, radius: 7f);
            canvas.Disc(center: at, color: 0xFFE040E0u, radius: 5.5f);
            legend.Add(item: Mark(kind: "body", label: body.Label, world: body.Position, pixel: at, color: 0xFFE040E0u));
        }

        return map;
    }

    private static string Mark(string kind, string label, Vector3 world, Vector2 pixel, uint color) => string.Create(provider: CultureInfo.InvariantCulture,
        handler: $"{kind} {label} world=({world.X:F1}, {world.Y:F1}, {world.Z:F1}) pixel=({pixel.X:F0}, {pixel.Y:F0}) color=#{(color & 0xFFFFFFu):X6}");

    /// <summary>Returns the lowest and highest heights a set of ground heights holds, NaN aside: the ramp a map draws them
    /// across by default.</summary>
    /// <param name="heights">The heights.</param>
    /// <returns>The ramp, or <see langword="null"/> when every height is NaN.</returns>
    public static (float Low, float High)? RampOf(ReadOnlySpan<float> heights) {
        var (low, high) = (float.PositiveInfinity, float.NegativeInfinity);

        foreach (var h in heights) {
            if (float.IsNaN(f: h)) { continue; }
            (low, high) = (MathF.Min(x: low, y: h), MathF.Max(x: high, y: h));
        }

        return (float.IsInfinity(f: low) ? null : (low, high));
    }

    // The ground's paint (WorldMapPaint): its ramp's colour at each column's height, leant to the steep colour where too
    // steep to stand on (past the world's own walkable slope, WorldCollision.MaxSlopeDegrees), shaded by its slope to a
    // light from the north-west, darkened along each contour, and the void colour where no ground answers. A world that
    // authors no walkable slope grounds nothing, so its map marks no ground steep.
    private static void Relief(Canvas canvas, float[] heights, float cell, (float Low, float High)? ramp, GroundPaint palette, float walkableDegrees) {
        var (low, high) = (ramp ?? (RampOf(heights: heights) ?? (0f, 1f)));
        var range = MathF.Max(x: (high - low), y: 0.001f);
        var step = ((palette.Contour > 0f) ? palette.Contour : ((range > 40f) ? 5f : 2f));
        var contours = (palette.Contour >= 0f);
        // A slope past the walkable angle is a normal whose rise is under that angle's cosine: no arc cosine a column.
        var walkable = ((walkableDegrees > 0f) ? MathF.Cos(x: float.DegreesToRadians(degrees: walkableDegrees)) : -1f);
        var (ambient, lit) = ((1f - (0.75f * palette.Relief)), palette.Relief);
        var contour = (1f - palette.ContourShare);

        var (width, height) = (canvas.Width, canvas.Height);

        for (var row = 0; (row < height); row++) {
            for (var column = 0; (column < width); column++) {
                var h = heights[((row * width) + column)];

                if (float.IsNaN(f: h)) { canvas.Set(color: palette.Void, column: column, row: row); continue; }
                var east = At(column: Math.Min(val1: (column + 1), val2: (width - 1)), row: row);
                var west = At(column: Math.Max(val1: (column - 1), val2: 0), row: row);
                var south = At(column: column, row: Math.Min(val1: (row + 1), val2: (height - 1)));
                var north = At(column: column, row: Math.Max(val1: (row - 1), val2: 0));
                var normal = Vector3.Normalize(value: new Vector3(x: ((west - east) / (2f * cell)), y: 1f, z: ((north - south) / (2f * cell))));
                var color = palette.At(value: (palette.Metres ? h : ((h - low) / range)));

                if (normal.Y < walkable) { color = Vector3.Lerp(value1: color, value2: palette.Steep, amount: palette.SteepShare); }
                color *= (ambient + (lit * MathF.Max(x: 0f, y: Vector3.Dot(vector1: normal, vector2: Light))));
                if (contours && ((MathF.Floor(x: (h / step)) != MathF.Floor(x: (east / step))) || (MathF.Floor(x: (h / step)) != MathF.Floor(x: (south / step))))) { color *= contour; }
                canvas.Set(column: column, row: row, color: Pack(color: color));
            }
        }

        float At(int column, int row) {
            var value = heights[((row * canvas.Width) + column)];

            return (float.IsNaN(f: value) ? low : value);
        }
    }
    // A paint with its colours parsed once for a drawing.
    private readonly struct GroundPaint {
        private readonly float[] m_at;
        private readonly Vector3[] m_colors;

        public GroundPaint(WorldMapPaint paint) {
            var ramp = ((paint.Ramp is { Count: >= 2 } authored) ? authored : WorldMapPaint.NeutralRamp);

            m_at = new float[ramp.Count];
            m_colors = new Vector3[ramp.Count];
            for (var index = 0; (index < ramp.Count); index++) { (m_at[index], m_colors[index]) = (ramp[index].At, ColorOf(fallback: WorldMapPaint.NeutralRamp[0].Color, value: ramp[index].Color)); }
            Metres = paint.Metres;
            Steep = ColorOf(fallback: WorldMapPaint.NeutralSteep, value: paint.Steep);
            SteepShare = paint.SteepShare;
            Void = Pack(color: ColorOf(fallback: WorldMapPaint.NeutralVoid, value: paint.Void));
            Contour = paint.Contour;
            ContourShare = paint.ContourShare;
            Relief = paint.Relief;
        }

        public bool Metres { get; }
        public Vector3 Steep { get; }
        public float SteepShare { get; }
        public uint Void { get; }
        public float Contour { get; }
        public float ContourShare { get; }
        public float Relief { get; }

        // The ramp's colour at a value: the first stop's under it, the last stop's over it, blended between.
        public Vector3 At(float value) {
            if (!(value > m_at[0])) { return m_colors[0]; }
            for (var index = 1; (index < m_at.Length); index++) {
                if (value <= m_at[index]) { return Vector3.Lerp(value1: m_colors[(index - 1)], value2: m_colors[index], amount: ((value - m_at[(index - 1)]) / (m_at[index] - m_at[(index - 1)]))); }
            }

            return m_colors[^1];
        }
    }
    // A field lattice row as a blue wash over the relief: none where it reads zero, deep where it reads one.
    private static void TintByField(Canvas canvas, WorldDefinition definition, string field, WorldGroundGrid grid, float[] heights, List<string> legend) {
        var lattices = WorldScatterFields.Lattices(definition: definition);
        var found = false;

        for (var region = 0; (region < definition.FieldRegions.Count); region++) {
            var row = definition.FieldRegions[region].Fields.ToList().FindIndex(match: candidate => string.Equals(a: candidate.Name, b: field, comparisonType: StringComparison.Ordinal));

            if (row < 0) { continue; }
            found = true;
            for (var y = 0; (y < canvas.Height); y++) {
                for (var x = 0; (x < canvas.Width); x++) {
                    var h = heights[((y * canvas.Width) + x)];
                    var point = new FixedVector3(X: FixedQ4816.FromDouble(value: (grid.MinX + ((x + 0.5) * grid.Cell))), Y: FixedQ4816.FromDouble(value: (float.IsNaN(f: h) ? 0f : h)), Z: FixedQ4816.FromDouble(value: (grid.MinZ + ((y + 0.5) * grid.Cell))));

                    if (lattices[region].Lattice.TrySampleBilinear(field: row, value: out var value, worldPosition: in point)) {
                        canvas.Blend(column: x, row: y, color: 0xFFE8A040u, share: (0.65f * Math.Clamp(max: 1f, min: 0f, value: ((float)value))));
                    }
                }
            }
        }
        legend.Add(item: (found ? $"field {field} tinted blue by value" : $"field {field} is no field lattice row of this world"));
    }
    // Every scatter copy in the map's rectangle as a dot its footprint wide (a pixel at least), coloured by prototype.
    private static void DrawScatter(Canvas canvas, WorldDefinition definition, WorldMap map, List<string> legend) {
        if (!WorldScatterGenerator.Declares(definition: definition)) { return; }
        var generator = WorldScatterGenerator.Of(definition: definition);
        var fields = WorldScatterFields.Initial(definition: definition);
        var request = map.Request;
        var box = new FixedAabb(
            Maximum: new FixedVector3(X: FixedQ4816.FromDouble(value: request.MaxX), Y: FixedQ4816.FromDouble(value: request.Top), Z: FixedQ4816.FromDouble(value: request.MaxZ)),
            Minimum: new FixedVector3(X: FixedQ4816.FromDouble(value: request.MinX), Y: FixedQ4816.FromDouble(value: request.Bottom), Z: FixedQ4816.FromDouble(value: request.MinZ))
        );
        var colors = new Dictionary<string, uint>(comparer: StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        foreach (var placement in generator.Placements) {
            var variants = (definition.Placements[placement].Scatter?.Variants ?? []);
            // A cover denser than the map can resolve washes the ground in its colour instead of hiding the relief.
            var spacing = ((definition.Placements[placement].Scatter?.MinSpacing ?? 1f) / map.Cell);
            var share = Math.Clamp(max: 1f, min: 0.08f, value: ((spacing * spacing) / 9f));
            // Each cell is a pure function of the definition, the cell and the fields, so the cells generate at once
            // and draw in the generator's order.
            var keys = new List<WorldScatterCellKey>();

            foreach (var key in generator.CellsTouching(box: in box, placement: placement)) { keys.Add(item: key); }
            var cells = new WorldScatterCell[keys.Count];

            // One cell a partition, on the job pool whose worker draws, or across the runtime's pool for a tool (PoolFork).
            Puck.Abstractions.Jobs.PoolFork.Run(body: index => cells[index] = generator.Generate(fields: fields, key: keys[index]), helpers: (Workers(request: request) - 1), partitions: keys.Count);
            foreach (var cell in cells) {
                foreach (var instance in cell.Instances) {
                    var prototype = ((instance.Variant < variants.Count) ? variants[instance.Variant].PrototypeId : definition.Placements[placement].PrototypeId);

                    if (!colors.TryGetValue(key: prototype, value: out var color)) {
                        color = Palette[(colors.Count % Palette.Length)];
                        colors[prototype] = color;
                    }
                    counts[prototype] = (counts.GetValueOrDefault(key: prototype) + 1);
                    // Half a metre a unit of scale: a copy's own bounds are the generator's conservative reach, far wider
                    // than what it draws.
                    var radius = ((0.5f * ((float)instance.Scale)) / map.Cell);
                    var center = new Vector3(x: ((float)instance.Position.X), y: ((float)instance.Position.Y), z: ((float)instance.Position.Z));

                    canvas.Disc(center: map.PixelOf(point: center), color: color, radius: MathF.Max(x: 0.6f, y: radius), share: share);
                }
            }
        }
        foreach (var (prototype, color) in colors) {
            legend.Add(item: string.Create(provider: CultureInfo.InvariantCulture, handler: $"scatter {prototype} copies={counts[prototype]} color=#{(color & 0xFFFFFFu):X6}"));
        }
    }
    // Each placement that is no scatter, at its origin, as a small white square.
    private static void DrawPlacements(Canvas canvas, WorldDefinition definition, WorldMap map) {
        var frames = definition.PlacementFrames;

        foreach (var placement in definition.Placements) {
            if ((placement.Scatter is not null) || !frames.TryGetValue(key: placement.Id, value: out var frame)) { continue; }
            var at = map.PixelOf(point: frame.Position);

            canvas.Square(center: at, color: 0xFF101010u, half: 2.5f);
            canvas.Square(center: at, color: 0xFFF2F2F2u, half: 1.5f);
        }
    }
    // Each route's path through its posed spawns and walked points.
    private static void DrawRoutes(Canvas canvas, WorldDefinition definition, WorldMap map, List<string> legend) {
        foreach (var route in definition.Routes) {
            Vector2? last = null;

            foreach (var chapter in route.Chapters) {
                foreach (var step in chapter.Steps) {
                    var point = step switch {
                        WorldRouteStep.PoseBody { Point: { } at } => at.Value,
                        WorldRouteStep.PoseBody { Spawn: { } spawn } => WorldDefinitionRows.FindSpawnPoint(id: spawn, spawnPoints: definition.SpawnPoints)?.Position.Value,
                        WorldRouteStep.Go { Point: { } at } => at.Value,
                        _ => ((Vector3?)null),
                    };

                    if (point is not { } next) { continue; }
                    var pixel = map.PixelOf(point: next);

                    if (last is { } from) { canvas.Line(color: 0xFFF08A30u, from: from, thick: true, to: pixel); }
                    canvas.Disc(center: pixel, color: 0xFFF08A30u, radius: 2.5f);
                    last = pixel;
                }
            }
            legend.Add(item: $"route {route.Name} drawn orange");
        }
    }
    // The threads a drawing's forks run on at most off the job pool: the request's, at least one, which the fork's
    // fallback bounds by the processors (PoolFork.Run); on a pool's worker the pool's cap decides.
    private static int Workers(WorldMapRequest request) => Math.Max(val1: 1, val2: request.Workers);
    // A colour as the canvas takes it, 0xFFRRGGBB: also the packed pixel of an image whose bytes run blue, green, red,
    // alpha.
    internal static uint Pack(Vector3 color) =>
        0xFF000000u | (((uint)VectorFunctions.ToUnorm8(value: color.X)) << 16) | (((uint)VectorFunctions.ToUnorm8(value: color.Y)) << 8) | VectorFunctions.ToUnorm8(value: color.Z);
    // One colour channel leant from one value to another by a share in 256ths: the one blend every map pixel takes.
    internal static uint Lean(uint from, uint to, int share) => ((uint)(((int)from) + (((((int)to) - ((int)from)) * share) >> 8)));
    // An authored map colour's red, green and blue. The document's validator has refused a colour that does not parse,
    // so one met here takes the fallback rather than stopping a frame.
    internal static Vector3 ColorOf(string? value, string fallback) {
        var color = HexColor.Parse(fallback: HexColor.Parse(fallback: default, value: fallback), value: value).Rgba;

        return new(x: color.X, y: color.Y, z: color.Z);
    }

    // The pixels a map's marks are drawn on, four bytes each, written from 0xFFRRGGBB colours: a map's own, in red,
    // green, blue, alpha order, or an image's a caller hands it, whose bytes run blue first when it says so. Every mark
    // a map or a map's image draws is drawn here.
    internal sealed class Canvas(int width, int height, byte[]? pixels = null, bool blueFirst = false) {
        // Where a pixel's red and blue bytes lie; green is second and alpha fourth either way.
        private readonly int m_red = (blueFirst ? 2 : 0);
        private readonly int m_blue = (blueFirst ? 0 : 2);

        public int Width { get; } = width;
        public int Height { get; } = height;
        public byte[] Pixels { get; } = (pixels ?? new byte[((width * height) * 4)]);

        public void Set(int column, int row, uint color) {
            if ((((uint)column) >= ((uint)Width)) || (((uint)row) >= ((uint)Height))) { return; }
            var at = (((row * Width) + column) * 4);

            (Pixels[(at + m_red)], Pixels[(at + 1)], Pixels[(at + m_blue)], Pixels[(at + 3)]) = (((byte)(color >> 16)), ((byte)(color >> 8)), ((byte)color), 0xFF);
        }
        public void Blend(int column, int row, uint color, float share) {
            if ((((uint)column) >= ((uint)Width)) || (((uint)row) >= ((uint)Height)) || (share <= 0f)) { return; }
            var at = (((row * Width) + column) * 4);
            var part = ((int)MathF.Round(x: (MathF.Min(x: share, y: 1f) * 256f)));

            Pixels[(at + m_red)] = ((byte)Lean(from: Pixels[(at + m_red)], share: part, to: ((color >> 16) & 0xFFu)));
            Pixels[(at + 1)] = ((byte)Lean(from: Pixels[(at + 1)], share: part, to: ((color >> 8) & 0xFFu)));
            Pixels[(at + m_blue)] = ((byte)Lean(from: Pixels[(at + m_blue)], share: part, to: (color & 0xFFu)));
            Pixels[(at + 3)] = 0xFF;
        }
        public void Disc(Vector2 center, uint color, float radius, float share = 1f) {
            var reach = ((int)MathF.Ceiling(x: radius));

            for (var dy = -reach; (dy <= reach); dy++) {
                for (var dx = -reach; (dx <= reach); dx++) {
                    var distance = new Vector2(x: (((MathF.Floor(x: center.X) + dx) + 0.5f) - center.X), y: (((MathF.Floor(x: center.Y) + dy) + 0.5f) - center.Y)).Length();

                    if (distance <= (radius + 0.5f)) { Blend(column: (((int)MathF.Floor(x: center.X)) + dx), row: (((int)MathF.Floor(x: center.Y)) + dy), color: color, share: (share * Math.Clamp(max: 1f, min: 0f, value: ((radius + 0.5f) - distance)))); }
                }
            }
        }
        public void Square(Vector2 center, uint color, float half) {
            for (var row = ((int)MathF.Floor(x: (center.Y - half))); (row <= ((int)MathF.Floor(x: (center.Y + half)))); row++) {
                for (var column = ((int)MathF.Floor(x: (center.X - half))); (column <= ((int)MathF.Floor(x: (center.X + half)))); column++) { Set(color: color, column: column, row: row); }
            }
        }
        public void Line(Vector2 from, Vector2 to, uint color, bool thick = false) {
            var steps = ((int)MathF.Ceiling(x: MathF.Max(x: MathF.Abs(x: (to.X - from.X)), y: MathF.Abs(x: (to.Y - from.Y)))));

            for (var k = 0; (k <= steps); k++) {
                var at = Vector2.Lerp(amount: ((steps == 0) ? 0f : (((float)k) / steps)), value1: from, value2: to);

                if (thick) { Disc(center: at, color: color, radius: 1f); } else { Set(column: ((int)MathF.Floor(x: at.X)), row: ((int)MathF.Floor(x: at.Y)), color: color); }
            }
        }
    }
}
