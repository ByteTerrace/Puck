using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for <c>bodies.arrivals.bodies</c>: a visitor takes the declared bodies in their order, and a declared
/// body holds nothing but a visitor.</summary>
public sealed class VisitorBodiesLawTests {
    // THE LAW: with visitor bodies declared out of index order, the census fills only the other peer bodies, and each
    // visitor takes the first free declared body in the declared order; a body the declaration names admits no other
    // kind of arrival, and any other peer body admits no visitor.
    [Fact]
    public void VisitorsTakeTheDeclaredBodiesInOrderAndNothingElseDoes() {
        var seats = WorldBodiesLimits.LocalSeatCount;
        var document = Fixtures.PeerPopulationDocument(networkPlayers: 4);

        document = document with {
            PopulationRaw = document.Population with {
                NetworkPlayers = 2,
                Arrivals = new WorldArrivals(Bodies: [(seats + 3), (seats + 1)]),
            },
        };

        Assert.Empty(collection: Errors(document: document));

        var population = new WorldPopulation(definition: document);

        Assert.Equal(expected: 2, actual: population.SetSimulatedCount(count: 4));
        Assert.True(condition: population.IsActive(index: seats));
        Assert.True(condition: population.IsActive(index: (seats + 2)));

        Assert.Equal(expected: (seats + 3), actual: Admit(population: population));
        Assert.Equal(expected: (seats + 1), actual: Admit(population: population));
        Assert.False(condition: population.HoldsFor(index: (seats + 1), remoteHuman: false));
        Assert.False(condition: population.HoldsFor(index: seats, remoteHuman: true));
        Assert.False(condition: population.TryAdmitTransferredEntityAt(
            slot: (seats + 1),
            source: IntentSource.Idle,
            occupant: default,
            admitted: out _,
            refusal: out _
        ));
    }

    // THE LAW: a declaration naming a local seat's body, a body past the capacity or one body twice is refused by name.
    [Fact]
    public void AMalformedDeclarationIsRefused() {
        var seats = WorldBodiesLimits.LocalSeatCount;
        var document = Fixtures.PeerPopulationDocument(networkPlayers: 4);

        document = document with {
            PopulationRaw = document.Population with { Arrivals = new WorldArrivals(Bodies: [0, (seats + 9), (seats + 1), (seats + 1)]) },
        };

        var errors = Errors(document: document);

        Assert.Contains(collection: errors, filter: error => error.Contains(value: "bodies.arrivals.bodies[0] 0 is outside", comparisonType: StringComparison.Ordinal));
        Assert.Contains(collection: errors, filter: error => error.Contains(value: $"bodies.arrivals.bodies[1] {(seats + 9)} is outside", comparisonType: StringComparison.Ordinal));
        Assert.Contains(collection: errors, filter: error => error.Contains(value: $"bodies.arrivals.bodies[3] names body {(seats + 1)} again", comparisonType: StringComparison.Ordinal));
    }

    private static List<string> Errors(WorldDefinition document) {
        var errors = new List<string>();

        _ = WorldDefinitionValidator.TryValidateLocally(definition: document, errors: errors, compilation: out _);

        return errors;
    }
    private static int Admit(WorldPopulation population) {
        Assert.True(
            condition: population.TryAdmitRemotePeer(
                source: IntentSource.Live,
                grantTemplates: [],
                identityDomain: string.Empty,
                identitySubject: string.Empty,
                admitted: out var admitted,
                refusal: out var refusal
            ),
            userMessage: refusal
        );

        return admitted.BodyIndex;
    }
}
