using System.Diagnostics;
using System.Numerics;

using Puck.Abstractions.Sources;

namespace Puck.World.Client;

/// <summary>
/// The <c>worldMap</c> producer: a player's minimap over the one map product (<see cref="WorldMap"/>). It derives only
/// the ground round the body (<see cref="WorldGroundHeights"/>): a window of the world's ground lattice that holds what
/// the map shows and a tile's margin on every side, at the column edge its settings ask (<see cref="WorldMapSettings.CellOf"/>),
/// on a few workers beside the frame, nearest the body first, drawn again as tiles land. When the body walks near the
/// window's edge, a window round it takes its place, reading every tile it shares with the last from the process's own
/// tiles; when the solid field changes, only the tiles whose part of it changed are derived again. A tile a player's
/// package carries prewarmed, or an earlier run derived, is read back. Each frame the feed writes the part of the drawn
/// window round its body, north up, with every live body marked over it, so a minimap costs a crop and a few dots a
/// frame and no second view of the world. Ground not yet derived shows the void colour, and the map's colours run
/// across the heights of the first window the field filled, so walking does not shift them.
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
    // the derivation of the one before; the map already drawn stands until the new window's first drawing. A derivation
    // that failed is kept as the feeds' fault until the next window.
    private WorldMap? MapNow(WorldMapSettings settings, Vector3 focus, out string? fault) {
        var key = new WindowKey(Cell: settings.CellOf(), Marks: MarksOf(settings: settings), Top: settings.Top);

        lock (m_gate) {
            if (!m_windows.TryGetValue(key: key, value: out var window)) {
                window = new Window();
                m_windows.Add(key: key, value: window);
            }
            if (client.StaticField is { } field) {
                // What the map shows round the body, each way, and a tile's room past it.
                var reach = ((MathF.Max(x: settings.Span, y: ((settings.Span * settings.Height) / Math.Max(val1: 1, val2: settings.Width))) / 2f) + (WorldGroundHeights.TileColumns * key.Cell));

                if (!ReferenceEquals(objA: field, objB: window.Field) || !Holds(focus: focus, reach: (reach - ((WorldGroundHeights.TileColumns * key.Cell) / 2f)), window: window.Grid)) {
                    Restart(field: field, focus: focus, key: key, reach: reach, window: window);
                }
            }
            fault = window.Fault;

            return window.Map;
        }
    }
    // Whether a window holds the square of a reach either side of a focus.
    private static bool Holds(WorldGroundGrid window, Vector3 focus, float reach) =>
        ((window.Width > 0) && ((focus.X - reach) >= window.MinX) && ((focus.Z - reach) >= window.MinZ) &&
            ((focus.X + reach) <= (window.MinX + (window.Width * window.Cell))) && ((focus.Z + reach) <= (window.MinZ + (window.Height * window.Cell))));
    // Starts a window round a focus over a field, stopping the one before. A new field draws its colours afresh.
    private void Restart(Window window, WindowKey key, WorldQueryField field, Vector3 focus, float reach) {
        var definition = client.Definition;
        var grid = WorldGroundGrid.Aligned(bottom: Bottom, cell: key.Cell, maxX: (focus.X + reach), maxZ: (focus.Z + reach), minX: (focus.X - reach), minZ: (focus.Z - reach), top: key.Top);
        var request = new WorldMapRequest(Marks: key.Marks, MaxX: (grid.MinX + (grid.Width * grid.Cell)), MaxZ: (grid.MinZ + (grid.Height * grid.Cell)), MinX: grid.MinX, MinZ: grid.MinZ, Scatter: false, Top: key.Top);

        if (!ReferenceEquals(objA: field, objB: window.Field)) { window.Ramp = null; }
        window.Field = field;
        window.Grid = grid;
        window.Fault = null;
        window.Cancel?.Cancel();
        window.Cancel?.Dispose();
        window.Cancel = new CancellationTokenSource();

        var cancel = window.Cancel.Token;

        _ = Task.Run(action: () => {
            try {
                Derive(cancel: cancel, definition: definition, field: field, focus: new Vector2(x: focus.X, y: focus.Z), grid: grid, request: request, window: window);
            } catch (Exception exception) when ((exception is not OperationCanceledException)) {
                lock (m_gate) {
                    if (!cancel.IsCancellationRequested) { window.Fault = $"the world map could not be drawn: {exception.Message}"; }
                }
            }
        }, cancellationToken: cancel);
    }
    // Derives a window's ground nearest the focus first, drawing it again at most every RedrawInterval as tiles land and
    // once when the last has. The first window a field fills fixes the colours' heights.
    private void Derive(Window window, WorldDefinition definition, WorldQueryField field, WorldGroundGrid grid, Vector2 focus, WorldMapRequest request, CancellationToken cancel) {
        var drawn = Stopwatch.GetTimestamp();

        var ground = WorldGroundHeights.Derive(
            cancel: cancel,
            focus: focus,
            grid: grid,
            ground: WorldMap.GroundOf(field: field),
            landed: heights => {
                var last = Interlocked.Read(location: ref drawn);

                if (heights.Complete || (Stopwatch.GetElapsedTime(startingTimestamp: last) < RedrawInterval) || (Interlocked.CompareExchange(comparand: last, location1: ref drawn, value: Stopwatch.GetTimestamp()) != last)) {
                    return;
                }
                Publish(cancel: cancel, map: WorldMap.Draw(cameras: [], definition: definition, ground: heights, ramp: window.Ramp, request: request), window: window);
            },
            workers: request.Workers
        );

        lock (m_gate) {
            if (!cancel.IsCancellationRequested) { window.Ramp ??= WorldMap.RampOf(heights: ground.Heights); }
        }
        Publish(cancel: cancel, map: WorldMap.Draw(cameras: [], definition: definition, ground: ground, ramp: window.Ramp, request: request), window: window);
    }
    private void Publish(Window window, WorldMap map, CancellationToken cancel) {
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
    private readonly record struct WindowKey(float Cell, float Top, WorldMapMarks Marks);
    // One window's state, guarded by the producer's gate: the field and lattice window it derives, its derivation, its
    // latest drawing, the heights its colours run across, and why it failed.
    private sealed class Window {
        public WorldQueryField? Field;
        public WorldGroundGrid Grid;
        public CancellationTokenSource? Cancel;
        public WorldMap? Map;
        public (float Low, float High)? Ramp;
        public string? Fault;
    }
    // One minimap: its pixels, written for every tick its source instance converts.
    private sealed class Feed(WorldMapProducer owner, WorldMapSettings settings) : WorldBgraUploadFeed(
        content: ImageContentClass.Presentation,
        cadence: ImageSourceCadence.Tick,
        height: settings.Height,
        producer: WorldImageProducerSettings.WorldMapId,
        width: settings.Width
    ) {
        private readonly WorldMapProducer m_owner = owner;
        private readonly WorldMapSettings m_settings = settings;

        private string? m_fault;

        public override string? Fault => m_fault;

        protected override void Paint(ulong tick) {
            var map = m_owner.MapNow(fault: out m_fault, focus: m_owner.Client.Position(index: m_settings.Body), settings: m_settings);

            Draw(map: map);
        }

        // The crop round the body, nearest map pixel to each image pixel, then each live body as a dot and the centred
        // body as a white-ringed arrow pointing the way it faces.
        private void Draw(WorldMap? map) {
            var (width, height) = (m_settings.Width, m_settings.Height);
            var client = m_owner.Client;

            var pixels = Pixels;

            if (map is null) {
                for (var at = 0; (at < pixels.Length); at += BytesPerPixel) { (pixels[at], pixels[(at + 1)], pixels[(at + 2)], pixels[(at + 3)]) = (0x20, 0x16, 0x1A, 0xFF); }
                return;
            }
            var centre = client.Position(index: m_settings.Body);
            var metres = (m_settings.Span / width);
            var source = map.Rgba;

            for (var y = 0; (y < height); y++) {
                for (var x = 0; (x < width); x++) {
                    var world = new Vector3(x: (centre.X + ((x - (width / 2f)) * metres)), y: 0f, z: (centre.Z + ((y - (height / 2f)) * metres)));
                    var pixel = map.PixelOf(point: world);

                    var (column, row) = (((int)MathF.Floor(x: pixel.X)), ((int)MathF.Floor(x: pixel.Y)));
                    var to = (((y * width) + x) * BytesPerPixel);

                    if ((((uint)column) < ((uint)map.Width)) && (((uint)row) < ((uint)map.Height))) {
                        var from = (((row * map.Width) + column) * BytesPerPixel);

                        (pixels[to], pixels[(to + 1)], pixels[(to + 2)], pixels[(to + 3)]) = (source[(from + 2)], source[(from + 1)], source[from], 0xFF);
                    } else {
                        (pixels[to], pixels[(to + 1)], pixels[(to + 2)], pixels[(to + 3)]) = (0x20, 0x16, 0x1A, 0xFF);
                    }
                }
            }
            for (var index = 0; (index < client.EntityCapacity); index++) {
                if ((index == m_settings.Body) || !client.IsActive(index: index)) { continue; }
                var other = client.Position(index: index);

                Dot(bgr: (0xE0, 0x40, 0xE0), radius: 3f, x: (((other.X - centre.X) / metres) + (width / 2f)), y: (((other.Z - centre.Z) / metres) + (height / 2f)));
            }
            var forward = Vector3.Transform(rotation: client.Orientation(index: m_settings.Body), value: -Vector3.UnitZ);
            var heading = Vector2.Normalize(value: (new Vector2(x: forward.X, y: forward.Z) + new Vector2(x: 0f, y: -1e-6f)));

            var (cx, cy) = ((width / 2f), (height / 2f));

            for (var step = 0f; (step <= 10f); step += 0.5f) { Dot(bgr: (0xFF, 0xFF, 0xFF), radius: 1.5f, x: (cx + (heading.X * step)), y: (cy + (heading.Y * step))); }
            Dot(bgr: (0xFF, 0xFF, 0xFF), radius: 5f, x: cx, y: cy);
            Dot(bgr: (0xE0, 0x40, 0xE0), radius: 3.5f, x: cx, y: cy);
        }
        private void Dot(float x, float y, float radius, (byte B, byte G, byte R) bgr) {
            var reach = ((int)MathF.Ceiling(x: radius));

            for (var dy = -reach; (dy <= reach); dy++) {
                for (var dx = -reach; (dx <= reach); dx++) {
                    var (column, row) = ((((int)MathF.Floor(x: x)) + dx), (((int)MathF.Floor(x: y)) + dy));

                    if ((((uint)column) >= ((uint)m_settings.Width)) || (((uint)row) >= ((uint)m_settings.Height)) || (((dx * dx) + (dy * dy)) > (radius * radius))) { continue; }
                    var to = (((row * m_settings.Width) + column) * BytesPerPixel);

                    (Pixels[to], Pixels[(to + 1)], Pixels[(to + 2)], Pixels[(to + 3)]) = (bgr.B, bgr.G, bgr.R, 0xFF);
                }
            }
        }
    }

    // The client, for the feeds this producer opens.
    private WorldClient Client => client;
}
