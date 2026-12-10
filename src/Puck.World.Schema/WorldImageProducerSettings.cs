using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using Puck.Maths;

namespace Puck.World;

/// <summary>The settings of the <c>testPattern</c> producer: the deterministic animated test pattern, rendered from the
/// world's simulation tick (never the wall clock) into a CPU buffer and uploaded each frame.</summary>
/// <param name="Width">The pattern framebuffer width in pixels, 1 to <see cref="WorldDefinitionValidator.MaxSurfaceDimension"/>.</param>
/// <param name="Height">The pattern framebuffer height in pixels, 1 to <see cref="WorldDefinitionValidator.MaxSurfaceDimension"/>.</param>
public sealed record WorldTestPatternSettings(int Width, int Height);
/// <summary>One stop of a world map's ground ramp (<see cref="WorldMapPaint.Ramp"/>).</summary>
/// <param name="At">Where the stop stands: a share of the way from the lowest ground drawn to the highest, 0 to 1, or
/// a height in metres when the paint says so (<see cref="WorldMapPaint.Metres"/>).</param>
/// <param name="Color">The ground's colour there, as <c>#RRGGBB</c>.</param>
public sealed record WorldMapStop(float At, string Color);
/// <summary>How a world map paints its ground. Every member has a neutral default, so a map with no paint is a plain
/// grey relief; a world or a library sets the look.</summary>
/// <param name="Ramp">The ground's colour by height: two to eight stops in rising order, blended between. Two greys by
/// default.</param>
/// <param name="Metres">Whether the ramp's stops stand at heights in metres rather than at shares of the heights
/// drawn. A ramp in shares runs across the first ground the map fills; a ramp in metres means the same everywhere.</param>
/// <param name="Steep">The colour ground too steep to walk leans to, as <c>#RRGGBB</c>; a mid grey by default.</param>
/// <param name="SteepShare">How far steep ground leans to it, 0 to 1.</param>
/// <param name="Void">The colour where no ground answers, as <c>#RRGGBB</c>; near black by default.</param>
/// <param name="Contour">The height between contour lines, in metres. Zero, the default, takes 2 m, or 5 m once the
/// heights drawn span more than 40 m; a negative value draws none.</param>
/// <param name="ContourShare">How far a contour line darkens the ground under it, 0 to 1.</param>
/// <param name="Relief">How strongly the ground is shaded by its slope to the light, 0 (flat colour) to 1.</param>
public sealed record WorldMapPaint(IReadOnlyList<WorldMapStop>? Ramp = null, bool Metres = false, string? Steep = null, float SteepShare = 0.75f, string? Void = null,
    float Contour = 0f, float ContourShare = 0.28f, float Relief = 0.6f) {
    /// <summary>The most stops a ramp holds.</summary>
    public const int MaxStops = 8;
    /// <summary>The paint a map with none takes.</summary>
    public static WorldMapPaint Neutral { get; } = new();
    /// <summary>The ramp a paint with none takes: dark grey low to light grey high.</summary>
    public static IReadOnlyList<WorldMapStop> NeutralRamp { get; } = [new(At: 0f, Color: "#4C4C4C"), new(At: 1f, Color: "#D6D6D6")];
    /// <summary>The steep colour a paint with none takes.</summary>
    public const string NeutralSteep = "#6C6C6C";
    /// <summary>The void colour a paint with none takes.</summary>
    public const string NeutralVoid = "#18181A";

    /// <summary>Tests equality over the authored members, the ramp compared stop by stop, so two paints a document
    /// spells alike are one paint to whatever keys a drawing by it.</summary>
    /// <param name="other">The other paint.</param>
    /// <returns><see langword="true"/> when both paints draw the same ground alike.</returns>
    public bool Equals(WorldMapPaint? other) =>
        ((other is not null) && (Metres == other.Metres) && (Steep == other.Steep) && (SteepShare == other.SteepShare) && (Void == other.Void) && (Contour == other.Contour) &&
            (ContourShare == other.ContourShare) && (Relief == other.Relief) && SequenceEqualityComparer<WorldMapStop>.Instance.Equals(x: Ramp, y: other.Ramp));
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(value1: Metres, value2: Steep, value3: SteepShare, value4: Void, value5: Contour, value6: ContourShare, value7: Relief, value8: (Ramp?.Count ?? -1));
}
/// <summary>How a world map marks the live bodies over its ground.</summary>
/// <param name="Row">A state row keyed by body index whose number sorts each body: zero or less (or no cell) leaves the
/// body off the map, and one or more picks the body's colour from <paramref name="Colors"/>, the last colour for any
/// number past the list. With no row, every live body is marked in the first colour.</param>
/// <param name="Colors">The dots' colours, each as <c>#RRGGBB</c>; white by default.</param>
/// <param name="Radius">A dot's radius in image pixels, within (0, 16].</param>
/// <param name="Viewer">How the map's own body (<see cref="WorldMapSettings.Body"/>) is marked: <c>arrow</c>, a ringed
/// dot with a line the way it faces, by default, or <c>none</c>.</param>
public sealed record WorldMapDots(string? Row = null, IReadOnlyList<string>? Colors = null, float Radius = 3f, string Viewer = WorldMapDots.Arrow) {
    /// <summary>The viewer mark that draws a ringed dot and its heading.</summary>
    public const string Arrow = "arrow";
    /// <summary>The viewer mark that draws nothing.</summary>
    public const string None = "none";
    /// <summary>The most colours a map's dots choose among.</summary>
    public const int MaxColors = 16;
    /// <summary>The colour a dot takes when none is authored.</summary>
    public const string NeutralColor = "#FFFFFF";
    /// <summary>The marks a map's dots take when none are authored: every live body, white, with the viewer's arrow.</summary>
    public static WorldMapDots Neutral { get; } = new();
}
/// <summary>A level that floods a world map: ground below it is drawn in the level's colour, as a sea or a lake a
/// state value raises and lowers.</summary>
/// <param name="Source">The level's height in metres, as an authored <c>state.&lt;row&gt;[.&lt;key&gt;]</c>
/// reference read each time the map is painted.</param>
/// <param name="Color">The flooded ground's colour, as <c>#RRGGBB</c>.</param>
/// <param name="Share">How far flooded ground leans to the colour, 0 to 1; wholly by default.</param>
public sealed record WorldMapLevel(string Source, string Color, float Share = 1f);
/// <summary>The settings of the <c>worldMap</c> producer: the world from above, north up, round a body or a fixed
/// centre, its ground painted by height and slope (<see cref="WorldMapPaint"/>), optionally flooded to a level a state
/// value sets, with the live bodies marked over it; a player's minimap. Only the ground the image shows is derived, as
/// its centre moves.</summary>
/// <param name="Width">The image width in pixels, 1 to <see cref="WorldDefinitionValidator.MaxSurfaceDimension"/>.</param>
/// <param name="Height">The image height in pixels, 1 to <see cref="WorldDefinitionValidator.MaxSurfaceDimension"/>.</param>
/// <param name="Span">How many metres the image's width shows, within (0, 4000].</param>
/// <param name="Body">The body the image is centred on, by index; the first local seat's body by default.</param>
/// <param name="Cell">The edge of one ground column, in metres, at most <paramref name="Span"/>: finer shows smaller
/// features and costs more ground to derive. Zero, the default, takes the least power of two no finer than one image
/// pixel (<see cref="CellOf"/>).</param>
/// <param name="Top">The height the ground search starts from, in metres: a column shows the highest surface below it,
/// so a world of rooms under roofs maps its floors with a top under the roofs. 300 by default.</param>
/// <param name="Marks">What the map marks over the ground besides the live bodies, any of <c>spawns</c>,
/// <c>placements</c> and <c>routes</c>; none by default.</param>
/// <param name="Center">A fixed centre for the image, as <c>[x, z]</c> in metres, for a map of a whole place; by
/// default the image follows <paramref name="Body"/>.</param>
/// <param name="Paint">How the ground is painted; the neutral grey relief by default.</param>
/// <param name="Dots">How the live bodies are marked; every one a white dot by default.</param>
/// <param name="Level">A level that floods the ground below it, or none.</param>
public sealed record WorldMapSettings(int Width, int Height, float Span = 80f, int Body = 0, float Cell = 0f, float Top = 300f, IReadOnlyList<string>? Marks = null,
    IReadOnlyList<float>? Center = null, WorldMapPaint? Paint = null, WorldMapDots? Dots = null, WorldMapLevel? Level = null) {
    /// <summary>The marks a map may draw (<see cref="Marks"/>).</summary>
    public static IReadOnlyList<string> MarkNames { get; } = ["spawns", "placements", "routes"];

    /// <summary>Returns the edge of one ground column the map derives: <see cref="Cell"/>, or where that is zero the least
    /// power of two at least one image pixel (<see cref="Span"/> over <see cref="Width"/>).</summary>
    /// <returns>The edge, in metres.</returns>
    public float CellOf() => ((Cell > 0f) ? Cell : MathF.Pow(x: 2f, y: MathF.Ceiling(x: MathF.Log2(x: (Span / Math.Max(val1: 1, val2: Width))))));
}
/// <summary>The settings of the <c>qr</c> producer: an authorable QR code (ISO/IEC 18004). The document names a payload
/// string and the engine derives the scannable module grid (<see cref="Puck.Assets.Qr.QrEncoder"/>), rendered CPU-side
/// into a static B8G8R8A8 framebuffer and uploaded once, never re-derived from the tick. <c>screen.source &lt;index&gt;
/// qr</c> is the live-authoring twin, and <c>world.identify</c> is the one caller that mints its payload (the running
/// world's own document id and content-address pin) rather than being handed one.</summary>
/// <param name="Payload">The encoded string, UTF-8 byte mode. It must fit version
/// <see cref="Puck.Assets.Qr.QrEncoder.MaxSupportedVersion"/> at <paramref name="EcLevel"/>; validation refuses an
/// oversized payload by name (its byte count against the level's capacity) and never truncates it.</param>
/// <param name="EcLevel">The error-correction level: <c>L</c>, <c>M</c>, <c>Q</c>, or <c>H</c> (case-insensitive,
/// parsed by <see cref="Puck.Assets.Qr.QrErrorCorrection.TryParse"/>). Defaults to <c>M</c>.</param>
/// <param name="QuietZoneModules">The white quiet-zone border width in modules on every side. ISO/IEC 18004 recommends
/// at least 4, and a borderless code does not scan; validation refuses only a negative width, since a screen's framing
/// sometimes supplies the margin itself.</param>
public sealed record WorldQrSettings(string Payload, string EcLevel = "M", int QuietZoneModules = 4);
/// <summary>The settings of the <c>color</c> producer: one flat colour, a one-pixel image a screen stretches over its
/// face. A session screen past the presentation's nesting depth shows its fallback colour through it.</summary>
/// <param name="Color">The colour, as <c>#RRGGBB</c>.</param>
public sealed record WorldColorSettings(string Color);
/// <summary>The settings of the <c>camera</c> producer: the platform's live camera feed. The platform may negotiate a
/// nearby extent; every screen and probe socket naming the same sensor of the same seat shares one feed, opened at the
/// richest profile any consumer requests.</summary>
/// <param name="Profile">The preferred capture extent and maximum upload cadence, or <see langword="null"/> for the
/// platform default; a probe socket never needs one. Omitted from the wire when null.</param>
/// <param name="Controls">The authored device-control state (<see cref="WorldCameraControls"/>), or
/// <see langword="null"/> to leave every control at its driver default. One physical device carries one control state
/// across color and infrared, so the first declared camera screen authoring this for a seat wins regardless of sensor,
/// and a later <c>UpsertScreen</c> mutation re-resolves and applies the change live. Omitted from the wire when
/// null.</param>
/// <param name="Sensor">Which physical sensor this source's shared feed opens: <see cref="WorldCameraSensor.Color"/>
/// (the default) or <see cref="WorldCameraSensor.Infrared"/>, the infrared frame source a Windows Hello capable device
/// carries. Each sensor gets its own shared feed, so different sources may request different sensors at once; the
/// engine honors a Windows Face Authentication Profile V2 when published and admits simultaneous capture only after both
/// native streams prove live. An absent infrared source faults the bind loudly (the slot shows unbound
/// glass).</param>
/// <param name="Seat">The 1-based local seat this source names: a camera is an input device seated like a pad, never
/// hardware named directly. <see langword="null"/> means the enclosing seat scope (an identity's HUD panel, a
/// seat-scoped probe socket) or seat 1 at world scope. Validated within <c>1..population.localSeats</c> when present.
/// Omitted from the wire when null.</param>
public sealed record WorldCameraSettings(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldFeedProfile? Profile = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCameraControls? Controls = null,
    WorldCameraSensor Sensor = WorldCameraSensor.Color,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Seat = null);
