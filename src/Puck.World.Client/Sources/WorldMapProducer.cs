using System.Numerics;

using Puck.Abstractions.Gpu;
using Puck.Abstractions.Sources;
using Puck.Hosting;

namespace Puck.World.Client;

/// <summary>
/// The <c>worldMap</c> producer: a player's minimap over the one map product (<see cref="WorldMap"/>). The world's map is
/// drawn once a world, on a worker, over the presentation query field the client holds and the live definition; each
/// frame the feed writes the part of it round its body, north up, with every live body marked over it, so a minimap costs
/// a crop and a few dots a frame and no second view of the world. Until the map is drawn the feed shows the void colour.
/// </summary>
/// <param name="client">The presentation client whose definition, query field and bodies the map reads.</param>
public sealed class WorldMapProducer(WorldClient client) : IWorldImageProducer {
    private const int BytesPerPixel = 4;
    // The map the feeds crop from: the whole of the world's places with room to walk out, at a pixel of under a metre,
    // which a minimap shows enlarged; drawn on the request's few workers beside the frame.
    private const float MapMargin = 120f;
    private const int MapPixels = 400;

    private readonly Lock m_gate = new();
    private WorldQueryField? m_drawnFor;
    private Task? m_drawing;
    private WorldMap? m_map;

    /// <inheritdoc/>
    public ImageContentClass Content => ImageContentClass.Presentation;
    /// <inheritdoc/>
    public string Id => WorldImageProducerSettings.WorldMapId;
    /// <inheritdoc/>
    public ImageSourceTransport Transport => ImageSourceTransport.Uploaded;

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

    // The world's map, drawn once for each presentation query field the client publishes (a new field is new solid
    // geometry), never two at once; null while the first is drawing or while the client holds no field yet. A draw that
    // failed is kept as the feeds' fault until the next field.
    private WorldMap? MapNow(out string? fault) {
        lock (m_gate) {
            if ((client.StaticField is { } field) && !ReferenceEquals(objA: field, objB: m_drawnFor) && (m_drawing is null or { IsCompleted: true })) {
                var definition = client.Definition;
                var extent = WorldMap.ExtentOf(cameras: [], definition: definition, least: 160f, margin: MapMargin);
                var request = new WorldMapRequest(MaxX: extent.MaxX, MaxZ: extent.MaxZ, MinX: extent.MinX, MinZ: extent.MinZ, Pixels: MapPixels);
                m_drawnFor = field;
                // The map already drawn stands until the next one lands.
                m_drawing = Task.Run(action: () => {
                    var map = WorldMap.Draw(cameras: [], definition: definition, field: field, request: request);

                    lock (m_gate) { m_map = map; }
                });
            }
            fault = ((m_drawing is { IsFaulted: true } failed) ? $"the world map could not be drawn: {failed.Exception?.InnerException?.Message}" : null);
            return m_map;
        }
    }

    // One minimap: its pixels, written for every tick its source instance converts.
    private sealed class Feed : IWorldUploadFeed, IImageSourceReference {
        private readonly WorldMapProducer m_owner;
        private readonly WorldMapSettings m_settings;
        private readonly byte[] m_pixels;
        private ImageSourceStamp m_stamp;

        public Feed(WorldMapProducer owner, WorldMapSettings settings) {
            (m_owner, m_settings) = (owner, settings);
            m_pixels = new byte[settings.Width * settings.Height * BytesPerPixel];
            Descriptor = new ImageSourceDescriptor(
                Cadence: ImageSourceCadence.Tick,
                Color: ImageColorEncoding.Srgb,
                Content: ImageContentClass.Presentation,
                Format: ImagePixelFormat.B8G8R8A8Unorm,
                Height: (uint)settings.Height,
                Producer: WorldImageProducerSettings.WorldMapId,
                Transport: ImageSourceTransport.Uploaded,
                Width: (uint)settings.Width
            );
        }

        public ImageSourceDescriptor Descriptor { get; }
        public string? Fault { get; private set; }
        public Vector3 Light { get; private set; }
        public void Dispose() { }
        public FrameRender Write(long tick, GpuRegion region) {
            ArgumentNullException.ThrowIfNull(argument: region);
            var map = m_owner.MapNow(fault: out var fault);

            Fault = fault;
            Draw(map: map);
            _ = region.Write(bytes: m_pixels, offset: ImageSourceUploadLayout.HeaderBytes);
            Light = WorldImageLight.Average(bgra: m_pixels);
            m_stamp = new ImageSourceStamp(Sequence: (m_stamp.Sequence + 1UL), Tick: (ulong)Math.Max(val1: 0L, val2: tick));

            return FrameRender.Rendered;
        }
        public bool TryWriteReference(Span<byte> rgba, out ImageSourceStamp stamp) => ImageSourceConversion.TryWriteStampedBgra(bgra: m_pixels, rgba: rgba, stamp: out stamp, written: m_stamp);

