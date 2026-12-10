using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

using Puck.Abstractions.Sources;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>
/// The <c>worldMap</c> producer: a player's minimap over the one map product (<see cref="WorldMap"/>). It derives only
/// the ground round the body (<see cref="WorldGroundHeights"/>): a window of the world's ground lattice that holds what
/// the map shows and a tile's margin on every side, at the column edge its settings ask (<see cref="WorldMapSettings.CellOf"/>),
/// on a few workers beside the frame, nearest the body first, drawn again as tiles land. When the body walks near the
/// window's edge, a window round it takes its place, reading every tile it shares with the last from the process's own
/// tiles; when the solid field changes, only the tiles whose part of it changed are derived again. A tile a player's
/// package carries prewarmed, or an earlier run derived, is read back. The feed's image is the part of the drawn window
/// round its centre (its body, or a fixed centre its settings name), north up, flooded below a level a state value
/// gives, with the live bodies its dots admit marked over it. It is painted again only when what it shows changed, so
/// a still minimap costs a few comparisons a frame, a moving one a crop and a few dots, and neither a second view of
/// the world. How the ground, the flood and the dots look is the settings' (<see cref="WorldMapPaint"/>,
/// <see cref="WorldMapLevel"/>, <see cref="WorldMapDots"/>), each with a neutral default. Ground not yet derived shows
/// the paint's void colour, and a ramp in shares runs across the heights of the first window the field filled, so
/// moving does not shift its colours.
/// </summary>
/// <param name="client">The presentation client whose definition, query field and bodies the map reads.</param>
public sealed class WorldMapProducer(WorldClient client) : IWorldImageProducer {
    private const int BytesPerPixel = 4;
    // The places a player package prewarms each map's ground over: the spawn points with room to walk out.
    private const float PreparedMargin = 120f;
    // The height below which no column's search looks for ground.
    private const float Bottom = -100f;

    // How often the map is drawn again while tiles land.
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(milliseconds: 250);

    private readonly Lock m_gate = new();
    // One window for each column edge, top and marks the feeds ask: feeds that ask alike share it and its drawing.
    private readonly Dictionary<WindowKey, Window> m_windows = [];

    /// <inheritdoc/>
    public ImageContentClass Content => ImageContentClass.Presentation;
    /// <inheritdoc/>
    public string Id => WorldImageProducerSettings.WorldMapId;
    /// <inheritdoc/>
    public ImageSourceTransport Transport => ImageSourceTransport.Uploaded;

