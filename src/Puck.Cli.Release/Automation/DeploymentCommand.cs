using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Puck.Assets;
using Puck.Storage;
using Puck.World;
using Puck.World.Server;

namespace Puck.Cli.Automation;

/// <summary><c>puck deployment</c>: prepares, deploys, rolls back, inspects and recovers a hosted-world deployment group
/// through an installed release host (<see cref="WorldReleaseHost"/>), and qualifies and rehearses a release pair offline.
/// Only the subcommands that drive a host take <c>--host</c>.</summary>
public static class DeploymentCommand {
    public static int Prepare(string packageDirectory, string siloPath, string? outputPath, string label, string sourceRevision, string engine, string persistenceContract, string peerProtocolContract) {
        if (!Directory.Exists(path: packageDirectory)) {
            throw new DirectoryNotFoundException(message: packageDirectory);
        }
        if (!WorldSiloDefinitionSerialization.TryLoadFile(
            siloPath,
            out var silo,
            out var siloReason
        )) {
            throw new InvalidDataException(message: siloReason);
        }
        if (silo!.Worlds.Count == 0) {
            throw new InvalidDataException(message: "release preparation requires a non-empty silo world inventory");
        }
        var packageRoot = Path.GetFullPath(path: packageDirectory).TrimEnd(trimChar: Path.DirectorySeparatorChar);
        var destination = Path.GetFullPath(path: (outputPath ?? Path.Combine(
            path1: packageRoot,
            path2: "release.json"
        )));
        var destinationInsidePackage = (destination.StartsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: (packageRoot + Path.DirectorySeparatorChar)
        ) || string.Equals(
            a: destination,
            b: packageRoot,
            comparisonType: StringComparison.OrdinalIgnoreCase
        ));

        if (string.Equals(
            a: destination,
            b: packageRoot,
            comparisonType: StringComparison.OrdinalIgnoreCase
        )) {
            throw new InvalidDataException(message: "release manifest output must be a file path");
        }
        if (
            File.Exists(path: destination) &&
            destinationInsidePackage &&
            !IsReleaseManifest(path: destination)
        ) {
            throw new InvalidDataException(message: $"refusing to overwrite an existing non-release package file '{destination}'");
        }
        var machines = CliWorldVocabulary.EnsureInstalled();
        var definitions = new SortedDictionary<string, string>(comparer: StringComparer.Ordinal);
        var definitionFiles = new SortedDictionary<string, string>(comparer: StringComparer.Ordinal);
        var artifacts = new SortedDictionary<string, string>(comparer: StringComparer.Ordinal);
        var definitionPaths = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        // A composed definition validates beside the directory its silo resolves every hosted document's relative paths
        // beside (WorldSiloDefinition.DocumentDirectory, resolved as WorldSiloHost resolves it): the asset layout the
        // documents run in, which holds the patches, scores, sample sets and machine content they name. The package
        // carries only the documents and release artifacts, so its own directory is never that layout; a silo naming no
        // directory refuses a relative path here exactly as it would at activation.
        var documentDirectory = silo.ResolveDocumentDirectory();

