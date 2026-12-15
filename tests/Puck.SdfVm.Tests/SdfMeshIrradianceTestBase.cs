using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>Provides a probe volume, its clock and test geometry. Each law owns and disposes its volumes.</summary>
public abstract class SdfMeshIrradianceTestBase : IDisposable {
    // The volume, its own trace scene and the law's independent geometry queries share a single budget.
    private protected Puck.Hosting.Jobs.MemoryAccount Account { get; } = SdfTestMemory.TraceAccount();
    private readonly List<SdfMeshIrradiance> m_volumes = [];

    /// <summary>Disposes the volumes the law made.</summary>
    public void Dispose() {
        foreach (var volume in m_volumes) { volume.Dispose(); }
        m_volumes.Clear();
        // A job or a reader it served can hold the last scene past the volume's disposal.
        TestLiveness.Until(step: () => Account.ReadOwners().Owners.Count == 0,
            reason: () => $"The trace still holds {string.Join(", ", Account.ReadOwners().Owners.Select(owner => owner.Name))}.");
    }
    // A volume the law owns, disposed with it, on a clock the law steps by frames (Step), so the grants its budget makes
    // are the frames the law drives, never the wall time they take.
    // Native storage as the World gives it, behind the guard that ends the run at a double free, an overrun or a write
    // into freed storage, so the laws drive the volume's native lifetimes (its words, blocks and geometry copies).
    private static readonly Puck.Abstractions.Memory.GuardedAllocator Native = new(inner: new Puck.Abstractions.Memory.SystemAllocator(), quarantineBytes: (64L << 20));

    protected SdfMeshIrradiance Volume(int? eraBits = null) {
        var volume = new SdfMeshIrradiance(allocator: Native, eraBits: eraBits, account: Account) { Time = VirtualClock.ForDevice() };

        m_volumes.Add(item: volume);
        return volume;
    }
    // Lets a span of the volume's clock pass, a frame by default.
    protected static void Step(SdfMeshIrradiance volume, TimeSpan? span = null) => ((VirtualClock)volume.Time).Advance(by: (span ?? VirtualClock.Frame));

    // A uniform sky of one colour, in nits.
    protected static SdfSky UniformSky(Vector3 color) {
        var sky = new SdfSky();
        var gradient = new SdfSkyGradient { Count = 2u };

        sky.ClearLayers();
        gradient.SetStop(color: color, elevation: -1f, index: 0);
        gradient.SetStop(color: color, elevation: 1f, index: 1);
        _ = sky.Add(label: "uniform", parameters: gradient, visibility: SdfSkyVisibility.Both);
        return sky;
    }
    // The device's reading of a frame's sky, made from the CPU reference's map (SdfSkyEnvironment.Render), as a residency's
    // tables make one from the map their environment producer copies back; a law hands it to the volume's staging, the
    // same reading for as long as the sky is the same.
    protected static SdfSkyReading SkyReadingOf(SdfFrame frame) {
        var layers = new SdfSkyLayer[SdfSky.MaxLayers];
        var map = new Vector3[SdfSkyEnvironment.Texels];

        frame.Sky.Pack(lights: frame.Lights, farDistance: frame.FarDistance, details: new SdfSkyDetails(), block: out var block, layers: layers);
        SdfSkyEnvironment.Render(block: in block, layers: layers, map: map);
        return SdfSkyReading.FromMap(map: map, label: DeliveryLabel.ForSource(source: DeliveryPublicSource.Host), publication: new Puck.Abstractions.Collections.ReferenceRevision(Owner: frame.Sky, Revision: 0));
    }


    // A long sunlit floor under a camera at its west end, beyond the finest window's reach.
    protected static SdfFrame OpenFloor() {
        var lights = new SdfLights();

        lights.Set(index: 0, light: new SdfLight(Color: Vector3.One, Direction: Vector3.Normalize(value: new Vector3(x: 0.3f, y: 1f, z: 0.2f)), Kind: SdfLightKind.Directional, Param: 0f, Shadows: true, Weight: 1000f));
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        return Frame() with {
            FarDistance = 400f,
            IndirectBounces = 0,
            Lights = lights,
            MeshDraws = [Draw(mesh: Box(low: new Vector3(x: -10f, y: -0.3f, z: -20f), high: new Vector3(x: 300f, y: 0f, z: 20f)))],
        };
    }