/// <summary>The settings of the <c>capture</c> producer: a live compositor capture of a desktop window keyed by title,
/// or of a whole monitor keyed by index. <paramref name="MonitorIndex"/> null is window mode; non-null is whole-monitor
/// mode, and <paramref name="WindowTitle"/> is then unused.</summary>
/// <param name="WindowTitle">The captured window's title in window mode; <see langword="null"/> in monitor mode.
/// Omitted from the wire when null.</param>
/// <param name="Profile">This capture's output extent and maximum refresh cadence.</param>
/// <param name="MonitorIndex">The 0-based monitor to capture whole (0 is the primary), or <see langword="null"/> for
/// window mode. Omitted from the wire when null.</param>
public sealed record WorldCaptureSettings(
    WorldFeedProfile Profile,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WindowTitle = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MonitorIndex = null);
/// <summary>
/// The settings shapes of the image producers the engine ships, and the one binding of a
/// <see cref="WorldScreenSource.Producer"/>'s settings object to a typed shape. A binding reads the object through the
/// world document's own serializer, so a member the shape does not declare is refused by name and a member it requires
/// is refused when absent, exactly as a document row is; the result is kept per source, so a source read every frame
/// binds once.
/// </summary>
public static class WorldImageProducerSettings {
    /// <summary>The camera producer's id.</summary>
    public const string CameraId = "camera";
    /// <summary>The desktop-capture producer's id.</summary>
    public const string CaptureId = "capture";
    /// <summary>The flat-colour producer's id.</summary>
    public const string ColorId = "color";
    /// <summary>The producer id of a <see cref="WorldScreenSource.Machine"/> source's render-graph instance. The machine
    /// arm stays typed because it names a <c>machines</c> row, so no document producer may take this id.</summary>
    public const string MachineId = "machine";
    /// <summary>The producer id of a <see cref="WorldScreenSource.Probe"/> source's render-graph instance. The probe arm
    /// stays typed because it names a <c>probes</c> row, so no document producer may take this id.</summary>
    public const string ProbeId = "probe";
    /// <summary>The QR producer's id.</summary>
    public const string QrId = "qr";
    /// <summary>The test-pattern producer's id.</summary>
    public const string TestPatternId = "testPattern";
    /// <summary>The world map producer's id.</summary>
    public const string WorldMapId = "worldMap";