    /// <summary>Returns the settings of every map a world shows: each screen source or magazine entry, and each HUD frame
    /// candidate, naming this producer whose settings bind.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The settings, in the order the world names them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldMapSettings> ShownIn(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        IEnumerable<WorldScreenSource?> sources = [
            .. definition.Screens.SelectMany(selector: static screen => ((IEnumerable<WorldScreenSource?>)[screen.Source, .. (screen.Magazine?.Entries ?? [])])),
            .. definition.Hud.Panels.SelectMany(selector: static panel => panel.Elements.SelectMany(selector: static element => element.FrameCandidates.Select(selector: static candidate => ((WorldScreenSource?)candidate.Source)))),
        ];

        return [.. sources.OfType<WorldScreenSource.Producer>()
            .Where(predicate: static producer => string.Equals(a: producer.Id, b: WorldImageProducerSettings.WorldMapId, comparisonType: StringComparison.Ordinal))
            .Select(selector: static producer => WorldImageProducerSettings.Bind<WorldMapSettings>(producer: producer).Value)
            .OfType<WorldMapSettings>()];
    }
    /// <summary>Returns the paint a world's own maps wear: the first map it shows that sets one, so a tool that draws the
    /// world from above (<c>puck map</c>, <c>world.map</c>) draws it as the world does.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The paint, or <see langword="null"/> when the world shows no map or none sets a paint, which draws the
    /// neutral relief.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldMapPaint? PaintIn(WorldDefinition definition) => ShownIn(definition: definition).Select(selector: static settings => settings.Paint).FirstOrDefault(predicate: static paint => paint is not null);
    /// <summary>Returns the window of the ground lattice a player package prewarms for a map a world shows: the world's
    /// places (its spawn points) with room to walk out, at the map's column edge and top.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="settings">The map's settings.</param>
    /// <returns>The window.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static WorldGroundGrid PreparedWindow(WorldDefinition definition, WorldMapSettings settings) {
        ArgumentNullException.ThrowIfNull(argument: settings);

        var extent = WorldMap.ExtentOf(cameras: [], definition: definition, least: 160f, margin: PreparedMargin);

        return WorldGroundGrid.Aligned(bottom: Bottom, cell: settings.CellOf(), maxX: extent.MaxX, maxZ: extent.MaxZ, minX: extent.MinX, minZ: extent.MinZ, top: settings.Top);
    }
    /// <inheritdoc/>
    public bool TryOpen(WorldScreenSource.Producer source, out IWorldImageFeed? feed, out string? fault) {
        ArgumentNullException.ThrowIfNull(argument: source);
        var (settings, refusal) = WorldImageProducerSettings.Bind<WorldMapSettings>(producer: source);

        if ((settings is null) || (settings.Width <= 0) || (settings.Height <= 0) || !(settings.Span > 0f)) {
            feed = null;
            fault = (refusal ?? "a world map with no pixels or no span");

            return false;
        }
        feed = new Feed(owner: this, settings: settings);
        fault = null;

        return true;
    }

    // The drawn window round a focus for one map's settings; null while the client holds no field yet or before the
    // window's first tiles land. A new field, or a focus near the window's edge, starts a window round the focus and stops
    // the derivation of the one before (WorldGroundWindow); the map already drawn stands until the new window's first
    // drawing. A derivation that failed is kept as the feeds' fault until the next window.
    private WorldMap? MapNow(WorldMapSettings settings, Vector3 focus, out string? fault) {
        var key = new WindowKey(Cell: settings.CellOf(), Marks: MarksOf(settings: settings), Paint: settings.Paint, Top: settings.Top);

        lock (m_gate) {
            if (!m_windows.TryGetValue(key: key, value: out var window)) {
                var made = new Window();

                made.Landed = (heights, cancel) => Landed(cancel: cancel, heights: heights, key: key, window: made);
                window = made;
                m_windows.Add(key: key, value: window);
            }
            if (client.StaticField is { } field) {
                // What the map shows round the body, each way, and a tile's room past it; a window round the body takes
                // its place once the body has walked half a tile.
                var tile = (WorldGroundHeights.TileColumns * key.Cell);
                var reach = new WorldGroundReach(Bottom: Bottom, Cell: key.Cell, Top: key.Top,
                    Reach: ((MathF.Max(x: settings.Span, y: ((settings.Span * settings.Height) / Math.Max(val1: 1, val2: settings.Width))) / 2f) + tile), Slack: (tile / 2f));
                var fresh = !ReferenceEquals(objA: field, objB: window.Ground.Field);

                window.Definition = client.Definition;
                if (window.Ground.Follow(field: field, focus: focus, landed: window.Landed!, reach: reach)) {
                    window.Drawn = Stopwatch.GetTimestamp();
                    // A new field draws its colours afresh.
                    if (fresh) { window.Ramp = null; }
                }
            }
            fault = ((window.Ground.Fault is { } failure) ? $"the world map could not be drawn: {failure}" : null);

            return window.Map;
        }
    }
    // Draws a window's ground as its tiles land, at most every RedrawInterval, and once when the last has. The first
    // window a field fills fixes the colours' heights.
    private void Landed(Window window, WindowKey key, WorldGroundHeights heights, CancellationToken cancel) {
        var grid = heights.Grid;
        var request = new WorldMapRequest(Marks: key.Marks, MaxX: (grid.MinX + (grid.Width * grid.Cell)), MaxZ: (grid.MinZ + (grid.Height * grid.Cell)), MinX: grid.MinX, MinZ: grid.MinZ, Paint: key.Paint, Scatter: false, Top: key.Top);
        (float Low, float High)? ramp;
        WorldDefinition? definition;

        if (!heights.Complete) {
            var last = Interlocked.Read(location: ref window.Drawn);

            if ((Stopwatch.GetElapsedTime(startingTimestamp: last) < RedrawInterval) || (Interlocked.CompareExchange(comparand: last, location1: ref window.Drawn, value: Stopwatch.GetTimestamp()) != last)) { return; }
        }
        lock (m_gate) {
            if (cancel.IsCancellationRequested) { return; }
            if (heights.Complete) { window.Ramp ??= WorldMap.RampOf(heights: heights.Heights); }
            ramp = window.Ramp;
            definition = window.Definition;
        }
        if (definition is null) { return; }

        var map = WorldMap.Draw(cameras: [], definition: definition, ground: heights, ramp: ramp, request: request);

        lock (m_gate) {
            if (!cancel.IsCancellationRequested) { window.Map = map; }
        }
    }
    private static WorldMapMarks MarksOf(WorldMapSettings settings) {
        var marks = WorldMapMarks.None;

        foreach (var mark in (settings.Marks ?? [])) {
            marks |= mark switch {
                "spawns" => WorldMapMarks.Spawns,
                "placements" => WorldMapMarks.Placements,
                "routes" => WorldMapMarks.Routes,
                _ => WorldMapMarks.None,
            };
        }

        return marks;
    }

    // What a window is shared by: the column edge, top and marks of the feeds that read it.
    private readonly record struct WindowKey(float Cell, float Top, WorldMapMarks Marks, WorldMapPaint? Paint);
    // One window's state: the ground window it follows and what its landings call, when its drawing was last started
    // (a Stopwatch timestamp, exchanged between the derivation's threads), and, guarded by the producer's gate, the
    // definition its marks are drawn from, its latest drawing and the heights its colours run across.
    private sealed class Window {
        public readonly WorldGroundWindow Ground = new();
        public Action<WorldGroundHeights, CancellationToken>? Landed;
        public long Drawn;
        public WorldDefinition? Definition;
        public WorldMap? Map;
        public (float Low, float High)? Ramp;
    }
    // One minimap: its pixels, written for every tick its source instance converts.
    private sealed class Feed(WorldMapProducer owner, WorldMapSettings settings) : WorldBgraUploadFeed(
        content: ImageContentClass.Presentation,
        cadence: ImageSourceCadence.Tick,
        height: settings.Height,
        producer: WorldImageProducerSettings.WorldMapId,
        width: settings.Width
    ) {
        // The slot of a body whose cell in the dots' row has not been looked up yet.
        private const int Unread = -2;
        // The ring round the map's own body and the line of its heading.
        private const uint Ring = 0xFFFFFFFFu;

        private readonly WorldMapProducer m_owner = owner;
        private readonly WorldMapSettings m_settings = settings;
        // The state the image reads: the dots' row and the level's source.
        private readonly WorldStateLease m_reads = new();
        private readonly int[] m_columns = new int[settings.Width];
        private readonly uint[] m_dotColors = [.. ((settings.Dots?.Colors is { Count: > 0 } colors) ? colors : [WorldMapDots.NeutralColor]).Select(selector: static color => Bgra(color: color, fallback: WorldMapDots.NeutralColor))];
        private readonly float m_dotRadius = (settings.Dots ?? WorldMapDots.Neutral).Radius;
        private readonly uint m_flood = Bgra(color: settings.Level?.Color, fallback: WorldMapPaint.NeutralVoid);
        // The level's share in 256ths.
        private readonly int m_floodShare = ((int)MathF.Round(x: (Math.Clamp(max: 1f, min: 0f, value: (settings.Level?.Share ?? 1f)) * 256f)));
        private readonly uint m_void = Bgra(color: settings.Paint?.Void, fallback: WorldMapPaint.NeutralVoid);

        private int[] m_dotSlots = [];
        // What the pixels hold: nothing but the void colour, or a drawing and the signature of what was marked over it.
        private bool m_blank;
        private WorldMap? m_shown;
        private int m_painted;
        private string? m_fault;

        public override string? Fault => m_fault;

        protected override bool Paint(ulong tick) {
            var centre = ((m_settings.Center is { Count: 2 } set) ? new Vector3(x: set[0], y: 0f, z: set[1]) : m_owner.Client.Position(index: m_settings.Body));
            var map = m_owner.MapNow(fault: out m_fault, focus: centre, settings: m_settings);

            return Draw(centre: centre, map: map);
        }
        /// <inheritdoc/>
        protected override void Dispose(bool disposing) {
            if (disposing) { m_reads.Release(); }
        }

        // The image: the part of the drawn window round the centre, the nearest map column to each image pixel and its
        // ground flooded where it lies under the level, then each live body the dots admit and the map's own body as a
        // ringed dot with its heading. It is painted again only when something it shows changed: the drawing, the
        // columns under its corner (by a quarter column), the level (by a centimetre) or a mark (by a pixel).
        private bool Draw(WorldMap? map, Vector3 centre) {
            var (width, height) = (m_settings.Width, m_settings.Height);
            var client = m_owner.Client;
            var target = MemoryMarshal.Cast<byte, uint>(span: Pixels.AsSpan());

            if (map is null) {
                if (m_blank) { return false; }
                target.Fill(value: m_void);
                (m_blank, m_shown) = (true, null);

                return true;
            }
            if (!ReferenceEquals(objA: m_reads.Mirror, objB: client.StateMirror)) {
                m_reads.Bind(bodyIndex: -1, mirror: client.StateMirror);
                Array.Fill(array: m_dotSlots, value: Unread);
            }

            var metres = (m_settings.Span / width);
            var step = (metres / map.Cell);
            var corner = map.PixelOf(point: new Vector3(x: (centre.X - ((width / 2f) * metres)), y: 0f, z: (centre.Z - ((height / 2f) * metres))));
            var level = (((m_settings.Level is { } flood) && m_reads.TryNumber(reference: flood.Source, truth: false, value: out var read)) ? read : float.NegativeInfinity);
            var viewer = ((m_settings.Dots ?? WorldMapDots.Neutral).Viewer == WorldMapDots.Arrow);
            var signature = new HashCode();

            signature.Add(value: MathF.Floor(x: (corner.X * 4f)));
            signature.Add(value: MathF.Floor(x: (corner.Y * 4f)));
            signature.Add(value: MathF.Round(x: (level * 100f)));
            for (var index = 0; (index < client.EntityCapacity); index++) {
                if (!client.IsActive(index: index)) { continue; }
                var own = (index == m_settings.Body);
                var group = GroupOf(index: index);

                if (own ? !viewer : (group < 0)) { continue; }
                var at = Place(centre: centre, metres: metres, point: client.Position(index: index));

                signature.Add(value: index);
                signature.Add(value: group);
                signature.Add(value: ((int)MathF.Floor(x: at.X)));
                signature.Add(value: ((int)MathF.Floor(x: at.Y)));
                if (own) { signature.Add(value: ((int)MathF.Round(x: (Heading(index: index) * 64f)))); }
            }

            var painted = signature.ToHashCode();

            if (ReferenceEquals(objA: map, objB: m_shown) && (painted == m_painted)) { return false; }
            (m_blank, m_shown, m_painted) = (false, map, painted);

            var source = MemoryMarshal.Cast<byte, uint>(span: map.Rgba.AsSpan());
            var heights = map.Ground.Heights;
            var columns = m_columns;

            for (var x = 0; (x < width); x++) {
                var column = ((int)MathF.Floor(x: (corner.X + (x * step))));

                columns[x] = ((((uint)column) < ((uint)map.Width)) ? column : -1);
            }
            for (var y = 0; (y < height); y++) {
                var row = ((int)MathF.Floor(x: (corner.Y + (y * step))));
                var line = target.Slice(start: (y * width), length: width);

                if (((uint)row) >= ((uint)map.Height)) {
                    line.Fill(value: m_void);
                    continue;
                }
                var from = (row * map.Width);

                for (var x = 0; (x < width); x++) {
                    var column = columns[x];

                    if (column < 0) {
                        line[x] = m_void;
                        continue;
                    }
                    // The map's texel is red, green, blue, alpha in memory; the image's is blue, green, red, alpha.
                    var texel = source[(from + column)];
                    var pixel = ((texel & 0xFF00FF00u) | ((texel & 0xFFu) << 16) | ((texel >> 16) & 0xFFu));

                    line[x] = ((heights[(from + column)] < level) ? Flooded(pixel: pixel) : pixel);
                }
            }
            for (var index = 0; (index < client.EntityCapacity); index++) {
                if ((index == m_settings.Body) || !client.IsActive(index: index)) { continue; }
                var group = GroupOf(index: index);

                if (group < 0) { continue; }
                var other = client.Position(index: index);

                var at = Place(centre: centre, metres: metres, point: other);

                Dot(color: m_dotColors[group], radius: m_dotRadius, target: target, x: at.X, y: at.Y);
            }
            if (viewer && client.IsActive(index: m_settings.Body)) {
                var at = Place(centre: centre, metres: metres, point: client.Position(index: m_settings.Body));
                var turn = Heading(index: m_settings.Body);
                var heading = new Vector2(x: MathF.Sin(x: turn), y: -MathF.Cos(x: turn));

                for (var along = 0f; (along <= 10f); along += 0.5f) { Dot(color: Ring, radius: 1.5f, target: target, x: (at.X + (heading.X * along)), y: (at.Y + (heading.Y * along))); }
                Dot(color: Ring, radius: (m_dotRadius + 2f), target: target, x: at.X, y: at.Y);
                Dot(color: m_dotColors[Math.Max(val1: 0, val2: GroupOf(index: m_settings.Body))], radius: (m_dotRadius + 0.5f), target: target, x: at.X, y: at.Y);
            }

            return true;
        }
        // Where a world point lies in the image, in pixels from its top-left corner.
        private Vector2 Place(Vector3 point, Vector3 centre, float metres) =>
            new(x: (((point.X - centre.X) / metres) + (m_settings.Width / 2f)), y: (((point.Z - centre.Z) / metres) + (m_settings.Height / 2f)));
        // A body's heading in radians clockwise from north (-Z), as the image turns.
        private float Heading(int index) {
            var forward = Vector3.Transform(rotation: m_owner.Client.Orientation(index: index), value: -Vector3.UnitZ);

            return MathF.Atan2(y: forward.X, x: -forward.Z);
        }
        // The colour a body's dot takes, as an index of the dots' colours, or -1 when the dots leave it off the map: its
        // number in the dots' row, read at the cell its index keys. Each body's slot is found once and kept.
        private int GroupOf(int index) {
            if (m_settings.Dots?.Row is not { } row) { return 0; }
            if (index >= m_dotSlots.Length) {
                var held = m_dotSlots.Length;

                Array.Resize(array: ref m_dotSlots, newSize: Math.Max(val1: (index + 1), val2: (held * 2)));
                Array.Fill(array: m_dotSlots, count: (m_dotSlots.Length - held), startIndex: held, value: Unread);
            }
            if (m_dotSlots[index] == Unread) {
                var key = index.ToString(provider: CultureInfo.InvariantCulture);

                m_dotSlots[index] = m_reads.Slot(key: key, row: row, source: $"{row}.{key}", target: true);
            }

            return ((m_reads.TryNumber(slot: m_dotSlots[index], value: out var number) && (number >= 0.5f))
                ? (Math.Min(val1: ((int)MathF.Round(x: number)), val2: m_dotColors.Length) - 1)
                : -1
            );
        }
        // A pixel of ground under the level, leant to the level's colour by its share.
        private uint Flooded(uint pixel) {
            var share = m_floodShare;
            var blue = Lean(from: (pixel & 0xFFu), to: (m_flood & 0xFFu));
            var green = Lean(from: ((pixel >> 8) & 0xFFu), to: ((m_flood >> 8) & 0xFFu));
            var red = Lean(from: ((pixel >> 16) & 0xFFu), to: ((m_flood >> 16) & 0xFFu));

            return (0xFF000000u | (red << 16) | (green << 8) | blue);

            uint Lean(uint from, uint to) => ((uint)(((int)from) + (((((int)to) - ((int)from)) * share) >> 8)));
        }
        private void Dot(Span<uint> target, float x, float y, float radius, uint color) {
            var reach = ((int)MathF.Ceiling(x: radius));
            var (centreX, centreY) = (((int)MathF.Floor(x: x)), ((int)MathF.Floor(x: y)));

            for (var dy = -reach; (dy <= reach); dy++) {
                var row = (centreY + dy);

                if (((uint)row) >= ((uint)m_settings.Height)) { continue; }
                for (var dx = -reach; (dx <= reach); dx++) {
                    var column = (centreX + dx);

                    if ((((uint)column) >= ((uint)m_settings.Width)) || (((dx * dx) + (dy * dy)) > (radius * radius))) { continue; }
                    target[((row * m_settings.Width) + column)] = color;
                }
            }
        }
        // A colour as the image's pixels hold it: blue, green, red, alpha in memory.
        private static uint Bgra(string? color, string fallback) {
            var parsed = HexColor.Parse(fallback: HexColor.Parse(fallback: default, value: fallback), value: color).Rgba;

            return (0xFF000000u | (Byte(share: parsed.X) << 16) | (Byte(share: parsed.Y) << 8) | Byte(share: parsed.Z));

            static uint Byte(float share) => ((uint)Math.Clamp(value: MathF.Round(x: (share * 255f)), min: 0f, max: 255f));
        }
    }

    // The client, for the feeds this producer opens.
    private WorldClient Client => client;
}
