using System.Numerics;
using System.Reflection;
using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfIrradianceConvergenceLawTests : SdfMeshIrradianceTestBase {
    [Fact]
    public void LosingATraceWakeDoesNotAllocateWhileEarlierJobsSettle() {
        var volume = Volume();
        const BindingFlags Private = BindingFlags.NonPublic;
        var type = typeof(SdfMeshIrradiance);
        var resume = type.GetMethod("TryResumeTrace", Private | BindingFlags.Instance)!.CreateDelegate<Action<object>>(volume);
        var parked = type.GetField("TraceParked", Private | BindingFlags.Static)!.GetValue(null)!;
        // A waker saw TraceParked. The frame has since finished the run, and
        // all reusable lighting jobs are still in their settlement hooks.
        resume(parked);
        var slots = type.GetFields(Private | BindingFlags.Instance)
            .Where(field => typeof(BackgroundJob).IsAssignableFrom(field.FieldType) && field.GetValue(volume) is not null)
            .Select(field => (Field: field, Job: field.GetValue(volume))).ToArray();
        Assert.NotEmpty(slots);
        foreach (var slot in slots) { slot.Field.SetValue(volume, null); }
        try {
            var before = GC.GetAllocatedBytesForCurrentThread();
            resume(parked);
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, bytes);
        } finally {
            foreach (var slot in slots) { slot.Field.SetValue(volume, slot.Job); }
        }
    }

    [Fact]
    public void ATraceThatBecomesRunnableBeforeJobSettlementUsesTheReturningJob() {
        // Pause between the worker giving up its run and the pool returning the channel-free
        // job. A new unit can become runnable in that interval, even on the frame thread.
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        var frame = Frame() with { ConvergesLighting = false };
        var volume = Volume();
        var available = typeof(SdfMeshIrradiance).GetField("m_traceSpare", Private)!;
        var holder = typeof(SdfMeshIrradiance).GetField("m_traceHolder", Private)!;
        var job = Assert.IsAssignableFrom<BackgroundJob>(available.GetValue(volume));
        available.SetValue(volume, null);
        try {
            TestLiveness.Until(reason: volume.Describe, step: () => {
                Step(volume);
                _ = volume.Stage(frame, SdfIndirectTier.Medium, bakePending: false, write: static _ => { });
                return holder.GetValue(volume) is not null;
            });
            Assert.False(holder.GetValue(volume) is BackgroundJob);
            Assert.Null(available.GetValue(volume));
        } finally {
            _ = job.GetType().GetMethod("OnSettled", Private)!.Invoke(job, null);
        }

        _ = Trace(volume, frame, SdfIndirectTier.Medium);
        TestLiveness.Until(reason: volume.Describe, step: () => ReferenceEquals(job, available.GetValue(volume)));
    }

    /// <summary>A lighting-converged frame waits for its scene and window's trace and relights the window from no bounce until it
    /// converges, writing its table once, including a cold scene and a replacement: the probes its view reads are a function of the
    /// scene, lighting and window alone, the same on a fresh volume as on one whose asynchronous frames left other bounce.
    /// A slot no view reads may still hold what earlier frames relit there (a fresh volume never relights it), so the law
    /// compares the slots the view's gathers name (<see cref="AssertReadAlike"/>), not the whole table.</summary>
    [Fact]
    public void AConvergedLightingFrameRendersTheWindowTracedToTheEnd() {
        var frame = (Frame() with { ConvergesLighting = true });
        var fresh = Volume();
        var landed = Array.Empty<uint>();
        var freshParameters = Converge(frame: frame, tier: SdfIndirectTier.High, volume: fresh, write: memory => landed = memory.ToArray());
        var locked = Volume();
        var writes = 0;
        var words = Array.Empty<uint>();

        _ = Trace(frame: (frame with { ConvergesLighting = false }), volume: locked);
        var lockedParameters = Converge(frame: frame, tier: SdfIndirectTier.High, volume: locked, write: memory => {
            writes++;
            words = memory.ToArray();
        });

        Assert.Equal(actual: writes, expected: 1);
        AssertReadAlike(frame: frame, expected: (fresh, freshParameters, landed), actual: (locked, lockedParameters, words));

        var changed = frame with { MeshDraws = [frame.MeshDraws[0], frame.MeshDraws[2]] };
        var replaced = Volume();
        var replacement = Array.Empty<uint>();

        var replacedParameters = Converge(frame: changed, tier: SdfIndirectTier.High, volume: replaced, write: memory => replacement = memory.ToArray());
        var tracedBefore = locked.Counters.Read(kind: SdfMeshIrradiance.Traced);

        lockedParameters = Converge(frame: changed, tier: SdfIndirectTier.High, volume: locked, write: memory => {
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
            const int Words = SdfMeshIrradianceProbe.ProbeWords;
            var before = expected.Words.AsSpan(start: (slot * Words), length: Words);
            var after = actual.Words.AsSpan(start: (slot * Words), length: Words);
            // A change of lighting advances the epoch even when the final light equals a fresh volume's.
            const uint RecordFlags = ~SdfMeshIrradianceProbe.EpochMask;

            Assert.True(condition: ((before[0] & RecordFlags) == (after[0] & RecordFlags)) && before[1..].SequenceEqual(other: after[1..]),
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
    /// <summary>THE LAW: a scene build a worker runs when a converging frame comes leaves that frame answering waiting for
    /// its scene; the build that faults after the frame's slice returned keeps the volume Settling, so its frame stays
    /// withheld, and the next frame to resolve a scene fails with the fault, whatever its draws; the frame after it builds
    /// again. A converging frame builds no scene of its own on the pool: with none in flight it builds on its own thread
    /// (AwaitScene), so the build the law faults is the background one an earlier frame started.</summary>
    [Fact]
    public void AConvergingFramesSceneBuildThatFaultsAfterItsSliceKeepsTheFrameWithheldAndReportsTheFault() {
        const BindingFlags Private = (BindingFlags.Instance | BindingFlags.NonPublic);
        var plinth = Box(low: new Vector3(x: 1f, y: 0f, z: 1f), high: new Vector3(x: 2f, y: 1f, z: 2f));
        using var trap = new FaultingIndices(indices: plinth.Indices.ToArray(), owner: Environment.CurrentManagedThreadId);
        var frame = Frame();

        frame = frame with { ConvergesLighting = true, MeshDraws = [.. frame.MeshDraws, Draw(mesh: new SdfMesh(indices: trap.Memory, positions: plinth.Positions))] };

        var volume = Volume();
        var build = typeof(SdfMeshIrradiance).GetField(name: "m_build", bindingAttr: Private)!;

        try {
            // Frames that do not converge start the scene's build as a job of the volume's, once its words stand, and a
            // worker holds it on the trapped indices.
            TestLiveness.Until(reason: volume.Describe, step: () => {
                if (build.GetValue(obj: volume) is BackgroundJob started) { return (started.Status == JobStatus.Running); }
                HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero);
                _ = volume.Stage(bakePending: false, frame: (frame with { ConvergesLighting = false }), tier: SdfIndirectTier.Medium, write: static _ => { });
                return false;
            });
            HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero);
            _ = volume.Stage(bakePending: false, frame: frame, tier: SdfIndirectTier.Medium, write: static _ => { });
            Assert.Equal(expected: SdfMeshConvergenceStage.Scene, actual: volume.Convergence.Stage);
            trap.Release();
            Assert.True(condition: SpinWait.SpinUntil(condition: () => (build.GetValue(obj: volume) is BackgroundJob { Status: JobStatus.Faulted }), millisecondsTimeout: 30_000));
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
    [Fact]
    public void ARefusedSceneStillOwesItsBuildUntilTheRetryPublishes() {
        var box = Box(new Vector3(-1f), new Vector3(1f));
        using var trap = new FaultingIndices(box.Indices.ToArray(), Environment.CurrentManagedThreadId, refuse: true);
        var frame = Frame() with { MeshDraws = [Draw(new SdfMesh(indices: trap.Memory, positions: box.Positions))] };
        var volume = Volume();

        // Freeze the retry clock. The worker loses its workspace just as it starts to read the mesh.
        trap.Release();
        TestLiveness.Until(reason: volume.Describe, step: () => {
            _ = volume.Stage(frame, SdfIndirectTier.Medium, bakePending: false, write: static _ => { });
            return trap.Refused && !volume.HostWorking;
        });
        // Land the refusal with a staging even if the job finished as the loop tested HostWorking.
        _ = volume.Stage(frame, SdfIndirectTier.Medium, bakePending: false, write: static _ => { });
        Assert.False(volume.Readiness.Settled, volume.Describe());
        Assert.True(volume.SettlingNow.HasFlag(SdfMeshSettling.Build));
        Step(volume, TimeSpan.FromSeconds(5));
        trap.Resume();
        _ = Trace(volume, frame, SdfIndirectTier.Medium);
        Assert.True(volume.Readiness.Settled);
    }

    // Indices a mesh reads freely on the thread that made it and that fault anywhere else once released, so a scene
    // build on the pool is held until the law lets it fail.
    private sealed class FaultingIndices(uint[] indices, int owner, bool refuse = false) : System.Buffers.MemoryManager<uint> {
        private volatile bool m_resumed;
        public volatile bool Refused;
        public void Resume() => m_resumed = true;
        private readonly ManualResetEventSlim m_released = new();

        public void Release() => m_released.Set();
        public override Span<uint> GetSpan() {
            if (Environment.CurrentManagedThreadId == owner) { return indices; }
            _ = m_released.Wait(millisecondsTimeout: 30_000);
            if (m_resumed) { return indices; }
            if (refuse) {
                Refused = true;
                throw new Puck.Abstractions.Memory.HostMemoryRefusedException("sdf.mesh-gi.scene-build", 1200);
            }
            throw new InvalidOperationException(message: "The trapped mesh's indices fault its scene build.");
        }
        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { if (disposing) { m_released.Dispose(); } }
    }
    /// <summary>THE LAW: on the host loop's pump a lighting-converged frame drives its drain on its own thread only within
    /// its iteration's allowance, and waits on no background job. With no allowance its drain spans iterations, a control
    /// phase before each, every frame returning Settling with the drain's progress while the drain goes on on the job pool
    /// between them, and no wait of the volume's expires on the pump. A lighting change mid-drain stops that pass. The
    /// probes the view gathers then agree with a fresh volume drained under the new lighting off the pump.</summary>
    [Fact]
    public void AConvergedLightingFrameDrainsAcrossIterationsAndDiscardsAPassWhoseLightingChanged() {
        var frame = (Frame() with { ConvergesLighting = true });
        var lights = new SdfLights();

        lights.Set(index: 0, light: frame.Lights.Records[0] with { Weight = (0.5f * frame.Lights.Records[0].Weight) });
        lights.Count = 1;
        lights.ShadowSlots.Configure(fadeCapacity: 0, slots: 0);

        var dimmed = (frame with { Lights = lights });
        var expected = Array.Empty<uint>();
        var fresh = Volume();

        // Off the pump too a converging frame waits on no background job: one a worker holds leaves it answering waiting,
        // and the frames after it converge (Converge).
        var freshParameters = Converge(frame: dimmed, tier: SdfIndirectTier.High, volume: fresh, write: memory => expected = memory.ToArray());
        Assert.NotEmpty(collection: expected);

        var volume = Volume();
        var words = Array.Empty<uint>();
        var parameters = default(SdfMeshIrradianceParameters);
        var phases = 0;
        var writes = 0;
        var stages = new HashSet<SdfMeshConvergenceStage>();
        SdfMeshConvergence? interrupted = null;

        try {
            TestLiveness.Until(reason: volume.Describe, step: () => {
                // The control phase: a fresh allowance of nothing, so no wait the frame takes may block.
                HostWaits.BeginPumpIteration(allowance: TimeSpan.Zero);
                var dimming = interrupted is not null;

                Step(volume);
                phases++;
                parameters = volume.Stage(bakePending: false, frame: (dimming ? dimmed : frame), tier: SdfIndirectTier.High, write: memory => {
                    writes++;
                    words = memory.ToArray();
                });

                var convergence = volume.Convergence;
                if (convergence.Stage != SdfMeshConvergenceStage.None) { Assert.Equal(0, writes); }

                _ = stages.Add(item: convergence.Stage);
                if ((interrupted is null) && (convergence is { Stage: SdfMeshConvergenceStage.Drain, Done: > 0 })) {
                    Assert.True(condition: volume.Settling);
                    interrupted = convergence;
                }
                return dimming && !volume.Settling;
            });
        } finally {
            HostWaits.EndPump();
        }

        var expired = new WaitRecord[16];
        var count = HostWaits.Expired(destination: expired);

        Assert.True(condition: (interrupted is { Done: > 0 } drain) && (drain.Done < drain.Total), userMessage: $"stages={string.Join(separator: ',', values: stages)} interrupted={interrupted}");
        Assert.False(condition: volume.Settling);
        Assert.Equal(expected: SdfMeshConvergenceStage.None, actual: volume.Convergence.Stage);
        Assert.True(condition: (phases > 2), userMessage: $"phases={phases}");
        Assert.Equal(1, writes);
        Assert.DoesNotContain(collection: expired.AsSpan(start: 0, length: count).ToArray(), filter: static record => (record.Reason.Subsystem == SdfMeshIrradiance.SourceName) && record.OnPump);
        AssertReadAlike(frame: dimmed, expected: (fresh, freshParameters, expected), actual: (volume, parameters, words));
    }

    [Fact]
    public void AnOrdinaryFramePublishesTheSlotsOfAWithheldDrain() {
        var frame = Frame() with { ConvergesLighting = true, IndirectLevels = 1 };
        var volume = Volume();
        // Hand the drain to the worker. It can finish between iterations, but only a staging publishes.
        TestLiveness.Until(reason: volume.Describe, step: () => {
            try {
                HostWaits.BeginPumpIteration(TimeSpan.Zero);
                Step(volume);
                _ = volume.Stage(frame, SdfIndirectTier.Medium, bakePending: false,
                    write: static _ => Assert.Fail("A suspended drain wrote its table."));
            } finally {
                HostWaits.EndPump();
            }
            if (volume.Convergence.Stage != SdfMeshConvergenceStage.Drain) { return false; }
            TestLiveness.Until(step: () => !volume.HostWorking, reason: volume.Describe);
            return volume.SettlingNow.HasFlag(SdfMeshSettling.Unpublished);
        });

        Step(volume);
        var writes = 0;
        var parameters = volume.Stage(frame with { ConvergesLighting = false }, SdfIndirectTier.Medium,
            bakePending: false, write: words => {
                Assert.False(words.IsEmpty);
                writes++;
            });
        Assert.Equal(1, writes);
        Assert.True(parameters.Enabled);
        Assert.Equal(SdfMeshConvergenceStage.None, volume.Convergence.Stage);
    }
}
