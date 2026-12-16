using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Cli.Packaging;

namespace Puck.Cli.Azure;

/// <summary>
/// The inventory the Azure application bundle carries, <c>release.json</c>: every file of the bundle with its SHA-256,
/// bound to one commit and the stable channel, so a deployment proves it deploys exactly what the build produced.
/// <c>puck azure build</c> writes it (<see cref="Write"/>) and <c>puck azure deploy-applications</c> checks it
/// (<see cref="Verify"/>) before anything is deployed; <c>publish-static</c> serves the same file as the website's release
/// marker.
/// </summary>
public static class AzureBundle {
    /// <summary>The inventory's file name at the bundle's root.</summary>
    public const string InventoryName = "release.json";

    /// <summary>Writes the inventory over every file in the bundle, then verifies it.</summary>
    /// <param name="directory">The bundle.</param>
    /// <param name="commit">The full lowercase commit the bundle was built from.</param>
    /// <exception cref="IOException">The bundle already has an inventory.</exception>
    /// <exception cref="InvalidDataException">The written inventory does not verify.</exception>
    public static void Write(string directory, string commit) {
        CliGit.ValidateCommit(commit: commit);
        var root = Path.GetFullPath(path: directory);

        if (File.Exists(path: Path.Combine(
            path1: root,
            path2: InventoryName
        ))) { throw new IOException(message: "Bundle already has a release manifest."); }
        var files = new JsonArray();

        foreach (var file in Directory.EnumerateFiles(
            path: root,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        ).Order(comparer: StringComparer.Ordinal)) {
            files.Add(item: ReleaseInventory.Entry(
                name: Puck.Abstractions.PuckPaths.Relative(
                path: file,
                relativeTo: root
            ),
                nameKey: "path",
                path: file
            ));
        }
        var release = new JsonObject { ["commit"] = commit, ["channel"] = "stable", ["files"] = files };

        Puck.Confinement.AtomicFile.WriteAllText(
            contents: (release.ToJsonString(options: new JsonSerializerOptions { NewLine = "\n", WriteIndented = true }) + "\n"),
            path: Path.Combine(
                path1: root,
                path2: InventoryName
            )
        );
        Verify(
            commit: commit,
            directory: directory
        );
    }
    /// <summary>Verifies that the inventory names this commit and the stable channel, and matches every file in the bundle
    /// exactly: each listed file by its SHA-256, and no file it does not list.</summary>
    /// <param name="directory">The bundle.</param>
    /// <param name="commit">The full lowercase commit the deployment deploys.</param>
    /// <exception cref="InvalidDataException">The inventory names another commit or channel, lists a bad path, or does not
    /// match the files.</exception>
    public static void Verify(string directory, string commit) {
        CliGit.ValidateCommit(commit: commit);
        var root = Path.GetFullPath(path: directory);
        var manifestPath = Path.Combine(
            path1: root,
            path2: InventoryName
        );
        var release = JsonNode.Parse(json: File.ReadAllText(path: manifestPath))!;

        if (
            (((string?)release["commit"]) != commit) ||
            (((string?)release["channel"]) != "stable")
        ) {
            throw new InvalidDataException(message: "Expected a stable production bundle for this workflow commit.");
        }
        var paths = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (release["files"] is not JsonArray files) {
            throw new InvalidDataException(message: "release.json must contain a 'files' array.");
        }
        foreach (var file in files) {
            var relative = ((string)file!["path"]!);

            if (!Puck.Confinement.PortablePath.IsRelative(path: relative)) {
                throw new InvalidDataException(message: $"Invalid or duplicate artifact path: {relative}");
            }

            var path = Path.GetFullPath(path: Path.Combine(
                path1: root,
                path2: relative
            ));

            if (
                !Puck.Abstractions.PuckPaths.IsWithin(path: path, root: root) ||
                !paths.Add(item: relative) ||
                (relative == InventoryName)
            ) {
                throw new InvalidDataException(message: $"Invalid or duplicate artifact path: {relative}");
            }
            ReleaseInventory.Require(
                name: relative,
                path: path,
                sha256: ((string?)file["sha256"])
            );
        }
        var actual = Directory.EnumerateFiles(
            path: root,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        )
            .Where(predicate: file => (file != manifestPath)).Select(selector: file => Puck.Abstractions.PuckPaths.Relative(
            path: file,
            relativeTo: root
        )).ToArray();

        if (
            (paths.Count == 0) ||
            !paths.SetEquals(other: actual)
        ) { throw new InvalidDataException(message: "The artifact file inventory is incomplete."); }
        Console.WriteLine(value: $"Verified the bundle's {paths.Count} files for {commit}.");
    }
}