        foreach (var row in silo.Worlds.OrderBy(keySelector: static row => row.Owner).ThenBy(
            static row => row.World.ToString(),
            StringComparer.Ordinal
        )) {
            var definitionPath = FindComposedDefinition(
                packageDirectory: packageRoot,
                worldName: row.World.ToString()
            );
            var relative = Puck.Abstractions.PuckPaths.Relative(path: definitionPath, relativeTo: packageRoot);

            if (!WorldDefinitionLoader.TryReadPublishable(
                catalog: machines,
                definition: out var definition,
                documentDirectory: documentDirectory,
                json: File.ReadAllText(path: definitionPath),
                reason: out var definitionReason,
                sourceName: definitionPath
            )) {
                throw new InvalidDataException(message: $"composed definition '{relative}' is invalid: {definitionReason}");
            }
            var canonical = WorldDefinitionSerialization.Serialize(definition: definition);

            if (!canonical.AsSpan().SequenceEqual(other: File.ReadAllBytes(path: definitionPath))) {
                throw new InvalidDataException(message: $"definition '{relative}' is not a canonical composed world output; run 'puck assemble worlds --hosted' first");
            }
            var identity = row.RootKey;

            if (!definitions.TryAdd(
                key: identity,
                value: ContentPin.Compute(content: canonical).ToString()
            )) {
                throw new InvalidDataException(message: $"release definition identity '{identity}' is duplicated");
            }
            definitionFiles.Add(
                key: identity,
                value: relative
            );
            definitionPaths.Add(item: Path.GetFullPath(path: definitionPath));
        }
        foreach (var path in Directory.EnumerateFiles(
            path: packageRoot,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        )) {
            var fullPath = Path.GetFullPath(path: path);

            if (
                destinationInsidePackage &&
                string.Equals(
                a: fullPath,
                b: destination,
                comparisonType: StringComparison.OrdinalIgnoreCase
            )
            ) {
                continue;
            }
            var relative = Puck.Abstractions.PuckPaths.Relative(path: path, relativeTo: packageDirectory);

            if (definitionPaths.Contains(item: fullPath)) {
                continue;
            }
            artifacts[relative] = ContentPin.OfFile(path: path).ToString();
        }
        var manifest = new WorldReleaseManifest {
            Artifacts = artifacts,
            CoordinatorContract = WorldReleaseManifest.CurrentCoordinatorContract,
            DefinitionFiles = definitionFiles,
            Definitions = definitions,
            Engine = engine,
            Label = label,
            PeerProtocolContract = peerProtocolContract,
            PersistenceContract = persistenceContract,
            SourceRevision = sourceRevision,
        };

