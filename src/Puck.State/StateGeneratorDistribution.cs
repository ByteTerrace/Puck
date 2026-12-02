using Puck.Maths;

namespace Puck.State;

/// <summary>
/// Builds exact <see cref="GeneratingFunction"/> sum distributions from declared <see cref="StateGenerator"/>
/// definitions (<see cref="GeneratorSource.UniformRange"/> and <see cref="GeneratorSource.WeightedNumeric"/>), shared
/// by rule-expression <c>$odds:</c> operands and chance-node compilation in <c>Puck.World.Schema</c> /
/// <c>Puck.State.Search</c>.
/// </summary>
public static class StateGeneratorDistribution {
    /// <summary>Attempts to build the exact sum <see cref="GeneratingFunction"/> for <paramref name="drawCount"/> draws
    /// from <paramref name="generator"/>.</summary>
    /// <param name="generator">The declared numeric generator.</param>
    /// <param name="drawCount">The number of draws whose sum distribution is computed (must be non-negative).</param>
    /// <param name="distribution">The exact generating function on success.</param>
    /// <param name="error">A diagnostic message when <paramref name="generator"/> cannot be represented exactly.</param>
    /// <returns><see langword="true"/> when the exact distribution was constructed.</returns>
    public static bool TryBuild(StateGenerator generator, int drawCount, out GeneratingFunction distribution, out string? error) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        distribution = GeneratingFunction.Zero;
        error = null;

        if (drawCount < 0) {
            error = $"draw count {drawCount} must be non-negative";
            return false;
        }
        if (drawCount == 0) {
            distribution = GeneratingFunction.One;
            return true;
        }

        try {
            switch (generator.Source) {
                case GeneratorSource.UniformRange: {
                        if ((generator.RangeMin is not { } min) || (generator.RangeMax is not { } max) || (min > max)) {
                            error = "uniformRange generator requires valid rangeMin <= rangeMax";
                            return false;
                        }
                        if (StateGenerator.IsSpread(mode: generator.Mode) && (drawCount > 1)) {
                            error = $"mode '{generator.Mode}' correlates successive draws to guarantee spread; exact marginal odds support drawCount = 1";
                            return false;
                        }

                        var single = GeneratingFunction.Uniform(minimum: min, maximum: max);

                        distribution = ((drawCount == 1)
                            ? single
                            : single.Pow(exponent: drawCount));
                        return true;
                    }
                case GeneratorSource.WeightedNumeric: {
                        var weighted = generator.Weighted;

                        if ((weighted is null) || (weighted.Count == 0)) {
                            error = "weightedNumeric generator has no outcomes";
                            return false;
                        }
                        if (StateGenerator.IsSpread(mode: generator.Mode) && (drawCount > 1)) {
                            error = $"mode '{generator.Mode}' correlates successive draws to guarantee spread; exact marginal odds support drawCount = 1";
                            return false;
                        }

                        if (!StateGenerator.IsExhausting(mode: generator.Mode)) {
                            var pairs = new (long Value, ulong Weight)[weighted.Count];

                            for (var i = 0; (i < weighted.Count); ++i) {
                                var entry = weighted[i];
                                var mult = (entry.Multiplicity ?? 1);

                                if (mult < 1) {
                                    error = $"weighted outcome {i} has non-positive multiplicity {mult}";
                                    return false;
                                }

                                pairs[i] = (entry.Value, checked((entry.Weight * ((ulong)mult))));
                            }

                            var single = GeneratingFunction.FromWeighted(outcomes: pairs);

                            if (single.IsZero) {
                                error = "weightedNumeric generator has zero total weight";
                                return false;
                            }

                            distribution = ((drawCount == 1)
                                ? single
                                : single.Pow(exponent: drawCount));
                            return true;
                        }

                        // WithoutReplacement or RestartOnExhaustion: exact multiset draw without replacement when all
                        // active units share an equal weight (the standard bag/deck model).
                        ulong? commonWeight = null;
                        var items = new List<(long Value, int Multiplicity)>(capacity: weighted.Count);

                        for (var i = 0; (i < weighted.Count); ++i) {
                            var entry = weighted[i];

                            if (entry.Weight == 0UL) { continue; }

                            var mult = (entry.Multiplicity ?? 1);

                            if (mult < 1) {
                                error = $"weighted outcome {i} has non-positive multiplicity {mult}";
                                return false;
                            }
                            if (commonWeight is { } expected && (entry.Weight != expected)) {
                                error = $"without-replacement exact generating function requires uniform unit weights (saw {expected} and {entry.Weight})";
                                return false;
                            }

                            commonWeight = entry.Weight;
                            items.Add(item: (entry.Value, mult));
                        }

                        if (items.Count == 0) {
                            error = "weightedNumeric generator has zero total weight";
                            return false;
                        }

                        distribution = GeneratingFunction.FromBagDraw(
                            drawCount: drawCount,
                            items: items.ToArray()
                        );
                        return true;
                    }
                default:
                    error = $"generator source '{generator.Source}' does not admit an exact numeric generating function (expected uniformRange or weightedNumeric)";
                    return false;
            }
        } catch (OverflowException ex) {
            error = $"exact generating function exceeded the NTT field capacity: {ex.Message}";
            return false;
        } catch (ArgumentOutOfRangeException ex) {
            error = ex.Message;
            return false;
        }
    }
}
