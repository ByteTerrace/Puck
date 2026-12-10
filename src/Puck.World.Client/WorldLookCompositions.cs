using Puck.World.Authoring;

namespace Puck.World.Client;

/// <summary>
/// Composes the creations a look's attachment choices pick (<see cref="WorldLookAttachmentPlan.Compose"/>) off the frame
/// thread, for a presentation that draws bodies wearing them: a combination asked for that its plan does not hold yet is
/// composed on a worker, which also warms everything a registration reads (the rig, the look's followed rig, the part
/// table, the engine document and the identity), so the frame that draws it compiles nothing. Each presentation that
/// draws bodies owns one.
/// </summary>
/// <remarks>A plan holds its compositions weakly; this holds each landed one until its owner's next
/// <see cref="Settle"/> finds something holding it or nothing landed since, so none is collected between landing and the
/// owner's next rebuild. A combination a worker failed is remembered and answered with the look's base, so it is not
/// composed again.</remarks>
public sealed class WorldLookCompositions {
    private readonly Lock m_gate = new();
    private readonly HashSet<Request> m_pending = [];
    private readonly HashSet<Request> m_failed = [];
    private readonly List<WorldPrototype> m_landedHeld = [];
    private int m_landed;
    // The landings the owner's last settle took as seen. Written and read by the owner's thread alone.
    private int m_landedSeen;

    // One requested composition: a look's plan and the cases its choices picked.
    private sealed class Request(WorldLookAttachmentPlan plan, int[] cases) : IEquatable<Request> {
        public WorldLookAttachmentPlan Plan { get; } = plan;
        public int[] Cases { get; } = cases;

        public bool Equals(Request? other) => ((other is not null) && ReferenceEquals(objA: Plan, objB: other.Plan) && Puck.Maths.SequenceEqualityComparer<int>.Instance.Equals(x: Cases, y: other.Cases));
        public override bool Equals(object? obj) => Equals(other: (obj as Request));
        public override int GetHashCode() => HashCode.Combine(value1: System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o: Plan), value2: Puck.Maths.SequenceEqualityComparer<int>.Instance.GetHashCode(obj: Cases));
    }

    /// <summary>Gets whether a worker landed a composition since the mark the last <see cref="Settle"/> took, which the
    /// owner answers with a rebuild that draws it.</summary>
    public bool Landed => (Volatile.Read(location: ref m_landed) != m_landedSeen);

    /// <summary>Marks the landings so far, before the owner reads what it draws, for the <see cref="Settle"/> that follows
    /// the read.</summary>
    /// <returns>The mark.</returns>
    public int Mark() => Volatile.Read(location: ref m_landed);

    /// <summary>Returns the creation a look's cases pick when it is ready: the composition its plan holds, or the base
    /// when no case attaches or a worker failed to compose them; otherwise starts composing it, once, and answers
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
            if (m_pending.Add(item: request)) { Start(look: look, request: request); }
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
            _ = m_landedHeld.RemoveAll(match: composed => holds(obj: composed) || (Volatile.Read(location: ref m_landed) == mark));
        }
    }

    // Composes one request on a worker and warms everything a registration reads.
    private void Start(Request request, WorldLook look) {
        _ = Task.Run(action: () => {
            var failed = false;

            try {
                var composed = request.Plan.Compose(cases: request.Cases);

                // The plan holds it weakly; this holds it until the owner's settle finds it held.
                lock (m_gate) { m_landedHeld.Add(item: composed); }
                // A composition holding state derives its rig on the frame thread, which owns that state.
                if (!composed.SharesDerivations) { return; }
                _ = composed.Hash;
                _ = composed.EngineDocument;
                _ = CreationMotionPlan.Of(rig: composed.Rig.Follow(partDynamics: look.Motion.PartDynamics));
                _ = CreationPartCompiler.Compile(document: composed.Document);
            } catch (Exception exception) when (exception is Puck.Assets.Documents.DocumentValidationException or ArgumentException or InvalidOperationException) {
                failed = true;
                WorldClientDiagnostics.Report(channel: "world.attachments", text: $"'{request.Plan.Basis.Id}' did not compose with cases [{string.Join(separator: ", ", values: request.Cases)}]; the body wears it alone: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
            } finally {
                lock (m_gate) {
                    _ = m_pending.Remove(item: request);
                    if (failed) { _ = m_failed.Add(item: request); }
                }
                _ = Interlocked.Increment(location: ref m_landed);
            }
        });
    }
}
