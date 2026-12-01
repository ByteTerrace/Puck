using Puck.Maths;

namespace Puck.World.Client;

/// <summary>Evaluates <see cref="OverlayPredicate"/>s for a local seat — the seam every ranked-candidate reader
/// (a HUD frame element's sources, a camera's anchor list) selects through, so the evaluator and the thing it gates
/// can live in different assemblies.</summary>
public interface IOverlayPredicateEvaluator {
    /// <summary>Evaluates a predicate for one local seat; a <see langword="null"/> predicate is true.</summary>
    /// <param name="slot">The 0-based local seat.</param>
    /// <param name="predicate">The predicate, or <see langword="null"/>.</param>
    bool Evaluate(int slot, OverlayPredicate? predicate);
    /// <summary>Evaluates a predicate for the world scope: true when it holds for any joined local seat.</summary>
    /// <param name="predicate">The predicate, or <see langword="null"/>.</param>
    bool EvaluateAnySeat(OverlayPredicate? predicate);
}
/// <summary>The recency presence curve a windowed fact reads (<see cref="OverlayPredicate.Recently"/>,
/// <see cref="OverlayPredicate.Speaking"/>): 1 through the window after the fact last held, easing to 0 across the
/// fade, 0 once the fade has elapsed. Ticks are the time base; seconds enter only through the rate.</summary>
public static class OverlayRecency {
    /// <summary>Returns the presence of a fact that last held on <paramref name="lastHeldTick"/> as of
    /// <paramref name="completedTick"/>.</summary>
    /// <param name="completedTick">The current completed simulation tick.</param>
    /// <param name="lastHeldTick">The tick the fact last held on; 0 means never.</param>
    /// <param name="rateHz">The simulation rate; a non-positive rate reads 0 presence.</param>
    /// <param name="windowSeconds">How long after <paramref name="lastHeldTick"/> presence stays 1.</param>
    /// <param name="fadeSeconds">How long after the window presence eases to 0; 0 cuts.</param>
    public static float Presence(ulong completedTick, ulong lastHeldTick, int rateHz, float windowSeconds, float fadeSeconds) {
        if (
            (rateHz <= 0) ||
            (lastHeldTick == 0UL) ||
            (completedTick < lastHeldTick)
        ) {
            return 0f;
        }

        // The tick delta stays exact before the conversion: a float loses single-tick resolution after roughly
        // 19 hours at 240 Hz.
        var elapsedSeconds = (((double)(completedTick - lastHeldTick)) / rateHz);

        if (elapsedSeconds < windowSeconds) {
            return 1f;
        }

        if (fadeSeconds <= 0f) {
            return 0f;
        }

        return ((float)Math.Clamp(
            max: 1.0,
            min: 0.0,
            value: (1.0 - ((elapsedSeconds - windowSeconds) / fadeSeconds))
        ));
    }
}
/// <summary>Evaluates the logical structure shared by overlay predicates in every presentation scope.</summary>
public static class OverlayPredicateLogic {
    /// <summary>Evaluates a predicate using the facts supplied by its presentation scope.</summary>
    public static bool Evaluate(int slot, OverlayPredicate? predicate, Func<int, OverlayPredicate, bool> fact) {
        switch (predicate) {
            case null:
                return true;
            // Indexed, since the lists are interfaces and a foreach over one boxes its enumerator for each predicate every frame.
            case OverlayPredicate.All all: {
                    var inners = (all.Predicates ?? []);

                    for (var index = 0; (index < inners.Count); index++) {
                        if (!Evaluate(
                            fact: fact,
                            predicate: inners[index],
                            slot: slot
                        )) {
                            return false;
                        }
                    }

                    return true;
                }
            case OverlayPredicate.Any any: {
                    var inners = (any.Predicates ?? []);

                    for (var index = 0; (index < inners.Count); index++) {
                        if (Evaluate(
                            fact: fact,
                            predicate: inners[index],
                            slot: slot
                        )) {
                            return true;
                        }
                    }

                    return false;
                }
            case OverlayPredicate.Not not:
                return !Evaluate(
                    fact: fact,
                    predicate: not.Predicate,
                    slot: slot
                );
            default:
                return fact(slot, predicate);
        }
    }
}

