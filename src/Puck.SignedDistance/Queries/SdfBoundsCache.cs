using Puck.Abstractions.Counting;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

/// <summary>Reuses exact box answers from one immutable compiled field. A contact provider owns one cache for its
/// field revision; mutable fields, including lattice columns, remain outside it.</summary>
/// <param name="field">The immutable program whose bounds are reused.</param>
/// <remarks>
/// <para>A box's interval (<see cref="TryDistanceBounds"/>) is shared only by identical boxes. Sweep proposals, query
/// budgets, refusals and reached fractions therefore stay unchanged.</para>
/// <para>A clearance reading (<see cref="TryClearanceBounds"/>) also reuses an enclosing box. Each box has one enclosure, a
/// function of the box alone: the cells of a lattice as wide as the box's widest side (a power of two, at least
/// <see cref="EnclosureFloorShift"/> raws) that the box touches, so a box that moved less than a cell keeps it. When the
/// held interval over the enclosure proves it clear, the box is clear: over a field whose interval reading is isotonic (an
/// interval over a box holds the interval over every box inside it, region-indexed or not; every program but one holding
/// a path's stroke or an elliptic profile, SdfFieldEvaluator.BoxBoundsIsotonic) the box's own interval would prove it
/// clear too, and a caller decides as it would from the box's own. Over any other field, and for any answer not clear,
/// the reading is the box's own. A box proved clear
/// with room to spare reads its enclosure after it, so the boxes near it that move with a body are answered without a
/// walk; one near a surface never reads it, so a box against the ground costs what it did.</para>
/// <para>Storage is bounded and allocated once, at the first answer kept; replacement follows query order, never time.
/// Concurrent callers share the entries under one gate and walk the field outside it, so two that miss one cold box
/// together both walk it, to the same answer; its work counts are pacing counts. Which entries a cache holds depends on
/// which threads asked first, so no answer may depend on them: an identical box's interval is the box's own, and an
/// enclosure answers only a decision the box's own interval takes alike.</para>
/// </remarks>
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

    /// <summary>The narrowest enclosure lattice, as a shift of raws: a sixteenth of a metre.</summary>
    public const int EnclosureFloorShift = 12;
    // The widest: a box wider than 2^40 raws (2^24 metres) has no enclosure.
    private const int EnclosureCeilingShift = 40;

    private const int Sets = 64;
    private const int Ways = 4;

    private readonly SdfFieldEvaluator m_field = (field ?? throw new ArgumentNullException(paramName: nameof(field)));
    // Whether an enclosing box may answer a clearance reading: only over an isotonic reading
    // (SdfFieldEvaluator.BoxBoundsIsotonic), where the box's own interval would decide alike.
    private readonly bool m_encloses = field.BoxBoundsIsotonic;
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
    /// <summary>Gets the clearance readings an enclosing box's held interval answered, without a walk.</summary>
    public long EnclosureAnswers { get; private set; }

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

        lock (m_gate) {
            BoundsQueries++;
            if (TryHeld(box: in box, distance: out distance)) {
                return true;
            }
            FieldEvaluations++;
        }

        return Walk(box: in box, distance: out distance, lower: lower, upper: upper);
    }
    /// <inheritdoc/>
    /// <remarks>The box's own held interval when the cache holds it; else its enclosure's (see the type's remarks) when
    /// that proves the enclosure clear; else the box's own, walked and kept, after which a box clear by more than its
    /// enclosure's cell reads the enclosure too, for the boxes near it.</remarks>
    public bool TryClearanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
        if (!m_encloses ||
            !lower.TryDelta(delta: out var low, origin: FixedPosition.Zero) ||
            !upper.TryDelta(delta: out var high, origin: FixedPosition.Zero)) {
            return TryDistanceBounds(distance: out distance, lower: lower, upper: upper);
        }

        var box = new FixedAabb(Maximum: high, Minimum: low);
        var enclosed = (TryEnclosure(box: in box, cell: out var cell, enclosure: out var enclosure) && (enclosure != box));
        var enclosureHeld = false;

        ProcessWork.Count(kind: Queries);
        lock (m_gate) {
            BoundsQueries++;
            if (TryHeld(box: in box, distance: out distance)) {
                return true;
            }
            if (enclosed && TryHeld(box: in enclosure, distance: out var held)) {
                enclosureHeld = true;
                if (Clear(distance: held)) {
                    EnclosureAnswers++;
                    distance = held;
                    return true;
                }
            }
            FieldEvaluations++;
        }

        var answered = Walk(box: in box, distance: out distance, lower: lower, upper: upper);

        // A box clear by more than a cell of the lattice its enclosure stands on, as far as its step scale proposes, is
        // likely to see its enclosure clear too: reading it now answers the boxes near this one without a walk. The
        // reading is kept whatever it answers, so the enclosure is read once however many boxes ask after it.
        if (answered && enclosed && !enclosureHeld && Clear(distance: distance) &&
            ((((Int128)distance.Lower.Value) * StepScale.Value) >> FixedQ4816.FractionBitCount) >= cell) {
            lock (m_gate) {
                FieldEvaluations++;
            }
            _ = Walk(box: in enclosure, distance: out _, lower: FixedPosition.FromLocal(local: enclosure.Minimum), upper: FixedPosition.FromLocal(local: enclosure.Maximum));
        }

        return answered;
    }

    // Whether an interval proves its box clear: bounded, its lower end above zero.
    private static bool Clear(FixedInterval distance) => (!distance.IsUnbounded && (distance.Lower > FixedQ4816.Zero));
    // The box's enclosure: on each axis, the cells it touches of the lattice whose cell is the least power of two raws at
    // least the box's widest side (and EnclosureFloorShift), so the enclosure is a function of the box alone and holds
    // every box of its size that moved less than a cell. None for a box too wide or too near the carrier's ends to
    // enclose.
    private static bool TryEnclosure(in FixedAabb box, out long cell, out FixedAabb enclosure) {
        cell = 0L;
        enclosure = default;

        var widest = Math.Max(val1: Side(lower: box.Minimum.X, upper: box.Maximum.X),
            val2: Math.Max(val1: Side(lower: box.Minimum.Y, upper: box.Maximum.Y), val2: Side(lower: box.Minimum.Z, upper: box.Maximum.Z)));

        if ((widest < 0L) || (widest > (1L << EnclosureCeilingShift))) {
            return false;
        }

        var shift = Math.Max(val1: EnclosureFloorShift, val2: (64 - System.Numerics.BitOperations.LeadingZeroCount(value: (ulong)Math.Max(val1: (widest - 1L), val2: 0L))));

        cell = (1L << shift);
        if (!TryCells(cells: out var x, lower: box.Minimum.X, shift: shift, upper: box.Maximum.X) ||
            !TryCells(cells: out var y, lower: box.Minimum.Y, shift: shift, upper: box.Maximum.Y) ||
            !TryCells(cells: out var z, lower: box.Minimum.Z, shift: shift, upper: box.Maximum.Z)) {
            return false;
        }

        enclosure = new FixedAabb(Maximum: new FixedVector3(X: x.Upper, Y: y.Upper, Z: z.Upper), Minimum: new FixedVector3(X: x.Lower, Y: y.Lower, Z: z.Lower));
        return true;

        static long Side(FixedQ4816 lower, FixedQ4816 upper) => (((Int128)upper.Value - lower.Value) is var side && (side <= long.MaxValue)) ? (long)side : -1L;
        // The lattice cells an axis's ends fall in, their ends inclusive; none where the last cell's end leaves the carrier.
        static bool TryCells(FixedQ4816 lower, FixedQ4816 upper, int shift, out (FixedQ4816 Lower, FixedQ4816 Upper) cells) {
            var first = ((lower.Value >> shift) << shift);
            var last = (((Int128)(upper.Value >> shift) << shift) + ((1L << shift) - 1L));

            cells = default;
            if (last > long.MaxValue) {
                return false;
            }
            cells = (FixedQ4816.FromRawBits(value: first), FixedQ4816.FromRawBits(value: (long)last));
            return true;
        }
    }
    // The set a box's entries share.
    private static int SetOf(in FixedAabb box) {
        var hash = ProbeHash.Create();

        box.Minimum.AppendHash(hash: ref hash);
        box.Maximum.AppendHash(hash: ref hash);
        return ((int)(hash.Value & (Sets - 1)));
    }
    // The interval the cache holds for exactly this box; called under the gate.
    private bool TryHeld(in FixedAabb box, out FixedInterval distance) {
        var first = (SetOf(box: in box) * Ways);

        for (var way = 0; ((m_entries is { } entries) && (way < Ways)); way++) {
            ref readonly var entry = ref entries[(first + way)];

            if (entry.Valid && (entry.Box == box)) {
                distance = entry.Distance;
                return true;
            }
        }
        distance = default;
        return false;
    }
    // Walks the field over a box, given by its corners as asked, and keeps the answer. The walk runs outside the gate: the
    // field answers concurrent walks, and an answer is a function of the box alone, so two callers that miss one box
    // together keep the same answer twice.
    private bool Walk(in FixedAabb box, FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
        ProcessWork.Count(kind: Evaluations);
        var answered = m_field.TryDistanceBounds(distance: out distance, instructionsWalked: out var walked, lower: lower, rotationsExpanded: out var rotations, upper: upper);

        ProcessWork.Add(amount: walked, kind: Instructions);
        ProcessWork.Add(amount: rotations, kind: Rotations);

        lock (m_gate) {
            InstructionsWalked += walked;
            RotationsExpanded += rotations;

            if (answered) {
                var set = SetOf(box: in box);
                var kept = (m_entries ??= new Entry[(Sets * Ways)]);
                var next = (m_next ??= new byte[Sets]);

                kept[((set * Ways) + next[set])] = new Entry(Box: box, Distance: distance, Valid: true);
                next[set] = ((byte)((next[set] + 1) % Ways));
            }
        }

        return answered;
    }

    private readonly record struct Entry(FixedAabb Box, FixedInterval Distance, bool Valid);
}
