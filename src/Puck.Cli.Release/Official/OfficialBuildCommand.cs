using Puck.Abstractions;
using System.CommandLine;

using Puck.Assets.Documents;
using Puck.Cli.Schema;
using Puck.Launcher.Release;
using Puck.World;
using Puck.Cli.Assemble;

namespace Puck.Cli.Official;

// The `puck official build` verb: writes a puck.official.manifest.v1 tree from the shipped browser-wasm engine, the
// authoring workspace under the worlds directory, the world documents it authors, every world of the published package
// composed (its entry named), and the off-disk assets they reference. No upload, no signing, no GitHub workflow — those are a separate, later concern.
// The manifest's build.commit and build.dirty name the worlds tree it was built from (TryReadTree). Exit 0 wrote the
// tree, 1 the engine's own publish failed, 2 a refusal (ledger drift, an engine built with another world schema than the
// bundle it would ship beside, a worlds tree that differs from its commit or has none without --allow-dirty, a
// composition or asset-hash mismatch) or an unreadable/unwritable path.
public static class OfficialBuildCommand {
    // The porcelain-output interpretation alone, pulled out of TryReadTree so it is testable without shelling out to
    // git: `git status --porcelain -z --no-renames` prints one NUL-ended `XY path` entry (the path relative to the
    // checkout root, an ignored directory as `dir/`) per changed, untracked or ignored path. The tree differs only when
    // one of those paths is a file the build reads (or lies under such a directory): an ignored capture or compiled
    // world the build never opens changes nothing it publishes.
    public static bool ReadFilesDiffer(string checkoutRoot, string porcelainStdout, IReadOnlyCollection<string> readFiles) {
        var read = readFiles.Select(selector: static file => PuckPaths.Normalize(path: file)).ToHashSet(comparer: PuckPaths.Comparer);

        foreach (var entry in porcelainStdout.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\0')) {
            if (entry.Length < 4) {
                continue;
            }

            var path = PuckPaths.Normalize(path: Path.Combine(
                path1: checkoutRoot,
                path2: entry[3..]
            ));

            if (
                read.Contains(item: path) ||
                (entry.EndsWith(value: '/') && read.Any(predicate: file => file.StartsWith(comparisonType: PuckPaths.Comparison, value: path)))
            ) {
                return true;
            }
        }

        return false;
    }

    private static int Refuse(string why) => CliExit.Refuse(
        verb: "official build",
        what: "refused",
        why: why
    );
    private static int Run(bool allowDirty, string channel, string? engineDirectory, string treeRoot, string worlds, int waitSeconds) {
        if (!Puck.Confinement.PortablePath.IsRelative(allowDirectories: false, path: channel)) {
            return CliExit.Refuse(verb: "official build", what: "--channel", why: $"'{channel}' must be a single portable directory name.");
        }
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return 2;
        }

        var worldsDirectory = Path.GetFullPath(path: worlds);

        if (!Directory.Exists(path: worldsDirectory)) {
            return CliExit.Refuse(
                verb: "official build",
                what: CliPaths.ToDisplay(fullPath: worldsDirectory),
                why: "the worlds directory does not exist"
            );
        }

        Console.Out.WriteLine(value: "official build: checking the generated schema, model shape and name registry (puck generate schema --check)...");

        if (SchemaCommand.Product(clock: TimeProvider.System).Run(arg: true) != CliExit.Success) {
            return Refuse(why: "'puck generate schema --check' found drift; regenerate with 'puck generate schema' first.");
        }

        // Without --engine the tree ships the engine this checkout publishes, so engine, schema bundle and worlds come from
        // one tree.
        if (engineDirectory is null) {
            Console.Out.WriteLine(value: "official build: publishing the browser engine from this checkout (puck assemble browser)...");

            if (AssembleBrowserCommand.Publish(repositoryRoot: repositoryRoot, waitSeconds: waitSeconds) is var published and not CliExit.Success) {
                return published;
            }

            engineDirectory = Path.Combine(path1: repositoryRoot, path2: AssembleBrowserCommand.AppBundleRelativePath);
        }

        Directory.CreateDirectory(path: treeRoot);

        var writer = new OfficialObjectWriter(root: treeRoot);

