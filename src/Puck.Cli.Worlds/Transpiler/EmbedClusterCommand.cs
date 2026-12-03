using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Puck.Embeddings;
using Puck.World.Transpiler.Embeddings;

namespace Puck.Cli.Transpiler;

internal static class EmbedClusterCommand {
    private const string Verb = "embed cluster";

    public static Command Create() {
        var input = new Argument<string>("input") { Description = "Named numeric observations in JSON, a .puck root with an embedding lock, or the embedding lock itself." };
        var space = new Option<string?>("--space") { Description = "Embedding lock space; optional for a lock with a single space." };
        var clusters = CliOptions.Count<int>(name: "--clusters", description: "Number of centroids.", minimum: 1);
        clusters.Required = true;
        var epochs = CliOptions.Count(defaultValue: 3, description: "Number of passes over the input.", minimum: 1, name: "--epochs");
        var seed = new Option<int>("--seed") { Description = "Seed for initialization, shuffling and donor selection." };
        var batchSize = CliOptions.OptionalCount<int>(name: "--batch-size", description: "Override the automatic mini-batch size.", minimum: 1);
        var peakStep = new Option<double?>("--peak-step") { Description = "Override the automatic starting EMA step (0 < step <= 1)." };
        var finalization = new Option<EMeansFinalization>("--finalization") { Description = "LastEpochMean (default), SlowAverage, or TrainingAverage." };
        var fork = new Option<bool>("--fork") { Description = "Fork a large batch's assignment across idle processors; the codebook is the same either way." };
        var halfLife = new Option<double>("--slow-half-life") { Description = "SlowAverage half-life in epochs.", DefaultValueFactory = _ => 0.5 };
        var table = new Option<string?>("--puck-table") { Description = "Print a .puck Int table body with the given row name instead of a JSON codebook." };
        var command = new Command("cluster", "Bake an unnormalized Euclidean e-means codebook from a fixed dataset.") {
            input, space, clusters, epochs, seed, batchSize, peakStep, finalization, fork, halfLife, table,
        };
        command.SetAction(async (parse, cancellationToken) => await ExecuteAsync(
            path: parse.GetRequiredValue(input),
            space: parse.GetValue(space),
            options: new EMeansOptions(
                Clusters: parse.GetValue(clusters),
                Epochs: parse.GetValue(epochs),
                Seed: parse.GetValue(seed),
                BatchSize: parse.GetValue(batchSize),
                PeakStep: parse.GetValue(peakStep),
                Finalization: parse.GetValue(finalization),
                SlowHalfLifeEpochs: parse.GetValue(halfLife),
                Fork: parse.GetValue(fork)
            ),
            table: parse.GetValue(table),
            cancellationToken: cancellationToken
        ).ConfigureAwait(false));

        return command;
    }

    private static async Task<int> ExecuteAsync(string path, string? space, EMeansOptions options, string? table, CancellationToken cancellationToken) {
        try {
            var fromRoot = path.EndsWith(".puck", StringComparison.OrdinalIgnoreCase);
            var fromLock = fromRoot || path.EndsWith(EmbeddingLock.LockSuffix, StringComparison.OrdinalIgnoreCase);
            if (!fromLock && space is not null) {
                throw new FormatException("--space applies to an embedding lock, not a numeric matrix.");
            }
            var input = fromLock
                ? await ReadLockAsync(path: fromRoot ? EmbeddingLock.DeriveLockPath(path) : path, space: space, cancellationToken: cancellationToken).ConfigureAwait(false)
                : await ReadMatrixAsync(path: path, cancellationToken: cancellationToken).ConfigureAwait(false);
            var (rows, dimensions, identity) = input;
            if (table is not null) {
                ValidateTable(table, rows);
            }

            var matrix = new double[checked(rows.Count * dimensions)];
            var offset = 0;
            foreach (var point in rows.Values) {
                point.CopyTo(matrix, offset);
                offset += dimensions;
            }

            var model = EMeansTrainer.Fit(points: matrix, dimensions: dimensions, options: options, cancellationToken: cancellationToken);
            var labels = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var loss = 0.0;

            foreach (var (name, point) in rows) {
                cancellationToken.ThrowIfCancellationRequested();
                var match = model.Assign(point);
                loss += match.SquaredDistance;
                labels.Add(name, match.Cluster);
            }
            if (table is null) {
                var centroids = new double[model.Clusters][];
                for (var cluster = 0; cluster < model.Clusters; cluster++) {
                    centroids[cluster] = model.GetCentroid(cluster).ToArray();
                }

                Console.WriteLine(JsonSerializer.Serialize(new {
                    algorithm = "e-means",
                    metric = "squared-euclidean",
                    options,
                    dimensions,
                    embeddingIdentity = identity,
                    batchSize = model.BatchSize,
                    peakStep = model.PeakStep,
                    revivedCount = model.RevivedCount,
                    meanSquaredDistance = loss / rows.Count,
                    centroids,
                    labels,
                }));
            } else {
                var result = new StringBuilder().Append("table ").Append(table).AppendLine(" {");
                foreach (var (key, label) in labels) {
                    result.Append("  ")
                        .Append(JsonSerializer.Serialize(key))
                        .Append(" = ")
                        .AppendLine(label.ToString(CultureInfo.InvariantCulture));
                }
                Console.Write(result.AppendLine("}").ToString());
            }

            return CliExit.Success;
        } catch (Exception exception) when (exception is ArgumentException or FormatException or JsonException or IOException or OverflowException or InvalidOperationException or UnauthorizedAccessException) {
            return CliExit.Refuse(verb: Verb, what: path, why: exception.Message);
        }
    }

