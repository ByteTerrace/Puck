using Puck.Abstractions;
using Puck.Cli.Canary;
using Puck.Cli.Source;
using Puck.World;
using Puck.World.Server;

namespace Puck.Cli.Test;

public static partial class TestCommand {
    /// <summary>Everything a run's paths name, in the order they named it.</summary>
    /// <param name="Worlds">The test worlds: generated from <c>.puck</c> test blocks, authored scheduled verdict worlds,
    /// and test-world documents.</param>
    /// <param name="Canaries">The canary proofs: directories holding a <c>canary.json</c>.</param>
    /// <param name="Disclosures">The disclosure fixtures: <c>&lt;stem&gt;.disclosure.json</c> files beside their
    /// <c>&lt;stem&gt;.puck</c> world.</param>
    /// <param name="Filtered">How many of them <c>--filter</c> left out.</param>
    private sealed record TestSelection(IReadOnlyList<TestWorld> Worlds, IReadOnlyList<CanaryManifest> Canaries, IReadOnlyList<string> Disclosures, int Filtered) {
        public bool IsEmpty => ((Worlds.Count == 0) && (Canaries.Count == 0) && (Disclosures.Count == 0));
    }

    // Whether a file is a disclosure fixture.
    private static bool IsDisclosureFixture(string path) => path.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: WorldDisclosureFixture.Suffix);
    // The fixture beside a .puck world, named for its stem, or null when it has none.
    private static string? FixtureBeside(string world) {
        if (!world.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: WorldDocumentName.SourceSuffix)) {
            return null;
        }

        var fixture = (world[..^WorldDocumentName.SourceSuffix.Length] + WorldDisclosureFixture.Suffix);

        return (File.Exists(path: fixture) ? fixture : null);
    }
    // A fixture's name: its world's stem.
    private static string FixtureName(string fixture) => Path.GetFileName(path: fixture)[..^WorldDisclosureFixture.Suffix.Length];
    // Reads what every path names. A file is a canary manifest, a disclosure fixture, or a world (a .puck source's test
    // worlds and the fixture beside it, or a test-world document as it stands). A directory holding a canary.json is that
    // canary; any other directory is swept for test worlds, canary directories and disclosure fixtures alike. Every path's
    // proofs run as one set, so the worlds several sources share compose once.
    private static bool TrySelect(IReadOnlyList<string> paths, CliGlob[] filters, string repositoryRoot, string generatedDirectory, out TestSelection selection, out string what, out string why) {
        var worlds = new List<TestWorld>();
        var canaries = new List<CanaryManifest>();
        var disclosures = new List<string>();
        var filtered = 0;
        var written = new Dictionary<string, string>(comparer: Puck.Assets.Documents.DocumentName.Comparer);

        var refusal = (What: string.Empty, Why: string.Empty);

        selection = new TestSelection(Canaries: canaries, Disclosures: disclosures, Filtered: 0, Worlds: worlds);
        what = string.Empty;
        why = string.Empty;

        bool AddCanary(string directory) {
            if (!CanaryManifestLoader.TryLoad(directory: directory, error: out var error, manifest: out var manifest, repositoryRoot: repositoryRoot)) {
                refusal = (CliPaths.ToDisplay(fullPath: directory), error);

                return false;
            }
            if (canaries.Any(predicate: known => PuckPaths.Comparer.Equals(x: known.DirectoryPath, y: manifest.DirectoryPath))) {
                return true;
            }
            if (canaries.FirstOrDefault(predicate: known => string.Equals(a: known.Id, b: manifest.Id, comparisonType: StringComparison.Ordinal)) is { } twin) {
                refusal = (CliPaths.ToDisplay(fullPath: directory), $"names canary '{manifest.Id}', as {CliPaths.ToDisplay(fullPath: twin.DirectoryPath)} does; one run cannot report two proofs under one id.");

                return false;
            }
            if (Selected(filters: filters, name: manifest.Id)) {
                canaries.Add(item: manifest);
            } else {
                filtered++;
            }

            return true;
        }
        void AddDisclosure(string fixture) {
            if (disclosures.Contains(value: fixture, comparer: PuckPaths.Comparer)) {
                return;
            }
            if (Selected(filters: filters, name: FixtureName(fixture: fixture))) {
                disclosures.Add(item: fixture);
            } else {
                filtered++;
            }
        }

        foreach (var path in paths.Select(selector: static path => Path.GetFullPath(path: path)).Distinct(comparer: PuckPaths.Comparer)) {
            if (File.Exists(path: path)) {
                if (string.Equals(a: Path.GetFileName(path: path), b: CanaryManifestLoader.ManifestFileName, comparisonType: StringComparison.Ordinal)) {
                    if (!AddCanary(directory: Path.GetDirectoryName(path: path)!)) {
                        (what, why) = refusal;

                        return false;
                    }

                    continue;
                }
                if (IsDisclosureFixture(path: path)) {
                    AddDisclosure(fixture: path);

                    continue;
                }

                // A world with a fixture beside it is that fixture's proof, so it refuses for want of test blocks only
                // when it has no fixture either.
                var fixture = FixtureBeside(world: path);

                if (!TryCollectFile(filtered: out var fileFiltered, filters: filters, generatedDirectory: generatedDirectory, path: path, reason: out var reason, sweeping: (fixture is not null), worlds: out var fileWorlds, written: written)) {
                    (what, why) = (CliPaths.ToDisplay(fullPath: path), reason!);

                    return false;
                }

                filtered += fileFiltered;
                worlds.AddRange(collection: fileWorlds);
                if (fixture is not null) {
                    AddDisclosure(fixture: fixture);
                }

                continue;
            }
            if (!Directory.Exists(path: path)) {
                (what, why) = (CliPaths.ToDisplay(fullPath: path), "is neither a world document, a .puck source, a disclosure fixture, a canary nor a directory.");

                return false;
            }
            if (CanaryManifestLoader.IsCanaryDirectory(directory: path)) {
                if (!AddCanary(directory: path)) {
                    (what, why) = refusal;

                    return false;
                }

                continue;
            }
            if (!TryCollectWorlds(filtered: out var swept, filters: filters, generatedDirectory: generatedDirectory, path: path, reason: out var sweepReason, worlds: out var directoryWorlds, written: written)) {
                (what, why) = (CliPaths.ToDisplay(fullPath: path), sweepReason!);

                return false;
            }

            filtered += swept;
            worlds.AddRange(collection: directoryWorlds);

            // The walk reads git's view of the tree, so ignored scratch never answers as a proof.
            foreach (var file in (FileWalk.Enumerate(exclude: [], include: [], roots: [path], verb: Verb) ?? [])) {
                if (string.Equals(a: Path.GetFileName(path: file), b: CanaryManifestLoader.ManifestFileName, comparisonType: StringComparison.Ordinal)) {
                    if (!AddCanary(directory: Path.GetDirectoryName(path: file)!)) {
                        (what, why) = refusal;

                        return false;
                    }
                } else if (IsDisclosureFixture(path: file)) {
                    AddDisclosure(fixture: file);
                }
            }
        }

        selection = new TestSelection(Canaries: canaries, Disclosures: disclosures, Filtered: filtered, Worlds: worlds);

        return true;
    }
}
