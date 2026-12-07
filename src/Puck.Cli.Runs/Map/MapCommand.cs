using System.CommandLine;
using System.Globalization;
using System.Numerics;

using Puck.Abstractions.Waiting;
using Puck.Cli.Motion;
using Puck.SignedDistance.Queries;
using Puck.World;
using Puck.World.Client;

namespace Puck.Cli.Map;

/// <summary>
/// <c>puck map &lt;world&gt;</c>: a world from above, read headless and deterministically from its own documents
/// (<see cref="WorldMap"/>). It builds the world's presentation query field, the solid scene a camera, a probe and a pick
/// ask, maps its ground, every scatter copy at the fields' authored values, the routes, the fixed cameras and the spawn
/// points, writes the image as a PNG and prints one legend line for each mark. A running World draws the same map with its
/// bodies and their trails (<c>world.map</c>). Exit codes: 0 written, 1 the world could not be read or mapped, 2 a
/// usage error.
/// </summary>
public static class MapCommand {
    /// <summary>Creates the verb.</summary>
    /// <returns>The <c>map</c> command.</returns>
    public static Command Create() {
        var worldArgument = new Argument<string>(name: "world") { Description = "The world: a package folder or a .puck document." };
        var outOption = new Option<string?>(name: "--out") { Description = "The PNG to write (default: <world>.map.png in the working directory)." };
        var pixelsOption = new Option<int>(name: "--pixels") { DefaultValueFactory = static _ => 512, Description = "Pixels along the map's longer side, 16 to 4096." };
        var boundsOption = new Option<string?>(name: "--bounds") { Description = "The rectangle to map, as minX,minZ,maxX,maxZ in metres (default: the spawn points and fixed cameras, padded 40 m)." };
        var fieldOption = new Option<string?>(name: "--field") { Description = "A field lattice row to tint the ground by, such as moisture." };
        var noScatterOption = new Option<bool>(name: "--no-scatter") { Description = "Leave the scatter copies out." };
        var command = new Command(description: "Maps a world from above: its ground, scatter, routes, cameras and spawn points, as a PNG and a legend.", name: "map") {
            worldArgument,
            outOption,
            pixelsOption,
            boundsOption,
            fieldOption,
            noScatterOption,
        };

        command.SetAction(action: parseResult => Run(
            bounds: parseResult.GetValue(option: boundsOption),
            field: parseResult.GetValue(option: fieldOption),
            outPath: parseResult.GetValue(option: outOption),
            pixels: parseResult.GetValue(option: pixelsOption),
            scatter: !parseResult.GetValue(option: noScatterOption),
            worldPath: parseResult.GetValue(argument: worldArgument)!
        ));

        return command;
    }