    private static async Task<(SortedDictionary<string, double[]> Rows, int Dimensions, EmbeddingIdentity? Identity)> ReadMatrixAsync(string path, CancellationToken cancellationToken) {
        await using var stream = File.OpenRead(path);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (json.RootElement.ValueKind != JsonValueKind.Object) {
            throw new FormatException("Expected an object mapping sample names to arrays of numbers.");
        }

        var rows = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
        var dimensions = 0;
        foreach (var row in json.RootElement.EnumerateObject()) {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.Value.ValueKind != JsonValueKind.Array || row.Value.GetArrayLength() == 0) {
                throw new FormatException($"Sample '{row.Name}' must be a nonempty numeric array.");
            }
            if (dimensions == 0) {
                dimensions = row.Value.GetArrayLength();
            }
            if (row.Value.GetArrayLength() != dimensions) {
                throw new FormatException($"Sample '{row.Name}' must have {dimensions} coordinates.");
            }
            var point = new double[dimensions];
            var index = 0;
            foreach (var coordinate in row.Value.EnumerateArray()) {
                if (coordinate.ValueKind != JsonValueKind.Number || !coordinate.TryGetDouble(out point[index])) {
                    throw new FormatException($"Sample '{row.Name}' has a nonnumeric coordinate at {index}.");
                }
                index++;
            }
            if (!rows.TryAdd(row.Name, point)) {
                throw new FormatException($"Duplicate sample name '{row.Name}'.");
            }
        }

        return (rows, dimensions, null);
    }

    private static async Task<(SortedDictionary<string, double[]> Rows, int Dimensions, EmbeddingIdentity? Identity)> ReadLockAsync(string path, string? space, CancellationToken cancellationToken) {
        var content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        var locked = EmbeddingLock.Parse(json: content);
        if (space is null && locked.Spaces.Count == 1) {
            space = locked.Spaces.Keys.Single();
        }
        if (space is null || !locked.Spaces.TryGetValue(space, out var selected)) {
            throw new FormatException("Name one existing embedding lock space with --space.");
        }
        var refusals = new List<string>();
        if (!selected.Identity.TryValidate(path: space, refusals: refusals)) {
            throw new FormatException(string.Join(" ", refusals));
        }

        var rows = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var (hash, entry) in selected.Entries) {
            cancellationToken.ThrowIfCancellationRequested();
            if (EmbeddingText.Hash(text: entry.Text).Hex != hash) {
                throw new FormatException($"Lock entry '{hash}' does not match its text digest.");
            }
            if (!StateVector.TryParseBase64Url(text: entry.Vector, dimensions: selected.Identity.Dimensions, vector: out var vector, error: out var error)) {
                throw new FormatException($"Lock entry '{hash}' has an invalid vector: {error}");
            }

            var point = new double[vector.Dimensions];
            for (var i = 0; i < point.Length; i++) {
                point[i] = vector.Components[i];
            }
            rows.Add(hash, point);
        }

        return (rows, selected.Identity.Dimensions, selected.Identity);
    }

    private static void ValidateTable(string table, SortedDictionary<string, double[]> rows) {
        if (table.Length == 0 || !char.IsAsciiLetter(table[0]) ||
            table.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_') ||
            !CellName.TryParse(table, out _, out _)) {
            throw new FormatException("--puck-table must be a simple .puck identifier.");
        }
        if (rows.Count > StateCapacity.MaxCellsPerRow) {
            throw new FormatException($"A .puck table takes at most {StateCapacity.MaxCellsPerRow} rows; omit --puck-table for JSON.");
        }
        foreach (var key in rows.Keys) {
            if (!CellName.TryParse(key, out _, out var reason)) {
                throw new FormatException($"Sample name '{key}' cannot be a .puck table key: {reason}.");
            }
        }
    }
}
