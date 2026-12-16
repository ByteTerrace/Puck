using System.Security.Cryptography;
using System.Text.Json;
using Puck.Assets.Documents;
using Puck.Launcher.Release;
using Puck.World;

namespace Puck.Cli.Canary;

// A stub-shaped leg's runner: it never launches Puck.World.dll from the shared build path CanaryCommand's other
// legs depend on. Each leg gets its own disposable <run>/install/ tree (stub.json, current,
// versions/<v>/...), a leg-private release-source directory signed by a throwaway root/issuing/subject chain
// verified by the ordinary release verifier. It observes installation, activation and successive stub launches,
// concatenating their transcripts before the shared assertion engine runs — so leg.expect authors over the
// combined proof exactly like every other leg's single-process transcript.
public static partial class CanaryCommand {
    // A version label that is not strictly greater is refused by AttestationReleaseVerifier's own version-
    // monotonicity check; both legs stage this as the pre-existing baseline before either boot runs.
    private const string StubBaselineVersion = "1.0.0";
    private const string StubReleaseVersion = "2.0.0";
    private const string StubReleaseChannel = "development";
    private const string StubAppId = "puck.world";

    private static CanaryLegRun RunStubLeg(CanaryManifest manifest, bool discriminating, string worldArtifact, string stubArtifact, CanaryBudget budget) {
        try {
            return (discriminating
                ? RunStubDiscriminatingLegCore(
                    budget: budget,
                    manifest: manifest,
                    stubArtifact: stubArtifact,
                    worldArtifact: worldArtifact
                )
                : RunStubPositiveLegCore(
                    budget: budget,
                    manifest: manifest,
                    stubArtifact: stubArtifact,
                    worldArtifact: worldArtifact
                )
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException)) {
            var leg = (discriminating
                ? manifest.Discriminating
                : manifest.Positive
            );

            return CanaryLegRun.InfrastructureFailure(
                leg: leg,
                runDirectory: "not-created",
                reason: exception.Message.ReplaceLineEndings(replacementText: " ")
            );
        }
    }
    private static CanaryLegRun RunStubPositiveLegCore(CanaryManifest manifest, string worldArtifact, string stubArtifact, CanaryBudget budget) =>
        RunInstalledLeg(manifest, worldArtifact, stubArtifact, budget, broken: false);
    private static CanaryLegRun RunStubDiscriminatingLegCore(CanaryManifest manifest, string worldArtifact, string stubArtifact, CanaryBudget budget) =>
        RunInstalledLeg(manifest, worldArtifact, stubArtifact, budget, broken: true);
    private static CanaryLegRun RunInstalledLeg(CanaryManifest manifest, string worldArtifact, string stubArtifact, CanaryBudget budget, bool broken) {
        var leg = (broken ? manifest.Discriminating : manifest.Positive);
        var run = CreateRunDirectory(id: manifest.Id, leg: leg.Name);
        var install = Path.Combine(path1: run, path2: "install");
        var source = Path.Combine(path1: run, path2: "release");
        var payload = Path.Combine(path1: run, path2: "payload");

        MaterializeStubInstall(installDirectory: install, stubArtifact: stubArtifact);
        CliFiles.CopyDirectory(destination: payload, source: Path.GetDirectoryName(path: worldArtifact)!);
        if (!Puck.Cli.Automation.ComposedWorlds.TryResolvePrimary(entry: out var entry, primary: leg.WorldPath, reason: out var reason)) {
            throw new IOException(message: $"the stub leg's world {leg.WorldPath} {reason}");
        }
        var authored = Path.GetDirectoryName(path: entry)!;
        // The installed world sits where the authored one does, under worlds/<package directory>, and its prepared
        // document carries the entry's own name, so the leg boots whichever world its manifest names.
        var prepared = Path.Combine(path1: payload, path2: "worlds", path3: Path.GetFileName(path: authored));
        var document = WorldDocumentName.DocumentFile(name: WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: entry)));

        // The world's package directory is copied with its siblings, the packages a relative import such as
        // ../standard reaches, so the installed world resolves every import and asset it names.
        CliFiles.CopyDirectory(destination: Path.GetDirectoryName(path: prepared)!, source: Path.GetDirectoryName(path: authored)!);
        if (Puck.Cli.Assemble.WorldAssembly.AssembleHosted(entry: leg.WorldPath, folder: prepared) != 0) {
            throw new IOException(message: "assembling the hosted documents failed for the stub release payload");
        }
        using var key = ECDsa.Create(curve: ECCurve.NamedCurves.nistP256);
        var first = PublishRelease(key: key, payloadDirectory: payload, releaseDirectory: source, sequence: 1, version: StubBaselineVersion);

        WriteSelfUpdateConfigFile(cacheRoot: install, path: Path.Combine(path1: run, path2: "update-config.json"), releaseDirectory: source, trustAnchor: first);
        var options = new UpdateOptions(StubAppId, StubReleaseChannel, install, first, "0.0.0");
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        Puck.Launcher.LauncherServiceRegistration.AddSelfUpdate(services, options, new DirectoryReleaseSource(root: source));
        using (var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services: services)) {
            var updater = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<UpdateService>(provider: provider);
            var applied = updater.ApplyAsync(DateTimeOffset.UtcNow, budget.Cancellation).GetAwaiter().GetResult();

            if (!applied.Applied) { throw new IOException(message: applied.Detail); }
            File.WriteAllText(Path.Combine(path1: run, path2: "initial-install.log"), applied.Detail);
        }
        if (broken) { File.Delete(path: Path.Combine(path1: payload, path2: Puck.Confinement.InstallLayout.ExecutableFileName(name: "Puck.World"))); }
        _ = PublishRelease(key: key, payloadDirectory: payload, releaseDirectory: source, sequence: 2, version: StubReleaseVersion);
        var stub = Path.Combine(path1: install, path2: Puck.Confinement.InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub"));

        WorldLaunchRequest Arguments(string version, string state) => new(Artifact: stub, Step: "canary") {
            Arguments = ["--update-config-file", Path.Combine(path1: run, path2: "update-config.json")],
            Executable = stub,
            ExitAfterSeconds = manifest.TimeoutSeconds,
            StateDirectory = Path.Combine(path1: run, path2: state),
            World = Path.Combine(install, "versions", version, "worlds", Path.GetFileName(path: authored), document),
        };
        var baseline = LaunchStub(Arguments(state: "state-baseline", version: StubBaselineVersion),
            (broken ? "update.check\nupdate.apply\nwire.errors\n" : ReadScriptWithSubstitution(leg: leg, runDirectory: run)), manifest, budget);

        File.WriteAllText(Path.Combine(path1: run, path2: "baseline-stdout.log"), baseline.Stdout);
        File.WriteAllText(Path.Combine(path1: run, path2: "baseline-stderr.log"), baseline.Stderr);
        CliProcessResult boot1;

        if (broken) {
            var failed = LaunchStub(Arguments(state: "state-broken", version: StubReleaseVersion), string.Empty, manifest, budget);

            boot1 = failed with { Stdout = (baseline.Stdout + failed.Stdout), Stderr = (baseline.Stderr + failed.Stderr) };
        } else {
            boot1 = baseline;
        }
        var boot2 = LaunchStub(Arguments(state: "state-final", version: (broken ? StubBaselineVersion : StubReleaseVersion)),
            "update.status\nworld.status\nwire.errors\n", manifest, budget);

        WriteLegConfirmationFixtures(installDirectory: install, runDirectory: run);
        return BuildStubLegRun(boot1: boot1, boot2: boot2, invariants: [
            new(Detail: $"baseline installed through UpdateService and booted: exit {baseline.ExitCode}", Passed: (!baseline.TimedOut && (baseline.ExitCode == 0))),
            new(Detail: $"final stub boot exited {boot2.ExitCode}", Passed: (!boot2.TimedOut && (boot2.ExitCode == 0))),
            new(Detail: "the selected application recorded its startup health", Passed: StartupProven(installDirectory: install))
        ], leg: leg, runDirectory: run);
    }
    private static CanaryLegRun BuildStubLegRun(CliProcessResult boot1, CliProcessResult boot2, IReadOnlyList<CanaryAssertionResult> invariants, CanaryLeg leg, string runDirectory) {
        File.WriteAllText(
            contents: boot1.Stdout,
            path: Path.Combine(
                path1: runDirectory,
                path2: "boot1-stdout.log"
            )
        );
        File.WriteAllText(
            contents: boot1.Stderr,
            path: Path.Combine(
                path1: runDirectory,
                path2: "boot1-stderr.log"
            )
        );
        File.WriteAllText(
            contents: boot2.Stdout,
            path: Path.Combine(
                path1: runDirectory,
                path2: "boot2-stdout.log"
            )
        );
        File.WriteAllText(
            contents: boot2.Stderr,
            path: Path.Combine(
                path1: runDirectory,
                path2: "boot2-stderr.log"
            )
        );

        var transcript = new CanaryTranscript(
            RunDirectory: runDirectory,
            Stderr: [.. CliText.Lines(text: boot1.Stderr), .. CliText.Lines(text: boot2.Stderr)],
            Stdout: [.. CliText.Lines(text: boot1.Stdout), .. CliText.Lines(text: boot2.Stdout)]
        );

        return new CanaryLegRun(
            Assertions: CanaryAssertions.Evaluate(
                leg: leg,
                primaryTranscript: transcript
            ),
            AuthorityEndpoint: string.Empty,
            AuthorityTranscripts: ImmutableEmptyAuthorityTranscripts,
            ExitCode: boot2.ExitCode,
            InfrastructureError: null,
            Invariants: invariants,
            Leg: leg,
            RunDirectory: runDirectory,
            TimedOut: (boot1.TimedOut || boot2.TimedOut),
            Transcript: transcript
        );
    }
    // Every stub boot ends the World it launches the way every other leg does: the runner's quit follows the boot's
    // input, and --exit-after-seconds at the leg's own timeout stops a World this runner can no longer kill.
    private static CliProcessResult LaunchStub(WorldLaunchRequest request, string input, CanaryManifest manifest, CanaryBudget budget) {
        using var launch = WorldLaunch.Admit(cancellationToken: budget.Cancellation, request: request);

        var result = launch.Run(
            cancellationToken: budget.Cancellation,
            input: (input + RunnerQuit),
            timeout: TimeSpan.FromSeconds(value: manifest.TimeoutSeconds)
        );

        budget.Tally.StubLaunched(result: result);

        return result;
    }
    private static string ReadScriptWithSubstitution(CanaryLeg leg, string runDirectory) {
        var input = File.ReadAllText(path: leg.ScriptPath)
            .Replace(
            oldValue: "{run}",
            newValue: runDirectory.Replace(
                newChar: '\\',
                oldChar: '/'
            ),
            comparisonType: StringComparison.Ordinal
        );

        return (input.EndsWith(value: '\n')
            ? input
            : (input + Environment.NewLine)
        );
    }
    // <installDirectory>/Puck.Launcher.Stub.exe reads stub.json, state/ and versions/ from its own directory
    // (AppContext.BaseDirectory) — the stub build output is copied here so nothing this leg does can touch the
    // artifact the other legs in this run share. The build log sits outside that output directory.
    private static void MaterializeStubInstall(string installDirectory, string stubArtifact) {
        var stubOutput = Path.GetDirectoryName(path: stubArtifact)!;

        CliFiles.CopyDirectory(destination: installDirectory, files: Directory.EnumerateFiles(path: stubOutput), source: stubOutput);
        File.WriteAllBytes(
            bytes: new Puck.Confinement.StubConfiguration(AppExecutableFileName: Puck.Confinement.InstallLayout.ExecutableFileName(name: "Puck.World"), MaxAttempts: 1).Serialize(),
            path: Path.Combine(
                path1: installDirectory,
                path2: Puck.Confinement.InstallLayout.StubConfigFileName
            )
        );
    }
    // Publish the entire prepared application. The ordinary stager alone creates versions/<version>.
    private static ReleaseTrustAnchor PublishRelease(string releaseDirectory, string payloadDirectory, string version, ECDsa key, ulong sequence) {
        File.WriteAllText(Path.Combine(path1: payloadDirectory, path2: "release-version.txt"), version);
        // The tree `puck channel publish` writes: the payload walked into the channel's unsigned manifest and its objects.
        var unsigned = new DirectoryReleaseSource(root: releaseDirectory).Publish(payloadDirectory, UpdateService.CurrentRid(), new ReleaseManifest(
            App: StubAppId,
            Channel: StubReleaseChannel,
            MinimumSupported: null,
            Notes: null,
            Payloads: [],
            Revoked: null,
            Rollout: new ReleaseRollout(Percent: 100),
            Schema: ReleaseManifest.CurrentSchema,
            Signature: null,
            StateGeneration: 0,
            Version: version
        ));
        var path = Path.Combine(path1: releaseDirectory, path2: StubReleaseChannel, path3: "manifest.json");
        var signed = ReleaseSigner.Sign(manifest: unsigned, root: key, sequence: sequence);

        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(signed.Manifest, DocumentJsonOptions.Shared));
        return signed.TrustAnchor;
    }
    private static void WriteSelfUpdateConfigFile(string cacheRoot, string path, string releaseDirectory, ReleaseTrustAnchor trustAnchor) => File.WriteAllText(
        contents: JsonSerializer.Serialize(value: new SelfUpdateConfigFile(
            CacheRoot: cacheRoot,
            Channel: StubReleaseChannel,
            ReleaseSourceDirectory: releaseDirectory,
            TrustAnchorAlgorithm: trustAnchor.Algorithm,
            TrustAnchorDomain: trustAnchor.Domain,
            TrustAnchorPublicKeySubjectPublicKeyInfoBase64: trustAnchor.PublicKeySubjectPublicKeyInfoBase64
        )),
        path: path
    );
    // The proof a puck.release.manifest.v1-shaped positive.expect can read without parsing any wire format: literal
    // expected-version fixtures beside a snapshot of the release record's current version after both boots, checked
    // through the shared filesDiffer assertion. Both fixtures are written into every leg's run directory
    // (regardless of which one that leg's own expect references) because RunSelected re-evaluates the POSITIVE
    // leg's assertions against the DISCRIMINATING leg's transcript to prove the positive observation turns red —
    // that comparison reads files from the discriminating leg's own run directory.
    private static void WriteLegConfirmationFixtures(string installDirectory, string runDirectory) {
        File.WriteAllText(
            contents: (Puck.Confinement.ReleasePolicy.ReadUnlocked(installRoot: installDirectory).Current ?? ""),
            path: Path.Combine(
                path1: runDirectory,
                path2: "current-after"
            )
        );
        File.WriteAllText(
            contents: StubBaselineVersion,
            path: Path.Combine(
                path1: runDirectory,
                path2: $"expected-{StubBaselineVersion}.txt"
            )
        );
        File.WriteAllText(
            contents: StubReleaseVersion,
            path: Path.Combine(
                path1: runDirectory,
                path2: $"expected-{StubReleaseVersion}.txt"
            )
        );
    }

    // The current version's startup proof is in the release record and no launch of its payload is still counted.
    private static bool StartupProven(string installDirectory) {
        var policy = Puck.Confinement.ReleasePolicy.ReadUnlocked(installRoot: installDirectory);

        return ((policy.Current is { } current) && policy.ProvenInstalls.Any(predicate: proof => (proof.Version == current)) &&
            policy.ProvenInstalls.Where(predicate: proof => (proof.Version == current)).All(predicate: proof => (policy.AttemptsFor(payloadPin: proof.PayloadPin) == 0)));
    }
}
