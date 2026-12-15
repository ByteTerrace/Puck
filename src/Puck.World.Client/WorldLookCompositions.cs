using System.Runtime.CompilerServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.World.Authoring;

namespace Puck.World.Client;

/// <summary>
/// Prepares the creations bodies wear off the frame thread, for a presentation that draws bodies: composes the creations
/// a look's attachment choices pick (<see cref="WorldLookAttachmentPlan.Compose"/>), and warms everything a registration
/// of a creation worn with a look derives (the identity, the field key, the rig, the look's followed rig and its motion
/// plan, the part table, the engine document and whether the rigid catalogue copies it), so the frame that admits the
/// form compiles nothing. A plain look's creation and a composition take the one warming path. Each presentation that
/// draws bodies owns one.
/// </summary>
/// <remarks>Each preparation is a background job of the bake's class on the presentation's pool, a derivation a unit, and
/// lands through the owner's channel, which the owner drains where it reads what landed (<see cref="Landed"/>,
/// <see cref="Mark"/>), so a preparation that settled before the read lands in it. What is warm is recorded
/// process-wide, since the derivations are process-wide caches: a creation worn with a look one owner prepared is prepared
/// for every owner. A plan holds its compositions weakly; the job holds what it composed until it lands, and this holds
/// each landed one until its owner's next <see cref="Settle"/> finds something holding it or nothing landed since, so none
/// is collected between composing and the owner's next rebuild. A combination a job failed is remembered and answered with
/// the look's base, so it is not composed again.</remarks>
/// <param name="jobs">The pool the preparations run on: the presentation's, or <see langword="null"/> for the process's
/// offline pool (<see cref="JobPool.Offline"/>).</param>
public sealed class WorldLookCompositions(JobPool? jobs = null) {
    private readonly Lock m_gate = new();
    private readonly HashSet<Request> m_pending = [];
    private readonly HashSet<Request> m_failed = [];
    private readonly HashSet<(ByReference<WorldPrototype> Creation, ByReference<object> Followers)> m_warming = [];
    private readonly List<WorldPrototype> m_landedHeld = [];
    // The preparations in flight and the channel they land through. A preparation the pool drops as it settles holds
    // nothing to release.
    private readonly WorldClientJobs<LookJob> m_jobs = new(discard: static _ => { }, jobClass: JobClass.Bake, kind: "world-looks", pool: jobs);
    private Action<JobResult<LookJob>>? m_land;
    // The landings so far, and those the owner's last settle took as seen. Written and read by the owner's thread alone.
    private int m_landed;
    private int m_landedSeen;

    // The follower maps (WorldLookMotion.PartDynamics, by reference; null for none) each creation has been warmed under.
    // A creation is replaced, never mutated, on edit, so an edited row is warmed again; and the derivations warmed are
    // products of code, so a code change forgets them with the caches they fill.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, PreparedLooks> Prepared = new();

    private sealed class PreparedLooks {
        public readonly Lock Gate = new();
        public readonly List<object?> Followers = [];
    }

    // One requested composition: a look's plan and the cases its choices picked.
    private sealed class Request(WorldLookAttachmentPlan plan, int[] cases) : IEquatable<Request> {
        public WorldLookAttachmentPlan Plan { get; } = plan;
        public int[] Cases { get; } = cases;

        public bool Equals(Request? other) => ((other is not null) && ReferenceEquals(objA: Plan, objB: other.Plan) && Puck.Maths.SequenceEqualityComparer<int>.Instance.Equals(x: Cases, y: other.Cases));
        public override bool Equals(object? obj) => Equals(other: (obj as Request));
        public override int GetHashCode() => HashCode.Combine(value1: RuntimeHelpers.GetHashCode(o: Plan), value2: Puck.Maths.SequenceEqualityComparer<int>.Instance.GetHashCode(obj: Cases));
    }

    /// <summary>Gets whether a job landed a composition or a warming since the mark the last <see cref="Settle"/> took,
    /// which the owner answers with a rebuild that draws it. Lands what settled first; the owner's thread.</summary>
    public bool Landed {
        get {
            Land();
            return (m_landed != m_landedSeen);
        }
    }

    /// <summary>Marks the landings so far, before the owner reads what it draws, for the <see cref="Settle"/> that follows
    /// the read. Lands what settled first; the owner's thread.</summary>
    /// <returns>The mark.</returns>
    public int Mark() {
        Land();
        return m_landed;
    }

