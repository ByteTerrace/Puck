using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Maths;

namespace Puck.Embeddings;

/// <summary>How an offline Euclidean codebook is finalized.</summary>
public enum EMeansFinalization {
    /// <summary>Recompute each nonempty centroid from the assignments made during the last epoch.</summary>
    LastEpochMean,
    /// <summary>Return a second, slower moving average intended for out-of-sample use.</summary>
    SlowAverage,
    /// <summary>Return the training EMA centroids directly.</summary>
    TrainingAverage,
}

/// <summary>Authoring-time settings for Euclidean e-means. Null tuning values use the paper's scaling laws.</summary>
/// <param name="Clusters">Number of centroids.</param>
/// <param name="Epochs">Number of complete passes over the dataset.</param>
/// <param name="Seed">Seed for initialization, shuffling and revival.</param>
/// <param name="BatchSize">Optional mini-batch size override.</param>
/// <param name="PeakStep">Optional peak EMA step in (0, 1].</param>
/// <param name="Finalization">How to turn the statistics into the published codebook.</param>
/// <param name="SlowHalfLifeEpochs">Half-life of the slow independent statistics, in epochs.</param>
/// <param name="Fork">Whether a large batch's exact assignment may fork across idle processors through
/// <see cref="PoolFork"/>. Each point writes only its own assignment and the reductions stay serial and ordered, so
/// forking never changes the codebook.</param>
public sealed record EMeansOptions(
    int Clusters,
    int Epochs = 3,
    int Seed = 0,
    int? BatchSize = null,
    double? PeakStep = null,
    EMeansFinalization Finalization = EMeansFinalization.LastEpochMean,
    double SlowHalfLifeEpochs = 0.5,
    bool Fork = false
);

/// <summary>An unnormalized Euclidean codebook baked outside simulation. Centroid index breaks distance ties.</summary>
public sealed class EMeansCodebook {
    private readonly double[] m_centroids;

    internal EMeansCodebook(double[] centroids, int dimensions, int batchSize, double peakStep, long revivedCount) {
        m_centroids = centroids;
        Dimensions = dimensions;
        BatchSize = batchSize;
        PeakStep = peakStep;
        RevivedCount = revivedCount;
    }

    /// <summary>Number of coordinates in a point.</summary>
    public int Dimensions { get; }
    /// <summary>Number of centroids.</summary>
    public int Clusters => m_centroids.Length / Dimensions;
    /// <summary>Resolved mini-batch size.</summary>
    public int BatchSize { get; }
    /// <summary>Resolved starting step of the cosine schedule.</summary>
    public double PeakStep { get; }
    /// <summary>Number of donor splits performed during training.</summary>
    public long RevivedCount { get; }

    /// <summary>Borrow the unnormalized coordinates of a centroid.</summary>
    public ReadOnlySpan<double> GetCentroid(int cluster) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: cluster);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: cluster, other: Clusters);

        return m_centroids.AsSpan(start: cluster * Dimensions, length: Dimensions);
    }

    /// <summary>Assign an observation to its nearest centroid by squared Euclidean distance.</summary>
    public (int Cluster, double SquaredDistance) Assign(ReadOnlySpan<double> point) {
        if (point.Length != Dimensions) {
            throw new ArgumentException("Point dimensions do not match the codebook.", nameof(point));
        }

        EMeansTrainer.ValidateCoordinates(values: point, parameter: nameof(point));

        return EMeansTrainer.Nearest(point: point, centroids: m_centroids);
    }
}