    private static int Run(string worldPath, string? outPath, int pixels, string? bounds, string? field, bool scatter) {
        if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: worldPath, reason: out var reason)) {
            Console.Error.WriteLine(value: $"map: '{fullPath}': {reason}");
            return 1;
        }
        if ((pixels < 16) || (pixels > 4096)) {
            Console.Error.WriteLine(value: "map: --pixels takes 16 to 4096.");
            return 2;
        }

        var cameras = FixedCameras(definition: definition, worldPath: worldPath);
        var extent = WorldMap.ExtentOf(cameras: cameras, definition: definition);

        if (bounds is not null) {
            var parts = bounds.Split(separator: ',');

            if ((parts.Length != 4) || !parts.All(predicate: static part => float.TryParse(provider: CultureInfo.InvariantCulture, result: out _, s: part, style: NumberStyles.Float))) {
                Console.Error.WriteLine(value: "map: --bounds takes minX,minZ,maxX,maxZ in metres.");
                return 2;
            }
            var values = parts.Select(selector: static part => float.Parse(provider: CultureInfo.InvariantCulture, s: part, style: NumberStyles.Float)).ToArray();

            extent = (values[0], values[1], values[2], values[3]);
        }

        var presentation = new WorldPresentationField();

        presentation.Rebuild(definition: definition, faces: []);
        presentation.Adopt(wait: WaitDeadline.In(budget: TimeSpan.FromMinutes(minutes: 10)));
        if (presentation.Field is not { } queryField) {
            Console.Error.WriteLine(value: $"map: '{fullPath}' built no presentation query field.");
            return 1;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // What the field did for the map: the ground probes and their samples, the box bounds that proved the air over
        // each block of columns empty, and the regions the field's index recorded and dropped.
        var (marchesBefore, samplesBefore) = (SdfQueryWork.ProcessWork.Read(kind: SdfQueryWork.Marches), SdfQueryWork.ProcessWork.Read(kind: SdfQueryWork.Samples));
        var (regionsBefore, resetsBefore) = (SdfFieldEvaluator.RegionWork.Read(kind: SdfFieldEvaluator.RegionsBuilt), SdfFieldEvaluator.RegionWork.Read(kind: SdfFieldEvaluator.RegionResets));
        WorldMap map;

        try {
            map = WorldMap.Draw(
                cameras: cameras,
                definition: definition,
                field: queryField,
                request: new WorldMapRequest(Field: field, MaxX: extent.MaxX, MaxZ: extent.MaxZ, MinX: extent.MinX, MinZ: extent.MinZ, Pixels: pixels, Scatter: scatter, Workers: Environment.ProcessorCount)
            );
        } catch (ArgumentException exception) {
            Console.Error.WriteLine(value: $"map: {exception}");
            return 1;
        }

        var path = Path.GetFullPath(path: (outPath ?? $"{Path.GetFileNameWithoutExtension(path: fullPath.TrimEnd(Path.DirectorySeparatorChar, '/'))}.map.png"));

        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: started);

        var (marches, samples) = ((SdfQueryWork.ProcessWork.Read(kind: SdfQueryWork.Marches) - marchesBefore), (SdfQueryWork.ProcessWork.Read(kind: SdfQueryWork.Samples) - samplesBefore));

        map.WritePng(path: path);
        Console.Out.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"map: wrote {path} ({map.Width}x{map.Height}, {map.Cell:F3} m a pixel, west {extent.MinX:F1} north {extent.MinZ:F1} east {extent.MaxX:F1} south {extent.MaxZ:F1}, north up) in {elapsed.TotalSeconds:F1} s"));
        Console.Out.WriteLine(value: (map.Ground.FromCache
            ? "map: the ground was read back from the derived cache"
            : string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"map: the ground took {map.Ground.BoxBounds} box bounds and {marches} probes of {samples} samples ({(samples / ((double)Math.Max(val1: 1L, val2: marches))):F1} a probe); the field's index recorded {(SdfFieldEvaluator.RegionWork.Read(kind: SdfFieldEvaluator.RegionsBuilt) - regionsBefore)} regions and dropped them all {(SdfFieldEvaluator.RegionWork.Read(kind: SdfFieldEvaluator.RegionResets) - resetsBefore)} times")));
        foreach (var line in map.Legend) { Console.Out.WriteLine(value: $"  {line}"); }

        return 0;
    }
    // The world's fixed cameras (no anchor), with the eye and aim point their rigs resolve to, as the camera clearance of
    // puck motion resolves them; none when the world's cameras cannot be compiled offline.
    private static IReadOnlyList<WorldMapCamera> FixedCameras(WorldDefinition definition, string worldPath) {
        if (!MotionClearance.TryCreate(clearance: out var clearance, error: out _, worldPath: worldPath) || (clearance is null)) { return []; }
        var cameras = new List<WorldMapCamera>();

        foreach (var camera in definition.Cameras) {
            if ((camera.Anchor is not null) || (camera.Anchors is not null)) { continue; }
            if (clearance.TryResolve(camera: camera.Name, eye: out var eye, position: Vector3.Zero, target: out var target, yawDegrees: 0.0)) {
                cameras.Add(item: new WorldMapCamera(Eye: eye, FieldOfView: 1f, Name: camera.Name, Target: target));
            }
        }
        return cameras;
    }
}
