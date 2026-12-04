using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.Testing;

using Xunit;

namespace Puck.World.Client.Tests;

// The GPU work and creation laws of the overlay package's graph: region copies, submission
// identity across a device loss, that the descriptor pools the node states for the graph are the pools it creates, that
// a refused install is retried once per change of the operator's GPU faults or, for a heap refusal, of the heap's
// release revision, and that every creation the graph's install makes, failed in turn through GpuCreationFaults, is
// refused by name and releases exactly what was created before it, and the same graph swapped in again installs and
// draws.
public sealed partial class OverlayPackageLawTests {
    /// <summary>On a device that stages the overlay's region, the node leases the region-copy pipeline with the graph's
    /// build, states and creates the region's reserved copy pool beside the graph's, and records the region's copy ahead
    /// of the pass while it owes words: the first frames copy the static prefix into the device-local destination, a
    /// cursor that appears copies its records, and a steady frame owes nothing, so its counts are the ring's.</summary>
    [Fact]
    public void AStagedRegionIsCopiedAheadOfThePassAndASteadyFrameCopiesNothing() {
        using var rig = new Rig(staged: true);

        _ = ProduceUntilPublished(node: rig.Node);
        Assert.Equal(
            actual: rig.Gpu.PoolsCreated,
            expected: ShaderPipelineRenderNode.DescriptorPools(
                inFlight: InFlight,
                plan: rig.Node.Plan!,
                preview: false,
                stagedRegions: 1
            )
        );

        var copies = rig.Gpu.Count(key: "IGpuRecorder.Dispatch");

        Assert.True(
            condition: (copies > 0),
            userMessage: "The staged region's first frame recorded no copy."
        );
        rig.ShowCursor();

        for (var frame = 0; (frame < 8); frame++) {
            _ = rig.Node.ProduceFrame(context: default);
        }

        Assert.True(
            condition: (rig.Gpu.Count(key: "IGpuRecorder.Dispatch") > copies),
            userMessage: "The cursor's records were never copied."
        );
        var settledCopies = rig.Gpu.Count(key: "IGpuRecorder.Dispatch");
        _ = rig.Node.ProduceFrame(context: default);
        Assert.Equal(expected: settledCopies, actual: rig.Gpu.Count(key: "IGpuRecorder.Dispatch"));
    }
    /// <summary>A staged region's copy dispatch counts under the graph's region-copy pass, whose class follows the
    /// device (per-backend-deterministic) because a device that rings the region records no copy, never outside every
    /// pass, whose work both backends are held to.</summary>
    [Fact]
    public void AStagedRegionsCopyCountsUnderThePerBackendRegionCopyPass() {
        using var rig = new Rig(staged: true);

        var sample = new GpuWorkSample();
        var dispatches = GpuWork.SubmissionKinds.IndexOf(value: GpuWork.Dispatches);

        // The first completed submission is the one that copies the region's static prefix; the bound is liveness.
        TestLiveness.Until(
            step: () => {
                _ = rig.Node.ProduceFrame(context: default);

                return rig.Node.TryReadCompleted(sample: sample);
            }
        );
        Assert.Equal(
            actual: sample.PassLabels.ToArray(),
            expected: ["overlay", ShaderPipelineRenderNode.RegionCopiesPass]
        );
        Assert.Equal(
            actual: (sample.GetPassClass(pass: 0), sample.GetPassClass(pass: 1)),
            expected: (Puck.Abstractions.Counting.WorkClass.Deterministic, Puck.Abstractions.Counting.WorkClass.PerBackendDeterministic)
        );
        Assert.True(condition: sample.TryGetPassCount(
            column: dispatches,
            pass: 1,
            value: out var copies
        ));
        Assert.True(
            condition: (copies > 0),
            userMessage: "The staged region's first copy counted under no region-copy pass."
        );
        Assert.Equal(
            actual: sample.GetOutsidePassCount(column: dispatches),
            expected: 0L
        );
    }
    [Fact]
    public void SubmissionIdentityKeepsIncreasingAcrossADeviceLoss() {
        using var rig = new Rig();
        var sample = new GpuWorkSample();

        _ = ProduceUntilPublished(node: rig.Node);
        _ = rig.Node.ProduceFrame(context: default);
        Assert.True(condition: rig.Node.TryReadCompleted(sample: sample));

        var before = sample.Submission;

        rig.Node.OnDeviceLost();
        Assert.False(condition: rig.Node.TryReadCompleted(sample: sample));

        _ = ProduceUntilPublished(node: rig.Node);
        _ = rig.Node.ProduceFrame(context: default);
        Assert.True(condition: rig.Node.TryReadCompleted(sample: sample));
        Assert.True(
            condition: (sample.Submission > before),
            userMessage: $"The rebuilt overlay graph's submission {sample.Submission} did not follow {before}."
        );
    }
    [Fact]
    public void TheDescriptorPoolsTheOverlayGraphStatesAreThePoolsItCreates() {
        using var rig = new Rig();

        _ = ProduceUntilPublished(node: rig.Node);

        Assert.Equal(
            actual: rig.Gpu.PoolsCreated,
            expected: ShaderPipelineRenderNode.DescriptorPools(
                inFlight: InFlight,
                plan: rig.Node.Plan!,
                preview: false
            )
        );
    }
    /// <summary>The operator's GPU faults are an input of a refused candidate (<see cref="GpuCreationFaults.Revision"/>):
    /// a refusal a fault caused holds over unchanged frames, arming another fault retries the candidate exactly once
    /// (refused again by the fault just armed, whose firing is no further change), and disarming retries it exactly once
    /// more, which installs the graph.</summary>
    [Fact]
    public void ArmingAFaultRetriesARefusedCandidateOnceAndDisarmingInstallsItOnce() {
        var faults = new GpuCreationFaults();
        using var rig = new Rig(
            faults: faults,
            trackObjects: true
        );

        void ProduceUntil(Func<bool> condition, string what) => TestLiveness.Until(
            reason: () => what,
            step: () => {
                _ = rig.Node.ProduceFrame(context: default);

                return condition();
            }
        );

        faults.Arm(kind: GpuCreationKind.Image);
        ProduceUntil(
            condition: () => (rig.Node.LastSwapError is not null),
            what: "The armed image fault never refused the graph."
        );

        var imagesAsked = faults.SeenOf(kind: GpuCreationKind.Image);

        for (var frame = 0; (frame < 3); frame++) {
            _ = rig.Node.ProduceFrame(context: default);
        }

        Assert.Equal(
            actual: (faults.SeenOf(kind: GpuCreationKind.Image), rig.Node.IsBuildingCandidate),
            expected: (imagesAsked, false)
        );

        faults.Arm(kind: GpuCreationKind.Image);
        ProduceUntil(
            condition: () => ((faults.SeenOf(kind: GpuCreationKind.Image) == (imagesAsked + 1L)) && (rig.Node.LastSwapError is not null)),
            what: "Arming a fault never retried the refused graph."
        );

        for (var frame = 0; (frame < 3); frame++) {
            _ = rig.Node.ProduceFrame(context: default);
        }

        Assert.Equal(
            actual: (faults.SeenOf(kind: GpuCreationKind.Image), rig.Node.IsBuildingCandidate),
            expected: ((imagesAsked + 1L), false)
        );
        Assert.StartsWith(
            actualString: rig.Node.LastSwapError!.Message,
            expectedStartString: $"[{GpuCreationFaults.RefusalCode}] "
        );

        faults.Disarm();
        ProduceUntil(
            condition: () => rig.Node.IsReady,
            what: "Disarming never installed the refused graph."
        );
        Assert.Null(@object: rig.Node.LastSwapError);

        var created = rig.Gpu.Created.Count;

        for (var frame = 0; (frame < 3); frame++) {
            _ = rig.Node.ProduceFrame(context: default);
        }

        Assert.Equal(
            actual: rig.Gpu.Created.Count,
            expected: created
        );
    }
    /// <summary>A graph whose pools the device's heap cannot admit is refused by name before it creates anything, tries
    /// nothing again over frames that return no heap space, and installs once another owner returns heap space: the
    /// heap's release revision (<see cref="IGpuBindings.HeapReleaseRevision"/>) is the change a heap refusal waits
    /// for.</summary>
    [Fact]
    public void AGraphTheHeapRefusesInstallsOnceAnotherOwnerReturnsHeapSpace() {
        using var rig = new Rig();
        IGpuBindings bindings = rig.Gpu;
        var pools = ShaderPipelineRenderNode.DescriptorPools(
            inFlight: InFlight,
            plan: new RenderGraphCompiler(packages: RenderGraphPackageCatalog.Engine).Compile(definition: Graph()).Pipeline,
            preview: false
        );
        var demand = ((uint)pools.Sum(selector: static pool => ((long)pool.HeapDescriptors)));

        rig.Gpu.DescriptorHeap = new GpuDescriptorHeapBudget(capabilities: (GpuDeviceCapabilities.FromDirectX(
            resourceBindingTier: 3,
            rootSignatureVersion: "1.1",
            samplerHeapSize: 64,
            shaderModel: "6.6",
            staticSamplerHeapSize: 0,
            viewHeapSize: 0
        ) with {
            ViewHeapSize = demand,
        }));

        // Another owner holds one view descriptor of a heap exactly the graph's size.
        var other = bindings.CreatePool(
            name: default,
            sizes: new GpuDescriptorPoolSizes(
                MaxSets: 1,
                StorageBufferCount: 1,
                StorageImageCount: 0
            )
        );

        TestLiveness.Until(
            reason: () => "The heap never refused the graph.",
            step: () => {
                _ = rig.Node.ProduceFrame(context: default);

                return (rig.Node.LastSwapError is not null);
            }
        );
        Assert.IsType<GpuDescriptorHeapRefusalException>(@object: rig.Node.LastSwapError);
        Assert.StartsWith(
            actualString: rig.Node.LastSwapError!.Message,
            expectedStartString: $"[{GpuDescriptorHeapBudget.RefusalCode}] 'shader pipeline root' needs {demand} view "
        );
        Assert.Empty(collection: rig.Gpu.PoolsCreated.Skip(count: 1));

        var admissions = rig.Gpu.Admissions;

        // Frames that return no heap space try nothing again.
        for (var frame = 0; (frame < 3); frame++) {
            _ = rig.Node.ProduceFrame(context: default);
        }

        Assert.Equal(
            actual: (rig.Gpu.Admissions, rig.Node.IsBuildingCandidate),
            expected: (admissions, false)
        );

        // The other owner's release is the change a heap refusal waits for: the graph builds again and installs, with
        // no device loss.
        bindings.DestroyPool(poolHandle: other);
        _ = ProduceUntilPublished(node: rig.Node);
        Assert.Null(@object: rig.Node.LastSwapError);
        Assert.Equal(
            actual: rig.Gpu.Admissions,
            expected: (admissions + 1)
        );
        Assert.Equal(
            actual: rig.Gpu.PoolsCreated.Skip(count: 1),
            expected: pools
        );
    }
    [Fact]
    public void EveryCreationOfTheOverlayGraphFaultedInTurnIsRefusedByNameAndReleasesWhatWasCreated() {
        var expected = new Dictionary<GpuCreationKind, long>();
        var measuredFaults = new GpuCreationFaults();

        using (var measured = new Rig(
            faults: measuredFaults,
            trackObjects: true
        )) {
            _ = ProduceUntilPublished(node: measured.Node);

            foreach (var kind in GpuCreationFaults.Kinds) {
                expected[kind] = measuredFaults.SeenOf(kind: kind);
            }
        }

        // The recorder creates its framebuffers at install, so a framebuffer fault refuses the install by name like any
        // other creation rather than escaping a produced frame.
        Assert.True(condition: (expected[GpuCreationKind.Framebuffer] > 0L));

        var faulted = 0;

        foreach (var kind in GpuCreationFaults.Kinds) {
            for (var nth = 1; (nth <= expected[kind]); nth++) {
                var faults = new GpuCreationFaults();
                using var rig = new Rig(
                    faults: faults,
                    trackObjects: true
                );

                faults.Arm(
                    kind: kind,
                    nth: nth
                );
                TestLiveness.Until(
                    reason: () => $"The {GpuCreationFaults.NameOf(kind: kind)} creation {nth} fault was never reported.",
                    step: () => {
                        _ = rig.Node.ProduceFrame(context: default);

                        return (rig.Node.LastSwapError is not null);
                    }
                );

                // Refused by the fault, which names the creation it failed, and everything created before it released
                // exactly once.
                var fault = Assert.IsType<GpuCreationFaultException>(@object: rig.Node.LastSwapError);

                Assert.Equal(
                    actual: (fault.Kind, fault.Creation),
                    expected: (kind, nth)
                );
                Assert.Equal(
                    actual: $"{kind} {nth}: unreleased [{string.Join(separator: ", ", values: rig.Gpu.Created.Where(predicate: static created => (created.DisposeCount != 1)))}], held {rig.Gpu.Memory.Held}",
                    expected: $"{kind} {nth}: unreleased [], held 0"
                );

                // The same graph swapped in again installs and publishes.
                rig.Swap();
                _ = ProduceUntilPublished(node: rig.Node);
                Assert.Null(@object: rig.Node.LastSwapError);
                faulted++;
            }
        }

        Assert.Equal(
            actual: faulted,
            expected: expected.Values.Sum()
        );
        Assert.True(condition: (faulted > 0));
    }
}
