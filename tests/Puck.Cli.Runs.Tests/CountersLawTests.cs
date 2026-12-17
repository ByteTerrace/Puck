using System.Text.Json;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Cli.Counters;
using Puck.World;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// CONTRACT UNDER TEST: the counters reading <c>puck bench counters</c> takes tags every count it reads from
/// <c>world.counters --json</c> with the class the World's legend declares, loosened to a per-backend-deterministic pass's
/// class (a GPU node's submission and revision are pacing), and refuses a reading it cannot trust. How two readings are
/// compared is <c>puck bench compare</c>'s (tests/Puck.Cli.Bench.Tests/BenchCompareLawTests.cs).
/// </summary>
public sealed partial class CountersLawTests {
    // Synthetic counter legend and samples mix executed and skipped passes on any machine.
    private const string Reading = """
        {"sources":[{"name":"state.arena","counts":{"state.arena.visits":12}}],
         "gpu":{"device":{"backend":"vulkan","adapter":"Example GPU","vendor":4318,"device":10118,"driver":"566.36","driver.raw":2374860800,"api":"1.4.303","driver.name":"","driver.id":0,"conformance":""},
                "nodes":[{"name":"world","sample":{"submission":61,"revision":3,"passes":[{"label":"upload","class":"per-backend-deterministic","state":"executed","details":[],"counts":{"gpu.dispatches":1}},{"label":"mask","class":"deterministic","state":"executed","details":[],"counts":{"gpu.dispatches":1}},{"label":"sky","class":"deterministic","state":"skipped","details":[]}],"outside":{"gpu.command-buffers":1}},"lifetime":{"gpu.created.pipelines":14}}]},
         "allocation":{"gcMode":"workstation, concurrent","windows":{"world.counters.read":0}},
         "kinds":{"state.arena.visits":{"unit":"lanes","class":"deterministic"},"gpu.dispatches":{"unit":"count","class":"deterministic"},"gpu.command-buffers":{"unit":"count","class":"deterministic"},"gpu.created.pipelines":{"unit":"count","class":"per-backend-deterministic"}}}
        """;

