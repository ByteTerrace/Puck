using Puck.AdvancedGamingBrick;
using Puck.Assets;
using Puck.World;
using Puck.World.Client;
using System.CommandLine;
using System.Text.Json;

namespace Puck.Cli;

/// <summary>Prewarms the source-backed products runtime loaders consume, into a player package.</summary>
public static class PlayerDerivedProducts {
    /// <summary>The derived products a set of world definitions reference: the AGB BIOS when a machine of the AGB engine
    /// takes the bundled firmware, and each authored Rust guest variant an addon row's module path names.</summary>
    public sealed class Needs {
        private readonly Dictionary<string, WasmGuestBuild> m_guests = new(comparer: StringComparer.Ordinal);
        private readonly List<WorldDefinition> m_maps = [];

        /// <summary>Gets whether a machine takes the bundled AGB BIOS.</summary>
        public bool AgbBios { get; private set; }
        /// <summary>Gets the Rust guest variants addon rows name, by their first logical output.</summary>
        public IReadOnlyCollection<WasmGuestBuild> Guests => m_guests.Values;
        /// <summary>Gets the definitions that show their world map (<see cref="WorldMapProducer.ShownIn"/>), whose ground
        /// a player derives at its first boot unless the package carries it.</summary>
        public IReadOnlyList<WorldDefinition> Maps => m_maps;

        /// <summary>Notes what one definition references.</summary>
        /// <param name="definition">The definition.</param>
        /// <param name="documentDirectory">The directory beside which its addon module paths resolve.</param>
        public void Note(WorldDefinition definition, string documentDirectory) {
            if (WorldMapProducer.ShownIn(definition: definition).Count != 0) {
                m_maps.Add(item: definition);
            }
            foreach (var machine in definition.Machines) {
                AgbBios |= (
                    string.Equals(a: machine.Engine, b: AdvancedGamingBrickEngine.EngineId, comparisonType: StringComparison.Ordinal) &&
                    !((machine.Configuration.ValueKind == JsonValueKind.Object) && machine.Configuration.TryGetProperty(propertyName: "firmware", value: out _))
                );
            }
            foreach (var addon in definition.Addons) {
                if (
                    WorldDocumentPaths.TryResolve(documentDirectory: documentDirectory, path: addon.ModulePath, reason: out _, resolved: out var module) &&
                    WasmGuestBuild.TryFind(build: out var build, path: module, workspace: out _)
                ) {
                    m_guests[build!.Outputs[0]] = build;
                }
            }
        }
    }

    /// <summary>Creates the shared player-cache preparation command, which prewarms every product the engine can
    /// derive.</summary>
    /// <returns>The prewarm command.</returns>
    public static Command Create() {
        var output = CliOptions.Output(description: "Player directory receiving the prewarmed derived cache.", required: true);
        var command = new Command(description: "Produce the AGB BIOS and every Rust addon cache for a player build; needs clang and ld.lld, and a Rust toolchain with wasm32-unknown-unknown.", name: "prewarm") { output };

        command.SetAction(action: result => {
            Prepare(output: Path.GetFullPath(path: result.GetRequiredValue(option: output)), agbBios: true, guests: WasmGuestBuild.ReadBuilds(), maps: []);
            return 0;
        });
        return command;
    }
    /// <summary>Produces the named derived products without copying repository binaries.</summary>
    /// <param name="output">The player's asset or executable directory.</param>
    /// <param name="agbBios">Whether to produce the native AGB BIOS.</param>
    /// <param name="guests">The authored Rust guest variants to produce.</param>
    /// <param name="maps">The definitions whose map's ground to derive (<see cref="Needs.Maps"/>).</param>
    public static void Prepare(string output, bool agbBios, IReadOnlyCollection<WasmGuestBuild> guests, IReadOnlyList<WorldDefinition> maps) {
        var cache = Path.Combine(path1: output, path2: DerivedBytes.ShippingDirectoryName);

        if (agbBios) {
            _ = AgbFirmwareCompiler.GetImage(packageDirectory: cache, prewarm: true);
        }
        foreach (var build in guests) {
            _ = build.GetImage(packageDirectory: cache, prewarm: true);
        }
        Console.WriteLine(value: $"Prewarmed {(agbBios ? "the AGB BIOS and " : string.Empty)}{guests.Count} Rust addon guest(s) in {Puck.Abstractions.PuckPaths.Slashed(path: cache)}.");
        PrepareGround(cache: cache, maps: maps);
    }

    // Derives each map-showing world's ground over the lattice its map producer draws, from the field a World presents
    // it with, so the player's minimap reads it on its first boot. The ground is a cache whose miss the player derives
    // again, so a world whose field cannot be keyed or built is named and skipped, never fatal.
    private static void PrepareGround(string cache, IReadOnlyList<WorldDefinition> maps) {
        foreach (var definition in maps) {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();

            if (WorldPresentationField.Of(definition: definition, wait: Puck.Abstractions.Waiting.WaitDeadline.In(budget: TimeSpan.FromMinutes(minutes: 10))) is not { } field) {
                Console.Error.WriteLine(value: $"Skipped the map ground of '{definition.DocumentId}': it builds no presentation field, so a player derives it.");
                continue;
            }

            // Maps of one column edge and top share their tiles, so each such window is derived once.
            var (shipped, tiles) = (0, 0);

            foreach (var window in WorldMapProducer.ShownIn(definition: definition).Select(selector: settings => WorldMapProducer.PreparedWindow(definition: definition, settings: settings)).Distinct()) {
                var ground = WorldGroundHeights.Derive(grid: window, ground: WorldMap.GroundOf(field: field), workers: Environment.ProcessorCount);

                shipped += ground.Ship(packageDirectory: cache);
                tiles += ground.TileCount;
            }

            Console.WriteLine(value: $"Prewarmed {shipped} of the {tiles} map ground tiles of '{definition.DocumentId}' in {System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: started).TotalSeconds:F1} s{((shipped < tiles) ? "; the rest read a sampled field, whose values no key names, so a player derives them" : string.Empty)}.");
        }
    }
}
