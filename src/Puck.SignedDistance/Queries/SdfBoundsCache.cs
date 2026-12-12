using Puck.Abstractions.Counting;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

/// <summary>Reuses exact box answers from one immutable compiled field. A contact provider owns one cache for its
/// field revision; mutable fields, including lattice columns, remain outside it.</summary>
/// <param name="field">The immutable program whose bounds are reused.</param>
/// <remarks>Only identical boxes share an answer. Sweep proposals, query budgets, refusals and reached fractions
/// therefore stay unchanged. Storage is bounded and allocated once, at the first answer kept; replacement follows query
/// order, never time.
/// Concurrent callers share the entries under one gate and walk the field outside it, so two that miss one cold box
/// together both walk it, to the same answer; its work counts are pacing counts.</remarks>
public sealed class SdfBoundsCache(SdfFieldEvaluator field) : IFieldBounds {
    // Every kind but the scratch ones counts work actually done, which follows what reached the cache (a caller may
    // refuse a box before asking, as a field collider's interior witnesses do) and which of two threads missing one cold
    // box together walks it, so each is a pacing count; the logical requests are their callers' to count.
    /// <summary>Gets the kind counting boxes requested from immutable fields.</summary>
    public static WorkKind Queries { get; } = new(name: "sdf.bounds.queries", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting cache misses that evaluate the field.</summary>
    public static WorkKind Evaluations { get; } = new(name: "sdf.bounds.evaluations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting instructions visited after instance culling.</summary>
    public static WorkKind Instructions { get; } = new(name: "sdf.bounds.instructions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting full interval rotation expansions on a cache miss.</summary>
    public static WorkKind Rotations { get; } = new(name: "sdf.bounds.rotation-expansions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets cheap instance-bound ranks computed by actual culling box walks; frame discovery computes none.</summary>
    public static WorkKind PrepassBounds { get; } = new(name: "sdf.bounds.prepass-bounds", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets box reach-scratch arrays created, including frame-discovery and zero-length requests.</summary>
    public static WorkKind ScratchArraysCreated { get; } = new(name: "sdf.bounds.reach-scratch-arrays-created", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets cumulative box reach-scratch element payload created; excludes headers and is not live or physical memory.</summary>
    public static WorkKind ScratchPayloadCreated { get; } = new(name: "sdf.bounds.reach-scratch-payload-created", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the process-wide immutable bounds work, including every authority's field. Every thread that walks a
    /// box counts here (a bake's bounds walk on many at once), so the counts are sharded per thread.</summary>
    public static ShardedWorkCounterSet ProcessWork { get; } = new(name: "sdf.bounds", kinds: [Queries, Evaluations, Instructions, Rotations, PrepassBounds, ScratchArraysCreated, ScratchPayloadCreated]);

    private const int Sets = 64;
    private const int Ways = 4;

    private readonly SdfFieldEvaluator m_field = (field ?? throw new ArgumentNullException(paramName: nameof(field)));
    // Allocated at the first answer kept: most of a world's static colliders are never asked a box, and each carries a
    // cache of its own.
    private Entry[]? m_entries;
    private byte[]? m_next;
    private readonly Lock m_gate = new();

    /// <inheritdoc/>
    public FixedQ4816 StepScale => m_field.StepScale;
    /// <summary>Gets the number of requested boxes, including reused answers.</summary>
    public long BoundsQueries { get; private set; }
    /// <summary>Gets the number of requests sent to the field instead of answered from the cache.</summary>
    public long FieldEvaluations { get; private set; }
    /// <summary>Gets the instructions actually visited by those field evaluations, after instance culling.</summary>
    public long InstructionsWalked { get; private set; }
    /// <summary>Gets the full interval rotation expansions performed by field evaluations.</summary>
    public long RotationsExpanded { get; private set; }

    /// <inheritdoc/>
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
        ProcessWork.Count(kind: Queries);

        if (!lower.TryDelta(delta: out var low, origin: FixedPosition.Zero) ||
            !upper.TryDelta(delta: out var high, origin: FixedPosition.Zero)) {
            lock (m_gate) {
                BoundsQueries++;
                FieldEvaluations++;
            }

            ProcessWork.Count(kind: Evaluations);
            return m_field.TryDistanceBounds(distance: out distance, lower: lower, upper: upper);
        }

        var box = new FixedAabb(Maximum: high, Minimum: low);
        var hash = ProbeHash.Create();

        low.AppendHash(hash: ref hash);
        high.AppendHash(hash: ref hash);
        var set = ((int)(hash.Value & (Sets - 1)));
        var first = (set * Ways);

        lock (m_gate) {
            BoundsQueries++;

            for (var way = 0; ((m_entries is { } entries) && (way < Ways)); way++) {
                ref readonly var entry = ref entries[(first + way)];

                if (entry.Valid && (entry.Box == box)) {
                    distance = entry.Distance;
                    return true;
                }
            }

            FieldEvaluations++;
        }

        // The walk runs outside the gate: the field answers concurrent walks, and an answer is a function of the box
        // alone, so two callers that miss one box together keep the same answer twice.
        ProcessWork.Count(kind: Evaluations);
        var answered = m_field.TryDistanceBounds(distance: out distance, instructionsWalked: out var walked, lower: lower, rotationsExpanded: out var rotations, upper: upper);

        ProcessWork.Add(amount: walked, kind: Instructions);
        ProcessWork.Add(amount: rotations, kind: Rotations);

        lock (m_gate) {
            InstructionsWalked += walked;
            RotationsExpanded += rotations;

            if (answered) {
                var kept = (m_entries ??= new Entry[(Sets * Ways)]);
                var next = (m_next ??= new byte[Sets]);

                kept[(first + next[set])] = new Entry(Box: box, Distance: distance, Valid: true);
                next[set] = ((byte)((next[set] + 1) % Ways));
            }
        }

        return answered;
    }

    private readonly record struct Entry(FixedAabb Box, FixedInterval Distance, bool Valid);
}
