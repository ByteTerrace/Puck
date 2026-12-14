using System.Globalization;
using System.Numerics;

using Puck.Commands;
using Puck.World.Client;

namespace Puck.World;

/// <summary>
/// The <c>world.map</c> verb: the running World's map from above (<see cref="WorldMap"/>), the map <c>puck map</c> draws
/// from the documents, over the world the World runs now: its live definition, the presentation query field it already
/// holds (<see cref="WorldClient.StaticField"/>) and its bodies where the presentation draws them, with the trail each has
/// walked since sampling began. It draws on a worker, so the frame thread never waits for it, and writes a PNG on the
/// World's machine; <c>world.map status</c> reads the last map's legend. Presentation only: nothing reaches the
/// simulation.
/// </summary>
/// <param name="client">The boot world's presentation client.</param>
public sealed class WorldMapCommandModule(WorldClient client) : ICommandModule, IDisposable {
    private const string Verb = "world.map";
    private const int TrailCapacity = 2400;
    private static readonly CommandForms Forms = CommandForms.Of(verb: Verb, "[<file.png>] [pixels:<16..4096>] [field:<row>] [bounds:<minX,minZ,maxX,maxZ>] [scatter:off]", "status", "trail on|off");
    private static readonly TimeSpan TrailPeriod = TimeSpan.FromMilliseconds(milliseconds: 250);

