using System.Text.Json.Serialization.Metadata;
using Puck.SignedDistance;
using Puck.Testing;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.World.Presentation.Tests;

// The shipped sky presets: each template in skies.puck, expanded inside a world's sky or atmosphere block, lowers to
// ordinary render.sky or render.atmosphere rows, and those rows resolve to the stack or the air the template spells, layer
// by layer under its own labels, with the argument it was given reaching its layer.
public sealed partial class WorldRenderLightingSkyLawTests {
    private const string SkiesSource = $"{ShippedWorldDocuments.WorldDirectory}/standard/skies.puck";

    // The sky a world importing skies.puck resolves when its sky block (or the given section's) expands the given preset
    // call.
    private static SdfSky PresetSky(string call, string section = "sky") {
        using var scratch = new TemporaryDirectory(prefix: "puck-sky-preset-");
        var source = Path.Combine(path1: scratch.RootPath, path2: "probe.puck");

        // The library and every standard library its imports reach (the sun is a star, a star's pull is gravity's), so a
        // library that gains an import still compiles here.
        var libraries = new List<string> { "skies" };

        for (var at = 0; (at < libraries.Count); at++) {
            foreach (var line in File.ReadLines(path: RepositoryPaths.Resolve(relativePath: $"{ShippedWorldDocuments.WorldDirectory}/standard/{libraries[at]}.puck"))) {
                if (line.StartsWith(value: "import \"", comparisonType: StringComparison.Ordinal) && (line.IndexOf(value: '"', startIndex: 8) is > 8 and var end) &&
                    (line[8..end] is var imported) && !imported.Contains(value: '/') && !libraries.Contains(item: imported)) {
                    libraries.Add(item: imported);
                }
            }
        }
        foreach (var library in libraries) {
            File.Copy(destFileName: Path.Combine(path1: scratch.RootPath, path2: $"{library}.puck"), sourceFileName: RepositoryPaths.Resolve(relativePath: $"{ShippedWorldDocuments.WorldDirectory}/standard/{library}.puck"));
        }
        File.WriteAllText(
            contents: $"schema: \"puck.world.definition.v1\"\ndocumentId: \"probe\"\n\nimport \"skies\"\n\nrender {{\n  {section} {{\n    {call}\n  }}\n}}\n",
            path: source
        );

        var compilation = WorldCompileSession.Shared.CompileFile(path: source);

        Assert.True(condition: compilation.Success, userMessage: $"{call} does not compile against {SkiesSource}.");
        Assert.True(
            condition: WorldJsonPayload.TryParse(
                error: out var error,
                info: ((JsonTypeInfo<WorldRenderDefaults>)WorldJsonContext.Default.Options.GetTypeInfo(type: typeof(WorldRenderDefaults))),
                json: compilation.RequireJson()["render"]!.ToJsonString(),
                value: out var render
            ),
            userMessage: error
        );

        return Resolve(defaults: BaseDefaults() with { Atmosphere = render.Atmosphere, Sky = render.Sky }).Sky;
    }
    private static (SdfSkyLayerKind Kind, string Label)[] StackOf(SdfSky sky) => [.. Enumerable.Range(count: sky.LayerCount, start: 0).Select(selector: index => (sky.LayerAt(index: index).Kind, sky.LabelAt(index: index)))];

    [Fact]
    public void EachShippedPresetResolvesToTheStackItSpells() {
        var clearDay = PresetSky(call: "clearDay(cloudiness: 0.4)");

        Assert.Equal(
            actual: StackOf(sky: clearDay),
            expected: [(SdfSkyLayerKind.Gradient, "air"), (SdfSkyLayerKind.Disc, "sun"), (SdfSkyLayerKind.Clouds, "cumulus")]
        );
        Assert.Equal(expected: 0.4f, actual: clearDay.Parameters<SdfSkyClouds>(index: 2).Coverage);
        Assert.Equal(expected: 0.0006f, actual: PresetSky(call: "clearDayAir()", section: "atmosphere").Atmosphere.FogDensity);

        var starryNight = PresetSky(call: "starryNight(density: 32)");

        Assert.Equal(
            actual: StackOf(sky: starryNight),
            expected: [(SdfSkyLayerKind.Gradient, "air"), (SdfSkyLayerKind.Stars, "stars")]
        );
        Assert.Equal(expected: 32f, actual: starryNight.Parameters<SdfSkyStars>(index: 1).Density);

        var polarNight = PresetSky(call: "polarNight(clock: \"night\", intensity: 2)");

        Assert.Equal(
            actual: StackOf(sky: polarNight),
            expected: [(SdfSkyLayerKind.Gradient, "air"), (SdfSkyLayerKind.Stars, "stars"), (SdfSkyLayerKind.Aurora, "curtains")]
        );
        // The curtains at the preset's night-sky luminance, two nits.
        Assert.Equal(expected: 4f, actual: polarNight.Parameters<SdfSkyAurora>(index: 2).Intensity);

        var overcast = PresetSky(call: "overcast(cover: 0.7)");

        Assert.Equal(
            actual: StackOf(sky: overcast),
            expected: [(SdfSkyLayerKind.Gradient, "air"), (SdfSkyLayerKind.Clouds, "deck")]
        );
        Assert.Equal(expected: 0.7f, actual: overcast.Parameters<SdfSkyClouds>(index: 1).Coverage);
        Assert.Equal(expected: 0.01f, actual: PresetSky(call: "overcastAir()", section: "atmosphere").Atmosphere.FogDensity);
    }
}
