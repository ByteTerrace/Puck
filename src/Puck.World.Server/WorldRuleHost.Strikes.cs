using Puck.Maths;

namespace Puck.World.Server;

/// <summary>The rule host's strikes: the <c>forEach: strikes()</c> sweep and its <c>strike(each, …)</c> reads, over
/// the meetings the population's strike stage took this tick (<see cref="WorldPopulation.StrikeWitnesses"/>), before
/// any rule wrote.</summary>
public sealed partial class WorldRuleHost : IWorldStrikes {
    /// <inheritdoc/>
    public void CollectStrikes(List<CellKey> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        var witnesses = Host.Population.StrikeWitnesses;

        for (var index = 0; (index < witnesses.Count); index++) {
            if (Arena.Keys.TryResolveIndex(index: index, key: out var key)) {
                into.Add(item: key);
            }
        }
    }
    /// <inheritdoc/>
    public long StrikeGeneration(CellKey key) => checked(((long)Host.Input.Interval.Tick) + 1L);
    /// <inheritdoc/>
    public Fact Read(StrikeOperand operand) {
        ArgumentNullException.ThrowIfNull(argument: operand);

        if (!TryBoundStrike(witness: out var witness)) {
            return Fact.Absent(kind: operand.ValueKind);
        }

        return Fact.Finite(kind: operand.ValueKind, value: operand.Facet switch {
            StrikeFacet.Striker => witness.Striker,
            StrikeFacet.Struck => witness.Struck,
            StrikeFacet.Body => witness.Body,
            StrikeFacet.Name => (string.Equals(a: witness.Strike, b: operand.Name, comparisonType: StringComparison.Ordinal) ? 1L : 0L),
            StrikeFacet.Tick => checked((long)witness.Tick),
            StrikeFacet.Time => witness.Fraction.Value,
            StrikeFacet.Angle => FixedQ4816.ToDegrees(radians: witness.Bearing).Value,
            _ => witness.RelativeVelocity.Length.Value,
        });
    }

    // The body a strike: reference names for the meeting bound to $each, or -1 outside one.
    private int StrikeParty(StrikeParty party) => (TryBoundStrike(witness: out var witness)
        ? party switch {
            World.StrikeParty.Striker => witness.Striker,
            World.StrikeParty.Body => witness.Body,
            _ => witness.Struck,
        }
        : -1);
    private bool TryBoundStrike(out WorldStrikeWitness witness) {
        var witnesses = Host.Population.StrikeWitnesses;

        if (Arena.Keys.TryCandidateIndex(key: BoundEachKey, index: out var index) && (((uint)index) < ((uint)witnesses.Count))) {
            witness = witnesses[index];
            return true;
        }
        witness = default;
        return false;
    }
}
