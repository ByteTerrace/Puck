using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Cli.Counters;
using Puck.World;
using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>Laws for detail identities through readings and reports; their comparison is bench compare's
/// (tests/Puck.Cli.Bench.Tests/BenchCompareLawTests.cs).</summary>
public sealed class CountersDetailLawTests {
    [Fact]
    public void ReadingRetainsExecutedAndSkippedDetailsWithTheirPassClass() {
        // Synthetic GPU reading with the same detail label under an executed and a skipped pass.
        using var json = JsonDocument.Parse(json: """
            {"sources":[],"gpu":{"device":{"backend":"vulkan","adapter":"GPU","vendor":1,"device":2,"driver":"d","driver.raw":0,"api":"a","driver.name":"","driver.id":0,"conformance":""},
            "nodes":[{"name":"world","sample":{"submission":1,"revision":1,"passes":[
            {"label":"sky","class":"per-backend-deterministic","state":"executed","counts":{"gpu.dispatches":3},"details":[{"label":"plain","counts":{"gpu.dispatches":1}},{"label":"stars","counts":{"gpu.dispatches":2}}]},
            {"label":"shadow","class":"deterministic","state":"skipped","details":[{"label":"plain"},{"label":"slot:0"}]}],"outside":{}},"lifetime":null}]},
            "allocation":{"gcMode":"test","windows":{}},"kinds":{"gpu.dispatches":{"unit":"count","class":"deterministic"}}}
            """);

        Assert.True(condition: CountersReading.TryRead(reading: json.RootElement, backend: "vulkan", width: 8, height: 8,
            compiler: "test", run: out var run, reason: out var reason), userMessage: reason);
        Assert.Equal(expected: 3, actual: run.Counts.Count(predicate: static count => (count.Kind == "gpu.dispatches")));
        var stars = Assert.Single(collection: run.Counts, predicate: static count => (count.Detail == "stars"));

        Assert.Equal(expected: 2L, actual: stars.Value);
        Assert.Equal(expected: WorkClass.PerBackendDeterministic, actual: stars.Class);
        Assert.Equal(expected: new[] { "plain", "slot:0" }, actual: run.Passes[1].Details);
    }
    [Fact]
    public void ReportsRequireDetailKeysAndPassDetails() {
        var report = Report(run: Run(counts: [Count(detail: null, value: 1)]));
        var json = JsonNode.Parse(json: JsonSerializer.Serialize(value: report, jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport))!;

        json["runs"]![0]!["counts"]![0]!.AsObject().Remove(propertyName: "detail");
        Assert.Throws<JsonException>(testCode: () => JsonSerializer.Deserialize(json: json.ToJsonString(), jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport));
        json = JsonNode.Parse(json: JsonSerializer.Serialize(value: report, jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport))!;
        json["runs"]![0]!["passes"]![0]!.AsObject().Remove(propertyName: "details");
        Assert.Throws<JsonException>(testCode: () => JsonSerializer.Deserialize(json: json.ToJsonString(), jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport));
    }

    private static GpuDeviceIdentity Device => new(Backend: "vulkan", AdapterName: "GPU", VendorId: 1, DeviceId: 2,
        DriverVersion: "d", DriverVersionRaw: 0, ApiVersion: "a");

    private static WorldCount Count(string? detail, long value) => new(Source: "gpu", Node: "world", Pass: "sky",
        Kind: GpuWork.SkyHashes.Name, Class: WorkClass.PerBackendDeterministic, Value: value, Detail: detail);
    private static WorldCountersRun Run(IReadOnlyList<WorldCount> counts) => new(Backend: "vulkan", Device: Device,
        Width: 8, Height: 8, Compiler: "test", GcMode: "test", Counts: counts,
        Passes: [new WorldCountersPass(Class: WorkClass.Deterministic, Label: "sky", Node: "world", State: GpuPassState.Executed) { Details = ["plain", "stars", "clouds"] }]);
    private static WorldCountersReport Report(WorldCountersRun run) => new(Revision: new WorldCountersRevision(Commit: "test", SourceState: "test"),
        Workload: "world.json", Script: "script.txt", Runs: [run]);
}