    private readonly Lock m_gate = new();
    private readonly Dictionary<int, Queue<Vector3>> m_trails = [];
    private Timer? m_sampler;
    private Task? m_drawing;
    private string m_status = $"[{Verb}: no map drawn yet]";

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Local,
            bindability: CommandBindability.Unbindable,
            name: Verb,
            description: $"Draws the running world from above, as puck map does from its documents, with every live body and its trail: {Forms.Spelling}. The ground is the presentation query field the World holds; the scatter copies are the world's generator's at the fields' authored values; the routes, fixed cameras and spawn points are the live definition's. The file (default world.map.png in the working directory) is written on the World's machine by a worker; the answer names it at once, and status reads the last map's size, the seconds it took and one legend line for each mark. The bounds default to the spawn points and fixed cameras, padded 40 m; trail on samples each live body's drawn position four times a second (up to {TrailCapacity} points a body) and trail off stops and forgets.",
            forms: Forms,
            handler: (_, args) => Handle(args: args),
            routing: CommandRouting.Immediate
        );
    }
    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            m_sampler?.Dispose();
            m_sampler = null;
        }
    }

    // The verb draws on a thread of its own, which no frame or tick waits on.
    [OffPool(reason: OffPoolReason.Tool)]
    private CommandResult Handle(WireArgs args) {
        if ((args.Count == 1) && args.Is(index: 0, value: "status")) {
            lock (m_gate) { return new CommandResult(Output: m_status); }
        }
        if ((args.Count == 2) && args.Is(index: 0, value: "trail")) {
            if (args.Is(index: 1, value: "on")) {
                lock (m_gate) { m_sampler ??= new Timer(callback: _ => SampleTrails(), dueTime: TimeSpan.Zero, period: TrailPeriod, state: null); }
                return new CommandResult(Output: $"[{Verb}: trail sampling on]");
            }
            if (args.Is(index: 1, value: "off")) {
                lock (m_gate) {
                    m_sampler?.Dispose();
                    m_sampler = null;
                    m_trails.Clear();
                }
                return new CommandResult(Output: $"[{Verb}: trail sampling off, trails forgotten]");
            }
            return Forms.Refuse();
        }

        var path = Path.GetFullPath(path: "world.map.png");
        var pixels = 512;
        string? field = null;
        var scatter = true;
        (float MinX, float MinZ, float MaxX, float MaxZ)? bounds = null;

        for (var index = 0; (index < args.Count); index++) {
            var token = args[index].ToString();

            if (token.StartsWith(value: "pixels:", comparisonType: StringComparison.Ordinal)) {
                if (!int.TryParse(provider: CultureInfo.InvariantCulture, result: out pixels, s: token["pixels:".Length..]) || (pixels < 16) || (pixels > 4096)) { return Forms.Refuse(); }
            } else if (token.StartsWith(value: "field:", comparisonType: StringComparison.Ordinal)) {
                field = token["field:".Length..];
            } else if (token is "scatter:off") {
                scatter = false;
            } else if (token.StartsWith(value: "bounds:", comparisonType: StringComparison.Ordinal)) {
                var parts = token["bounds:".Length..].Split(separator: ',');
                var values = new float[4];

                if ((parts.Length != 4) || !parts.Select(selector: (part, at) => float.TryParse(provider: CultureInfo.InvariantCulture, result: out values[at], s: part, style: NumberStyles.Float)).All(predicate: static ok => ok)) { return Forms.Refuse(); }
                bounds = (values[0], values[1], values[2], values[3]);
            } else if (token.EndsWith(value: ".png", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                path = Path.GetFullPath(path: token);
            } else {
                return Forms.Refuse();
            }
        }
        lock (m_gate) {
            if (m_drawing is { IsCompleted: false }) { return CommandResult.Error(output: $"[{Verb}: a map is still being drawn; read world.map status]"); }

            var definition = client.Definition;
            var bodies = Bodies();
            var cameras = WorldMap.FixedCameras(client: client, definition: definition);
            var extent = (bounds ?? WorldMap.ExtentOf(cameras: cameras, definition: definition));
            var request = new WorldMapRequest(Field: field, MaxX: extent.MaxX, MaxZ: extent.MaxZ, MinX: extent.MinX, MinZ: extent.MinZ, Paint: WorldMapProducer.PaintIn(definition: definition), Pixels: pixels, Scatter: scatter);

            var read = client.StaticField;
            if (read.Field is not { } queryField) {
                read.Dispose();
                return CommandResult.Error(output: $"[{Verb}: the World holds no presentation query field yet]");
            }
            m_status = $"[{Verb}: drawing {path}]";
            m_drawing = Task.Run(action: () => {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                string status;

                try {
                    var map = WorldMap.Draw(bodies: bodies, cameras: cameras, definition: definition, field: queryField, request: request);

                    map.WritePng(path: path);
                    status = string.Join(separator: Environment.NewLine, values: map.Legend.Prepend(element: string.Create(provider: CultureInfo.InvariantCulture,
                        handler: $"[{Verb}: wrote {path} {map.Width}x{map.Height} {map.Cell:F3} m a pixel, west {extent.MinX:F1} north {extent.MinZ:F1} east {extent.MaxX:F1} south {extent.MaxZ:F1}, north up, in {System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: started).TotalSeconds:F1} s]")));
                } catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException) {
                    status = $"[{Verb}: drawing {path} failed: {exception.Message}]";
                } finally { read.Dispose(); }
                lock (m_gate) { m_status = status; }
            });
        }

        return new CommandResult(Output: $"[{Verb}: drawing {path} on a worker; world.map status reads it when done]");
    }

    // Every live body where the presentation draws it, with its trail.
    private List<WorldMapBody> Bodies() {
        var bodies = new List<WorldMapBody>();

        for (var index = 0; (index < client.EntityCapacity); index++) {
            if (!client.IsActive(index: index)) { continue; }
            var forward = Vector3.Transform(rotation: client.Orientation(index: index), value: -Vector3.UnitZ);
            var yaw = float.RadiansToDegrees(radians: MathF.Atan2(y: (0f - forward.X), x: (0f - forward.Z)));

            bodies.Add(item: new WorldMapBody(
                Label: $"body:{index}",
                Position: client.Position(index: index),
                Trail: (m_trails.TryGetValue(key: index, value: out var trail) ? [.. trail] : []),
                YawDegrees: yaw
            ));
        }
        return bodies;
    }
    // One sample of each live body's drawn position, a point kept only once the body has moved a quarter metre.
    private void SampleTrails() {
        lock (m_gate) {
            for (var index = 0; (index < client.EntityCapacity); index++) {
                if (!client.IsActive(index: index)) { continue; }
                var at = client.Position(index: index);

                if (!m_trails.TryGetValue(key: index, value: out var trail)) { m_trails[index] = trail = new Queue<Vector3>(); }
                if ((trail.Count > 0) && (Vector3.DistanceSquared(value1: trail.Last(), value2: at) < 0.0625f)) { continue; }
                trail.Enqueue(item: at);
                if (trail.Count > TrailCapacity) { _ = trail.Dequeue(); }
            }
        }
    }
}
