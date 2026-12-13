using System.Numerics;
using Puck.Abstractions.Presentation;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfCompositionFrameSourceLawTests {
    // THE LAW (C0.4): a background build never blocks the frame. The first frame films nothing and names the first
    // program's build; a moved program in ordinary presentation holds the program before it and answers nothing; a
    // tick-locked or converging frame carries the held program and answers waiting with the build's reason until the
    // build lands, and the frame after it carries the program its content calls for and answers nothing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABackgroundBuildNeverBlocksTheFrameAndLockedPresentationAnswersWaitingUntilItLands(bool tickLocked) {
        var emitter = new RadiusEmitter();
        using var gate = new BuildGate();
        var source = new SdfCompositionFrameSource(dresser: emitter, emitters: [emitter]);

        source.ObserveBuilds(observe: gate.Observe);

        // The first program builds off the frame: the frame films nothing and says why.
        Assert.Null(@object: Capture(source: source));
        Assert.True(condition: source.Building);
        Assert.Equal(expected: SdfCompositionFrameSource.FirstProgramWaiting, actual: source.Waiting);
        Assert.Null(@object: Capture(source: source));
        gate.Open();

        var first = Settle(source: source);

        Assert.Equal(expected: 1f, actual: first.Program.Instances[0].Radius);
        Assert.Null(@object: source.Waiting);
        gate.Close();
        emitter.Radius = 2f;

        var held = Capture(source: source)!;

        // The frame that found the content moved carries, and holds, the program before it, and answers nothing.
        Assert.True(condition: source.Building);
        Assert.Same(expected: first.Program, actual: held.Program);
        Assert.Null(@object: source.Waiting);
        gate.Open();

        var adopted = Settle(source: source, until: frame => !ReferenceEquals(objA: frame.Program, objB: first.Program));

        Assert.Equal(expected: 2f, actual: adopted.Program.Instances[0].Radius);
        gate.Close();

        if (tickLocked) {
            emitter.TickLocked = true;
        } else {
            source.BeginConvergence(request: new FrameCaptureRequest(path: "converge.png"));
        }
        emitter.Radius = 3f;

        // A locked or converging frame never waits for the build: it carries the held program with the build's reason,
        // frame after frame, until the build lands.
        for (var frame = 0; (frame < 3); frame++) {
            var waiting = Capture(source: source)!;

            Assert.Same(expected: adopted.Program, actual: waiting.Program);
            Assert.Equal(expected: SdfCompositionFrameSource.LockedWaiting, actual: source.Waiting);
        }
        gate.Open();

        var converged = Settle(source: source);

        Assert.Equal(expected: 3f, actual: converged.Program.Instances[0].Radius);
        Assert.Null(@object: source.Waiting);
        Assert.False(condition: gate.TimedOut);
    }
    // THE LAW: an emission due while an emitter prepares what it would derive (ISdfSceneEmitter.TryPrepareEmission)
    // waits for that work and never derives it on the frame's thread: the first frame films nothing and says why, a moved
    // program in ordinary presentation goes on with the program it holds and answers nothing, a tick-locked frame carries
    // that program with the preparation's reason, and the emission runs once the emitter is prepared. An offline capture
    // does not ask, and emits what its content calls for.
    [Fact]
    public void AnEmissionWaitsForItsEmittersPreparationWhileTheFramesGoOnWithTheProgramTheyHold() {
        var emitter = new RadiusEmitter { Preparing = true };
        var source = new SdfCompositionFrameSource(dresser: emitter, emitters: [emitter]);

        Assert.Null(@object: Capture(source: source));
        Assert.False(condition: source.Building);
        Assert.Equal(expected: SdfCompositionFrameSource.PreparingWaiting, actual: source.Waiting);
        Assert.Equal(expected: 0L, actual: source.Emissions);
        emitter.Preparing = false;

        var first = Settle(source: source);

        Assert.Equal(expected: 1f, actual: first.Program.Instances[0].Radius);
        emitter.Preparing = true;
        emitter.Radius = 2f;

        var held = Capture(source: source)!;

        Assert.Same(expected: first.Program, actual: held.Program);
        Assert.False(condition: source.Building);
        Assert.Null(@object: source.Waiting);
        emitter.TickLocked = true;
        Assert.Same(expected: first.Program, actual: Capture(source: source)!.Program);
        Assert.Equal(expected: SdfCompositionFrameSource.PreparingWaiting, actual: source.Waiting);
        Assert.Equal(expected: 1L, actual: source.Emissions);
        Assert.Equal(expected: 3L, actual: source.PreparingCaptures);
        emitter.Preparing = false;

        var adopted = Settle(source: source, until: frame => !ReferenceEquals(objA: frame.Program, objB: first.Program));

        Assert.Equal(expected: 2f, actual: adopted.Program.Instances[0].Radius);
        Assert.Null(@object: source.Waiting);
        emitter.TickLocked = false;
        emitter.Preparing = true;
        emitter.Radius = 3f;

        var asked = emitter.PreparationsAsked;
        var offline = source.CaptureOfflineFrame(deltaSeconds: 0f, height: 8, interpolationAlpha: 0f, width: 8)!;

        Assert.Equal(expected: 3f, actual: offline.Program.Instances[0].Radius);
        Assert.Equal(expected: asked, actual: emitter.PreparationsAsked);
    }
    // THE LAW: a slot keeps its row while its owner holds its seat. Another owner taking rows while a build stands, past
    // the table's end, moves no row the held program addresses, so the frames go on filming the held program with every
    // standing slot packed where it was, and the build lands on a later frame.
    [Fact]
    public void ASeatTakenWhileABuildStandsMovesNoStandingRowAndTheFramesGoOnFilming() {
        var emitter = new RadiusEmitter();
        using var gate = new BuildGate();
        var source = new SdfCompositionFrameSource(dresser: emitter, emitters: [emitter]);

        source.ObserveBuilds(observe: gate.Observe);
        gate.Open();

        var first = Settle(source: source);
        var seat = emitter.Seat;

        gate.Close();
        emitter.Radius = 2f;
        Assert.Same(expected: first.Program, actual: Capture(source: source)!.Program);
        Assert.True(condition: source.Building);
        _ = emitter.Seats.Take(count: 300, tag: "other");

        // The table grows past the new seat, and the held program's rows stand: the frame films at once, waiting for
        // nothing, while the standing build is still held by its gate.
        var grown = Capture(source: source)!;

        Assert.Same(expected: first.Program, actual: grown.Program);
        Assert.Null(@object: source.Waiting);
        Assert.Equal(expected: seat, actual: emitter.Seat);
        Assert.True(condition: (grown.DynamicTransforms.Count >= emitter.Seats.End), userMessage: $"the table holds {grown.DynamicTransforms.Count} rows for {emitter.Seats.End}");
        Assert.Equal(expected: 2f, actual: grown.DynamicTransforms[(seat + 1)].Position.X);
        Assert.Equal(expected: 0L, actual: source.LayoutWaits);
        gate.Open();

        var adopted = Settle(source: source, until: frame => !ReferenceEquals(objA: frame.Program, objB: first.Program));

        Assert.Equal(expected: 2f, actual: adopted.Program.Instances[0].Radius);
        Assert.Equal(expected: 2f, actual: adopted.DynamicTransforms[(seat + 1)].Position.X);
        Assert.Null(@object: source.Waiting);
        Assert.False(condition: gate.TimedOut);
    }
    // THE LAW: the frame that adopts a background build carries the words its program differs in from the program it
    // replaced, measured by the build, and owes only the dynamic-transform rows the rebuild's repack moved; the first
    // program, which replaced none, carries no delta, and the first frame owes every row.
    [Fact]
    public void AnAdoptedBuildCarriesItsDeltaAndOwesOnlyTheRowsItsRepackMoved() {
        var emitter = new RadiusEmitter();
        var source = new SdfCompositionFrameSource(dresser: emitter, emitters: [emitter]);
        var first = Settle(source: source);

        Assert.Null(@object: first.ProgramDelta);
        Assert.Equal(expected: 2L, actual: OwedRows(source: source));

        emitter.Radius = 2f;

        var adopted = Settle(source: source, until: frame => !ReferenceEquals(objA: frame.Program, objB: first.Program));
        var delta = Assert.IsType<SdfProgramDelta>(@object: adopted.ProgramDelta);

        Assert.True(condition: delta.LeadsFrom(program: first.Program));
        Assert.Same(expected: adopted.Program, actual: delta.To);
        Assert.InRange(actual: delta.Runs.Count, high: Puck.Abstractions.Gpu.GpuRegion.MaxCopyRuns, low: 1);
        Assert.Equal(expected: 3L, actual: OwedRows(source: source));
        Assert.Equal(expected: 2f, actual: adopted.DynamicTransforms[1].Position.X);
    }
    // THE LAW: an emission the builder refuses (an instance left open) throws from the capture that emits it, builds
    // nothing, and the next frame emits again.
    [Fact]
    public void AnEmissionThatThrowsThrowsFromItsCaptureAndTheNextFrameEmitsAgain() {
        var emitter = new RadiusEmitter();
        var source = new SdfCompositionFrameSource(dresser: emitter, emitters: [emitter]);

        _ = Settle(source: source);
        emitter.Unbalanced = true;
        source.BeginConvergence(request: new FrameCaptureRequest(path: "converge.png"));

        InvalidOperationException? thrown = null;

        for (var attempt = 0; ((attempt < 2000) && (thrown is null)); attempt++) {
            try {
                _ = Capture(source: source);
                Thread.Sleep(millisecondsTimeout: 1);
            } catch (InvalidOperationException exception) {
                thrown = exception;
            }
        }

        Assert.NotNull(@object: thrown);
        Assert.False(condition: source.Building);

        emitter.Unbalanced = false;
        emitter.Radius = 5f;

        Assert.Equal(expected: 5f, actual: Settle(source: source).Program.Instances[0].Radius);
    }

    // THE LAW: a copy keeps its index in the frame's copies for as long as a roster holds it, whatever joins or leaves any
    // roster and however an emitter reorders its own list: a joiner takes a leaver's index, the lowest first, then the
    // index past the last, and an index no joiner takes takes the last index's copy.
    [Fact]
    public void ACopyKeepsItsIndexWhileItsRosterHoldsIt() {
        var radius = new RadiusEmitter();
        var first = new CopyEmitter(count: 3);
        var second = new CopyEmitter(count: 2);
        var source = new SdfCompositionFrameSource(dresser: radius, emitters: [radius, first, second]);
        var settled = Settle(source: source);
        var (a0, a1, a2) = (first.Copies[0], first.Copies[1], first.Copies[2]);
        var (b0, b1) = (second.Copies[0], second.Copies[1]);

        Assert.Equal(expected: [a0, a1, a2, b0, b1], actual: settled.MeshInstances);

        // The first roster puts a new copy before the rest and lets its middle one go: the joiner takes the leaver's
        // index, and no other copy moves.
        var a3 = CopyEmitter.NewCopy();

        first.Copies.Remove(item: a1);
        first.Copies.Insert(index: 0, item: a3);
        first.Revision++;
        Assert.Equal(expected: [a0, a3, a2, b0, b1], actual: Capture(source: source)!.MeshInstances);

        // A copy that leaves with no joiner gives its index to the last copy, and a joiner past every leaver takes the
        // index past the last.
        first.Copies.Remove(item: a0);
        first.Revision++;
        Assert.Equal(expected: [b1, a3, a2, b0], actual: Capture(source: source)!.MeshInstances);

        var b2 = CopyEmitter.NewCopy();

        second.Copies.Insert(index: 0, item: b2);
        second.Revision++;
        Assert.Equal(expected: [b1, a3, a2, b0, b2], actual: Capture(source: source)!.MeshInstances);
    }

    // THE LAW: copies that leave with no joiner, the last among them below the last copy, close up from the highest: the
    // last copy moves through each vacated index to the lowest, the copies fill the indices below the new count, and the
    // pack reads each moved copy at the index it ends at.
    [Fact]
    public void CopiesThatLeaveWithNoJoinerCloseUpBehindTheLastCopy() {
        var radius = new RadiusEmitter();
        var copies = new CopyEmitter(count: 5);
        var source = new SdfCompositionFrameSource(dresser: radius, emitters: [radius, copies]);
        var (a, b, c, d, e) = (copies.Copies[0], copies.Copies[1], copies.Copies[2], copies.Copies[3], copies.Copies[4]);

        Assert.Equal(expected: [a, b, c, d, e], actual: Settle(source: source).MeshInstances);
        copies.Copies.Remove(item: a);
        copies.Copies.Remove(item: d);
        copies.Revision++;

        var closed = Capture(source: source)!;

        Assert.Equal(expected: [e, b, c], actual: closed.MeshInstances);
        Assert.Equal(expected: 3, actual: closed.MeshInstances.Select(selector: copy => copy.FrameSlot).Distinct().Count());
    }
    // THE LAW: a copy two rosters hold, or one roster holds twice, is one copy at one index for as long as any of them
    // holds it: a roster that takes up a copy another holds moves nothing, and one that lets it go while another holds it
    // leaves it standing, so a change the other roster names at it reads it where it stands.
    [Fact]
    public void ACopyRostersShareKeepsOneIndexUntilItsLastRosterLetsItGo() {
        var radius = new RadiusEmitter();
        var first = new CopyEmitter(count: 2);
        var second = new CopyEmitter(count: 0);
        var source = new SdfCompositionFrameSource(dresser: radius, emitters: [radius, first, second]);
        var (x, y) = (first.Copies[0], first.Copies[1]);

        Assert.Equal(expected: [x, y], actual: Settle(source: source).MeshInstances);
        second.Copies.Add(item: x);
        second.Copies.Add(item: x);
        second.Revision++;
        Assert.Equal(expected: [x, y], actual: Capture(source: source)!.MeshInstances);

        second.Copies.Clear();
        second.Revision++;
        Assert.Equal(expected: [x, y], actual: Capture(source: source)!.MeshInstances);

        // The first roster rewrites the copy in place and names it, as a pack does.
        _ = x.Update(assetSlot: 0, identity: x.Identity, motionIdentity: null, isDynamic: false, scale: 2f, clip: null, mesh: null, material: 0, otherAssetSlots: [],
            transform: new DynamicTransform(Orientation: Quaternion.Identity, Position: Vector3.UnitY));
        first.Changes = [0];

        var rewritten = Capture(source: source)!;

        Assert.Equal(expected: [x, y], actual: rewritten.MeshInstances);
        Assert.Equal(expected: Vector3.UnitY, actual: rewritten.DynamicTransforms[x.FrameSlot].Position);

        first.Changes = [];
        first.Copies.Remove(item: x);
        first.Revision++;
        Assert.Equal(expected: [y], actual: Capture(source: source)!.MeshInstances);
    }

    private static long OwedRows(SdfCompositionFrameSource source) {
        Assert.True(condition: source.MovedTransforms.TryRead(kind: SdfMovedTransforms.OwedRows, value: out var owed));

        return owed;
    }
    private static SdfFrame? Capture(SdfCompositionFrameSource source) => source.CaptureFrame(
        deltaSeconds: 0f,
        height: 8,
        interpolationAlpha: 0f,
        width: 8
    );
    // Captures until a frame carries the program its content calls for (no build stands and none is waited for) and
    // satisfies the condition. The source offers no completion signal for its background build, so the captures poll
    // under the liveness bound, which a loaded pool reaches only when the build never lands.
    private static SdfFrame Settle(SdfCompositionFrameSource source, Func<SdfFrame, bool>? until = null) {
        SdfFrame? settled = null;

        TestLiveness.Until(
            step: () => {
                settled = ((Capture(source: source) is { } frame) && !source.Building && (source.Waiting is null) && (until?.Invoke(arg: frame) ?? true)) ? frame : null;
                return (settled is not null);
            },
            reason: () => $"the composition did not settle: {source.Waiting}"
        );
        return settled!;
    }

    // Holds every background build on its own thread, inside the build, while the gate is closed: what a frame does while
    // a build stands is then decided by the test, not by how fast the pool runs it. A hold that outlives its bound is
    // recorded, which a frame that waited for the build it held would cause.
    private sealed class BuildGate : IDisposable {
        private readonly ManualResetEventSlim m_open = new(initialState: false);

        public bool TimedOut { get; private set; }

        public void Close() => m_open.Reset();
        public void Open() => m_open.Set();
        // The observation each build starts with, which holds the build at its last step while the gate is closed.
        public ISdfBuildObservation Observe() => new Holding(gate: this);
        public void Dispose() {
            m_open.Set();
            m_open.Dispose();
        }

        private void Hold() {
            if (!m_open.Wait(timeout: TimeSpan.FromSeconds(value: 30))) {
                TimedOut = true;
            }
        }

        private sealed class Holding(BuildGate gate) : ISdfBuildObservation {
            public void Built(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfProgramDelta? delta) => gate.Hold();
            public void Dispose() { }
        }
    }

    // A roster of rigid copies the test edits, moving Revision with each edit; it emits nothing and takes no seat.
    private sealed class CopyEmitter : ISdfSceneEmitter {
        public CopyEmitter(int count) {
            for (var index = 0; (index < count); index++) { Copies.Add(item: NewCopy()); }
        }

        public List<SdfMeshInstance> Copies { get; } = [];
        public long Revision { get; set; }
        public IReadOnlyList<SdfMeshInstance> MeshInstances => Copies;
        public IReadOnlyList<int> Changes { get; set; } = [];
        public IReadOnlyList<int>? MeshInstanceChanges => Changes;
        public long MeshInstancesRevision => Revision;

        public static SdfMeshInstance NewCopy() => new(AssetSlot: 0, Identity: new object(), IsDynamic: false, Scale: 1f,
            Transform: new DynamicTransform(Orientation: Quaternion.Identity, Position: Vector3.Zero));
        public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) { }
    }

    // One sphere instance of the radius the test sets, whose every change moves the emitter's revision; an unbalanced
    // emission leaves an instance open, which the build refuses. Of the two slots of its seat, a pack that owes them poses
    // the first at the origin and the second at the radius along X.
    private sealed class RadiusEmitter : ISdfSceneEmitter, ISdfFrameDresser {
        public RadiusEmitter() => Seat = Seats.Take(count: 2, tag: "radius");

        public SdfSlotSeats Seats { get; } = new();
        public int Seat { get; }
        public bool TickLocked { get; set; }
        // Whether the emitter answers that its next emission is still prepared elsewhere, and how often it was asked.
        public bool Preparing { get; set; }
        public int PreparationsAsked { get; private set; }
        private SdfProgram? m_dressed;
        private int m_revision;

        public float Radius {
            get;
            set {
                field = value;
                m_revision++;
            }
        } = 1f;
        public bool Unbalanced {
            get;
            set {
                field = value;
                m_revision++;
            }
        }
        public int RevisionComponentCount => 1;

        public void WriteRevision(Span<int> destination) => destination[0] = m_revision;
        public bool TryPrepareEmission() {
            PreparationsAsked++;
            return !Preparing;
        }
        public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) {
            var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

            _ = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: Radius);
            _ = builder.Sphere(material: material, radius: Radius);
            if (!Unbalanced) {
                _ = builder.EndInstance();
            }
        }
        public void PackDynamicTransforms(DynamicTransform[] slots, in SdfEmitContext context, SdfMovedTransforms moved) {
            if (!moved.Everything) {
                return;
            }

            slots[Seat] = new DynamicTransform(Orientation: Quaternion.Identity, Position: Vector3.Zero);
            slots[(Seat + 1)] = new DynamicTransform(Orientation: Quaternion.Identity, Position: (Vector3.UnitX * Radius));
        }
        public SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved, SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha) {
            var changed = !ReferenceEquals(objA: program, objB: m_dressed);

            m_dressed = program;

            return new SdfFrame(Program: program, ProgramChanged: changed, Time: 0f, Views: []) { DynamicTransforms = transforms };
        }
    }
}
