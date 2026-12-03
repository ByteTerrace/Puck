using System.Numerics;
using System.Reflection;
using Puck.Abstractions.Waiting;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfIrradianceConvergenceLawTests : SdfMeshIrradianceTestBase {
    /// <summary>A lighting-converged frame waits for its scene and window's trace and relights the window from no bounce until it
    /// converges, in one staging, including a cold scene and a replacement: the probes its view reads are a function of the
    /// scene, lighting and window alone, the same on a fresh volume as on one whose asynchronous frames left other bounce.
    /// A slot no view reads may still hold what earlier frames relit there (a fresh volume never relights it), so the law
    /// compares the slots the view's gathers name (<see cref="AssertReadAlike"/>), not the whole table.</summary>
    [Fact]
    public void AConvergedLightingFrameRendersTheWindowTracedToTheEnd() {
        var frame = (Frame() with { ConvergesLighting = true });
        var fresh = Volume();
        var landed = Array.Empty<uint>();
        var freshParameters = fresh.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.High, write: memory => landed = memory.ToArray());
        var locked = Volume();
        var writes = 0;
        var words = Array.Empty<uint>();

        _ = Trace(frame: (frame with { ConvergesLighting = false }), volume: locked);
        var lockedParameters = locked.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.High, write: memory => {
            writes++;
            words = memory.ToArray();
        });

        Assert.Equal(actual: writes, expected: 1);
        AssertReadAlike(frame: frame, expected: (fresh, freshParameters, landed), actual: (locked, lockedParameters, words));

        var changed = frame with { MeshDraws = [frame.MeshDraws[0], frame.MeshDraws[2]] };
        var replaced = Volume();
        var replacement = Array.Empty<uint>();

        var replacedParameters = replaced.Stage(bakePending: false, frame: changed, tier: SdfIndirectTier.High, write: memory => replacement = memory.ToArray());
        var tracedBefore = locked.Counters.Read(kind: SdfMeshIrradiance.Traced);

        lockedParameters = locked.Stage(bakePending: false, frame: changed, tier: SdfIndirectTier.High, write: memory => {
            writes++;
            words = memory.ToArray();
        });
        Assert.Equal(actual: writes, expected: 2);
        AssertReadAlike(frame: changed, expected: (replaced, replacedParameters, replacement), actual: (locked, lockedParameters, words));
        Assert.NotEqual(actual: words, expected: landed);
        // Removing the slab retraces only the probes it reached; the rest keep hits a trace would reproduce.
        Assert.InRange(actual: (locked.Counters.Read(kind: SdfMeshIrradiance.Traced) - tracedBefore), low: 1L, high: (SdfMeshIrradiance.MaxProbes - 1L));
    }
    // Asserts that two volumes converged under `frame` read alike where the law's view reads: the gathers at receivers on
    // the lower storey's floor and ceiling inside the camera's frustum (Frame's camera at (0, 2, 0) looking along +X, a
    // radian's field of view) name the same slots in both, and each named slot holds the same record words. Each volume is
    // staged once more first, which writes nothing to a converged volume and lets its gathers answer.
    private static void AssertReadAlike(SdfFrame frame, (SdfMeshIrradiance Volume, SdfMeshIrradianceParameters Parameters, uint[] Words) expected,
        (SdfMeshIrradiance Volume, SdfMeshIrradianceParameters Parameters, uint[] Words) actual) {
        foreach (var volume in new[] { expected.Volume, actual.Volume }) {
            _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.High, write: static _ => Assert.Fail(message: "a converged volume staged again wrote its table"));
        }

        var slots = ReadSlots(volume: expected.Volume, parameters: expected.Parameters);

        Assert.NotEmpty(collection: slots);
        Assert.Equal(expected: slots, actual: ReadSlots(volume: actual.Volume, parameters: actual.Parameters));
        foreach (var slot in slots) {
            var words = SdfMeshIrradianceProbe.ProbeWords;

            Assert.True(condition: expected.Words.AsSpan(start: (slot * words), length: words).SequenceEqual(other: actual.Words.AsSpan(start: (slot * words), length: words)),
                userMessage: $"slot {slot} differs");
        }

        static int[] ReadSlots(SdfMeshIrradiance volume, SdfMeshIrradianceParameters parameters) {
            var cells = new (int X, int Y, int Z)[SdfMeshIrradiance.GatherSlots];
            var weights = new float[SdfMeshIrradiance.GatherSlots];
            var first = new int[SdfMeshIrradianceProbe.Levels];
            var slots = new SortedSet<int>();

            for (var level = 1; (level < first.Length); level++) { first[level] = (first[(level - 1)] + parameters.Window(level: (level - 1)).Count); }
            for (var x = 4f; (x < 9.5f); x += 0.7f) {
                for (var z = (-0.45f * x); (z <= (0.45f * x)); z += 0.6f) {
                    foreach (var (y, normal) in new[] { (0f, Vector3.UnitY), (4f, -Vector3.UnitY) }) {
                        Assert.True(condition: volume.TryGather(cells: cells, normal: normal, point: new Vector3(x: x, y: y, z: z), reports: default, selection: out var selection, weights: weights));
                        for (var corner = 0; (corner < SdfMeshIrradiance.GatherSlots); corner++) {
                            if (weights[corner] <= 0f) { continue; }

                            var level = ((corner < 8) ? selection.Level : selection.RemainderLevel);
                            var cell = cells[corner];

                            _ = slots.Add(item: (first[level] + SdfMeshIrradiance.SlotOf(dims: parameters.Window(level: level).Dims, x: cell.X, y: cell.Y, z: cell.Z)));
                        }
                    }
                }
            }
            return [.. slots];
        }
    }
    /// <summary>THE LAW: a converging frame's scene build that faults after the frame's slice returned keeps the volume
    /// Settling, so its frame stays withheld, and the next frame to resolve a scene fails with the fault, whatever its
    /// draws; the frame after it builds again.</summary>
    [Fact]
    public void AConvergingFramesSceneBuildThatFaultsAfterItsSliceKeepsTheFrameWithheldAndReportsTheFault() {
        const BindingFlags Private = (BindingFlags.Instance | BindingFlags.NonPublic);
        var plinth = Box(low: new Vector3(x: 1f, y: 0f, z: 1f), high: new Vector3(x: 2f, y: 1f, z: 2f));
        var trap = new FaultingIndices(indices: plinth.Indices.ToArray(), owner: Environment.CurrentManagedThreadId);
        var frame = Frame();

        frame = frame with { ConvergesLighting = true, MeshDraws = [.. frame.MeshDraws, Draw(mesh: new SdfMesh(indices: trap.Memory, positions: plinth.Positions))] };

        var volume = Volume();
        var build = typeof(SdfMeshIrradiance).GetField(name: "m_build", bindingAttr: Private)!;

        try {
            HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero);
            _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.Medium, write: static _ => { });
            Assert.Equal(expected: SdfMeshConvergenceStage.Scene, actual: volume.Convergence.Stage);
            trap.Release();
            Assert.True(condition: SpinWait.SpinUntil(condition: () => (build.GetValue(obj: volume) is Task { IsFaulted: true }), millisecondsTimeout: 30_000));
            Assert.True(condition: volume.Settling);

            // Another frame's draws: the fault still reaches the frame, not a replacement build.
            HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero);
            var thrown = Assert.Throws<InvalidOperationException>(testCode: () => volume.Stage(bakePending: false, frame: Frame() with { ConvergesLighting = true }, tier: SdfIndirectTier.Medium, write: static _ => { }));

            Assert.Equal(expected: "The irradiance volume's scene build failed.", actual: thrown.Message);
            Assert.Null(@object: build.GetValue(obj: volume));
        } finally {
            HostWaits.EndPump();
            trap.Release();
        }
    }
    // Indices a mesh reads freely on the thread that made it and that fault anywhere else once released, so a scene
    // build on the pool is held until the law lets it fail.
    private sealed class FaultingIndices(uint[] indices, int owner) : System.Buffers.MemoryManager<uint> {
        private readonly ManualResetEventSlim m_released = new();

        public void Release() => m_released.Set();
        public override Span<uint> GetSpan() {
            if (Environment.CurrentManagedThreadId == owner) { return indices; }
            _ = m_released.Wait(millisecondsTimeout: 30_000);
            throw new InvalidOperationException(message: "The trapped mesh's indices fault its scene build.");
        }
        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }
    /// <summary>THE LAW: on the host loop's pump a lighting-converged frame waits only within its iteration's allowance.
    /// With no allowance its drain spans iterations, a control phase before each, every frame returning Settling with
    /// the drain's progress and its waits expiring on the pump through the wait door. A lighting change mid-drain stops
    /// that pass and leaves nothing in the light the next drain converges to: the words equal those of a fresh volume
    /// drained under the new lighting alone, off the pump, where the frame waits for its work to the end.</summary>
    [Fact]
    public void AConvergedLightingFrameDrainsAcrossIterationsAndDiscardsAPassWhoseLightingChanged() {
        var frame = (Frame() with { ConvergesLighting = true });
        var lights = new SdfLights();

        lights.Set(index: 0, light: frame.Lights.Records[0] with { Weight = (0.5f * frame.Lights.Records[0].Weight) });
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        var dimmed = (frame with { Lights = lights });
        var expected = Array.Empty<uint>();

        _ = Volume().Stage(bakePending: false, frame: dimmed, tier: SdfIndirectTier.High, write: memory => expected = memory.ToArray());
        Assert.NotEmpty(collection: expected);

        var volume = Volume();
        var words = Array.Empty<uint>();
        var phases = 0;
        var stages = new HashSet<SdfMeshConvergenceStage>();
        SdfMeshConvergence? interrupted = null;
        var until = DateTime.UtcNow.AddSeconds(value: 120d);

        try {
            do {
                // The control phase: a fresh allowance of nothing, so no wait the frame takes may block.
                HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero);
                phases++;
                _ = volume.Stage(bakePending: false, frame: ((interrupted is null) ? frame : dimmed), tier: SdfIndirectTier.High, write: memory => words = memory.ToArray());

                var convergence = volume.Convergence;

                _ = stages.Add(item: convergence.Stage);
                if ((interrupted is null) && (convergence is { Stage: SdfMeshConvergenceStage.Drain, Done: > 0 })) {
                    Assert.True(condition: volume.Settling);
                    interrupted = convergence;
                }
                Thread.Sleep(millisecondsTimeout: 1);
            } while (((interrupted is null) || volume.Settling) && (DateTime.UtcNow < until));
        } finally {
            HostWaits.EndPump();
        }

        var expired = new WaitRecord[16];
        var count = HostWaits.Expired(destination: expired);

        Assert.True(condition: (interrupted is { Done: > 0 } drain) && (drain.Done < drain.Total), userMessage: $"stages={string.Join(separator: ',', values: stages)} interrupted={interrupted}");
        Assert.False(condition: volume.Settling);
        Assert.Equal(expected: SdfMeshConvergenceStage.None, actual: volume.Convergence.Stage);
        Assert.True(condition: (phases > 2), userMessage: $"phases={phases}");
        Assert.Contains(collection: expired.AsSpan(start: 0, length: count).ToArray(), filter: static record => (record.Reason.Subsystem == SdfMeshIrradiance.SourceName) && record.OnPump && (record.BudgetTicks == 0L));
        // The dimming is a jump of the light, so the drained volume's keys carry a later lighting epoch than the fresh one's;
        // the light itself must agree word for word.
        Assert.Equal(expected: WithoutEpochs(words: expected), actual: WithoutEpochs(words: words));
    }
    // A volume's words with each probe key's lighting epoch cleared (SdfMeshIrradianceProbe.EpochMask): what its light and
    // geometry are, whatever lighting history led to them.
    private static uint[] WithoutEpochs(uint[] words) {
        var cleared = words.ToArray();

        for (var at = 0; (at < cleared.Length); at += SdfMeshIrradianceProbe.ProbeWords) { cleared[at] &= ~SdfMeshIrradianceProbe.EpochMask; }
        return cleared;
    }
}