/// <summary>Evaluates an <see cref="OverlayPredicate.State"/> against the state mirror: text rows compare ordinally,
/// every other row compares as <see cref="FixedQ4816"/> through <see cref="ExpressionComparisons.Holds(ExpressionOp, FixedQ4816, FixedQ4816)"/>.
/// The binding reads the eased follower by default and the stored truth with <c>.$target</c>, at the tick the mirror
/// last read.</summary>
public static class OverlayStateComparison {
    /// <summary>Returns whether the predicate holds. An unparseable binding, one no manifest registered, an undeclared
    /// row, or an absent cell reads false.</summary>
    /// <param name="mirror">The state mirror the binding reads through.</param>
    /// <param name="state">The predicate.</param>
    /// <returns><see langword="true"/> when the predicate holds.</returns>
    public static bool Holds(WorldStateMirror mirror, OverlayPredicate.State state) {
        ArgumentNullException.ThrowIfNull(argument: mirror);
        ArgumentNullException.ThrowIfNull(argument: state);

        var slot = mirror.SlotOf(
            conversion: WorldStateConversion.Number,
            token: state.Binding
        );

        if (slot < 0) {
            return false;
        }

        var cell = mirror.Sample(slot: slot).Value;

        if (!cell.HasValue) {
            return false;
        }

        if (cell.Kind == CellKind.Text) {
            if (state.Text is not { } expectedText) {
                return false;
            }

            var equal = string.Equals(
                a: cell.AsText,
                b: expectedText,
                comparisonType: StringComparison.Ordinal
            );

            return ((state.Comparison == ExpressionOp.NotEqual)
                ? !equal
                : equal
            );
        }

        if (
            (cell.Kind is CellKind.Vector) ||
            (state.Value is not { } expected)
        ) {
            return false;
        }

        var value = (cell.Kind switch {
            CellKind.Fixed => FixedQ4816.FromRawBits(value: cell.AsFixed),
            CellKind.Bool => FixedQ4816.FromDouble(value: (cell.AsBool
                ? 1d
                : 0d)),
            _ => FixedQ4816.FromDouble(value: cell.AsInt),
        });

        return state.Comparison.Holds(
            expected: FixedQ4816.FromDouble(value: expected),
            value: value
        );
    }
}
/// <summary>Selects the first holding candidate of a ranked list — the one rule a HUD frame element's
/// <c>sources</c> and a camera's <c>anchors</c> both follow.</summary>
public static class OverlayRanking {
    /// <summary>Returns the index of the first candidate whose predicate holds for <paramref name="slot"/>, or -1
    /// when none does.</summary>
    /// <typeparam name="T">The candidate type.</typeparam>
    /// <param name="candidates">The candidates in rank order.</param>
    /// <param name="when">Reads a candidate's predicate (<see langword="null"/> always holds).</param>
    /// <param name="evaluator">The evaluator; <see langword="null"/> treats every predicate as holding.</param>
    /// <param name="slot">The 0-based local seat, or -1 for the world scope (any joined seat).</param>
    public static int FirstHolding<T>(IReadOnlyList<T> candidates, Func<T, OverlayPredicate?> when, IOverlayPredicateEvaluator? evaluator, int slot) {
        ArgumentNullException.ThrowIfNull(argument: candidates);
        ArgumentNullException.ThrowIfNull(argument: when);

        for (var index = 0; (index < candidates.Count); index++) {
            var predicate = when(arg: candidates[index]);

            if (
                (predicate is null) ||
                (evaluator is null) ||
                ((slot < 0)
                ? evaluator.EvaluateAnySeat(predicate: predicate)
                : evaluator.Evaluate(
                    predicate: predicate,
                    slot: slot
                ))
            ) {
                return index;
            }
        }

        return -1;
    }
}
/// <summary>One frame element's cross-fade state: the winning key, the outgoing key while a fade runs, and the
/// mix. Advanced once per produced frame; holds no references, so a preallocated array of these costs nothing per
/// frame.</summary>
public struct OverlayFrameCrossfade {
    private double m_startSeconds;
    private bool m_seeded;

    /// <summary>Gets the winning (incoming) key, or -1.</summary>
    public int Current { get; private set; }
    /// <summary>Gets the weight of <see cref="Current"/>, 0 to 1; 1 when no fade runs.</summary>
    public float Mix { get; private set; }
    /// <summary>Gets the outgoing key while a fade runs, or -1.</summary>
    public int Outgoing { get; private set; }

    /// <summary>Advances the fade to <paramref name="nowSeconds"/> with <paramref name="winner"/> as this frame's
    /// winning key. A change of winner starts a fade from the previous winner when <paramref name="fadeSeconds"/>
    /// is positive and a previous winner existed; a change mid-fade restarts from the current winner and drops the
    /// older outgoing key. The first call seeds without fading.</summary>
    /// <param name="winner">The winning key this frame, or -1.</param>
    /// <param name="nowSeconds">The presentation clock, seconds.</param>
    /// <param name="fadeSeconds">The authored fade length; 0 cuts.</param>
    public void Advance(int winner, double nowSeconds, float fadeSeconds) {
        if (!m_seeded) {
            m_seeded = true;
            Current = winner;
            Outgoing = -1;
            Mix = 1f;

            return;
        }

        if (winner != Current) {
            if (
                (fadeSeconds > 0f) &&
                (Current >= 0)
            ) {
                Outgoing = Current;
                m_startSeconds = nowSeconds;
            } else {
                Outgoing = -1;
            }

            Current = winner;
        }

        if (Outgoing < 0) {
            Mix = 1f;

            return;
        }

        var progress = ((nowSeconds - m_startSeconds) / fadeSeconds);

        if (progress >= 1.0) {
            Outgoing = -1;
            Mix = 1f;
        } else {
            Mix = ((float)Math.Max(
                val1: 0.0,
                val2: progress
            ));
        }
    }
}
