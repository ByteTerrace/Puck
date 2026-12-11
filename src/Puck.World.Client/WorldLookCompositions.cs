using System.Runtime.CompilerServices;
using Puck.Abstractions.Collections;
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
/// <remarks>What is warm is recorded process-wide, since the derivations are process-wide caches: a creation worn with a
/// look one owner prepared is prepared for every owner. A plan holds its compositions weakly; this holds each landed one
/// until its owner's next <see cref="Settle"/> finds something holding it or nothing landed since, so none is collected
/// between landing and the owner's next rebuild. A combination a worker failed is remembered and answered with the look's
/// base, so it is not composed again.</remarks>
public sealed class WorldLookCompositions {
    private readonly Lock m_gate = new();
    private readonly HashSet<Request> m_pending = [];
    private readonly HashSet<Request> m_failed = [];
    private readonly HashSet<(ByReference<WorldPrototype> Creation, ByReference<object> Followers)> m_warming = [];
    private readonly List<WorldPrototype> m_landedHeld = [];
    private int m_landed;
    // The landings the owner's last settle took as seen. Written and read by the owner's thread alone.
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

    /// <summary>Gets whether a worker landed a composition or a warming since the mark the last <see cref="Settle"/> took,
    /// which the owner answers with a rebuild that draws it.</summary>
    public bool Landed => (Volatile.Read(location: ref m_landed) != m_landedSeen);

    /// <summary>Marks the landings so far, before the owner reads what it draws, for the <see cref="Settle"/> that follows
    /// the read.</summary>
    /// <returns>The mark.</returns>
    public int Mark() => Volatile.Read(location: ref m_landed);

    /// <summary>Returns whether a registration of a creation worn with a look derives nothing on the frame thread: a worker
    /// warmed it, or it holds state, whose derivations belong to the frame thread that owns that state. Otherwise starts
    /// warming it on a worker, once, and answers <see langword="false"/>; the landing moves <see cref="Landed"/>.</summary>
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
                _ = Task.Run(action: () => {
                    try {
                        if (Warm(creation: creation, look: look) is { } refusal) {
                            WorldClientDiagnostics.Report(channel: "world.forms", text: $"'{creation.Id}' could not be prepared for look '{look.Name}': {refusal}");
                        }
                    } finally {
                        lock (m_gate) { _ = m_warming.Remove(item: (creation, followers)); }
                        _ = Interlocked.Increment(location: ref m_landed);
                    }
                });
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
        if (Warm(creation: creation, look: look) is { } refusal) {
            WorldClientDiagnostics.Report(channel: "world.forms", text: $"'{creation.Id}' could not be prepared for look '{look.Name}': {refusal}");
        }
    }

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
    // Derives on the calling worker everything a registration of a creation worn with a look reads, and records it warm.
    // Returns why the document refused a derivation, or null. A refused creation is recorded all the same: the frame
    // thread meets the refusal as it would have, and no worker tries again.
    private static string? Warm(WorldPrototype creation, WorldLook look) {
        string? refusal = null;

        if (creation.SharesDerivations) {
            try {
                _ = creation.Hash;
                _ = creation.FieldKey;
                _ = creation.EngineDocument;
                _ = CreationMotionPlan.Of(rig: creation.Rig.Follow(partDynamics: look.Motion.PartDynamics));
                _ = CreationPartCompiler.Compile(document: creation.Document);
                _ = WorldRigidAssets.IsRigid(creation: creation, look: look);
            } catch (Exception exception) when (exception is Puck.Assets.Documents.DocumentValidationException or ArgumentException or InvalidOperationException) {
                refusal = exception.Message.ReplaceLineEndings(replacementText: " ");
            }
        }

        var looks = Prepared.GetValue(key: creation, derive: static _ => new PreparedLooks());

        lock (looks.Gate) { looks.Followers.Add(item: look.Motion.PartDynamics); }
        return refusal;
    }
    // Composes one request on a worker and warms it as a plain look's creation is warmed.
    private void Start(Request request, WorldLook look) {
        _ = Task.Run(action: () => {
            var failed = false;

            try {
                var composed = request.Plan.Compose(cases: request.Cases);

                // The plan holds it weakly; this holds it until the owner's settle finds it held.
                lock (m_gate) { m_landedHeld.Add(item: composed); }
                if (Warm(creation: composed, look: look) is { } refusal) {
                    failed = true;
                    ReportRefusal(request: request, refusal: refusal);
                }
            } catch (Exception exception) when (exception is Puck.Assets.Documents.DocumentValidationException or ArgumentException or InvalidOperationException) {
                failed = true;
                ReportRefusal(request: request, refusal: exception.Message.ReplaceLineEndings(replacementText: " "));
            } finally {
                lock (m_gate) {
                    _ = m_pending.Remove(item: request);
                    if (failed) { _ = m_failed.Add(item: request); }
                }
                _ = Interlocked.Increment(location: ref m_landed);
            }
        });
    }
    private static void ReportRefusal(Request request, string refusal) =>
        WorldClientDiagnostics.Report(channel: "world.attachments", text: $"'{request.Plan.Basis.Id}' did not compose with cases [{string.Join(separator: ", ", values: request.Cases)}]; the body wears it alone: {refusal}");
}
