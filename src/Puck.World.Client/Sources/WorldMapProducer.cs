using System.Diagnostics;
using System.Numerics;

using Puck.Abstractions.Sources;

namespace Puck.World.Client;

/// <summary>
/// The <c>worldMap</c> producer: a player's minimap over the one map product (<see cref="WorldMap"/>). The world's map is
/// drawn for each presentation query field the client holds, on a few workers beside the frame, over the ground's
/// heights (<see cref="WorldGroundHeights"/>): read back at once from the derived cache when the solid field is one an
/// earlier run mapped, else derived tile by tile nearest the body first and drawn again as tiles land, so the ground
/// round the player shows first. Each frame the feed writes the part of the map round its body, north up, with every
/// live body marked over it, so a minimap costs a crop and a few dots a frame and no second view of the world. Ground
/// not yet derived shows the void colour.
/// </summary>
/// <param name="client">The presentation client whose definition, query field and bodies the map reads.</param>
public sealed class WorldMapProducer(WorldClient client) : IWorldImageProducer {
    private const int BytesPerPixel = 4;
    // The map the feeds crop from: the whole of the world's places with room to walk out, at a pixel of under a metre,
    // which a minimap shows enlarged. It leaves the scatter copies out: every copy is a ground projection of its own,
    // many times the ground's cost, and grass drawn at this scale is noise.
    private const float MapMargin = 120f;
    private const int MapPixels = 400;

    // How often the map is drawn again while tiles land.
    private static readonly TimeSpan RedrawInterval = TimeSpan.FromMilliseconds(milliseconds: 250);

    private readonly Lock m_gate = new();

    private WorldQueryField? m_drawnFor;
    private CancellationTokenSource? m_cancel;
    private Task? m_drawing;
    private WorldMap? m_map;

    /// <inheritdoc/>
    public ImageContentClass Content => ImageContentClass.Presentation;
    /// <inheritdoc/>
    public string Id => WorldImageProducerSettings.WorldMapId;
    /// <inheritdoc/>
    public ImageSourceTransport Transport => ImageSourceTransport.Uploaded;

    /// <summary>Returns the map request the producer draws a world's map from: the world's places with room to walk out,
    /// at a pixel of under a metre, no scatter. A player package prewarms its ground (<see cref="WorldGroundHeights.Ship"/>)
    /// over this request's lattice.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldMapRequest RequestFor(WorldDefinition definition) {
        var extent = WorldMap.ExtentOf(cameras: [], definition: definition, least: 160f, margin: MapMargin);

        return new WorldMapRequest(MaxX: extent.MaxX, MaxZ: extent.MaxZ, MinX: extent.MinX, MinZ: extent.MinZ, Pixels: MapPixels, Scatter: false);
    }
    /// <summary>Returns whether a world shows its map anywhere: a screen's source or magazine entry, or a HUD frame's
    /// candidate, naming this producer.</summary>
    /// <param name="definition">The world.</param>
    /// <returns><see langword="true"/> when one does.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool IsShownIn(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return (definition.Screens.Any(predicate: static screen => (Names(source: screen.Source) || (screen.Magazine?.Entries.Any(predicate: Names) ?? false))) ||
            definition.Hud.Panels.Any(predicate: static panel => panel.Elements.Any(predicate: static element => element.FrameCandidates.Any(predicate: static candidate => Names(source: candidate.Source)))));

        static bool Names(WorldScreenSource? source) => (source is WorldScreenSource.Producer { Id: WorldImageProducerSettings.WorldMapId });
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

    // The world's map for the presentation query field the client publishes (a new field is new solid geometry); null
    // while the client holds no field yet or before the first tiles land. A new field stops the derivation of the one
    // before; the map already drawn stands until the new one's first drawing. A draw that failed is kept as the feeds'
    // fault until the next field.
    private WorldMap? MapNow(Vector3 focus, out string? fault) {
        lock (m_gate) {
            if ((client.StaticField is { } field) && !ReferenceEquals(objA: field, objB: m_drawnFor)) {
                var definition = client.Definition;
                var request = RequestFor(definition: definition);

                m_drawnFor = field;
                m_cancel?.Cancel();
                m_cancel?.Dispose();
                m_cancel = new CancellationTokenSource();

                var cancel = m_cancel.Token;

                m_drawing = Task.Run(action: () => Derive(cancel: cancel, definition: definition, field: field, focus: new Vector2(x: focus.X, y: focus.Z), request: request), cancellationToken: cancel);
            }
            fault = ((m_drawing is { IsFaulted: true } failed) ? $"the world map could not be drawn: {failed.Exception?.InnerException?.Message}" : null);
            return m_map;
        }
    }
    // Derives the ground nearest the focus first, drawing the map again at most every RedrawInterval as tiles land and
    // once when the last has.
    private void Derive(WorldDefinition definition, WorldQueryField field, Vector2 focus, WorldMapRequest request, CancellationToken cancel) {
        var drawn = Stopwatch.GetTimestamp();

        var ground = WorldGroundHeights.Derive(
            cancel: cancel,
            focus: focus,
            grid: WorldMap.GridOf(request: request),
            ground: WorldMap.GroundOf(field: field),
            landed: heights => {
                var last = Interlocked.Read(location: ref drawn);

                if (heights.Complete || (Stopwatch.GetElapsedTime(startingTimestamp: last) < RedrawInterval) || (Interlocked.CompareExchange(comparand: last, location1: ref drawn, value: Stopwatch.GetTimestamp()) != last)) {
                    return;
                }
                Publish(cancel: cancel, map: WorldMap.Draw(cameras: [], definition: definition, ground: heights, request: request));
            },
            workers: request.Workers
        );

        Publish(cancel: cancel, map: WorldMap.Draw(cameras: [], definition: definition, ground: ground, request: request));
    }
    private void Publish(WorldMap map, CancellationToken cancel) {
        lock (m_gate) {
            if (!cancel.IsCancellationRequested) { m_map = map; }
        }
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
            var map = m_owner.MapNow(fault: out m_fault, focus: m_owner.Client.Position(index: m_settings.Body));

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
