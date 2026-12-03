using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// The bake pool's backlog (<see cref="SdfMeshBakeBacklog"/>) is counted in stages: admission waits at a fixed number of
/// rounds of the workers, whatever time the stages took.
/// </summary>
public sealed class SdfMeshBakeBacklogLawTests {
    private const int Workers = 16;

    [Fact]
    public void AdmissionWaitsAtTheLeadRoundsOfTheWorkers() {
        var round = SdfMeshBakeBacklog.Round(workers: Workers);

        Assert.Equal(expected: (SdfMeshBakeBacklog.LeadRounds * Workers), actual: round);
        Assert.False(condition: SdfMeshBakeBacklog.Holds(stages: (round - 1), workers: Workers));
        Assert.True(condition: SdfMeshBakeBacklog.Holds(stages: round, workers: Workers));
    }
    [Fact]
    public void AtLeastOneWorkerIsCounted() {
        Assert.Equal(expected: SdfMeshBakeBacklog.LeadRounds, actual: SdfMeshBakeBacklog.Round(workers: 0));
    }
}