    private static GpuDeviceIdentity Device(string backend) => new(
        AdapterName: "Example GPU",
        ApiVersion: "1.4.303",
        Backend: backend,
        DeviceId: 0x2786U,
        DriverVersion: "566.36",
        DriverVersionRaw: 0x8D8D8000UL,
        VendorId: 0x10DEU
    );
    [Fact]
    public void AReadingTagsEveryCountWithItsClass() {
        using var document = JsonDocument.Parse(json: Reading);

        Assert.True(condition: CountersReading.TryRead(
            backend: "vulkan",
            compiler: "toolchain",
            height: 144,
            reading: document.RootElement,
            reason: out var reason,
            run: out var run,
            width: 256
        ), userMessage: reason);

        string Class(string kind, string? pass = null) =>
            run.Counts.Single(predicate: count => ((count.Kind == kind) && (count.Pass == pass))).Class switch {
                WorkClass.Deterministic => "deterministic",
                WorkClass.PerBackendDeterministic => "per-backend-deterministic",
                WorkClass.Pacing => "pacing",
                _ => "allocation-zero-nonzero",
            };

        Assert.Equal(actual: Class(kind: "state.arena.visits"), expected: "deterministic");
        Assert.Equal(actual: Class(kind: "gpu.dispatches", pass: "upload"), expected: "per-backend-deterministic");
        Assert.Equal(actual: Class(kind: "gpu.dispatches", pass: "mask"), expected: "deterministic");
        Assert.Equal(actual: Class(kind: "gpu.command-buffers"), expected: "deterministic");
        Assert.Equal(actual: Class(kind: "gpu.created.pipelines"), expected: "per-backend-deterministic");
        Assert.Equal(actual: Class(kind: CountersReading.SubmissionKind), expected: "pacing");
        Assert.Equal(actual: Class(kind: CountersReading.RevisionKind), expected: "pacing");
        Assert.Equal(actual: Class(kind: "world.counters.read"), expected: "allocation-zero-nonzero");
        Assert.Equal(actual: run.GcMode, expected: "workstation, concurrent");
        Assert.Equal(actual: run.Device, expected: Device(backend: "vulkan"));
        Assert.Equal(
            actual: run.Passes.Select(selector: static pass => $"{pass.Node}/{pass.Label}/{pass.State}"),
            expected: ["world/upload/Executed", "world/mask/Executed", "world/sky/Skipped"]
        );
    }
    [Fact]
    public void AReadingItCannotTrustIsRefused() {
        static string Refusal(string reading, string backend = "vulkan") {
            using var document = JsonDocument.Parse(json: reading);

            Assert.False(condition: CountersReading.TryRead(
                backend: backend,
                compiler: "toolchain",
                height: 144,
                reading: document.RootElement,
                reason: out var reason,
                run: out _,
                width: 256
            ));

            return reason;
        }

        Assert.Contains(expectedSubstring: "device reports vulkan", actualString: Refusal(backend: "directx", reading: Reading));
        Assert.Contains(expectedSubstring: "not in the reading's kinds legend", actualString: Refusal(reading: Reading.Replace(comparisonType: StringComparison.Ordinal, newValue: "\"state.arena.other\":{\"unit\"", oldValue: "\"state.arena.visits\":{\"unit\"")));
        Assert.Contains(expectedSubstring: "unknown class", actualString: Refusal(reading: Reading.Replace(comparisonType: StringComparison.Ordinal, newValue: "\"class\":\"PerBackend\"", oldValue: "\"class\":\"per-backend-deterministic\"")));
        Assert.Contains(expectedSubstring: "pass 'mask' has the unknown class 'pacing'", actualString: Refusal(reading: Reading.Replace(comparisonType: StringComparison.Ordinal, newValue: "\"label\":\"mask\",\"class\":\"pacing\"", oldValue: "\"label\":\"mask\",\"class\":\"deterministic\"")));
        Assert.Contains(expectedSubstring: "device is unavailable", actualString: Refusal(reading: """{"sources":[],"gpu":{"device":null,"nodes":[]},"allocation":{"gcMode":"x","windows":{}},"kinds":{}}"""));
        Assert.Contains(expectedSubstring: "no gpu section", actualString: Refusal(reading: """{"sources":[],"allocation":{"gcMode":"x","windows":{}},"kinds":{}}"""));
    }
    [Fact]
    public void OnlyTheOneResponseInALegsOutputIsRead() {
        var line = $"[world.counters: {Reading.ReplaceLineEndings(replacementText: string.Empty)}]";

        Assert.True(condition: CountersReading.TryRead(backend: "vulkan", compiler: "toolchain", height: 144, reason: out var reason, run: out _, stdout: ["[world.cadence: off]", line, "[wire.errors: 0 rejected]"], width: 256), userMessage: reason);
        Assert.False(condition: CountersReading.TryRead(backend: "vulkan", compiler: "toolchain", height: 144, reason: out reason, run: out _, stdout: [line, line], width: 256));
        Assert.Contains(actualString: reason, expectedSubstring: "found 2");
        Assert.False(condition: CountersReading.TryRead(backend: "vulkan", compiler: "toolchain", height: 144, reason: out reason, run: out _, stdout: [], width: 256));
    }
    [Fact]
    public void TheDeviceIsSpelledAsWorldCountersWritesIt() {
        var identity = Device(backend: "directx") with { ConformanceVersion = "1.4.1.0", DriverId = 4U, DriverName = "Example driver" };
        var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(utf8Json: buffer)) {
            identity.WriteJson(writer: writer);
        }

        Assert.Equal(
            actual: JsonSerializer.Deserialize(jsonTypeInfo: WorldJsonContext.Default.GpuDeviceIdentity, utf8Json: buffer.ToArray()),
            expected: identity
        );
    }
}