    private static readonly Puck.Abstractions.CodeDerivedTable<WorldScreenSource.Producer, Binding> Bindings = new();

    private static bool TryReadShipped<T>(WorldScreenSource? source, string id, [NotNullWhen(returnValue: true)] out T? settings) where T : class {
        if (
            (source is WorldScreenSource.Producer producer) &&
            string.Equals(
                a: producer.Id,
                b: id,
                comparisonType: StringComparison.Ordinal
            ) &&
            (Bind<T>(producer: producer).Value is T bound)
        ) {
            settings = bound;

            return true;
        }

        settings = null;

        return false;
    }

    /// <summary>Binds a producer source's settings object to a settings shape.</summary>
    /// <typeparam name="T">The settings shape, registered with the world document's serializer.</typeparam>
    /// <param name="producer">The producer source.</param>
    /// <returns>The bound settings, or the refusal naming what did not bind.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="producer"/> is <see langword="null"/>.</exception>
    public static (T? Value, string? Refusal) Bind<T>(WorldScreenSource.Producer producer) where T : class {
        ArgumentNullException.ThrowIfNull(argument: producer);

        var binding = Bindings.GetValue(
            derive: static source => {
                var buffer = new ArrayBufferWriter<byte>();

                using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
                    writer.WriteStartObject();

                    if (source.Settings is { } members) {
                        foreach (var (name, value) in members) {
                            writer.WritePropertyName(propertyName: name);
                            value.WriteTo(writer: writer);
                        }
                    }

                    writer.WriteEndObject();
                }

                return new Binding(Json: buffer.WrittenMemory.ToArray());
            },
            key: producer
        );

