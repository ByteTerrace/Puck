using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.SdfVm;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.World.Tests;

/// <summary>THE LAW: the views pass's probe gather (<c>sdfMeshProbesAt</c>, <c>shade/sdf-mesh-irradiance.hlsli</c>) and
/// the CPU's (<see cref="SdfMeshIrradiance.TryGather(Vector3, Vector3, Span{ValueTuple{int, int, int}}, Span{float})"/>)
/// read the same probes with the same weights. A storeyed hall at the High tier is traced and published on the CPU; the
/// shipped gather then runs on both hardware backends over the published table words and the pass-block parameters
/// <see cref="SdfFrameBlock.WriteMeshIrradiance"/> packs, at receivers on floors, slab undersides, walls, an exhibit, an end
/// wall just past the finest window, the inside of a sealed room, surfaces past every window, and the far storeys of a
/// four-storey annex (4.5 m storeys, where an isotropic 8 m level would hold a probe plane in every other storey), whose
/// floors, ceilings and walls blend the storey level's share with another stage's, including walls under the roof slab
/// a coarse corner reaches across. Each receiver must answer from the same sixteen slots (the chosen and remainder stages' levels and cells), each
/// slot's weight within <see cref="WeightTolerance"/> of the CPU's, with the same share and each stage measured or not
/// alike.
/// <para>THE LAW, for light visibility: the occluded-light masks the probe service keys from the probes' traced-light
/// lists (<c>sdfProbeLightsKey</c>, <c>passes/sdf-probe-lights.hlsli</c>) and the views' reader of them
/// (<c>sdfMeshLightVisibility</c>) answer what <see cref="SdfMeshIrradianceProbe.SeesLight"/> answers over the CPU gather:
/// at each receiver, the weight of the measured slots whose list leaves the light visible, or whose level's table does
/// not key it. Seeded lists over the hall's probes and tables of two mask units, one unit and none
/// (<see cref="SdfMeshProbeLightTables"/>) cover ranks in each word, lights a table leaves out and lights past every map.</para></summary>
[SupportedOSPlatform("windows10.0.15063")]
[Trait("Category", "Gpu")]
public sealed class SdfMeshIrradianceGatherDeviceLawTests {
    private const string Kernel = "sdf-mesh-irradiance.comp";
    private const int Rows = 9;
    // Float rounding apart from the CPU's double octahedral encode and the record's FP16 offsets.
    private const float WeightTolerance = 0.002f;

