using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

using Puck.Abstractions.Sources;

namespace Puck.World.Client;

/// <summary>
/// The <c>worldMap</c> producer: a player's minimap over the one map product (<see cref="WorldMap"/>). It derives only
/// the ground round the map's centre (<see cref="WorldGroundHeights"/>): a window of the world's ground lattice that
/// holds what the map shows and a tile's margin on every side, at the column edge its settings ask
/// (<see cref="WorldMapSettings.CellOf"/>), as a background job on the presentation's pool, nearest the centre first,
/// drawn again as tiles land. When the centre moves near the window's edge, a window round it takes its place, reading every tile it
/// shares with the last from the process's own tiles; when the solid field changes, only the tiles whose part of it
/// changed are derived again. A tile a player's package carries prewarmed, or an earlier run derived, is read back.
/// Feeds that ask for the same ground drawn alike share one window, which goes with the last of them. The feed's image
/// is the part of the drawn window round its centre (its body, or a fixed centre its settings name), north up, flooded
/// below a level a state value gives, with the live bodies its dots admit marked over it. It is painted again only when
/// what it shows changed, so a still minimap costs a comparison of what it would show, a moving one a crop and a few
/// dots, and neither a second view of the world. How the ground, the flood and the dots look is the settings'
/// (<see cref="WorldMapPaint"/>, <see cref="WorldMapLevel"/>, <see cref="WorldMapDots"/>), each with a neutral default.
/// Ground not yet derived shows the paint's void colour, and a ramp in shares runs across the heights of the first
/// window the field filled, so moving does not shift its colours.
/// </summary>
/// <param name="client">The presentation client whose definition, query field and bodies the map reads.</param>
/// <param name="jobs">The pool the windows' ground is derived and drawn on (<see cref="WorldGroundWindow"/>), or
/// <see langword="null"/> for the process's offline pool.</param>
public sealed class WorldMapProducer(WorldClient client, Puck.Hosting.Jobs.JobPool? jobs = null) : IWorldImageProducer {
    // The places a player package prewarms each map's ground over: the spawn points with room to walk out.
    private const float PreparedMargin = 120f;
    // The height below which no column's search looks for ground.
    private const float Bottom = -100f;

    // How often the map is drawn again while tiles land.
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(milliseconds: 250);

    private readonly Lock m_gate = new();
    // The windows the open feeds read, by what each asks.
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