    /// <summary>Returns whether a registration of a creation worn with a look derives nothing on the frame thread: a job
    /// warmed it, or it holds state, whose derivations belong to the frame thread that owns that state. Otherwise starts
    /// warming it as a job, once, and answers <see langword="false"/>; the landing moves <see cref="Landed"/>.</summary>
    /// <param name="creation">The creation the body wears.</param>
    /// <param name="look">The look the body wears it with, whose part followers the warmed rig follows.</param>
    /// <returns>Whether the creation is ready to register.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="creation"/> or <paramref name="look"/> is
    /// <see langword="null"/>.</exception>
    public bool TryPrepared(WorldPrototype creation, WorldLook look) {
        ArgumentNullException.ThrowIfNull(argument: creation);
        ArgumentNullException.ThrowIfNull(argument: look);

        var followers = (object?)look.Motion.PartDynamics;

        if (!creation.SharesDerivations || IsPrepared(creation: creation, followers: followers)) { return true; }
        lock (m_gate) {
            if (m_warming.Add(item: (creation, followers))) {
                m_jobs.Submit(job: new LookJob(creation: creation, look: look, request: null));
            }
        }

        return false;
    }

    /// <summary>Warms a creation worn with a look on the calling thread, unless it is prepared already (<see cref="TryPrepared"/>):
    /// for a caller that is not presenting frames, such as a scene being built before its first frame.</summary>
    /// <param name="creation">The creation the body wears.</param>
    /// <param name="look">The look the body wears it with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="creation"/> or <paramref name="look"/> is
    /// <see langword="null"/>.</exception>
    public static void Prepare(WorldPrototype creation, WorldLook look) {
        ArgumentNullException.ThrowIfNull(argument: creation);
        ArgumentNullException.ThrowIfNull(argument: look);

        if (!creation.SharesDerivations || IsPrepared(creation: creation, followers: look.Motion.PartDynamics)) { return; }

        var warming = new Warming(creation: creation, look: look);

        while (warming.Next()) { }
        if (warming.Refusal is { } refusal) { ReportWarming(creation: creation, look: look, refusal: refusal); }
    }

    /// <summary>Returns the creation a look's cases pick when it is ready: the composition its plan holds, or the base
    /// when no case attaches or a job failed to compose them; otherwise starts composing it as a job, once, and answers
    /// <see langword="false"/>.</summary>
    /// <param name="plan">The look's plan.</param>
    /// <param name="cases">Each choice's case index, or -1, as <see cref="WorldLookAttachmentPlan.Read"/> fills them.</param>
    /// <param name="look">The look, whose motion the warmed rig follows.</param>
    /// <param name="creation">The creation to draw, or <see langword="null"/> while it is composed.</param>
    /// <returns>Whether <paramref name="creation"/> is ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> or <paramref name="look"/> is
    /// <see langword="null"/>.</exception>
    public bool TryCreation(WorldLookAttachmentPlan plan, ReadOnlySpan<int> cases, WorldLook look, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldPrototype? creation) {
        ArgumentNullException.ThrowIfNull(argument: plan);
        ArgumentNullException.ThrowIfNull(argument: look);

        var attaches = false;

        for (var choice = 0; (choice < cases.Length); choice++) {
            attaches |= (plan.Row(caseIndex: cases[choice], choice: choice) is not null);
        }
        if (!attaches) {
            creation = plan.Basis;

            return true;
        }
        if (plan.TryComposed(cases: cases, composed: out creation)) {
            return true;
        }

        var request = new Request(cases: cases.ToArray(), plan: plan);

        lock (m_gate) {
            if (m_failed.Contains(item: request)) {
                creation = plan.Basis;

                return true;
            }
            if (m_pending.Add(item: request)) { m_jobs.Submit(job: new LookJob(creation: null, look: look, request: request)); }
        }

        creation = null;

        return false;
    }
    /// <summary>Lets go of every landed composition the owner now holds, or of every one when nothing landed since
    /// <paramref name="mark"/>, and takes the mark as the landings seen, so one landing during the owner's read keeps what
    /// it landed and answers <see cref="Landed"/>. Called by the owner at each rebuild, after it read what it draws.</summary>
    /// <param name="mark">The <see cref="Mark"/> taken before the read.</param>
    /// <param name="holds">Whether the owner holds a composition now.</param>
    /// <exception cref="ArgumentNullException"><paramref name="holds"/> is <see langword="null"/>.</exception>
    public void Settle(int mark, Predicate<WorldPrototype> holds) {
        ArgumentNullException.ThrowIfNull(argument: holds);

        m_landedSeen = mark;
        lock (m_gate) {
            _ = m_landedHeld.RemoveAll(match: composed => holds(obj: composed) || (m_landed == mark));
        }
    }

    // Lands every preparation that settled since the last drain, on the owner's thread: a warming leaves the set in
    // flight, a composition leaves the pending set and is held until the owner's settle, or remembered as failed.
    private void Land() => m_jobs.Drain(land: m_land ??= LandResult);