        try {
            var (bundle, generator, worldSchemaId, schemaIdentity) = OfficialSchemaBundle.Build(repositoryRoot: repositoryRoot);

            // The studio boots the engine only against a bundle that carries the schema identity the engine reports
            // (engineBoot.ts), so a tree whose engine was built with another schema is refused here rather than there.
            if (!OfficialEngineScanner.TryReadSchemaIdentity(appBundleDirectory: engineDirectory, identity: out var engineIdentity, reason: out var identityReason)) {
                return Refuse(why: identityReason);
            }
            if (!string.Equals(a: engineIdentity, b: schemaIdentity, comparisonType: StringComparison.Ordinal)) {
                return Refuse(why: $"the engine in '{engineDirectory}' was built with world schema identity {engineIdentity}, but the schema bundle this build writes has identity {schemaIdentity}: their schemas differ, so the studio would refuse to boot it. Publish the engine from this checkout (puck assemble browser, or omit --engine), or build the tree with a CLI from the engine's checkout.");
            }

            var bundleBytes = System.Text.Encoding.UTF8.GetBytes(s: WorldSchema.ToCanonicalText(node: bundle));

            var (bundlePath, bundleHash, bundleSize) = writer.Put(bytes: bundleBytes);
            var worldSchemaBundle = new OfficialObjectRef(
                ContentType: "application/json",
                Hash: bundleHash,
                Path: bundlePath,
                Size: bundleSize
            );

            if (!OfficialWorldDocumentScanner.TryScan(
                composed: out var composed,
                composedDefinitions: out var definitions,
                documents: out var documents,
                entry: out var entry,
                reason: out var scanReason,
                sources: out var sources,
                workspaceRoot: out var workspaceRoot,
                worldsDirectory: worldsDirectory,
                writer: writer
            )) {
                return Refuse(why: scanReason!);
            }

            var readFiles = sources.Select(selector: source => Path.Combine(path1: workspaceRoot, path2: source.Name)).ToList();
            // Each world's asset rows, once each however many worlds reference the same file.
            var assets = new List<OfficialAssetEntry>();
            var seenAssets = new HashSet<(string Family, string Name, string Hash)>();

            foreach (var definition in definitions) {
                if (!OfficialAssetResolver.TryResolve(
                    assets: out var worldAssets,
                    definition: definition,
                    reason: out var assetReason,
                    writer: writer
                )) {
                    return Refuse(why: assetReason!);
                }

                foreach (var asset in worldAssets) {
                    if (!seenAssets.Add(item: (asset.Family, asset.Name, asset.Hash))) {
                        continue;
                    }

                    assets.Add(item: asset);

                    if (WorldDocumentPaths.TryResolve(documentDirectory: definition.DocumentDirectory, path: asset.Source, reason: out _, resolved: out var assetPath)) {
                        readFiles.Add(item: assetPath);
                    }
                }
            }

            if (!TryReadTree(
                commit: out var commit,
                dirty: out var dirty,
                readFiles: readFiles,
                refusal: out var treeRefusal,
                worldsDirectory: workspaceRoot
            )) {
                return Refuse(why: treeRefusal!);
            }

            if (
                dirty &&
                !allowDirty
            ) {
                return Refuse(why: ((commit == OfficialBuildInfo.NoCommit)
                    ? $"no commit holds the worlds directory {CliPaths.ToDisplay(fullPath: workspaceRoot)}; pass --allow-dirty for a local dry run"
                    : $"a file the build reads under {CliPaths.ToDisplay(fullPath: workspaceRoot)} differs from commit {commit}; pass --allow-dirty for a local dry run"
                ));
            }
            if (!OfficialEngineScanner.TryScan(
                appBundleDirectory: engineDirectory,
                engine: out var engine,
                reason: out var engineReason,
                writer: writer
            )) {
                return Refuse(why: engineReason!);
            }

            var manifest = new OfficialManifest(
                Assets: assets,
                Build: new OfficialBuildInfo(
                    Commit: commit,
                    Dirty: dirty,
                    Generator: generator,
                    WorldSchema: worldSchemaId
                ),
                Channel: channel,
                Composed: composed,
                Documents: documents,
                Engine: engine!,
                Entry: entry,
                Schema: OfficialManifest.CurrentSchema,
                Signature: null,
                Sources: sources,
                WorldSchemaBundle: worldSchemaBundle
            );

            CanonicalDocument<OfficialManifest> canonical;

            try {
                canonical = OfficialCanonicalizer.Canonicalize(document: manifest);
            } catch (DocumentValidationException exception) {
                return Refuse(why: exception.Message);
            }

            var buildsDirectory = Path.Combine(
                path1: treeRoot,
                path2: "builds",
                path3: commit
            );

            Directory.CreateDirectory(path: buildsDirectory);
            File.WriteAllBytes(
                path: Path.Combine(
                    path1: buildsDirectory,
                    path2: "manifest.json"
                ),
                bytes: canonical.Bytes
            );

            var channelDirectory = Path.Combine(
                path1: treeRoot,
                path2: channel
            );

            Directory.CreateDirectory(path: channelDirectory);
            // The channel's manifest is the live document a reader (puck channel serve, a deployed container) follows, so it
            // is replaced whole, never seen half written.
            Puck.Confinement.AtomicFile.WriteAllBytes(
                path: Path.Combine(
                    path1: channelDirectory,
                    path2: "manifest.json"
                ),
                bytes: canonical.Bytes
            );

            Console.Out.WriteLine(value: $"official build: wrote {channel} at commit {commit} (dirty={dirty}) — {sources.Count} source file(s), {documents.Count} document(s), {composed.Count} composed world(s), {assets.Count} asset(s), {engine!.Files.Count} engine file(s), manifest hash {canonical.Hash} — to {treeRoot}.");

            return 0;
        } catch (InvalidDataException exception) {
            return Refuse(why: exception.Message);
        }
    }
    // Runs git against the worlds directory; a git that cannot start is a refusal rather than an answer.
    private static bool TryRunGit(string worldsDirectory, string[] arguments, out ChildProcessResult result, out string? refusal) {
        result = default;
        refusal = null;

        try {
            result = CliGit.Run(
                arguments: arguments,
                repository: worldsDirectory
            );
        } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or InvalidOperationException)) {
            refusal = $"cannot run 'git {string.Join(separator: ' ', values: arguments)}' to read the worlds tree: {exception.Message}";

            return false;
        }

        return true;
    }

    // The tree the build names: the HEAD commit of the git checkout the worlds directory is read from, and whether a
    // file the build reads (readFiles) differs from it. A checkout is marked by a `.git` entry (a directory, or the file
    // a linked worktree carries) in the worlds directory or above it; with none, or with a HEAD that names no commit
    // yet, the commit is OfficialBuildInfo.NoCommit and the tree counts as differing, since no commit holds what was
    // read. Inside a checkout git must answer, and one that cannot is a refusal, never a guess. "Differs" covers a read
    // file git reports modified, staged, deleted, untracked or ignored; files the build never opens are not the tree's.
    public static bool TryReadTree(string worldsDirectory, IReadOnlyCollection<string> readFiles, out string commit, out bool dirty, out string? refusal) {
        commit = OfficialBuildInfo.NoCommit;
        dirty = true;
        refusal = null;

        var checkoutRoot = RepositoryPaths.Ascend(
            probe: static directory => (Path.Exists(path: Path.Combine(
                path1: directory.FullName,
                path2: ".git"
            ))
                ? directory.FullName
                : null
            ),
            start: worldsDirectory
        );

        if (checkoutRoot is null) {
            return true;
        }

        string[] headArguments = ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"];

        if (!TryRunGit(
            arguments: headArguments,
            refusal: out refusal,
            result: out var head,
            worldsDirectory: worldsDirectory
        )) {
            return false;
        }

        // `rev-parse --verify --quiet` exits 1, silently, for a HEAD that names no commit (a checkout with none yet).
        if (head.ExitCode == 1) {
            return true;
        }

        if (head.ExitCode != 0) {
            refusal = $"'git rev-parse --verify --quiet HEAD^{{commit}}' exited {head.ExitCode} in {CliPaths.ToDisplay(fullPath: worldsDirectory)}: {head.Stderr.Trim()}";

            return false;
        }

        string[] statusArguments = ["status", "--porcelain", "-z", "--no-renames", "--untracked-files=all", "--ignored", "--", "."];

        if (!TryRunGit(
            arguments: statusArguments,
            refusal: out refusal,
            result: out var status,
            worldsDirectory: worldsDirectory
        )) {
            return false;
        }

        if (status.ExitCode != 0) {
            refusal = $"'git status --porcelain' exited {status.ExitCode} in {CliPaths.ToDisplay(fullPath: worldsDirectory)}: {status.Stderr.Trim()}";

            return false;
        }

        commit = head.Stdout.Trim();
        dirty = ReadFilesDiffer(checkoutRoot: checkoutRoot, porcelainStdout: status.Stdout, readFiles: readFiles);

        return true;
    }
    public static Command Create() {
        var allowDirtyOption = new Option<bool>(name: "--allow-dirty") { Description = "Proceed even though a file the build reads differs from its commit, or no commit holds the worlds directory." };
        var channelOption = new Option<string>(name: "--channel") { Description = "The channel this build belongs to: one portable directory name (e.g. dev, stable, next).", Required = true };
        var engineOption = new Option<string>(name: "--engine") { Description = "A browser-wasm AppBundle directory (main.mjs + _framework/); omitted, this checkout's engine is published first (puck assemble browser)." };
        var treeOption = new Option<string>(name: "--tree") { Description = "The official tree's root, created if missing.", Required = true };
        var worldsOption = new Option<string>(name: "--worlds") { Description = "The asset package whose worlds the tree publishes (the hosted one is worlds/official).", Required = true };
        var waitOption = HeavyLease.WaitOption();
        var command = new Command(
            description: "Write a puck.official.manifest.v1 tree from the shipped engine, the authoring workspace, world documents, and their assets.",
            name: "build"
        ) { allowDirtyOption, channelOption, engineOption, treeOption, waitOption, worldsOption };

        command.Detail(detail: """
            Refuses unless `puck generate schema --check` passes in-process first — a document
            field added without regenerating its ledger never ships. Refuses by name on a composition failure or an
            asset row whose declared hash does not match its document's recomputed canonical hash.

            The engine must report the world schema identity the schema bundle carries (x-puck.identity, the content
            identity of the schema the bundle describes), the value World Studio compares before it runs anything:
            the build reads the engine's from the runtime configuration in its _framework/dotnet.js and refuses,
            naming both, when they differ or the engine names none. Without --engine the build first publishes this
            checkout's engine (puck assemble browser, admitted under the heavy lease and waiting at most --wait), so
            engine, bundle and worlds come from one tree.

            build.commit names the tree the worlds were read from: the HEAD commit of the git checkout holding the
            worlds directory, or "none" when no checkout holds it or its HEAD names no commit. build.dirty is true when
            git status reports a change to a file the build reads (a source, lock or .world.json document, or an asset
            file: modified, staged, deleted, untracked or ignored), and always with "none"; an ignored file the build
            never opens, such as a compiled world or a capture, does not count. A dirty tree is refused unless --allow-dirty is given.
            The world schema bundle's own x-puck.commit names the build of the generator that wrote it, as provenance.

            Writes <tree>/<channel>/manifest.json, <tree>/builds/<commit>/manifest.json (an immutable copy), and every
            referenced object under <tree>/objects/sha256/<hex[0..2]>/<hex64> — objects already present (by hash) are
            left untouched. A DirectoryReleaseSource-shaped reader and `puck channel serve`/`puck official verify` all
            read this tree as-is.

            Exit codes: 0 wrote the tree, 1 the engine's publish failed, 2 the build refused or a path was unreadable
            or unwritable.
            """);

        command.SetAction(action: parseResult => Run(
            allowDirty: parseResult.GetValue(option: allowDirtyOption),
            channel: parseResult.GetRequiredValue(option: channelOption),
            engineDirectory: parseResult.GetValue(option: engineOption),
            treeRoot: parseResult.GetRequiredValue(option: treeOption),
            waitSeconds: parseResult.GetValue(option: waitOption),
            worlds: parseResult.GetRequiredValue(option: worldsOption)
        ));

        return command;
    }
}