    [Fact]
    public void VulkanGathersTheProbesTheCpuGathers() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfMeshIrradianceGatherDeviceLawTests));

        Verify(services: device.Services, extension: ".spv");
    }
    [Fact]
    public void DirectXGathersTheProbesTheCpuGathers() {
        using var device = DirectXTestDevices.Hardware();

        Verify(services: device.Services, extension: ".dxil");
    }

    [Fact]
    public void VulkanReadsTheMasksAsTheCpuReadsTheLists() {
        using var device = HeadlessVulkanDevice.Create(applicationName: nameof(SdfMeshIrradianceGatherDeviceLawTests));

        VerifyMasks(services: device.Services, extension: ".spv");
    }
    [Fact]
    public void DirectXReadsTheMasksAsTheCpuReadsTheLists() {
        using var device = DirectXTestDevices.Hardware();

        VerifyMasks(services: device.Services, extension: ".dxil");
    }

    private readonly record struct Receiver(Vector3 Point, Vector3 Normal);

    // The lights the mask law's lists name, indices below this.
    private const int MaskLightCount = 200;
    // The lights the mask law reads: ranks in both units of level zero's table, lights a table leaves out (multiples of
    // seven at level zero), one past every table's map, and the lowest and highest listed indices.
    private static readonly uint[] MaskLights = [0u, 5u, 7u, 31u, 32u, 64u, 127u, 128u, 129u, 150u, 160u, 199u, 250u];

    private static void VerifyMasks(GpuDeviceServices services, string extension) {
        using var volume = new SdfMeshIrradiance();
        var (parameters, records) = Trace(volume: volume, frame: Hall());
        var slots = (records.Length / SdfMeshIrradianceProbe.ProbeWords);
        var counts = new int[SdfMeshIrradianceProbe.Levels];
        var first = new int[SdfMeshIrradianceProbe.Levels];
        var tables = new List<int>[SdfMeshIrradianceProbe.Levels];

        // Level zero keys every light but the multiples of seven (two mask units), level one every third light below 150
        // (one unit), level two none.
        for (var level = 0; (level < counts.Length); level++) {
            var keyed = level;

            counts[level] = parameters.Window(level: level).Count;
            first[level] = ((level == 0) ? 0 : (first[(level - 1)] + counts[(level - 1)]));
            tables[level] = [.. Enumerable.Range(start: 0, count: MaskLightCount).Where(predicate: light => keyed switch {
                0 => ((light % 7) != 0),
                1 => ((light < 150) && ((light % 3) == 0)),
                _ => false,
            })];
        }
        Assert.Equal(expected: slots, actual: counts.Sum());

        var keys = SdfMeshProbeLightTables.Of(counts: counts, tables: tables);
        var words = new uint[SdfMeshIrradianceProbe.TableWords(slots: slots)];
        var plane = SdfMeshIrradianceProbe.ListPlaneWord(slots: slots);
        var masks = new uint[keys.TotalWords];

        records.CopyTo(array: words, index: 0);
        for (var slot = 0; (slot < slots); slot++) { ListOf(slot: slot).CopyTo(array: words, index: (plane + (slot * SdfMeshIrradianceProbe.LightWords))); }
        keys.Words.CopyTo(array: masks, index: 0);
        // Every mask word set before keying, so a word the conversion fails to clear reads occluded.
        masks.AsSpan(start: keys.Words.Length).Fill(value: uint.MaxValue);

        var receivers = Receivers();

        using var table = Upload<uint>(services: services, data: words);
        using var keyedWords = Upload<uint>(services: services, data: masks);
        // The kernel writes the masks, which Direct3D 12 allows only in device-local memory: they are copied there first.
        using var lights = services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: keyedWords.SizeBytes, usage: GpuBufferUsage.Storage);
        using (var commands = services.CommandPoolFactory.Create(name: default)) {
            var command = commands.CommandBufferHandle;

            services.Recorder.BeginCommandBuffer(commandBufferHandle: command);
            services.Recorder.CopyBuffer(commandBufferHandle: command, destinationBufferHandle: lights.BufferHandle, sizeBytes: keyedWords.SizeBytes, sourceBufferHandle: keyedWords.BufferHandle);
            services.Recorder.EndCommandBuffer(commandBufferHandle: command);
            services.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);
        }
        using var input = Upload<Vector4>(services: services, data: Points(receivers: receivers));
        using var levels = Upload<uint>(services: services, data: PackedParameters(parameters: parameters));
        using var asked = Upload<uint>(services: services, data: MaskLights);

        _ = Dispatch(buffers: [(table, 4, false), (lights, 4, true)], extension: extension, groups: (uint)((slots + 63) / 64),
            image: null, kernel: "sdf-mesh-light-keys.comp", services: services);

        var results = Dispatch(buffers: [(table, 4, false), (input, 16, false), (levels, 16, false), (lights, 4, false), (asked, 4, false)],
            extension: extension, groups: (uint)receivers.Length, image: (Binding: 3, Height: (uint)MaskLights.Length), kernel: "sdf-mesh-light-masks.comp", services: services);
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];
        var occluded = 0;
        var unkeyed = 0;

        for (var index = 0; (index < receivers.Length); index++) {
            var receiver = receivers[index];

            Assert.True(condition: volume.TryGather(cells: cells, normal: receiver.Normal, point: receiver.Point, reports: default, selection: out var selection, weights: weights));
            for (var row = 0; (row < MaskLights.Length); row++) {
                var light = (int)MaskLights[row];
                var expected = 0f;

                for (var corner = 0; (corner < SdfMeshIrradiance.GatherSlots); corner++) {
                    if ((weights[corner] <= 0f) || !((corner < 8) ? selection.Measured : selection.RemainderMeasured)) { continue; }

                    var level = ((corner < 8) ? selection.Level : selection.RemainderLevel);
                    var cell = cells[corner];
                    var slot = (first[level] + SdfMeshIrradiance.SlotOf(dims: parameters.Window(level: level).Dims, x: cell.X, y: cell.Y, z: cell.Z));
                    var listed = SdfMeshIrradianceProbe.SeesLight(probeLights: ListOf(slot: slot), lightIndex: light);
                    var keyed = (tables[level].BinarySearch(item: light) >= 0);

                    if (!listed) {
                        if (keyed) { occluded++; } else { unkeyed++; }
                    }
                    if (listed || !keyed) { expected += weights[corner]; }
                }

                var gpu = results[((row * receivers.Length) + index)].X;

                Assert.True(condition: (MathF.Abs(x: (gpu - expected)) <= (SdfMeshIrradiance.GatherSlots * WeightTolerance)),
                    userMessage: $"receiver {index} at {receiver.Point} facing {receiver.Normal}: light {light} reads {gpu} on the GPU and {expected} on the CPU");
            }
        }
        Assert.True(condition: (occluded > 0), userMessage: "no measured slot reads a keyed light occluded");
        Assert.True(condition: (unkeyed > 0), userMessage: "no measured slot lists a light its table leaves out");
    }
    // A slot's traced-light list for the mask law, a function of the slot alone: up to sixteen distinct lights below
    // MaskLightCount (thirteen apart, which no sixteen steps wrap onto), a third of them visible.
    private static uint[] ListOf(int slot) {
        var list = new uint[SdfMeshIrradianceProbe.LightWords];
        var start = ((slot * 37) % MaskLightCount);

        for (var entry = 0; (entry < (slot % (SdfMeshIrradianceProbe.LightWords + 1))); entry++) {
            list[entry] = SdfMeshIrradianceProbe.PackLight(lightIndex: ((start + (entry * 13)) % MaskLightCount), visible: (((slot + entry) % 3) == 0));
        }
        return list;
    }

    private static void Verify(GpuDeviceServices services, string extension) {
        using var volume = new SdfMeshIrradiance();
        var (parameters, words) = Trace(volume: volume, frame: Hall());
        var receivers = Receivers();
        var results = Run(extension: extension, parameters: parameters, receivers: receivers, services: services, words: words);
        var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
        var weights = new float[SdfMeshIrradiance.GatherSlots];
        var levels = new int[SdfMeshIrradianceProbe.Levels];
        var blended = 0;

        Assert.True(condition: parameters.Window(level: 0).Present && parameters.Middle.Present && parameters.Far.Present);
        for (var level = 1; (level < levels.Length); level++) { levels[level] = (levels[(level - 1)] + parameters.Window(level: (level - 1)).Count); }
        for (var index = 0; (index < receivers.Length); index++) {
            var receiver = receivers[index];

            Assert.True(condition: volume.TryGather(cells: cells, normal: receiver.Normal, point: receiver.Point, reports: default, selection: out var selection, weights: weights));

            var label = string.Create(provider: CultureInfo.InvariantCulture, handler: $"receiver {index} at {receiver.Point} facing {receiver.Normal}, {selection}");
            var flags = results[((8 * receivers.Length) + index)];

            if (selection.RemainderLevel >= 0) { blended++; }
            for (var corner = 0; (corner < SdfMeshIrradiance.GatherSlots); corner++) {
                var gpuWeight = results[(((corner >> 2) * receivers.Length) + index)][corner & 3];
                var gpuSlot = results[(((4 + (corner >> 2)) * receivers.Length) + index)][corner & 3];
                var level = ((corner < 8) ? selection.Level : selection.RemainderLevel);
                var cell = cells[corner];
                var slot = ((weights[corner] > 0f) ? (levels[level] + SdfMeshIrradiance.SlotOf(dims: parameters.Window(level: level).Dims, x: cell.X, y: cell.Y, z: cell.Z)) : -1);

                Assert.True(condition: (MathF.Abs(x: (gpuWeight - weights[corner])) <= WeightTolerance),
                    userMessage: $"{label}: slot {corner} weighs {gpuWeight} on the GPU and {weights[corner]} on the CPU");
                if ((weights[corner] > WeightTolerance) || (gpuWeight > WeightTolerance)) {
                    Assert.True(condition: (gpuSlot == slot), userMessage: $"{label}: slot {corner} reads probe {gpuSlot} on the GPU and {slot} on the CPU");
                }
            }
            Assert.True(condition: (MathF.Abs(x: (flags.X - selection.Share)) <= WeightTolerance), userMessage: $"{label}: share {flags.X} on the GPU");
            Assert.True(condition: ((flags.Y == 1f) == selection.Measured), userMessage: $"{label}: measured differs");
            Assert.True(condition: ((flags.Z == 1f) == selection.RemainderMeasured), userMessage: $"{label}: remainder measured differs");
        }
        Assert.True(condition: (blended > 0), userMessage: "no receiver blends two stages");
    }
    // Receivers over the hall's surfaces, an exhibit, the end wall just past the finest window, and floors past each window.
    private static Receiver[] Receivers() {
        var receivers = new List<Receiver>();

        for (var x = -9.3f; (x < 24f); x += 1.37f) {
            for (var z = -5.2f; (z < 5.5f); z += 2.31f) {
                receivers.Add(item: new Receiver(Normal: Vector3.UnitY, Point: new Vector3(x: x, y: 0f, z: z)));
                receivers.Add(item: new Receiver(Normal: -Vector3.UnitY, Point: new Vector3(x: x, y: 4f, z: z)));
                receivers.Add(item: new Receiver(Normal: Vector3.UnitY, Point: new Vector3(x: x, y: 4.3f, z: z)));
            }
            for (var y = 0.4f; (y < 8.2f); y += 1.13f) {
                if ((y > 3.9f) && (y < 4.4f)) { continue; }
                receivers.Add(item: new Receiver(Normal: Vector3.UnitZ, Point: new Vector3(x: x, y: y, z: -5.7f)));
            }
        }
        for (var y = 0.3f; (y < 8.2f); y += 0.71f) {
            for (var z = -5.4f; (z < 5.5f); z += 1.53f) {
                receivers.Add(item: new Receiver(Normal: -Vector3.UnitX, Point: new Vector3(x: EndWall, y: y, z: z)));
                receivers.Add(item: new Receiver(Normal: Vector3.UnitX, Point: new Vector3(x: -9.7f, y: y, z: z)));
            }
        }
        foreach (var normal in new[] { -Vector3.UnitX, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) {
            receivers.Add(item: new Receiver(Normal: normal, Point: (new Vector3(x: 10.5f, y: 1f, z: 0f) + (normal * 0.5f))));
        }
        for (var y = 0.2f; (y < 3f); y += 0.7f) {
            receivers.Add(item: new Receiver(Normal: -Vector3.UnitX, Point: new Vector3(x: 63f, y: y, z: 1.65f)));
            receivers.Add(item: new Receiver(Normal: Vector3.UnitX, Point: new Vector3(x: 60.3f, y: y, z: 1.1f)));
        }
        foreach (var x in new[] { 30f, 70f, 140f, 400f, 2000f }) {
            receivers.Add(item: new Receiver(Normal: Vector3.UnitY, Point: new Vector3(x: x, y: 0f, z: 0f)));
        }
        // The annex's far storeys: floors, ceilings and walls of its second storey, and the walls of its top storey under
        // the roof slab.
        for (var x = 40.7f; (x < AnnexEnd); x += 4.6f) {
            receivers.Add(item: new Receiver(Normal: Vector3.UnitY, Point: new Vector3(x: x, y: AnnexStorey, z: (AnnexMiddle + 1.3f))));
            receivers.Add(item: new Receiver(Normal: -Vector3.UnitY, Point: new Vector3(x: x, y: ((2f * AnnexStorey) - 0.3f), z: (AnnexMiddle - 2.1f))));
            foreach (var y in new[] { (AnnexStorey + 1.3f), (AnnexStorey + 3.1f), ((3f * AnnexStorey) + 2.1f), ((3f * AnnexStorey) + 3.0f) }) {
                receivers.Add(item: new Receiver(Normal: Vector3.UnitZ, Point: new Vector3(x: x, y: y, z: (AnnexMiddle - 6f))));
                receivers.Add(item: new Receiver(Normal: -Vector3.UnitZ, Point: new Vector3(x: x, y: y, z: (AnnexMiddle + 6f))));
            }
        }
        return receivers.ToArray();
    }

    // A four-storey annex beside the hall, its storeys 4.5 m apart over 0.3 m slabs, 12 m wide, from x = 34 to AnnexEnd.
    private const float AnnexStorey = 4.5f;
    private const float AnnexMiddle = 26f;
    private const float AnnexStart = 34f;
    private const float AnnexEnd = 70f;

    private static IEnumerable<SdfMeshDraw> Annex() {
        for (var storey = 0; (storey <= 4); storey++) {
            var top = (storey * AnnexStorey);

            yield return Draw(low: new Vector3(x: (AnnexStart - 0.3f), y: (top - 0.3f), z: (AnnexMiddle - 6.3f)), high: new Vector3(x: (AnnexEnd + 0.3f), y: top, z: (AnnexMiddle + 6.3f)));
        }
        yield return Draw(low: new Vector3(x: (AnnexStart - 0.3f), y: 0f, z: (AnnexMiddle - 6.3f)), high: new Vector3(x: (AnnexEnd + 0.3f), y: (4f * AnnexStorey), z: (AnnexMiddle - 6f)));
        yield return Draw(low: new Vector3(x: (AnnexStart - 0.3f), y: 0f, z: (AnnexMiddle + 6f)), high: new Vector3(x: (AnnexEnd + 0.3f), y: (4f * AnnexStorey), z: (AnnexMiddle + 6.3f)));
        yield return Draw(low: new Vector3(x: (AnnexStart - 0.3f), y: 0f, z: (AnnexMiddle - 6f)), high: new Vector3(x: AnnexStart, y: (4f * AnnexStorey), z: (AnnexMiddle + 6f)));
        yield return Draw(low: new Vector3(x: AnnexEnd, y: 0f, z: (AnnexMiddle - 6f)), high: new Vector3(x: (AnnexEnd + 0.3f), y: (4f * AnnexStorey), z: (AnnexMiddle + 6f)));
    }

    // The end wall's inner face, just past the High tier's finest window about a camera at the origin.
    private const float EndWall = 24.3f;

    private static SdfMesh Box(Vector3 low, Vector3 high) {
        Vector3[] positions = [
            new(x: low.X, y: low.Y, z: low.Z), new(x: high.X, y: low.Y, z: low.Z), new(x: high.X, y: high.Y, z: low.Z), new(x: low.X, y: high.Y, z: low.Z),
            new(x: low.X, y: low.Y, z: high.Z), new(x: high.X, y: low.Y, z: high.Z), new(x: high.X, y: high.Y, z: high.Z), new(x: low.X, y: high.Y, z: high.Z),
        ];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5];

        return new SdfMesh(indices: indices, positions: positions);
    }
    private static SdfMeshDraw Draw(Vector3 low, Vector3 high) => new(identity: new object(), material: 0, mesh: Box(high: high, low: low), objectToWorld: Matrix4x4.Identity);
    // A two-storey hall 12 m wide, its storeys 4 m apart over 0.3 m slabs, from x = -10 to the end wall, with an exhibit
    // block on its floor, a sunlit ground outside and a sealed room 3 m on a side 60 m out; the camera stands in the hall
    // at the origin.
    private static SdfFrame Hall() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(value: 0.8f)));

        builder.Sphere(material: material, radius: 0.1f);

        var lights = new SdfLights();

        lights.Set(index: 0, light: new SdfLight(Color: Vector3.One, Direction: Vector3.Normalize(value: new Vector3(x: 0.3f, y: 1f, z: 0.2f)), Kind: SdfLightKind.Directional, Param: 0f, Shadows: true, Weight: 1000f));
        lights.Set(index: 1, light: new SdfLight(Color: Vector3.One, Direction: new Vector3(x: 5f, y: 3f, z: 0f), Kind: SdfLightKind.Point, Param: 20f, Shadows: true, Weight: SdfPhotometry.PositionalWeight(candela: 2000f)));
        lights.Count = 2;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        var gains = new SdfIndirectGains(Emission: 0f, Feedback: 1f, Lights: 1f, Screens: 0f, Sky: 1f);

        return new SdfFrame(
            Program: builder.Build(),
            ProgramChanged: true,
            Views: [new SdfViewSnapshot(Camera: CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: 0f, y: 2f, z: 0f), target: new Vector3(x: 1f, y: 2f, z: 0f), viewportHeight: 4u, viewportWidth: 4u), Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f))],
            Time: 0f
        ) {
            ConvergesLighting = true,
            FarDistance = 120f,
            IndirectBounces = 1,
            IndirectGains = gains,
            IndirectSources = gains.Sources,
            IndirectTier = SdfIndirectTier.High,
            Lights = lights,
            MeshDraws = [
                Draw(low: new Vector3(x: -200f, y: -0.6f, z: -200f), high: new Vector3(x: 2200f, y: -0.3f, z: 200f)),
                Draw(low: new Vector3(x: -10.3f, y: -0.3f, z: -6.3f), high: new Vector3(x: (EndWall + 0.3f), y: 0f, z: 6.3f)),
                Draw(low: new Vector3(x: -10.3f, y: 4f, z: -6.3f), high: new Vector3(x: (EndWall + 0.3f), y: 4.3f, z: 6.3f)),
                Draw(low: new Vector3(x: -10.3f, y: 8.3f, z: -6.3f), high: new Vector3(x: (EndWall + 0.3f), y: 8.6f, z: 6.3f)),
                Draw(low: new Vector3(x: -10.3f, y: 0f, z: -6.3f), high: new Vector3(x: (EndWall + 0.3f), y: 8.3f, z: -6f)),
                Draw(low: new Vector3(x: -10.3f, y: 0f, z: 6f), high: new Vector3(x: (EndWall + 0.3f), y: 8.3f, z: 6.3f)),
                Draw(low: new Vector3(x: -10.3f, y: 0f, z: -6f), high: new Vector3(x: -10f, y: 8.3f, z: 6f)),
                Draw(low: new Vector3(x: EndWall, y: 0f, z: -6f), high: new Vector3(x: (EndWall + 0.3f), y: 8.3f, z: 6f)),
                Draw(low: new Vector3(x: 10f, y: 0f, z: -0.5f), high: new Vector3(x: 11f, y: 2f, z: 0.5f)),
                Draw(low: new Vector3(x: 60f, y: -0.3f, z: 0f), high: new Vector3(x: 63.3f, y: 0f, z: 3.3f)),
                Draw(low: new Vector3(x: 60f, y: 3f, z: 0f), high: new Vector3(x: 63.3f, y: 3.3f, z: 3.3f)),
                Draw(low: new Vector3(x: 60f, y: 0f, z: 0f), high: new Vector3(x: 60.3f, y: 3f, z: 3.3f)),
                Draw(low: new Vector3(x: 63f, y: 0f, z: 0f), high: new Vector3(x: 63.3f, y: 3f, z: 3.3f)),
                Draw(low: new Vector3(x: 60.3f, y: 0f, z: 0f), high: new Vector3(x: 63f, y: 3f, z: 0.3f)),
                Draw(low: new Vector3(x: 60.3f, y: 0f, z: 3f), high: new Vector3(x: 63f, y: 3f, z: 3.3f)),
                .. Annex(),
            ],
        };
    }
    // Stages the volume until it settles, returning the parameters and the table it last published.
    private static (SdfMeshIrradianceParameters Parameters, uint[] Words) Trace(SdfMeshIrradiance volume, SdfFrame frame) {
        var words = Array.Empty<uint>();
        var parameters = default(SdfMeshIrradianceParameters);
        var deadline = DateTime.UtcNow.AddSeconds(value: 300d);

        do {
            parameters = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.High, write: memory => words = memory.ToArray());
            Thread.Sleep(millisecondsTimeout: 20);
        } while (volume.Settling && (DateTime.UtcNow < deadline));

        Assert.False(condition: volume.Settling, userMessage: volume.Describe());
        Assert.True(condition: (words.Length > 0), userMessage: volume.Describe());
        return (parameters, words);
    }
    private static Vector4[] Run(GpuDeviceServices services, string extension, SdfMeshIrradianceParameters parameters, Receiver[] receivers, uint[] words) {
        var packed = PackedParameters(parameters: parameters);
        var points = Points(receivers: receivers);

        using var table = Upload<uint>(services: services, data: words);
        using var input = Upload<Vector4>(services: services, data: points);
        using var levels = Upload<uint>(services: services, data: packed);

        return Dispatch(buffers: [(table, 4, false), (input, 16, false), (levels, 16, false)], extension: extension,
            groups: (uint)receivers.Length, image: (Binding: 3, Height: Rows), kernel: Kernel, services: services);
    }
    // The pass-block parameters the gather reads, as SdfFrameBlock packs them: a header row, each level's window, then each
    // level's spacing.
    private static uint[] PackedParameters(SdfMeshIrradianceParameters parameters) {
        var block = new byte[SdfFrameBlock.SizeBytes];

        SdfFrameBlock.WriteMeshIrradiance(block: block, volume: in parameters);

        var levelsOffset = ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.MeshIrradianceLevels));
        var spacingsOffset = ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.MeshIrradianceSpacings));
        var packed = new uint[(4 * (1 + (2 * SdfMeshIrradianceProbe.Levels)))];

        MemoryMarshal.Cast<byte, uint>(span: block.AsSpan(length: (16 * SdfMeshIrradianceProbe.Levels), start: levelsOffset)).CopyTo(destination: packed.AsSpan(start: 4));
        MemoryMarshal.Cast<byte, uint>(span: block.AsSpan(length: (16 * SdfMeshIrradianceProbe.Levels), start: spacingsOffset)).CopyTo(destination: packed.AsSpan(start: (4 * (1 + SdfMeshIrradianceProbe.Levels))));
        return packed;
    }
    // Each receiver's point, then its normal.
    private static Vector4[] Points(Receiver[] receivers) {
        var points = new Vector4[(2 * receivers.Length)];

        for (var index = 0; (index < receivers.Length); index++) {
            points[(2 * index)] = new Vector4(value: receivers[index].Point, w: 0f);
            points[((2 * index) + 1)] = new Vector4(value: receivers[index].Normal, w: 0f);
        }
        return points;
    }
    private static IGpuStorageBuffer Upload<T>(GpuDeviceServices services, ReadOnlySpan<T> data) where T : unmanaged {
        var buffer = services.BufferFactory.CreateHostVisible(name: default, sizeBytes: (ulong)(data.Length * Marshal.SizeOf<T>()), usage: GpuBufferUsage.Storage);

        buffer.Write<T>(data: data);
        return buffer;
    }
    // Dispatches a law kernel's `groups` groups and waits for it: its group 3 binds `buffers` in order, read-only or
    // read-write, at every binding but the results image's, which `image` names with its height (its width is `groups`).
    // Returns the image's texels, or none without an image.
    private static Vector4[] Dispatch(GpuDeviceServices services, string kernel, string extension, uint groups,
        (IGpuBuffer Buffer, uint Stride, bool Writes)[] buffers, (uint Binding, uint Height)? image) {
        var bindings = new List<GpuGroupBinding>();
        var at = 0u;

        foreach (var (_, _, writes) in buffers) {
            if (at == image?.Binding) { bindings.Add(item: new GpuGroupBinding(binding: at++, kind: GpuBindingKind.StorageImage)); }
            bindings.Add(item: new GpuGroupBinding(binding: at++, kind: (writes ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer)));
        }
        if (at == image?.Binding) { bindings.Add(item: new GpuGroupBinding(binding: at, kind: GpuBindingKind.StorageImage)); }

        var description = new GpuComputePipelineDescription(Bindings: [], Name: kernel, PushConstantBinding: null,
            Layout: new GpuPipelineLayoutDescription(groups: [new GpuGroupLayoutDescription(ordinal: 3, bindings: [.. bindings])], pushesIndex: false, stages: GpuShaderStage.Compute));
        using var module = services.ShaderModuleFactory.Create(stage: GpuShaderStage.Compute,
            bytecode: File.ReadAllBytes(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Assets", path3: "Shaders", path4: (kernel + extension))));
        using var pipeline = services.PipelineFactory.Create(computeShaderModule: module, description: description, name: default);
        using var output = ((image is { } results) ? services.ImageFactory.Create(format: GpuPixelFormat.R32G32B32A32Float, height: results.Height, name: default,
            usage: GpuImageUsage.Storage, width: groups) : null);
        using var readback = services.SurfaceTransferFactory.CreateReadback();
        using var commands = services.CommandPoolFactory.Create(name: default);
        var pool = services.Bindings.CreatePool(name: default, sizes: GpuDescriptorPoolSizes.ForGroups(groups: description.Layout!.Groups));

        try {
            var set = services.Bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[3], name: default, poolHandle: pool);

            foreach (var binding in bindings) {
                if (binding.Kind == GpuBindingKind.StorageImage) {
                    services.Bindings.WriteStorageImage(arrayElement: 0, binding: binding.Binding, descriptorSetHandle: set, imageViewHandle: output!.ImageViewHandle);
                    continue;
                }

                var (buffer, stride, _) = buffers[(int)(binding.Binding - (((image is { } named) && (binding.Binding > named.Binding)) ? 1u : 0u))];

                services.Bindings.WriteBuffer(binding: binding.Binding, bufferHandle: buffer.BufferHandle, bufferSize: buffer.SizeBytes,
                    descriptorSetHandle: set, elementStride: stride, kind: binding.Kind);
            }

            var recorder = services.Recorder;
            var command = commands.CommandBufferHandle;

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            if (output is not null) {
                recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: output.ImageHandle,
                    sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe, oldLayout: GpuImageLayout.Undefined,
                    destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader, newLayout: GpuImageLayout.General);
            }
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: pipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: 3, pipelineLayoutHandle: pipeline.LayoutHandle);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: groups, groupCountY: 1, groupCountZ: 1);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            services.QueueSubmitter.SubmitAndWait(commandBufferHandles: [command]);
            if (output is null) { return []; }

            var result = readback.Read(format: GpuPixelFormat.R32G32B32A32Float, height: image!.Value.Height, width: groups,
                sourceImageHandle: output.ImageHandle, sourceLayout: GpuImageLayout.General);

            return MemoryMarshal.Cast<byte, Vector4>(span: result.Span).ToArray();
        } finally {
            services.Bindings.DestroyPool(poolHandle: pool);
        }
    }
}