    protected static SdfMesh Sphere(Vector3 centre, float radius) {
        const int Rows = 32, Columns = 64;
        var positions = new Vector3[((Rows + 1) * (Columns + 1))];
        var indices = new List<uint>();

        for (var y = 0; (y <= Rows); y++) {
            var latitude = ((MathF.PI * y) / Rows);

            for (var x = 0; (x <= Columns); x++) {
                var longitude = (((2f * MathF.PI) * x) / Columns);

                positions[((y * (Columns + 1)) + x)] = (centre + (radius * new Vector3(x: (MathF.Sin(x: latitude) * MathF.Cos(x: longitude)), y: MathF.Cos(x: latitude), z: (MathF.Sin(x: latitude) * MathF.Sin(x: longitude)))));
                if ((y == Rows) || (x == Columns)) { continue; }
                var a = ((uint)((y * (Columns + 1)) + x));
                var b = ((a + Columns) + 1);

                indices.AddRange(collection: [a, (a + 1), b, (a + 1), (b + 1), b]);
            }
        }
        return new SdfMesh(positions: positions, indices: indices.ToArray());
    }

    // A box between two corners, its faces wound outward, as the bake winds them.
    protected static SdfMesh Box(Vector3 low, Vector3 high) {
        Vector3[] positions = [
            new(x: low.X, y: low.Y, z: low.Z), new(x: high.X, y: low.Y, z: low.Z), new(x: high.X, y: high.Y, z: low.Z), new(x: low.X, y: high.Y, z: low.Z),
            new(x: low.X, y: low.Y, z: high.Z), new(x: high.X, y: low.Y, z: high.Z), new(x: high.X, y: high.Y, z: high.Z), new(x: low.X, y: high.Y, z: high.Z),
        ];
        uint[] indices = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5];