        if (!WorldReleaseManifest.TryVerify(
            manifest: manifest,
            packageDirectory: packageDirectory,
            reason: out var manifestReason
        )) {
            throw new InvalidDataException(message: manifestReason);
        }
        Directory.CreateDirectory(path: Path.GetDirectoryName(path: destination)!);
        File.WriteAllBytes(
            destination,
            WorldReleaseManifest.Canonicalize(manifest: manifest)
        );
        Console.WriteLine(value: $"Prepared release {manifest.Identity} ({manifest.Label}) with {definitions.Count} definitions and {artifacts.Count} artifacts.");
        return 0;
    }

    // A durable operation that fails or is cancelled leaves a record behind, so its refusal also says where to look.
    // CliExit maps the exception to the exit code; this adds the hint, and says why a cancellation stopped the operation:
    // the caller's, or one the host's cancellation names itself (a lost controller lease). A cancellation neither the
    // caller nor the host explains is a defect in the release path, so its stack is printed to show where it began.
    private static async Task<int> WithRecoveryHintAsync(Func<Task<int>> action, CancellationToken cancellationToken) {
        const string Hint = "Run 'puck deployment status' to inspect the durable result; use 'puck deployment resume' if an operation is unfinished.";

        try {
            return await action().ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException error) {
            if (cancellationToken.IsCancellationRequested) {
                Console.Error.WriteLine(value: "The release operation stopped because its caller cancelled it (an interrupt or termination request).");
            } else if ((error.Message == new OperationCanceledException().Message) || (error.Message == new TaskCanceledException().Message)) {
                Console.Error.WriteLine(value: $"The release operation was cancelled without a reason; the cancellation began at:{Environment.NewLine}{error}");
            }
            Console.Error.WriteLine(value: Hint);

            throw;
        } catch (Exception error) {
            throw new InvalidOperationException(
                innerException: error,
                message: $"{error.Message} {Hint}"
            );
        }
    }
    private static string FindComposedDefinition(string packageDirectory, string worldName) {
        var candidates = Directory.EnumerateFiles(
            path: packageDirectory,
            searchOption: SearchOption.AllDirectories,
            searchPattern: ("*" + WorldDocumentName.DocumentSuffix)
        )
            .Where(predicate: path => string.Equals(
            a: WorldDocumentName.OfDocumentFile(path: Path.GetFileName(path: path)),
            b: worldName,
            comparisonType: StringComparison.Ordinal
        ))
            .ToArray();

        if (candidates.Length == 0) {
            throw new InvalidDataException(message: $"silo world '{worldName}' has no composed .world.json package output");
        }
        if (candidates.Length > 1) {
            throw new InvalidDataException(message: $"silo world '{worldName}' maps to multiple composed package outputs");
        }
        return Path.GetFullPath(path: candidates[0]);
    }
    private static bool IsReleaseManifest(string path) {
        try {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path: path));

            return (
                (document.RootElement.ValueKind == JsonValueKind.Object) &&
                document.RootElement.TryGetProperty(
                propertyName: "schema",
                value: out var schema
            ) &&
                string.Equals(
                a: schema.GetString(),
                b: WorldReleaseManifest.CurrentSchema,
                comparisonType: StringComparison.Ordinal
            )
            );
        } catch (JsonException) {
            return false;
        }
    }
    private static string NextAction(WorldReleaseGroupRecord record) => record.PendingPhase switch {
        WorldReleaseOperationPhase.Prepare => "Resume the pending operation; preparation has not drained the source.",
        WorldReleaseOperationPhase.Drain => "Resume drain and protected-root capture. Keep the source available for a failed-save retry.",
        WorldReleaseOperationPhase.Activate or WorldReleaseOperationPhase.Verify => "Resume the pending operation and verify the private candidate.",
        WorldReleaseOperationPhase.Recover => "Resume source recovery from the protected roots. Keep admission closed.",
        WorldReleaseOperationPhase.RecoverActivate => "Resume the restored source's private activation and admission publication.",
        WorldReleaseOperationPhase.Commit when (record.Admission == WorldReleaseAdmissionState.Closed) => "Resume the committed target and its admission publication. The pre-deployment save is no longer an automatic fallback.",
        _ when ((record.ActiveRelease is not null) && (record.Admission == WorldReleaseAdmissionState.Closed)) => "Resume the active release under fresh authority fences and publish its admission.",
        _ when record.RollbackEligible => "Roll back to the retained previous release, or accept this one: finalize the rollback window, or deploy the next release, which closes it.",
        WorldReleaseOperationPhase.Commit => "The release is admitted; deploying the next release accepts it.",
        _ when (record.ActiveRelease is null) => "Prepare the first managed deployment.",
        _ => "Prepare the next release."
    };
    private static async Task<int> StatusAsync(string? path, bool json, string? host, CancellationToken cancellationToken) {
        WorldReleaseGroupRecord record;

        if (path is not null) {
            record = WorldReleaseGroupStore.DeserializeValidated(bytes: await File.ReadAllBytesAsync(
                Path.GetFullPath(path: path),
                cancellationToken
            ));
        } else {
            var snapshot = await WorldReleaseHost.Select(name: host).ReadWorldReleaseStatusAsync(cancellationToken: cancellationToken);

            if (snapshot is null) {
                return CliExit.Refuse(
                    verb: "deployment status",
                    what: "the configured world deployment",
                    why: "it has no managed release record; establish its release identity before a managed deployment"
                );
            }
            record = snapshot.Value.Record;
        }
        var action = NextAction(record: record);

        if (json) {
            var options = new JsonSerializerOptions { NewLine = "\n", WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            var document = JsonSerializer.SerializeToNode(
                options: options,
                value: record
            )!.AsObject();

            document["nextAction"] = action;
            Console.WriteLine(value: document.ToJsonString(options: options));
        } else {
            Console.WriteLine(value: $"Group: {record.DeploymentGroup}");
            Console.WriteLine(value: $"Active: {(record.ActiveRelease ?? "none (first deployment)")}");
            Console.WriteLine(value: $"Previous: {(record.PreviousRelease ?? "none")}");
            Console.WriteLine(value: $"Admission: {record.Admission}");
            Console.WriteLine(value: $"Rollback: {(record.RollbackEligible
                ? "eligible"
                : "unavailable")}");
            Console.WriteLine(value: $"Operation: {(record.PendingOperationId?.ToString(format: "D") ?? "none")}");
            Console.WriteLine(value: $"Phase: {(record.PendingPhase?.ToString() ?? "idle")}");
            if (record.RestorePoint is { } point) { Console.WriteLine(value: $"Intentional rewind: {point.PointId:D} ({point.Identity})"); }
            Console.WriteLine(value: $"Protected worlds: {record.RecoveryRoots.Count}; retained operations: {record.History.Count}");
            if (record.PendingFailure is { } failure) { Console.WriteLine(value: $"Failure: {failure}"); }
            Console.WriteLine(value: $"Next: {action}");
        }
        return 0;
    }
    // The stable ID of a durable operation: repeating a command with the same ID resumes that operation rather than
    // starting another.
    private static Option<Guid?> Operation() => new("--operation") { Description = "A stable operation ID; repeating the same target with it resumes its pending operation." };

    // The installed release host a subcommand drives, on the subcommands that drive one.
    private static Option<string?> Host() => new(name: "--host") { Description = "Installed release host key; defaults to the single installed host." };

    /// <summary>Creates the <c>deployment</c> verb; <paramref name="clock"/> bounds its leases and qualification
    /// runs.</summary>
    /// <param name="clock">The CLI host's clock.</param>
    /// <param name="engines">What runs <c>qualify</c>'s legs' installed engines, or <see langword="null"/> to run them as
    /// processes.</param>
    /// <returns>The verb.</returns>
    public static Command Create(TimeProvider clock, IWorldReleaseQualificationEngines? engines = null) {
        var exercise = WorldReleaseExerciseCommand.Create();

        // A qualification leg's own program, which a packaged engine runs over its fixture; no operator runs it.
        exercise.Hidden = true;
        return new Command(
            description: "Prepare, deploy, roll back, inspect and recover a hosted-world deployment group through an installed release host.",
            name: "deployment"
        ) { PrepareCommand(), StatusCommand(), FinalizeCommand(clock: clock), QualifyCommand(clock: clock, engines: engines), ResumeCommand(clock: clock), DeployCommand(clock: clock), RollbackCommand(clock: clock), CheckpointCommand(clock: clock), RestoreCommand(clock: clock), exercise, WorldReleaseRehearsal.Create(clock: clock) };
    }
    private static Command PrepareCommand() {
        var package = new Argument<string>(name: "package-directory") { Description = "Package directory containing composed worlds and release artifacts." };
        var silo = new Option<string>("--silo") { Description = "Validated silo configuration whose owner/world rows name the composed definitions; each definition validates beside its documentDirectory, the asset layout it runs in.", Required = true };
        var output = CliOptions.Output(description: "The manifest file to write; absent, release.json in the package directory.");
        var label = new Option<string>("--label") { Description = "The release's human-readable label.", Required = true };
        var revision = new Option<string>("--source-revision") { Description = "The full source commit the release was built from.", Required = true };
        var engine = new Option<string>("--engine") { Description = "The payload identity (sha256/<hex>) of the host release that runs the release, as its signed manifest names it.", Required = true };
        var persistence = new Option<string>("--persistence-contract") { Description = "The persistence contract the release reads and writes, such as puck.world.persistence.v1.", Required = true };
        var peer = new Option<string>("--peer-protocol-contract") { Description = "The peer protocol contract the release speaks, such as puck.world.peer.v1.", Required = true };
        var prepare = new Command(
            description: "Create and verify an immutable hosted-world release manifest.",
            name: "prepare"
        ) { package, silo, output, label, revision, engine, persistence, peer };

        prepare.SetAction(action: parse => Prepare(
            packageDirectory: Path.GetFullPath(path: parse.GetRequiredValue(argument: package)),
            siloPath: Path.GetFullPath(path: parse.GetRequiredValue(option: silo)),
            outputPath: parse.GetValue(option: output),
            label: parse.GetRequiredValue(option: label),
            sourceRevision: parse.GetRequiredValue(option: revision),
            engine: parse.GetRequiredValue(option: engine),
            persistenceContract: parse.GetRequiredValue(option: persistence),
            peerProtocolContract: parse.GetRequiredValue(option: peer)
        ));
        return prepare;
    }
    private static Command StatusCommand() {
        var host = Host();
        var status = new Command(
            description: "Inspect the selected release host's world deployment, or a saved deployment-group file.",
            name: "status"
        );
        var statusPath = new Argument<string?>(name: "group-file") { Arity = ArgumentArity.ZeroOrOne, Description = "A saved deployment-group record to read instead of the configured deployment." };
        var json = CliOptions.Json(description: "Write the full validated state, with named phases and the next operator action, as JSON.");

        status.Arguments.Add(item: statusPath);
        status.Options.Add(item: json);
        status.Options.Add(item: host);
        status.SetAction(action: (parse, cancellationToken) => StatusAsync(
            parse.GetValue(argument: statusPath),
            parse.GetValue(option: json),
            parse.GetValue(option: host),
            cancellationToken
        ));
        return status;
    }
    private static Command FinalizeCommand(TimeProvider clock) {
        var host = Host();
        var finalize = new Command(
            description: "Close the admitted release's rollback window, retaining recovery history and artifacts.",
            name: "finalize"
        ) { host };

        finalize.SetAction(action: (parse, token) => WithRecoveryHintAsync(
            action: async () => {
                var finalized = await WorldReleaseHost.Select(name: parse.GetValue(option: host)).FinalizeWorldReleaseAsync(
                    cancellationToken: token,
                    clock: clock
                ).ConfigureAwait(continueOnCapturedContext: false);

                Console.WriteLine(value: $"Finalized {finalized.Record.ActiveRelease}. The previous release is no longer eligible for ordinary rollback; recovery history and artifacts are retained.");
                return CliExit.Success;
            },
            cancellationToken: token
        ));
        return finalize;
    }
    private static Command QualifyCommand(TimeProvider clock, IWorldReleaseQualificationEngines? engines) {
        var sourceManifest = new Argument<string>(name: "source-manifest") { Description = "The release.json of the release being left." };
        var targetManifest = new Argument<string>(name: "target-manifest") { Description = "The release.json of the release being entered." };
        var fixture = new Argument<string>(name: "fixture-directory") { Description = "The offline fixture whose saved worlds each leg imports." };
        var sourceEngine = new Option<string>("--source-engine") { Description = "The install root holding the source release's host release (puck assemble host, installed from its channel).", Required = true };
        var targetEngine = new Option<string>("--target-engine") { Description = "The install root holding the target release's host release.", Required = true };
        var evidenceDirectory = CliOptions.Output(
            description: "The directory that retains the isolated legs and their qualification evidence.",
            required: true
        );
        var qualificationSteps = CliOptions.Count(defaultValue: 60, description: "Exact continuation steps per packaged leg (1–1024).", maximum: 1024, minimum: 1, name: "--steps");
        var assetLayout = new Option<string?>("--document-directory") { Description = "The local copy of the asset layout the hosting silo resolves its documents' relative paths beside (its documentDirectory); the metadata transition decodes the fixture's saved definitions against it. Omit for documents that author no relative paths." };
        var qualify = new Command(
            description: "Exercise exact packaged releases in both directions against an offline fixture.",
            name: "qualify"
        ) {
            sourceManifest, targetManifest, fixture, sourceEngine, targetEngine, evidenceDirectory, qualificationSteps, assetLayout,
        };

        qualify.Detail(detail: """
            Exit codes: 0 the pair qualified and its receipt is under --output; 1 the pair was exercised and a leg failed
            its claim (a packaged engine exited nonzero or overran its limit, a report was incomplete, or two imports
            disagreed); 2 a refusal (unreadable manifests, an unsupported pair, an unmarked or mismatched fixture, an
            install that does not hold the release's engine, or an engine that cannot start).
            """);

        qualify.SetAction(action: async (parse, token) => {
            var sourcePath = Path.GetFullPath(path: parse.GetRequiredValue(argument: sourceManifest));
            var targetPath = Path.GetFullPath(path: parse.GetRequiredValue(argument: targetManifest));
            var source = (JsonSerializer.Deserialize<WorldReleaseManifest>(ConfinedFile.ReadAllBytes(
                maximumBytes: (1024 * 1024),
                path: sourcePath
            )) ?? throw new InvalidDataException(message: "missing source manifest"));
            var target = (JsonSerializer.Deserialize<WorldReleaseManifest>(ConfinedFile.ReadAllBytes(
                maximumBytes: (1024 * 1024),
                path: targetPath
            )) ?? throw new InvalidDataException(message: "missing target manifest"));

            if (!WorldReleaseTransitionPolicy.TryPrepare(
                changes: out var changes,
                reason: out var reason,
                source: source,
                target: target
            )) { throw new InvalidDataException(message: reason); }
            var evidence = Path.GetFullPath(path: parse.GetRequiredValue(option: evidenceDirectory));
            var services = new ServiceCollection();

            Puck.Storage.DependencyInjection.PuckStorageServiceRegistration.AddCore(services: services);
            using var provider = services.BuildServiceProvider();
            WorldReleaseArchive? archive = null;

            if (changes.Count != 0) {
                archive = new(
                    provider.GetRequiredService<IObjectBlobStore>(),
                    new DirectoryObjectStorageTarget(Path.Combine(
                        path1: evidence,
                        path2: "packages",
                        path3: Guid.NewGuid().ToString(format: "N")
                    )),
                    Guid.NewGuid()
                );
                await archive.SaveAsync(
                    source,
                    Path.GetDirectoryName(path: sourcePath)!,
                    token
                ).ConfigureAwait(continueOnCapturedContext: false);
                await archive.SaveAsync(
                    target,
                    Path.GetDirectoryName(path: targetPath)!,
                    token
                ).ConfigureAwait(continueOnCapturedContext: false);
            }
            var runner = new WorldReleaseQualificationRunner(
                Path.GetFullPath(path: parse.GetRequiredValue(argument: fixture)),
                evidence,
                Path.GetFullPath(path: parse.GetRequiredValue(option: sourceEngine)),
                Path.GetFullPath(path: parse.GetRequiredValue(option: targetEngine)),
                parse.GetValue(option: qualificationSteps),
                archive,
                clock,
                engines,
                ((parse.GetValue(option: assetLayout) is { } layout)
                    ? Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: layout))
                    : null
                )
            );
            var result = await runner.RunAsync(
                cancellationToken: token,
                source: source,
                target: target
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (result.Failure is { } failure) {
                Console.Error.WriteLine(value: $"puck deployment qualify: the pair did not qualify: {failure}");

                return CliExit.Failed;
            }

            return CliExit.Success;
        });
        return qualify;
    }
    private static Command ResumeCommand(TimeProvider clock) {
        var host = Host();
        var resume = new Command(
            description: "Resume the configured group's durable operation using its retained release inputs.",
            name: "resume"
        ) { host };

        resume.SetAction(action: (parse, token) => WithRecoveryHintAsync(
            action: async () => {
                var result = await WorldReleaseHost.Select(name: parse.GetValue(option: host)).ResumeWorldReleaseAsync(
                    cancellationToken: token,
                    clock: clock
                ).ConfigureAwait(continueOnCapturedContext: false);

                Console.WriteLine(value: result.Detail);
                return ((result.Completed && !result.SourceRecovered)
                    ? CliExit.Success
                    : CliExit.Failed
                );
            },
            cancellationToken: token
        ));
        return resume;
    }
    private static Command DeployCommand(TimeProvider clock) {
        var host = Host();
        var deployPackage = new Argument<string>(name: "package-directory") { Description = "The prepared package: composed worlds, artifacts, and their release.json." };
        var deployOperation = Operation();
        var deploy = new Command(
            description: "Export current state, qualify, and deploy an exact package while preserving authoritative progress.",
            name: "deploy"
        ) { deployPackage, deployOperation, host };

        deploy.SetAction(action: (parse, token) => WithRecoveryHintAsync(
            action: async () => {
                var result = await WorldReleaseHost.Select(name: parse.GetValue(option: host)).DeployWorldReleaseAsync(
                    parse.GetRequiredValue(argument: deployPackage),
                    parse.GetValue(option: deployOperation),
                    clock,
                    token
                ).ConfigureAwait(continueOnCapturedContext: false);

                Console.WriteLine(value: result.Detail);
                return ((result.Completed && !result.SourceRecovered)
                    ? CliExit.Success
                    : CliExit.Failed
                );
            },
            cancellationToken: token
        ));
        return deploy;
    }
    private static Command RollbackCommand(TimeProvider clock) {
        var host = Host();
        var rollbackOperation = Operation();
        var rollback = new Command(
            description: "Return to the retained previous release using current player progress.",
            name: "rollback"
        ) { rollbackOperation, host };

        rollback.SetAction(action: (parse, token) => WithRecoveryHintAsync(
            action: async () => {
                var result = await WorldReleaseHost.Select(name: parse.GetValue(option: host)).RollbackWorldReleaseAsync(
                    parse.GetValue(option: rollbackOperation),
                    clock,
                    token
                ).ConfigureAwait(continueOnCapturedContext: false);

                Console.WriteLine(value: result.Detail);
                return ((result.Completed && !result.SourceRecovered)
                    ? CliExit.Success
                    : CliExit.Failed
                );
            },
            cancellationToken: token
        ));
        return rollback;
    }
    private static Command CheckpointCommand(TimeProvider clock) {
        var host = Host();
        var checkpointId = new Option<Guid?>("--request") { Description = "Stable recovery-point request ID for retrying an interrupted capture." };
        var checkpoint = new Command(
            description: "Retain a coherent closed-group recovery point without stopping gameplay.",
            name: "checkpoint"
        ) { checkpointId, host };

        checkpoint.SetAction(action: async (parse, token) => {
            var point = await WorldReleaseHost.Select(name: parse.GetValue(option: host)).CaptureWorldReleasePointAsync(
                clock: clock,
                requestId: (parse.GetValue(option: checkpointId) ?? Guid.NewGuid()),
                token: token
            ).ConfigureAwait(continueOnCapturedContext: false);

            Console.WriteLine(value: JsonSerializer.Serialize(
                point,
                new JsonSerializerOptions { NewLine = "\n", WriteIndented = true }
            ));
            Console.WriteLine(value: $"Recovery point: {point.RequestId:D}; identity: {point.Identity}");
            return CliExit.Success;
        });
        return checkpoint;
    }
    private static Command RestoreCommand(TimeProvider clock) {
        var host = Host();
        var restorePoint = new Argument<Guid>(name: "recovery-point") { Description = "The recovery point's request ID, as deployment checkpoint printed it." };
        var restoreOperation = Operation();
        var discardProgress = new Option<bool>("--discard-progress") { Description = "Explicitly acknowledge discarding this entire group's progress after the selected point." };
        var restore = new Command(
            description: "Preview a recovery point, or explicitly rewind the complete deployment group.",
            name: "restore"
        ) { restorePoint, restoreOperation, discardProgress, host };

        restore.SetAction(action: (parse, token) => WithRecoveryHintAsync(
            action: async () => {
                var result = await WorldReleaseHost.Select(name: parse.GetValue(option: host)).RestoreWorldReleaseAsync(
                    parse.GetRequiredValue(argument: restorePoint),
                    parse.GetValue(option: restoreOperation),
                    parse.GetValue(option: discardProgress),
                    clock,
                    token
                ).ConfigureAwait(continueOnCapturedContext: false);

                Console.WriteLine(value: result.Detail);
                return ((!parse.GetValue(option: discardProgress) || (result.Completed && !result.SourceRecovered))
                    ? CliExit.Success
                    : CliExit.Failed
                );
            },
            cancellationToken: token
        ));
        return restore;
    }
}