    // The window a map's settings read, held for a feed until the feed hands it back.
    private Window Acquire(WorldMapSettings settings) {
        var cell = settings.CellOf();
        var centre = ((settings.Center is { Count: 2 } set) ? new Vector2(x: set[0], y: set[1]) : ((Vector2?)null));
        var key = new WindowKey(
            Body: ((centre is null) ? settings.Body : -1),
            Cell: cell,
            Center: (centre ?? default),
            Marks: MarksOf(settings: settings),
            Paint: settings.Paint,
            // What the map shows round its centre, each way, and a tile's room past it.
            Reach: ((MathF.Max(x: settings.Span, y: ((settings.Span * settings.Height) / Math.Max(val1: 1, val2: settings.Width))) / 2f) + (WorldGroundHeights.TileColumns * cell)),
            Top: settings.Top
        );

        lock (m_gate) {
            if (!m_windows.TryGetValue(key: key, value: out var window)) {
                var made = new Window(key: key, jobs: jobs);

                // Asked under the gate as a window starts: the definition and the colours' heights as they stand then.
                made.Drawer = () => Drawer(definition: client.Definition, key: made.Key, ramp: made.Ramp);
                window = made;
                m_windows.Add(key: key, value: window);
            }
            window.Feeds++;

            return window;
        }
    }
    // Hands a feed's window back. The last feed to leave stops its derivation and drops its drawing.
    private void Release(Window window) {
        lock (m_gate) {
            if (--window.Feeds > 0) { return; }
            _ = m_windows.Remove(key: window.Key);
            window.Ground.Dispose();
        }
    }
    // A window's drawing round a focus; null while the client holds no field yet or before the window's first tiles
    // land. The install point of the window's drawings: following the focus lands what its derivation drew since
    // (WorldGroundWindow.Follow). A new field, or a focus near the window's edge, starts a window round the focus and
    // cancels the derivation of the one before; the map already drawn stands until the new window's first drawing. A
    // derivation that failed is kept as the feeds' fault until the next window. The first window a field fills fixes
    // the colours' heights, once its last tile has landed and been drawn.
    private WorldMap? MapNow(Window window, Vector3 focus, out string? fault) {
        lock (m_gate) {
            using var fieldRead = client.StaticField;
            if (fieldRead.Field is { } field) {
                var key = window.Key;
                // A window round the focus takes this one's place once the focus has walked half a tile.
                var reach = new WorldGroundReach(Bottom: Bottom, Cell: key.Cell, Top: key.Top, Reach: key.Reach, Slack: ((WorldGroundHeights.TileColumns * key.Cell) / 2f));
                // A new field, which starts a window, draws its colours afresh.
                if (!ReferenceEquals(objA: field, objB: window.Ground.Field)) { window.Ramp = null; }
                _ = window.Ground.Follow(drawer: window.Drawer!, field: field, focus: focus, reach: reach);
                if ((window.Ramp is null) && (window.Ground is { Drawing: not null, Heights: { Complete: true } heights })) {
                    window.Ramp = WorldMap.RampOf(heights: heights.Heights);
                }
            }
            fault = ((window.Ground.Fault is { } failure) ? $"the world map could not be drawn: {failure}" : null);

            return window.Ground.Drawing;
        }
    }
    // What a new window's derivation draws its ground with, on the pool's worker as its tiles land: at most every
    // RedrawInterval, and once when the last has, with the colours' heights the field fixed, or for a field's first
    // window the heights it filled. It reads only what it was handed, never the producer's state.
    private static Func<WorldGroundHeights, WorldMap?> Drawer(WorldDefinition definition, WindowKey key, (float Low, float High)? ramp) {
        var drawn = Stopwatch.GetTimestamp();

        return heights => {
            if (!heights.Complete) {
                if (Stopwatch.GetElapsedTime(startingTimestamp: drawn) < RedrawInterval) { return null; }
                drawn = Stopwatch.GetTimestamp();
            }

            var grid = heights.Grid;
            var request = new WorldMapRequest(Marks: key.Marks, MaxX: (grid.MinX + (grid.Width * grid.Cell)), MaxZ: (grid.MinZ + (grid.Height * grid.Cell)), MinX: grid.MinX, MinZ: grid.MinZ, Paint: key.Paint, Scatter: false, Top: key.Top);

            return WorldMap.Draw(cameras: [], definition: definition, ground: heights, ramp: (heights.Complete ? (ramp ?? WorldMap.RampOf(heights: heights.Heights)) : ramp), request: request);
        };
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

    // What a window is shared by. The ground the feeds that read it ask: its column edge and top, how far it reaches,
    // and what it follows, a body (by index) or, when Body is -1, a fixed centre. And how it is drawn: its marks and
    // its paint, which compares by value, so a document installed again finds the window it had.
    private readonly record struct WindowKey(float Cell, float Top, float Reach, int Body, Vector2 Center, WorldMapMarks Marks, WorldMapPaint? Paint);
    // One window's state: the ground window it follows, which holds its latest drawing, and what makes a new window's
    // drawer, and, guarded by the producer's gate, how many feeds hold it and the heights its colours run across.
    private sealed class Window(WindowKey key, Puck.Hosting.Jobs.JobPool? jobs) {
        public readonly WorldGroundWindow Ground = new(jobs: jobs);
        public readonly WindowKey Key = key;
        public Func<Func<WorldGroundHeights, WorldMap?>>? Drawer;
        public int Feeds;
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
        // The ring round the map's own body and the line of its heading.
        private const uint Ring = 0xFFFFFFFFu;
        // How long the line of the viewer's heading is, in image pixels.
        private const float HeadingLength = 10f;
        // The steps to the radian a heading is drawn at.
        private const float HeadingSteps = 64f;

        // A mark the image shows: the pixel it falls in, its colour as an index of the dots' colours, and, for the map's
        // own body, its heading in HeadingSteps to the radian.
        private readonly record struct Mark(int X, int Y, int Colour, bool Viewer, int Heading);

        private readonly WorldMapProducer m_owner = owner;
        private readonly WorldMapSettings m_settings = settings;
        // The state the image reads: the dots' row and the level's source.
        private readonly WorldStateLease m_reads = new();
        private readonly uint[] m_dotColors = [.. ((settings.Dots?.Colors is { Count: > 0 } colors) ? colors : [WorldMapDots.NeutralColor]).Select(selector: static color => Colour(color: color, fallback: WorldMapDots.NeutralColor))];
        private readonly float m_dotRadius = (settings.Dots ?? WorldMapDots.Neutral).Radius;
        private readonly uint m_flood = Colour(color: settings.Level?.Color, fallback: WorldMapPaint.NeutralVoid);
        // The level's share in 256ths.
        private readonly int m_floodShare = ((int)MathF.Round(x: (Math.Clamp(max: 1f, min: 0f, value: (settings.Level?.Share ?? 1f)) * 256f)));
        private readonly uint m_void = Colour(color: settings.Paint?.Void, fallback: WorldMapPaint.NeutralVoid);

        // What the image shows, as last painted and as this frame asks: the map column each image column reads and the
        // map row each image row reads (-1 outside the map), the level and the marks. The image is painted from exactly
        // these and painted again only when one of them differs, so records that compare equal are equal images.
        private int[] m_columns = new int[settings.Width];
        private int[] m_columnsAsked = new int[settings.Width];
        private int[] m_rows = new int[settings.Height];
        private int[] m_rowsAsked = new int[settings.Height];
        private Mark[] m_marks = [];
        private Mark[] m_marksAsked = [];
        private int m_markCount;
        private float m_level;
        // The drawing the pixels were cropped from; null while they hold nothing but the void colour.
        private WorldMap? m_shown;
        private bool m_blank;

        // Each body's key in the dots' row and the reference that names its cell, spelled once. The slot itself is the
        // lease's to keep: it hands its slots back when the mirror installs a document.
        private (string Key, string Reference)[] m_dotCells = [];
        private Window? m_window = owner.Acquire(settings: settings);
        private WorldMap.Canvas? m_canvas;
        private string? m_fault;

        public override string? Fault => m_fault;

        protected override bool Paint(ulong tick) {
            if (m_window is not { } window) { return false; }
            var centre = ((window.Key.Body < 0) ? new Vector3(x: window.Key.Center.X, y: 0f, z: window.Key.Center.Y) : m_owner.Client.Position(index: window.Key.Body));
            var map = m_owner.MapNow(fault: out m_fault, focus: centre, window: window);

            return Draw(centre: centre, map: map);
        }
        /// <inheritdoc/>
        protected override void Dispose(bool disposing) {
            if (!disposing) { return; }
            m_reads.Release();
            if (Interlocked.Exchange(location1: ref m_window, value: null) is { } window) { m_owner.Release(window: window); }
        }

        // The image: the part of the drawn window round the centre, the nearest map column to each image pixel and its
        // ground flooded where it lies under the level (read to the centimetre), then each mark.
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
            // A reference keyed by $body reads the map's own body's cell.
            if (!ReferenceEquals(objA: m_reads.Mirror, objB: client.StateMirror)) { m_reads.Bind(bodyIndex: m_settings.Body, mirror: client.StateMirror); }

            var metres = (m_settings.Span / width);
            var step = (metres / map.Cell);
            var corner = map.PixelOf(point: new Vector3(x: (centre.X - ((width / 2f) * metres)), y: 0f, z: (centre.Z - ((height / 2f) * metres))));
            var (columns, rows) = (m_columnsAsked, m_rowsAsked);

            for (var x = 0; (x < width); x++) {
                var column = ((int)MathF.Floor(x: (corner.X + (x * step))));

                columns[x] = ((((uint)column) < ((uint)map.Width)) ? column : -1);
            }
            for (var y = 0; (y < height); y++) {
                var row = ((int)MathF.Floor(x: (corner.Y + (y * step))));

                rows[y] = ((((uint)row) < ((uint)map.Height)) ? row : -1);
            }

            var level = (((m_settings.Level is { } flood) && m_reads.TryNumber(reference: flood.Source, truth: false, value: out var read) && float.IsFinite(f: read))
                ? (MathF.Round(x: (read * 100f)) / 100f)
                : float.NegativeInfinity
            );
            var count = Gather(centre: centre, metres: metres);

            if (ReferenceEquals(objA: map, objB: m_shown) && (level == m_level) && columns.AsSpan().SequenceEqual(other: m_columns) && rows.AsSpan().SequenceEqual(other: m_rows) &&
                m_marksAsked.AsSpan(start: 0, length: count).SequenceEqual(other: m_marks.AsSpan(start: 0, length: m_markCount))) { return false; }
            (m_columns, m_columnsAsked) = (m_columnsAsked, m_columns);
            (m_rows, m_rowsAsked) = (m_rowsAsked, m_rows);
            (m_marks, m_marksAsked) = (m_marksAsked, m_marks);
            (m_blank, m_shown, m_level, m_markCount) = (false, map, level, count);

            var source = MemoryMarshal.Cast<byte, uint>(span: map.Rgba.AsSpan());
            var heights = map.Ground.Heights;

            for (var y = 0; (y < height); y++) {
                var line = target.Slice(start: (y * width), length: width);

                if (rows[y] < 0) {
                    line.Fill(value: m_void);
                    continue;
                }
                var from = (rows[y] * map.Width);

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
            // The marks, on the one canvas every map mark is drawn on, over this image's own pixels.
            var canvas = (m_canvas ??= new WorldMap.Canvas(blueFirst: true, height: height, pixels: Pixels, width: width));

            foreach (var mark in m_marks.AsSpan(start: 0, length: count)) {
                var at = new Vector2(x: (mark.X + 0.5f), y: (mark.Y + 0.5f));

                if (!mark.Viewer) {
                    canvas.Disc(center: at, color: m_dotColors[mark.Colour], radius: m_dotRadius);
                    continue;
                }
                var turn = (mark.Heading / HeadingSteps);

                canvas.Line(color: Ring, from: at, thick: true, to: (at + (new Vector2(x: MathF.Sin(x: turn), y: -MathF.Cos(x: turn)) * HeadingLength)));
                canvas.Disc(center: at, color: Ring, radius: (m_dotRadius + 2f));
                canvas.Disc(center: at, color: m_dotColors[mark.Colour], radius: (m_dotRadius + 0.5f));
            }

            return true;
        }
        // Gathers the marks this frame asks into the asked record and returns how many: each live body the dots admit
        // whose dot touches the image, then the map's own body as a ringed dot with its heading, last so it lies over
        // the rest.
        private int Gather(Vector3 centre, float metres) {
            var client = m_owner.Client;
            var count = 0;

            for (var index = 0; (index < client.EntityCapacity); index++) {
                if ((index == m_settings.Body) || !client.IsActive(index: index)) { continue; }
                var group = GroupOf(index: index);

                if (group >= 0) { Add(colour: group, heading: 0, index: index, reach: (m_dotRadius + 1f), viewer: false); }
            }
            if (((m_settings.Dots ?? WorldMapDots.Neutral).Viewer == WorldMapDots.Arrow) && client.IsActive(index: m_settings.Body)) {
                Add(colour: Math.Max(val1: 0, val2: GroupOf(index: m_settings.Body)), heading: ((int)MathF.Round(x: (Heading(index: m_settings.Body) * HeadingSteps))), index: m_settings.Body,
                    reach: (m_dotRadius + HeadingLength), viewer: true);
            }

            return count;

            void Add(int index, int colour, bool viewer, int heading, float reach) {
                var point = client.Position(index: index);
                var at = new Vector2(x: (((point.X - centre.X) / metres) + (m_settings.Width / 2f)), y: (((point.Z - centre.Z) / metres) + (m_settings.Height / 2f)));

                if ((at.X < -reach) || (at.Y < -reach) || (at.X > (m_settings.Width + reach)) || (at.Y > (m_settings.Height + reach))) { return; }
                if (count == m_marksAsked.Length) { Array.Resize(array: ref m_marksAsked, newSize: Math.Max(val1: 16, val2: (count * 2))); }
                m_marksAsked[count++] = new Mark(Colour: colour, Heading: heading, Viewer: viewer, X: ((int)MathF.Floor(x: at.X)), Y: ((int)MathF.Floor(x: at.Y)));
            }
        }
        // A body's heading in radians clockwise from north (-Z), as the image turns.
        private float Heading(int index) {
            var forward = Vector3.Transform(rotation: m_owner.Client.Orientation(index: index), value: -Vector3.UnitZ);

            return MathF.Atan2(y: forward.X, x: -forward.Z);
        }
        // The colour a body's dot takes, as an index of the dots' colours, or -1 when the dots leave it off the map: its
        // number in the dots' row, read at the cell its index keys.
        private int GroupOf(int index) {
            if (m_settings.Dots?.Row is not { } row) { return 0; }
            if (index >= m_dotCells.Length) { Array.Resize(array: ref m_dotCells, newSize: Math.Max(val1: (index + 1), val2: (m_dotCells.Length * 2))); }
            ref var cell = ref m_dotCells[index];

            if (cell.Key is null) {
                var key = index.ToString(provider: CultureInfo.InvariantCulture);

                cell = (key, $"{row}.{key}");
            }

            return ((m_reads.TryNumber(slot: m_reads.Slot(key: cell.Key, row: row, source: cell.Reference, target: true), value: out var number) && (number >= 0.5f))
                ? (Math.Min(val1: ((int)MathF.Round(x: number)), val2: m_dotColors.Length) - 1)
                : -1
            );
        }
        // A pixel of ground under the level, leant to the level's colour by its share.
        private uint Flooded(uint pixel) => (0xFF000000u |
            (WorldMap.Lean(from: ((pixel >> 16) & 0xFFu), share: m_floodShare, to: ((m_flood >> 16) & 0xFFu)) << 16) |
            (WorldMap.Lean(from: ((pixel >> 8) & 0xFFu), share: m_floodShare, to: ((m_flood >> 8) & 0xFFu)) << 8) |
            WorldMap.Lean(from: (pixel & 0xFFu), share: m_floodShare, to: (m_flood & 0xFFu)));
        // An authored colour as 0xFFRRGGBB, which is also the image's packed pixel (WorldMap.Pack).
        private static uint Colour(string? color, string fallback) => WorldMap.Pack(color: WorldMap.ColorOf(fallback: fallback, value: color));
    }

    // The client, for the feeds this producer opens.
    private WorldClient Client => client;
}
