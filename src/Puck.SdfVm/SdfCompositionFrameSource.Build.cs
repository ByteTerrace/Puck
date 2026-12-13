using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfCompositionFrameSource {
    // The pool the composition's builds run on: the one its host handed (Jobs), or the process's offline pool. The owner
    // its builds queue under at the bake's class and the channel they settle into are made with the first build, on the
    // pool it runs on then, which they keep. The frame thread drains the channel where a capture adopts (AdoptBuild).
    private readonly JobPool? m_jobs;
    private JobPool? m_buildPool;
    private JobOwner? m_buildOwner;
    private JobChannel<ProgramBuild>? m_builds;
    // The most builds the channel holds: one in flight at a time, and one an offline capture finished itself whose
    // settlement still comes.
    private const int BuildCapacity = 2;

    /// <summary>Gets the pool the composition's program builds run on, the one it was given, or <see langword="null"/>
    /// for the process's offline pool (<see cref="JobPool.Offline"/>).</summary>
    public JobPool? Jobs => m_jobs;

    // Submits a build to the composition's pool, making its owner and channel with the first. A build submitted as the
    // pool settles is dropped at once (Dropped), which the next capture finds.
    private void Submit(ProgramBuild build) {
        if ((m_buildPool is not { } pool) || (m_buildOwner is not { } owner) || (m_builds is not { } builds)) {
            pool = (m_jobs ?? SdfMeshJobs.Offline);
            // A frame waits on the build to show the content it emitted: awaited, never behind the bake's backlog.
            owner = pool.CreateOwner(jobClass: JobClass.Bake, name: "sdf-composition", urgency: JobUrgency.Awaited);
            builds = pool.CreateChannel<ProgramBuild>(capacity: BuildCapacity, discard: static build => build.Drop(), name: "sdf-composition");
            (m_buildPool, m_buildOwner, m_builds) = (pool, owner, builds);
        }
        pool.Submit(channel: builds, job: build, owner: owner);
    }
    // Lands every build that settled since the last drain, on the capturing thread: the one in flight is ready to adopt,
    // and one an offline capture already finished and adopted lands nothing. The channel's reading is handed on, since a
    // composition may be captured from one thread at a time but not always the same one.
    private void LandBuilds() {
        if (m_builds is not { } builds) { return; }
        try {
            while (builds.TryRead(result: out var result)) { result.Job.Land(fault: result.Fault); }
        } finally {
            builds.ReleaseReader();
        }
    }
    // Lets go of the build in flight as the composition goes: what it made, and the program it reads as the one it
    // replaces, are released once its last unit has returned (Drop, which the owner's cancellation, the channel's
    // disposal or a later settlement calls), or here when it has already landed.
    private void RetireBuilds(SdfProgram? held) {
        var building = m_building;

        m_building = null;
        if (building is null) {
            held?.Release();
        } else {
            building.Orphan(held: held);
        }
        m_buildOwner?.Dispose();
        m_builds?.Dispose();
    }

    // One program build, a job of the bake's class on the composition's pool: links the emitted composition into the
    // builder, builds, packs and validates the program, measures its delta from the held one, and hands it to the
    // observation the capturing thread made as it started the build (the residency's plan ahead of its bake, from a
    // snapshot of the bake, so no unit takes the bake's gate), one step after another, returning to the pool between
    // steps once a unit has spent its bound. What it reads is fixed as it is made on the frame thread; what it makes is
    // its own until a capture adopts it (Take) or it is dropped (Drop). An offline capture that must have it finishes the
    // steps no unit has run on its own thread (Finish), and a unit that comes after finds nothing left. The observation
    // is let go of once, run or not (LetGoOfObservation).
    private sealed class ProgramBuild(
        SdfCompositionFrameSource source,
        SdfProgramSegments.Composition composition,
        SdfProgramBuilder builder,
        SdfProgram? held,
        SdfProgramDelta? after,
        SdfProgramSegments.Composition? heldComposition,
        ISdfBuildObservation? observation,
        DynamicTransform[] emittedUnder
    ) : BackgroundJob {
        private ISdfBuildObservation? m_observation = observation;
        private enum Step {
            Link,
            Build,
            Pack,
            Validate,
            Delta,
            Observe,
            Done,
        }

        // The steps run under this gate, by a unit or by an offline capture's Finish, never both: a unit that finds the
        // gate held returns, since the capture finishes what is left.
        private readonly Lock m_steps = new();
        private Step m_step;
        private long m_started;
        private SdfProgram? m_built;
        private SdfProgramDelta? m_delta;
        private ExceptionDispatchInfo? m_fault;
        private bool m_takenOver;
        // Written on the frame thread: whether the build has landed (settled and drained, or finished by a capture), and
        // whether a capture took what it made.
        private bool m_landed;
        private bool m_taken;
        // Whether the composition let go of the build (Orphaned), whether the pool dropped it (Dropped), and whether what
        // it holds was released (Released), moved by interlocked operations on whichever thread meets each.
        private int m_state;
        private const int Orphaned = 1;
        private const int Dropped = 2;
        private const int Released = 4;
        // The program the composition held as it went, released with what the build made once the build has gone.
        private SdfProgram? m_releaseAfter;

        /// <summary>Gets whether the build has landed: a capture may adopt it.</summary>
        public bool Landed => m_landed;
        /// <summary>Gets whether the pool dropped the build unlanded (a settling pool's cancellation): it lands nothing, and
        /// a capture lets it go (<see cref="Orphan"/>).</summary>
        public bool WasDropped => ((Volatile.Read(location: ref m_state) & Dropped) != 0);
        /// <summary>Gets what a landed build made: its program, unless it faulted.</summary>
        public SdfProgram? Program => m_built;

        protected override JobStep RunUnit(JobUnit unit) {
            if (!m_steps.TryEnter()) { return JobStep.Done; }
            try {
                while (!m_takenOver && (m_step != Step.Done)) {
                    Advance();
                    if (unit.Spent) { break; }
                }
                m_fault?.Throw();
                return (((m_step == Step.Done) || m_takenOver) ? JobStep.Done : JobStep.Continue);
            } finally {
                m_steps.Exit();
            }
        }
        // Runs every step no unit has run, on the capture's thread, waiting only for the step a unit is running now, and
        // lands the build: an offline capture's door. The unit that follows, if any, finds nothing left.
        public void Finish() {
            lock (m_steps) {
                m_takenOver = true;
                while (m_step != Step.Done) { Advance(); }
            }
            m_landed = true;
        }
        // On the frame thread: the build settled and was drained. One a capture finished itself, or adopted, lands nothing
        // more.
        public void Land(ExceptionDispatchInfo? fault) {
            if (m_taken || m_landed) { return; }
            m_fault ??= fault;
            m_landed = true;
        }
        // On the frame thread, once landed: rethrows the fault it settled with, or takes what it made.
        public (SdfProgram Program, SdfProgramDelta? Delta) Take() {
            m_taken = true;
            m_fault?.Throw();
            return (m_built!, m_delta);
        }
        // The channel's discard action, on the thread that settles it, once every unit has returned: a build the
        // composition let go of releases what it made and the program the composition held; one it still holds is let
        // go by the next capture (WasDropped).
        public void Drop() {
            LetGoOfObservation();
            if ((Interlocked.Or(location1: ref m_state, value: Dropped) & Orphaned) != 0) { Release(); }
        }
        // On the frame thread as the composition lets go of the build (its disposal, or a capture that finds it dropped):
        // one landed or dropped is released now, and one still in flight once it has settled (Drop).
        public void Orphan(SdfProgram? held) {
            m_releaseAfter = held;
            if (((Interlocked.Or(location1: ref m_state, value: Orphaned) & Dropped) != 0) || m_landed) { Release(); }
        }

        // Runs the next step. A step that throws ends the build with its fault, releasing what it made.
        private void Advance() {
            try {
                switch (m_step) {
                    case Step.Link:
                        m_started = Stopwatch.GetTimestamp();
                        composition.Link(builder: builder);
                        m_step = Step.Build;
                        break;
                    case Step.Build:
                        m_built = builder.Build(replaces: held, storage: source.m_storage);
                        m_step = Step.Pack;
                        break;
                    case Step.Pack:
                        m_built!.Pack();
                        m_step = Step.Validate;
                        break;
                    case Step.Validate:
                        m_built!.ValidateIsa();
                        Volatile.Write(location: ref source.m_buildMilliseconds, value: Stopwatch.GetElapsedTime(startingTimestamp: m_started).TotalMilliseconds);
                        m_step = Step.Delta;
                        break;
                    case Step.Delta:
                        m_delta = (((held is null) || ReferenceEquals(objA: held, objB: m_built)) ? null : SdfProgramDelta.Between(after: after, changes: ((heldComposition is null) ? null : composition.ChangesFrom(from: heldComposition, fromProgram: held, program: m_built!)), from: held, to: m_built!));
                        m_step = Step.Observe;
                        break;
                    case Step.Observe:
                        // A program sharing the held field already has the plans the observation would make for it.
                        if (!m_built!.SharesField(other: held)) { Volatile.Read(location: ref m_observation)?.Built(delta: m_delta, program: m_built, transforms: emittedUnder); }
                        End();
                        break;
                }
            } catch (Exception exception) {
                m_fault = ExceptionDispatchInfo.Capture(source: exception);
                m_built?.Release();
                m_built = null;
                End();
            }
        }
        // The build has ended: the builder lets go of the emission, as it does again before the next links into it, so a
        // builder the composition keeps for its whole life holds no materials, paths or side tables between builds.
        private void End() {
            m_step = Step.Done;
            builder.Clear();
            LetGoOfObservation();
        }
        // Lets go of the observation once, run or not: what it holds (a snapshot's claims and rented storage) goes with it.
        private void LetGoOfObservation() => Interlocked.Exchange(location1: ref m_observation, value: null)?.Dispose();
        private void Release() {
            LetGoOfObservation();
            if ((Interlocked.Or(location1: ref m_state, value: Released) & Released) != 0) { return; }
            if (!m_taken) { m_built?.Release(); }
            m_built = null;
            m_releaseAfter?.Release();
            m_releaseAfter = null;
        }
    }
}