        return new SdfMesh(indices: indices, positions: positions);
    }
    protected static SdfMeshDraw Draw(SdfMesh mesh) => new(identity: new object(), material: 0, mesh: mesh, objectToWorld: Matrix4x4.Identity);
    // Two rooms 20 m square: a floor under the lower one, a slab between them from y = 4 to 4.3, and a ceiling over the
    // upper one; a static 20,000-candela point light in the upper room, 1 m over the slab, and no other light.
    protected static SdfFrame Frame() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: new Vector3(value: 0.8f)));

        builder.Sphere(material: material, radius: 0.1f);

        var lights = new SdfLights();

        lights.Set(index: 0, light: new SdfLight(Color: Vector3.One, Direction: new Vector3(x: 0f, y: 5.3f, z: 0f), Kind: SdfLightKind.Point, Param: 40f, Shadows: true, Weight: SdfPhotometry.PositionalWeight(candela: 20000f)));
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        var gains = new SdfIndirectGains(Emission: 0f, Feedback: 1f, Lights: 1f, Screens: 0f, Sky: 0f);

        return new SdfFrame(
            Program: builder.Build(),
            ProgramChanged: true,
            Views: [new SdfViewSnapshot(Camera: CameraSnapshot.LookAt(fieldOfViewRadians: 1f, position: new Vector3(x: 0f, y: 2f, z: 0f), target: new Vector3(x: 1f, y: 2f, z: 0f), viewportHeight: 4u, viewportWidth: 4u), Region: new NormalizedRect(Height: 1f, Width: 1f, X: 0f, Y: 0f))],
            Time: 0f
        ) {
            FarDistance = 60f,
            IndirectGains = gains,
            IndirectSources = gains.Sources,
            IndirectTier = SdfIndirectTier.High,
            // The window the standard authors (worlds/standard/quality.puck): the laws' windows are placed for its
            // look-ahead and storey spacing, not the engine's neutral default.
            IndirectWindow = StandardWindow,
            Lights = lights,
            MeshDraws = [
                Draw(mesh: Box(low: new Vector3(x: -10f, y: -0.3f, z: -10f), high: new Vector3(x: 10f, y: 0f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: -10f, y: 4f, z: -10f), high: new Vector3(x: 10f, y: 4.3f, z: 10f))),
                Draw(mesh: Box(low: new Vector3(x: -10f, y: 8.3f, z: -10f), high: new Vector3(x: 10f, y: 8.6f, z: 10f))),
            ],
        };
    }
    // The standard's indirect window: the finest window leads its view's gaze by a quarter of its width, and the middle
    // level spaces its probes 2 m apart vertically and 4 m across.
    protected static readonly SdfIndirectWindow StandardWindow = new(LookAhead: 0.25f, MiddleSpacing: new Vector3(x: 4f, y: 2f, z: 4f));
    // Stages a lighting-converged frame until its convergence lands (SdfMeshIrradiance.Convergence), as a residency holds
    // its tick while the frame answers waiting, handing each staging's table to `write`, and returns the parameters of the
    // staging that converged; `sky` is the reading of the frame's sky the stagings light by (SkyReadingOf), none by
    // default. One staging may return before it converges: its scene or its volume's storage waits while the process's
    // shared memory account finds no room on the machine, which a later staging retries once the volume's clock passes
    // the retry, and its drain stops at the convergence's deadline. So how loaded the machine is decides how many
    // stagings a law takes, never what they render.
    protected static SdfMeshIrradianceParameters Converge(SdfMeshIrradiance volume, SdfFrame frame, SdfIndirectTier tier, Action<ReadOnlyMemory<uint>> write, bool bakePending = false, SdfSkyReading? sky = null) {
        Assert.True(condition: frame.ConvergesLighting);

        var parameters = default(SdfMeshIrradianceParameters);

        TestLiveness.Until(reason: () => $"the lighting-converged frame never converged ({volume.Convergence}): {volume.Describe()}", step: () => {
            Step(volume: volume);
            parameters = volume.Stage(bakePending: bakePending, frame: frame, tier: tier, write: write, sky: sky);
            return (volume.Convergence.Stage == SdfMeshConvergenceStage.None);
        });
        return parameters;
    }
    // Stages the volume until its trace lands, returning the parameters and the last words it wrote; `sky` is the reading
    // of the frame's sky the staging lights by (SkyReadingOf), none by default.
    protected static (SdfMeshIrradianceParameters Parameters, uint[] Words) Trace(SdfMeshIrradiance volume, SdfFrame frame, SdfIndirectTier tier = SdfIndirectTier.High, SdfSkyReading? sky = null) {
        var words = Array.Empty<uint>();
        var parameters = default(SdfMeshIrradianceParameters);

        // One frame a step on the virtual clock; waits out the thread-pool worker between frames so frame counts, not
        // wall time, bound the trace.
        TestLiveness.Within(frames: 200_000, step: () => {
            Step(volume: volume);
            parameters = volume.Stage(bakePending: false, frame: frame, tier: tier, write: memory => {
                words = memory.ToArray();
            }, sky: sky);
            // At rest for measurement, not only unsettled: a lighting change relights without holding the volume settling,
            // and the volume converges once its relight has closed a cycle under the new lighting.
            return volume.Readiness.Settled;
        }, building: () => volume.HostWorking, reason: volume.Describe);

        Assert.True(condition: (words.Length > 0), userMessage: volume.Describe());

        // A listing measures only the probes a reader can read (the views' frusta about their surfaces), so a settled
        // window may hold slots never written, or written for a cell its window has since left, which the views reject by
        // the slot's full cell. Every written slot holds a cell that addresses that slot, and the cell at the first view's
        // camera is written, as itself, at every level that holds it.
        var first = 0;
        var eye = frame.Views[0].Camera.Position;
        for (var level = 0; level < SdfMeshIrradianceProbe.Levels; level++) {
            var window = parameters.Window(level);
            if (window.Present) {
                (int X, int Y, int Z) cell = ((int)MathF.Floor(x: (eye.X / window.Spacing.X)), (int)MathF.Floor(x: (eye.Y / window.Spacing.Y)), (int)MathF.Floor(x: (eye.Z / window.Spacing.Z)));
                var inside = (cell.X >= window.Low.X) && (cell.X < window.Low.X + window.Dims.X) && (cell.Y >= window.Low.Y) && (cell.Y < window.Low.Y + window.Dims.Y) && (cell.Z >= window.Low.Z) && (cell.Z < window.Low.Z + window.Dims.Z);
                if (inside) {
                    var at = (first + SdfMeshIrradiance.SlotOf(cell.X, cell.Y, cell.Z, window.Dims)) * SdfMeshIrradianceProbe.ProbeWords;
                    Assert.NotEqual(0u, words[at] & SdfMeshIrradianceProbe.WrittenFlag);
                    Assert.Equal((uint)cell.X, words[at + SdfMeshIrradianceProbe.CellWord]);
                    Assert.Equal((uint)cell.Y, words[at + SdfMeshIrradianceProbe.CellWord + 1]);
                    Assert.Equal((uint)cell.Z, words[at + SdfMeshIrradianceProbe.CellWord + 2]);
                }
            }
            for (var z = window.Low.Z; window.Present && z < window.Low.Z + window.Dims.Z; z++) {
                for (var y = window.Low.Y; y < window.Low.Y + window.Dims.Y; y++) {
                    for (var x = window.Low.X; x < window.Low.X + window.Dims.X; x++) {
                        var slot = SdfMeshIrradiance.SlotOf(x, y, z, window.Dims);
                        var at = (first + slot) * SdfMeshIrradianceProbe.ProbeWords;
                        if ((words[at] & SdfMeshIrradianceProbe.WrittenFlag) == 0u) { continue; }
                        var held = ((int)words[at + SdfMeshIrradianceProbe.CellWord], (int)words[at + SdfMeshIrradianceProbe.CellWord + 1], (int)words[at + SdfMeshIrradianceProbe.CellWord + 2]);
                        Assert.Equal(slot, SdfMeshIrradiance.SlotOf(held.Item1, held.Item2, held.Item3, window.Dims));
                    }
                }
            }
            first += window.Count;
        }
        return (parameters, words);
    }
    protected static ReadOnlySpan<uint> Probe(uint[] words, in SdfMeshIrradianceParameters parameters, int x, int y, int z) {
        var slot = SdfMeshIrradiance.SlotOf(dims: parameters.Finest.Dims, x: x, y: y, z: z);
        var probe = words.AsSpan(length: SdfMeshIrradianceProbe.ProbeWords, start: (slot * SdfMeshIrradianceProbe.ProbeWords));

        // The key's low bits carry the lighting epoch the probe was relit under.
        Assert.Equal(expected: SdfMeshIrradianceProbe.WrittenFlag, actual: (probe[0] & ~SdfMeshIrradianceProbe.EpochMask));
        Assert.Equal((uint)x, probe[SdfMeshIrradianceProbe.CellWord]);
        Assert.Equal((uint)y, probe[SdfMeshIrradianceProbe.CellWord + 1]);
        Assert.Equal((uint)z, probe[SdfMeshIrradianceProbe.CellWord + 2]);

        return probe;
    }
    protected static float Half(uint word, bool high) => ((float)BitConverter.UInt16BitsToHalf(value: ((ushort)(high ? (word >> 16) : word & 0xffffu))));
    protected static float Luminance(ReadOnlySpan<uint> probe, int face) {
        var sum = 0f;

        for (var channel = 0; (channel < 3); channel++) {
            var entry = ((3 * face) + channel);

            sum += Half(high: ((entry & 1) != 0), word: probe[(4 + (entry >> 1))]);
        }

        return sum;
    }
}