/// <summary>Offline, SIMD-accelerated Euclidean e-means after Bessa et al., arXiv:2611.09501.</summary>
/// <remarks>Does not normalize inputs or centroids. This is a cook-time floating-point tool, not a State
/// transform; commit the resulting assignments if they must be identical on every player machine.</remarks>
public static class EMeansTrainer {
    /// <summary>Fit a codebook to a rectangular row-major matrix of finite points.</summary>
    /// <param name="points">Borrowed row-major data; do not mutate it during training.</param>
    /// <param name="dimensions">Number of coordinates per point.</param>
    /// <param name="options">Clustering budget, seed, and optional overrides.</param>
    /// <param name="cancellationToken">Cancellation is checked between batches and during parallel assignment.</param>
    /// <returns>The trained codebook and the resolved tuning settings.</returns>
    public static EMeansCodebook Fit(ReadOnlyMemory<double> points, int dimensions, EMeansOptions options, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(argument: options);
        if ((dimensions < 1) || (points.Length == 0) || (points.Length % dimensions != 0)) {
            throw new ArgumentException("Provide a nonempty rectangular row-major matrix.", nameof(points));
        }

        var count = points.Length / dimensions;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: options.Clusters);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: options.Clusters, other: count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: options.Epochs);
        if (!Enum.IsDefined(value: options.Finalization)) {
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown finalization.");
        }
        if ((options.Finalization == EMeansFinalization.SlowAverage) &&
            (!double.IsFinite(options.SlowHalfLifeEpochs) || (options.SlowHalfLifeEpochs <= 0))) {
            throw new ArgumentOutOfRangeException(nameof(options), "Slow-average half-life must be finite and positive.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        ValidateCoordinates(values: points.Span, parameter: nameof(points));

        var k = options.Clusters;
        var epochs = options.Epochs;
        // Bessa et al., Section 3.3, Table 2. Use the smaller large-dataset coefficient from the paper.
        var knee = (count > 2_000_000 ? 0.0044 : 0.035) * Math.Pow(k, 0.13) * Math.Pow(count, 0.88) * Math.Pow(epochs, 0.81);
        var batchSize = options.BatchSize ?? (int)Math.Clamp(Math.Pow(2, Math.Round(Math.Log2(knee))), 1, count);
        if ((batchSize < 1) || (batchSize > count)) {
            throw new ArgumentOutOfRangeException(nameof(options), "Batch size must be in [1, point count].");
        }
        var peak = options.PeakStep ?? Math.Min(1, 0.824 * Math.Pow(k, -0.46) * Math.Pow(batchSize, 0.90) * Math.Pow(count, -0.45) * Math.Pow(epochs, -0.11));
        if (!(peak > 0 && peak <= 1)) {
            throw new ArgumentOutOfRangeException(nameof(options), "Peak step must be in (0, 1].");
        }

        var batchesPerEpoch = 1 + ((count - 1) / batchSize);
        var updates = (long)epochs * batchesPerEpoch;
        var random = Pcg32XshRr.Create(state: unchecked((ulong)options.Seed), stream: 0UL);
        var order = new int[count];
        for (var i = 0; i < order.Length; i++) {
            order[i] = i;
        }
        // Sample without replacement; the rest of the permutation will be shuffled before the first batch.
        for (var i = 0; i < k; i++) {
            var other = (int)random.NextUInt32(minimum: (uint)i, maximum: (uint)(count - 1));
            (order[i], order[other]) = (order[other], order[i]);
        }

        var ema = new MovingCentroids(clusters: k, dimensions: dimensions);
        for (var cluster = 0; cluster < k; cluster++) {
            var seed = points.Span.Slice(start: order[cluster] * dimensions, length: dimensions);
            seed.CopyTo(destination: ema.Centers.AsSpan(start: cluster * dimensions, length: dimensions));
            ema.Masses[cluster] = 1e-10;
        }

        var batch = new PointSums(clusters: k, dimensions: dimensions);
        var final = options.Finalization == EMeansFinalization.LastEpochMean ? new PointSums(clusters: k, dimensions: dimensions) : null;
        var slow = options.Finalization == EMeansFinalization.SlowAverage ? new MovingCentroids(clusters: k, dimensions: dimensions) : null;
        var slowRate = slow is not null ? -Math.Log(2) / options.SlowHalfLifeEpochs : 0;
        // Stable 1-exp(x) even for very long half-lives and small batches.
        var batchSlowStep = slow is not null ? -double.ExpM1(slowRate * ((double)batchSize / count)) : 0;
        var tail = count % batchSize;
        var tailSlowStep = slow is not null && tail != 0 ? -double.ExpM1(slowRate * ((double)tail / count)) : 0;
        var assigned = new int[batchSize];
        var donorUsed = new bool[k];
        long update = 0;
        long revivedCount = 0;

        for (var epoch = 0; epoch < epochs; epoch++) {
            random.Shuffle(order.AsSpan());
            for (var start = 0; start < count;) {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(batchSize, count - start);
                var batchStart = start;
                if (options.Fork && (double)length * k * dimensions >= 4_000_000) {
                    PoolFork.RunRanges(count: length, least: 64, idle: null, body: (_, first, end) => {
                        for (var i = first; i < end; i++) {
                            AssignPoint(i);
                        }
                    });
                } else {
                    for (var i = 0; i < length; i++) {
                        AssignPoint(i);
                    }
                }

                void AssignPoint(int i) {
                    var index = order[batchStart + i];
                    assigned[i] = Nearest(point: points.Span.Slice(index * dimensions, dimensions), centroids: ema.Centers).Cluster;
                }

                batch.Clear();
                for (var i = 0; i < length; i++) {
                    batch.Add(cluster: assigned[i], point: points.Span.Slice(order[start + i] * dimensions, dimensions));
                }

                var alpha = peak * (0.1 + 0.45 * (1 + Math.Cos(Math.PI * update / updates)));
                // A partial batch estimates the same expected mass as a full one. Scale both sufficient statistics.
                var scale = (double)batchSize / length;
                ema.Update(batch: batch, step: alpha, scale: scale);
                slow?.Update(batch: batch, step: length == batchSize ? batchSlowStep : tailSlowStep, scale: scale);
                if (epoch == epochs - 1) {
                    final?.AddBatch(batch: batch);
                }

                if (++update % 5 == 0) {
                    revivedCount += Revive(ema: ema, slow: slow, donorUsed: donorUsed, random: ref random);
                }
                start += length;
            }
        }

        final?.CopyMeans(destination: ema.Centers);
        slow?.CopyObservedCenters(destination: ema.Centers);

        return new EMeansCodebook(centroids: ema.Centers, dimensions: dimensions, batchSize: batchSize, peakStep: peak, revivedCount: revivedCount);
    }

    internal static void ValidateCoordinates(ReadOnlySpan<double> values, string parameter) {
        // A generous magnitude bound also keeps every squared distance and sufficient statistic finite.
        foreach (var value in values) {
            if (!double.IsFinite(value) || Math.Abs(value) > 1e100) {
                throw new ArgumentException("Coordinates must be finite with magnitude at most 1e100.", parameter);
            }
        }
    }

    internal static (int Cluster, double SquaredDistance) Nearest(ReadOnlySpan<double> point, ReadOnlySpan<double> centroids) {
        var cluster = 0;
        var bestCluster = 0;
        var bestDistance = double.PositiveInfinity;

        for (var offset = 0; offset < centroids.Length; offset += point.Length, cluster++) {
            var distance = VectorFunctions.SquaredDistance(left: point, right: centroids.Slice(offset, point.Length));
            if (distance < bestDistance) {
                bestCluster = cluster;
                bestDistance = distance;
            }
        }

        return (bestCluster, bestDistance);
    }


    private static int Revive(MovingCentroids ema, MovingCentroids? slow, bool[] donorUsed, ref Pcg32XshRr random) {
        var masses = ema.Masses;
        var total = 0.0;
        foreach (var mass in masses) {
            total += mass;
        }

        var threshold = 0.1 * total / masses.Length;
        var available = 0.0;
        foreach (var mass in masses) {
            if (mass >= threshold) {
                available += mass;
            }
        }
        Array.Clear(donorUsed);
        var revived = 0;

        for (var cluster = 0; cluster < masses.Length; cluster++) {
            if (donorUsed[cluster] || masses[cluster] >= threshold || !(available > 0)) {
                continue;
            }

            var ticket = (random.NextUInt32() * (1.0 / 4294967296.0)) * available;
            var donor = -1;

            for (var i = 0; i < masses.Length; i++) {
                if (donorUsed[i] || masses[i] < threshold) {
                    continue;
                }
                donor = i;
                ticket -= masses[i];
                if (ticket < 0) {
                    break;
                }
            }
            if (donor < 0) {
                break;
            }

            donorUsed[donor] = donorUsed[cluster] = true;
            available -= masses[donor];
            ema.Split(donor: donor, child: cluster);
            slow?.Split(donor: donor, child: cluster);
            revived++;
        }

        return revived;
    }

    private sealed class PointSums(int clusters, int dimensions) {
        private readonly double[] m_sums = new double[clusters * dimensions];
        private readonly int[] m_counts = new int[clusters];
        private readonly int[] m_used = new int[clusters];
        private int m_length;

        public ReadOnlySpan<int> Used => m_used.AsSpan(0, m_length);
        public int Count(int cluster) => m_counts[cluster];
        public ReadOnlySpan<double> GetSum(int cluster) => m_sums.AsSpan(cluster * dimensions, dimensions);

        public void Clear() {
            foreach (var cluster in Used) {
                m_counts[cluster] = 0;
                m_sums.AsSpan(cluster * dimensions, dimensions).Clear();
            }
            m_length = 0;
        }

        public void Add(int cluster, ReadOnlySpan<double> point) {
            if (m_counts[cluster]++ == 0) {
                m_used[m_length++] = cluster;
            }
            var offset = cluster * dimensions;
            for (var i = 0; i < dimensions; i++) {
                m_sums[offset + i] += point[i];
            }
        }

        public void AddBatch(PointSums batch) {
            foreach (var cluster in batch.Used) {
                Add(cluster: cluster, point: batch.GetSum(cluster: cluster));
                m_counts[cluster] += batch.Count(cluster: cluster) - 1;
            }
        }

        public void CopyMeans(Span<double> destination) {
            foreach (var cluster in Used) {
                var reciprocal = 1.0 / m_counts[cluster];
                var offset = cluster * dimensions;
                for (var i = 0; i < dimensions; i++) {
                    destination[offset + i] = m_sums[offset + i] * reciprocal;
                }
            }
        }
    }

    private sealed class MovingCentroids(int clusters, int dimensions) {
        public double[] Centers { get; } = new double[clusters * dimensions];
        public double[] Masses { get; } = new double[clusters];

        public void Update(PointSums batch, double step, double scale) {
            // S/N is unchanged by decay alone. Keep that ratio and its mass instead of scaling every
            // coordinate of empty clusters. For a touched cluster, Eq. 2 becomes:
            // c' = ((decay*N)/N')*c + (step*scale/N')*batchSum.
            var decay = 1 - step;
            for (var i = 0; i < Masses.Length; i++) {
                Masses[i] *= decay;
            }
            var contribution = step * scale;

            foreach (var cluster in batch.Used) {
                var oldMass = Masses[cluster];
                var mass = oldMass + contribution * batch.Count(cluster: cluster);
                if (!(mass > 0)) {
                    continue;
                }

                Masses[cluster] = mass;
                var keep = oldMass / mass;
                var add = contribution / mass;
                var sum = batch.GetSum(cluster: cluster);
                var center = Centers.AsSpan(cluster * dimensions, dimensions);
                for (var i = 0; i < center.Length; i++) {
                    center[i] = keep * center[i] + add * sum[i];
                }
            }
        }

        public void CopyObservedCenters(Span<double> destination) {
            for (var cluster = 0; cluster < Masses.Length; cluster++) {
                if (Masses[cluster] > 0) {
                    Centers.AsSpan(cluster * dimensions, dimensions).CopyTo(destination[(cluster * dimensions)..]);
                }
            }
        }

        public void Split(int donor, int child) {
            const double Perturbation = 1.0 / 128;
            Masses[child] = Masses[donor] *= 0.5;
            var origin = donor * dimensions;
            var target = child * dimensions;

            for (var i = 0; i < dimensions; i++) {
                var center = Centers[origin + i];
                var delta = (i % 2 == 0 ? Perturbation : -Perturbation) * center;
                Centers[origin + i] = center - delta;
                Centers[target + i] = center + delta;
            }
        }
    }
}