    private void LandResult(JobResult<LookJob> result) {
        var job = result.Job;

        if (result.Fault is { } fault) {
            WorldClientDiagnostics.Report(channel: "world.forms", text: $"'{(job.Creation ?? job.Request?.Plan.Basis)?.Id}' was not prepared for look '{job.Look.Name}': {fault.SourceException.Message.ReplaceLineEndings(replacementText: " ")}");
        }
        lock (m_gate) {
            if (job.Request is { } request) {
                _ = m_pending.Remove(item: request);
                if (job.Failed) { _ = m_failed.Add(item: request); }
                if (job.Composed is { } composed) { m_landedHeld.Add(item: composed); }
            } else {
                _ = m_warming.Remove(item: (job.Creation!, (object?)job.Look.Motion.PartDynamics));
            }
        }
        m_landed++;
    }

    // Whether a creation has been warmed under a look's followers.
    private static bool IsPrepared(WorldPrototype creation, object? followers) {
        if (!Prepared.TryGetValue(key: creation, value: out var looks)) { return false; }
        lock (looks.Gate) {
            foreach (var held in looks.Followers) {
                if (ReferenceEquals(objA: held, objB: followers)) { return true; }
            }
        }

        return false;
    }
    private static void ReportWarming(WorldPrototype creation, WorldLook look, string refusal) =>
        WorldClientDiagnostics.Report(channel: "world.forms", text: $"'{creation.Id}' could not be prepared for look '{look.Name}': {refusal}");
    private static void ReportRefusal(Request request, string refusal) =>
        WorldClientDiagnostics.Report(channel: "world.attachments", text: $"'{request.Plan.Basis.Id}' did not compose with cases [{string.Join(separator: ", ", values: request.Cases)}]; the body wears it alone: {refusal}");

    // One warming of a creation worn with a look: everything a registration reads, a derivation a step, then the record
    // that it is warm. A refusal ends the derivations and is kept: the creation is recorded warm all the same, so the frame
    // thread meets the refusal as it would have, and no job tries again.
    private sealed class Warming(WorldPrototype creation, WorldLook look) {
        private const int Steps = 6;
        private int m_step = (creation.SharesDerivations ? 0 : Steps);
        private bool m_recorded;

        public string? Refusal { get; private set; }

        // Runs the next derivation, or records the creation warm after the last; answers whether a step is left.
        public bool Next() {
            if (m_recorded) { return false; }
            if (m_step < Steps) {
                try {
                    switch (m_step) {
                        case 0: _ = creation.Hash; break;
                        case 1: _ = creation.FieldKey; break;
                        case 2: _ = creation.EngineDocument; break;
                        case 3: _ = CreationMotionPlan.Of(rig: creation.Rig.Follow(partDynamics: look.Motion.PartDynamics)); break;
                        case 4: _ = CreationPartCompiler.Compile(document: creation.Document); break;
                        default: _ = WorldRigidAssets.IsRigid(creation: creation, look: look); break;
                    }
                    m_step++;
                } catch (Exception exception) when (exception is Puck.Assets.Documents.DocumentValidationException or ArgumentException or InvalidOperationException) {
                    Refusal = exception.Message.ReplaceLineEndings(replacementText: " ");
                    m_step = Steps;
                }
                return true;
            }

            var looks = Prepared.GetValue(key: creation, derive: static _ => new PreparedLooks());

            lock (looks.Gate) { looks.Followers.Add(item: look.Motion.PartDynamics); }
            m_recorded = true;
            return false;
        }
    }

    // One preparation: a creation's warming, or a request's composition and then its warming, a step a unit. What it
    // composed is the job's until the owner lands it.
    private sealed class LookJob(WorldPrototype? creation, WorldLook look, Request? request) : BackgroundJob {
        private Warming? m_warming = ((creation is null) ? null : new Warming(creation: creation, look: look));

        public WorldPrototype? Creation { get; } = creation;
        public WorldLook Look { get; } = look;
        public Request? Request { get; } = request;
        public WorldPrototype? Composed { get; private set; }
        public bool Failed { get; private set; }

        protected override JobStep RunUnit(JobUnit unit) {
            while (!unit.CancellationRequested) {
                if (m_warming is null) {
                    try {
                        Composed = Request!.Plan.Compose(cases: Request.Cases);
                    } catch (Exception exception) when (exception is Puck.Assets.Documents.DocumentValidationException or ArgumentException or InvalidOperationException) {
                        Failed = true;
                        ReportRefusal(refusal: exception.Message.ReplaceLineEndings(replacementText: " "), request: Request!);
                        return JobStep.Done;
                    }
                    m_warming = new Warming(creation: Composed, look: Look);
                } else if (!m_warming.Next()) {
                    if (m_warming.Refusal is { } refusal) {
                        if (Request is { } composed) {
                            Failed = true;
                            ReportRefusal(refusal: refusal, request: composed);
                        } else {
                            ReportWarming(creation: Creation!, look: Look, refusal: refusal);
                        }
                    }
                    return JobStep.Done;
                }
                if (unit.Spent) { return JobStep.Continue; }
            }
            return JobStep.Done;
        }
    }
}