        lock (binding.Gate) {
            if (binding.Shape != typeof(T)) {
                try {
                    binding.Value = JsonSerializer.Deserialize(
                        jsonTypeInfo: WorldJsonContext.Default.For<T>(),
                        utf8Json: binding.Json
                    );
                    binding.Refusal = ((binding.Value is null)
                        ? "settings must be an object"
                        : null
                    );
                } catch (JsonException exception) {
                    binding.Value = null;
                    binding.Refusal = exception.Message;
                }

                binding.Shape = typeof(T);
            }

            return (((T?)binding.Value), binding.Refusal);
        }
    }
    /// <summary>Returns a producer source for settings: its id and its settings object as the document writes it.</summary>
    /// <typeparam name="T">The settings shape.</typeparam>
    /// <param name="id">The producer's id.</param>
    /// <param name="settings">The settings.</param>
    /// <returns>The source.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> or <paramref name="settings"/> is
    /// <see langword="null"/>.</exception>
    public static WorldScreenSource.Producer SourceOf<T>(string id, T settings) where T : class {
        ArgumentNullException.ThrowIfNull(argument: id);
        ArgumentNullException.ThrowIfNull(argument: settings);

        var element = JsonSerializer.SerializeToElement(
            jsonTypeInfo: WorldJsonContext.Default.For<T>(),
            value: settings
        );
        var members = new Dictionary<string, JsonElement>(comparer: StringComparer.Ordinal);

        foreach (var member in element.EnumerateObject()) {
            members[member.Name] = member.Value.Clone();
        }

        return new WorldScreenSource.Producer(
            Id: id,
            Settings: members
        );
    }
    /// <summary>Reads a source as the camera producer's, when it is one whose settings bind.</summary>
    /// <param name="source">The source.</param>
    /// <param name="camera">The camera settings, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="source"/> names the camera producer with valid settings.</returns>
    public static bool TryCamera(WorldScreenSource? source, [NotNullWhen(returnValue: true)] out WorldCameraSettings? camera) => TryReadShipped(
        id: CameraId,
        settings: out camera,
        source: source
    );
    /// <summary>Returns whether a screen source captures a desktop window or a whole monitor, the sources a local user
    /// can open as a passthrough source by engaging its screen.</summary>
    /// <param name="source">The screen's source, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="source"/> is the capture producer with valid
    /// settings.</returns>
    public static bool IsPassthroughCapture(WorldScreenSource? source) => TryCapture(
        capture: out _,
        source: source
    );
    /// <summary>Reads a source as the capture producer's, when it is one whose settings bind.</summary>
    /// <param name="source">The source.</param>
    /// <param name="capture">The capture settings, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="source"/> names the capture producer with valid settings.</returns>
    public static bool TryCapture(WorldScreenSource? source, [NotNullWhen(returnValue: true)] out WorldCaptureSettings? capture) => TryReadShipped(
        id: CaptureId,
        settings: out capture,
        source: source
    );
    /// <summary>Reads a source as the QR producer's, when it is one whose settings bind.</summary>
    /// <param name="source">The source.</param>
    /// <param name="qr">The QR settings, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="source"/> names the QR producer with valid settings.</returns>
    public static bool TryQr(WorldScreenSource? source, [NotNullWhen(returnValue: true)] out WorldQrSettings? qr) => TryReadShipped(
        id: QrId,
        settings: out qr,
        source: source
    );

    // One source's settings object, written once as JSON, and its last binding.
    private sealed class Binding(byte[] Json) {
        public Lock Gate { get; } = new();
        public byte[] Json { get; } = Json;

        public string? Refusal { get; set; }
        public Type? Shape { get; set; }
        public object? Value { get; set; }
    }
}
