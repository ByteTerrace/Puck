using Xunit;

namespace Puck.Embeddings.Tests;

public sealed class EMeansTrainerTests {
    [Fact]
    public void FinalMeanKeepsMagnitudeAndCountsTheTail() {
        var model = EMeansTrainer.Fit(
            points: new double[] { 1, 3, 9, 11, 16 },
            dimensions: 1,
            options: new EMeansOptions(Clusters: 1, Epochs: 1, BatchSize: 2),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.Equal(expected: 8.0, actual: model.GetCentroid(cluster: 0)[0]);
        Assert.Equal(expected: (0, 9.0), actual: model.Assign(point: [11]));
    }

    [Fact]
    public void EqualDirectionsAtDifferentMagnitudesAreDifferentClusters() {
        var model = EMeansTrainer.Fit(
            points: new double[] { 1, 1, 6, 6 },
            dimensions: 2,
            options: new EMeansOptions(Clusters: 2, Epochs: 1, BatchSize: 2),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.NotEqual(expected: model.Assign(point: [1, 1]).Cluster, actual: model.Assign(point: [6, 6]).Cluster);
        Assert.Equal(expected: 2.0, actual: model.Assign(point: [5, 5]).SquaredDistance);
    }

    [Theory]
    [InlineData(EMeansFinalization.LastEpochMean)]
    [InlineData(EMeansFinalization.SlowAverage)]
    [InlineData(EMeansFinalization.TrainingAverage)]
    public void EmptyClustersDoNotIntroduceNonfiniteCoordinates(EMeansFinalization finalization) {
        var model = EMeansTrainer.Fit(
            points: Enumerable.Repeat(element: 2.0, count: 128).ToArray(),
            dimensions: 2,
            options: new EMeansOptions(Clusters: 8, BatchSize: 4, Finalization: finalization),
            cancellationToken: TestContext.Current.CancellationToken
        );

        Assert.True(condition: model.RevivedCount > 0);
        for (var i = 0; i < model.Clusters; i++) {
            Assert.All(collection: model.GetCentroid(cluster: i).ToArray(), action: value => Assert.True(condition: double.IsFinite(value)));
        }
    }
}