        // The crop round the body, nearest map pixel to each image pixel, then each live body as a dot and the centred
        // body as a white-ringed arrow pointing the way it faces.
        private void Draw(WorldMap? map) {
            var (width, height) = (m_settings.Width, m_settings.Height);
            var client = m_owner.Client;

            if (map is null) {
                for (var at = 0; (at < m_pixels.Length); at += BytesPerPixel) { (m_pixels[at], m_pixels[at + 1], m_pixels[at + 2], m_pixels[at + 3]) = (0x20, 0x16, 0x1A, 0xFF); }
                return;
            }
            var centre = client.Position(index: m_settings.Body);
            var metres = (m_settings.Span / width);
            var source = map.Rgba;

            for (var y = 0; (y < height); y++) {
                for (var x = 0; (x < width); x++) {
                    var world = new Vector3(x: (centre.X + ((x - (width / 2f)) * metres)), y: 0f, z: (centre.Z + ((y - (height / 2f)) * metres)));
                    var pixel = map.PixelOf(point: world);
                    var (column, row) = ((int)MathF.Floor(x: pixel.X), (int)MathF.Floor(x: pixel.Y));
                    var to = (((y * width) + x) * BytesPerPixel);

                    if (((uint)column < (uint)map.Width) && ((uint)row < (uint)map.Height)) {
                        var from = (((row * map.Width) + column) * BytesPerPixel);

                        (m_pixels[to], m_pixels[to + 1], m_pixels[to + 2], m_pixels[to + 3]) = (source[from + 2], source[from + 1], source[from], 0xFF);
                    } else {
                        (m_pixels[to], m_pixels[to + 1], m_pixels[to + 2], m_pixels[to + 3]) = (0x20, 0x16, 0x1A, 0xFF);
                    }
                }
            }
            for (var index = 0; (index < client.EntityCapacity); index++) {
                if ((index == m_settings.Body) || !client.IsActive(index: index)) { continue; }
                var other = client.Position(index: index);

                Dot(x: ((other.X - centre.X) / metres) + (width / 2f), y: ((other.Z - centre.Z) / metres) + (height / 2f), radius: 3f, bgr: (0xE0, 0x40, 0xE0));
            }
            var forward = Vector3.Transform(rotation: client.Orientation(index: m_settings.Body), value: -Vector3.UnitZ);
            var heading = Vector2.Normalize(value: new Vector2(x: forward.X, y: forward.Z) + new Vector2(x: 0f, y: -1e-6f));
            var (cx, cy) = (width / 2f, height / 2f);

            for (var step = 0f; (step <= 10f); step += 0.5f) { Dot(x: (cx + (heading.X * step)), y: (cy + (heading.Y * step)), radius: 1.5f, bgr: (0xFF, 0xFF, 0xFF)); }
            Dot(x: cx, y: cy, radius: 5f, bgr: (0xFF, 0xFF, 0xFF));
            Dot(x: cx, y: cy, radius: 3.5f, bgr: (0xE0, 0x40, 0xE0));
        }
        private void Dot(float x, float y, float radius, (byte B, byte G, byte R) bgr) {
            var reach = (int)MathF.Ceiling(x: radius);

            for (var dy = -reach; (dy <= reach); dy++) {
                for (var dx = -reach; (dx <= reach); dx++) {
                    var (column, row) = ((int)MathF.Floor(x: x) + dx, (int)MathF.Floor(x: y) + dy);

                    if (((uint)column >= (uint)m_settings.Width) || ((uint)row >= (uint)m_settings.Height) || (((dx * dx) + (dy * dy)) > (radius * radius))) { continue; }
                    var to = (((row * m_settings.Width) + column) * BytesPerPixel);

                    (m_pixels[to], m_pixels[to + 1], m_pixels[to + 2], m_pixels[to + 3]) = (bgr.B, bgr.G, bgr.R, 0xFF);
                }
            }
        }
    }

    // The client, for the feeds this producer opens.
    private WorldClient Client => client;
}
