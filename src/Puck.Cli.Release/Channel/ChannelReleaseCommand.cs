using System.CommandLine;
using System.Globalization;
using Puck.Cli.Assemble;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel release</c>: the one command that makes a player release, on a person's machine and in the release
/// pipeline alike. It assembles the world for every platform a player release is made for from this checkout, writes them as
/// one release-source tree, checks that they are one release (<see cref="PlayerRelease"/>) and, given a key, signs
/// it.</summary>
public static class ChannelReleaseCommand {
    private const string Verb = "channel release";
    private const string TestChannel = "test";

    /// <summary>The player application's id.</summary>
    public const string App = "puck.world";

    /// <summary>Creates the <c>channel release</c> verb.</summary>
    /// <param name="clock">The CLI host's clock, which a cache fetch's wait runs on.</param>
    /// <returns>The verb.</returns>
    public static Command Create(TimeProvider clock) {
        var package = new Argument<string>(name: "package") { Description = "The world the release opens: an asset package folder such as worlds/official, or a source or document inside one." };
        var output = CliOptions.Output(description: "The release's folder: builds/<runtime>/ holds each platform's player folder (a rerun reuses its caches) and channel/ the release tree.", required: true);
        var test = new Option<bool>(name: "--test") { Description = $"Make a test release for your own machines: channel '{TestChannel}', signed by your own test key (created on first use beside your Puck folder), with the next version and sequence. `puck channel serve --lan` then serves it." };
        var channel = new Option<string?>(name: "--channel") { Description = $"The channel. Required without --test; with it, '{TestChannel}'." };
        var version = new Option<string?>(name: "--release-version") { Description = "The release's semantic version. Required without --test." };
        var sequence = CliOptions.OptionalCount(description: "The manifest's replay sequence, larger than every one this key signed before. Required to sign without --test, which counts minutes.", minimum: 1UL, name: "--sequence");
        var signingKey = new Option<string?>(name: "--signing-key") { Description = "The PKCS#8 root key file to sign with, created on first use. Absent without --test, the tree is left unsigned for `puck channel push`, which the release pipeline runs once it may reach the official key." };
        var extensions = new Option<string[]>(name: "--extension") { AllowMultipleArgumentsPerToken = true, Description = "An extension project to install beside the engine, such as src/Puck.World.Azure for a hosted authority's sign-in. Repeatable." };
        var signIn = new Option<string?>(name: "--sign-in") { Description = "The sign-in configuration of the deployment the release joins. Absent, the release still plays offline." };
        var noBake = new Option<bool>(name: "--no-bake") { Description = "Skip the baking boots, which need a GPU. The meshes then come from --caches, or a player's machine bakes what it needs." };
        var caches = new Option<string?>(name: "--caches") { Description = "With --no-bake: a channel store (an https URL or a directory) to take the mesh cache sets of this build's bake identity from. A missing set is a warning: the release ships without it." };
        var targets = new Option<string[]>(name: "--target") { AllowMultipleArgumentsPerToken = true, Description = "A device the build is checked for, as `puck assemble player --target` takes it. Repeatable." };
        var backends = new Option<string[]>(name: "--backend") { AllowMultipleArgumentsPerToken = true, Description = "The backends whose meshes are baked here: directx, vulkan. Absent, both. A platform whose backend is not baked ships no meshes, and its players bake them." };
        var bakePlaces = PlayerAssembly.BakePlacesOption();
        var bakeSeconds = CliOptions.Count(defaultValue: 600, description: "Seconds a boot waits for its bakes to settle at each place it stands, 1 to 600.", maximum: 600, minimum: 1, name: "--bake-seconds");
        var stateGeneration = CliOptions.Count(defaultValue: 0, description: "The generation of the saves this release writes: one more than the last release's when an older release could not read them. The launcher then keeps a copy of the saves until the new version has started.", minimum: 0, name: "--state-generation");
        var minimumSupported = new Option<string?>(name: "--minimum-supported") { Description = "The oldest version this release upgrades from. Absent leaves no floor." };
        var notes = new Option<string?>(name: "--notes") { Description = "The release notes. The line saying what the release is made from follows them." };
        var baseBranch = new Option<string?>(name: "--base") { Description = "The branch the release must contain all of. Absent, the integration branch: the one the main checkout holds." };
        var behindOk = new Option<bool>(name: "--behind-ok") { Description = "Make the release although the checkout lacks commits of --base, which it then says wherever it names itself." };
        var wait = HeavyLease.WaitOption();
        var command = new Command(description: "Make one player release for every platform from this checkout: assemble, publish as one tree, check, and sign.", name: "release") {
            package, output, test, channel, version, sequence, signingKey, extensions, signIn, noBake, caches, targets, backends, bakePlaces, bakeSeconds, stateGeneration, minimumSupported, notes, baseBranch, behindOk, wait,
        };

        command.Detail(detail: $"""
            Assembles the player folder for this machine's runtime as `puck assemble player` does, then every other platform's
            ({string.Join(separator: ", ", values: PlayerBuildLayout.Platforms)}) from the same build: the engine and the
            launcher are published for it, and the worlds and caches, which no platform changes, are taken from the first.
            Each platform ships the baked meshes of the graphics backend it uses and of no other. The release tree in
            <output>/channel holds all of them under one manifest, each file compressed where that helps.

            It is refused before anything is built when the checkout lacks commits of --base, the branch everybody tests,
            unless --behind-ok; it then says so in its notes. Each release says its commit, how far behind --base it is and the
            branches merged into it last: as it is made, in its notes, in each platform's player.json, and in every run's log.

            The release is refused, signed or not, when a platform is missing, was built from other sources (the commit and
            every uncommitted build input) or ships another world, or when the sources changed while it was made. The
            channel '{OfficialRelease.Current.Channel}' is the official one: only its confirmed root key may sign it, so a test
            release can never be taken for an official one.

            puck channel release worlds/official --test --output .tmp/release
            puck channel serve --tree .tmp/release/channel --lan

            Windows makes both platforms; Linux cannot make the Windows one, whose shaders only Windows compiles.

            Exit codes: 0 the release stands in <output>/channel; 1 a step failed or the platforms are not one release; 2 a
            refusal (invalid arguments, another machine's platform, the lease not granted within --wait).
            """);
        command.SetAction(action: async (parse, cancellationToken) => {
            var isTest = parse.GetValue(option: test);
            var name = (parse.GetValue(option: channel) ?? (isTest ? TestChannel : null));
            // Minutes count up by themselves and fit every version's number, so a person keeps no tally between test releases.
            var number = (parse.GetValue(option: sequence) ?? (isTest ? ((ulong)(clock.GetUtcNow().ToUnixTimeSeconds() / 60L)) : null));
            var label = (parse.GetValue(option: version) ?? ((isTest && (number is not null)) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"0.1.0-test.{number}") : null));
            var key = (parse.GetValue(option: signingKey) ?? (isTest ? Path.Combine(path1: Puck.Abstractions.PuckUserDirectory.Resolve(name: "channel-keys"), path2: "test.pk8") : null));

            if (name is null) { return CliExit.Refuse(verb: Verb, what: "--channel", why: "is required without --test."); }
            if (label is null) { return CliExit.Refuse(verb: Verb, what: "--release-version", why: "is required without --test."); }
            if ((key is not null) && (number is null)) { return CliExit.Refuse(verb: Verb, what: "--signing-key", why: "needs --sequence, larger than every one it signed before."); }
            if ((key is not null) && string.Equals(a: name, b: OfficialRelease.Current.Channel, comparisonType: StringComparison.OrdinalIgnoreCase)) {
                return CliExit.Refuse(verb: Verb, what: $"--channel {name}", why: "is the official channel, which no key file of your own may sign; name another, or leave --signing-key out and push with the official host.");
            }
            if (!OperatingSystem.IsWindows()) { return CliExit.Refuse(verb: Verb, what: "win-x64", why: "cannot be made here: only Windows compiles the Direct3D 12 shaders it ships."); }
            if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repository)) { return CliExit.Refused; }

            var measured = (parse.GetValue(option: baseBranch) ?? (CliGit.TryResolveIntegrationBranch(branch: out var integration, repository: repository) ? integration : null));

            if (measured is null) { return CliExit.Refuse(verb: Verb, what: "--base", why: "is needed: the main checkout holds no branch to measure this one against."); }
            if (!ReleaseProvenance.TryRead(baseBranch: measured, provenance: out var provenance, repository: repository, why: out var unmeasured)) { return CliExit.Refuse(verb: Verb, what: $"--base {measured}", why: $"{unmeasured}."); }
            if (provenance!.Behind > 0) {
                var lacks = $"this checkout lacks {provenance.Behind} commit(s) of {measured}, the newest {provenance.Newest}";

                if (!parse.GetValue(option: behindOk)) { return CliExit.Refuse(verb: Verb, what: "the release", why: $"would be made from an old state: {lacks}. Merge {measured} first, or pass --behind-ok to make it anyway."); }
                Console.Error.WriteLine(value: $"{(CliGitHub.IsActions ? "::warning::" : string.Empty)}{Verb}: MADE FROM AN OLD STATE: {lacks}.");
            }
            Console.Out.WriteLine(value: $"{Verb}: made from {provenance.Line}.");

            var root = Path.GetFullPath(path: parse.GetRequiredValue(option: output));
            var host = new PlayerAssembly(
                Agility: false,
                BackendNames: (parse.GetValue(option: backends) ?? []),
                Bake: !parse.GetValue(option: noBake),
                BakeSeconds: parse.GetValue(option: bakeSeconds),
                BakePlaces: parse.GetValue(option: bakePlaces),
                Extensions: (parse.GetValue(option: extensions) ?? []),
                From: null,
                Output: Path.Combine(path1: root, path2: "builds", path3: PlayerAssembly.HostRid),
                Package: Path.GetFullPath(path: parse.GetRequiredValue(argument: package)),
                Rid: PlayerAssembly.HostRid,
                SignIn: ((parse.GetValue(option: signIn) is { } configuration) ? Path.GetFullPath(path: configuration) : null),
                TargetNames: (parse.GetValue(option: targets) ?? []),
                WaitSeconds: parse.GetValue(option: wait),
                WorldsOnly: false
            );

            if (await AssemblePlayerCommand.RunAsync(cancellationToken: cancellationToken, options: host).ConfigureAwait(continueOnCapturedContext: false) is not 0 and var assembled) { return assembled; }
            if ((parse.GetValue(option: caches) is { } store) && !host.Bake &&
                (await ChannelCachesCommand.FetchAsync(cancellationToken: cancellationToken, clock: clock, folder: host.Output, notes: null, store: store, wait: TimeSpan.Zero).ConfigureAwait(continueOnCapturedContext: false) != CliExit.Success)) {
                Console.Error.WriteLine(value: $"{(CliGitHub.IsActions ? "::warning::" : string.Empty)}{Verb}: no complete mesh cache set matches this build; the release ships without it and a player's machine bakes what it needs.");
            }

            var builds = new List<PlayerAssembly> { host };

            foreach (var rid in PlayerBuildLayout.Platforms.Where(predicate: static rid => (rid != PlayerAssembly.HostRid))) {
                var other = (host with { From = host.Output, Output = Path.Combine(path1: root, path2: "builds", path3: rid), Rid = rid });

                if (await AssemblePlayerCommand.RunAsync(cancellationToken: cancellationToken, options: other).ConfigureAwait(continueOnCapturedContext: false) is not 0 and var failed) { return failed; }
                builds.Add(item: other);
            }

            // Every platform's record says what it was made from, and so does every run of it.
            foreach (var build in builds) {
                var recordPath = Path.Combine(path1: build.Output, path2: PlayerBuildLayout.RecordName);
                var record = CliFiles.ReadJson(path: recordPath);

                record["provenance"] = provenance.Line;
                CliFiles.WriteJson(path: recordPath, value: record);
                Console.Out.WriteLine(value: $"{Verb}: {build.Rid}: {((string?)record["meshSet"]) ?? "no record of its meshes"}.");
            }

            var tree = Path.Combine(path1: root, path2: "channel");
            var said = ((parse.GetValue(option: notes) is { Length: > 0 } written) ? $"{written} ({provenance.Line})" : $"Made from {provenance.Line}.");
            var manifest = new ReleaseManifest(App: App, Channel: name, MinimumSupported: parse.GetValue(option: minimumSupported), Notes: said, Payloads: [], Revoked: null,
                Rollout: new ReleaseRollout(Percent: 100), Schema: ReleaseManifest.CurrentSchema, Signature: null, StateGeneration: parse.GetValue(option: stateGeneration), Version: label);

            if (ChannelPublishCommand.Publish(inputs: [.. builds.Select(selector: static build => (build.Rid, build.Output))], manifest: manifest, outputRoot: tree, verb: Verb) is not 0 and var published) { return published; }
            if (key is null) {
                Console.Out.WriteLine(value: $"{Verb}: {App} {name} {label} stands unsigned in {CliPaths.ToDisplay(fullPath: tree)}. Sign and publish it with `puck channel push --tree {CliPaths.ToDisplay(fullPath: tree)} --channel {name} --sequence <n> --host <host>`.");
                return CliExit.Success;
            }
            return await ChannelCommand.PushAsync(cancellationToken: cancellationToken, channel: name, host: ReleaseChannelHost.Open(directory: tree, keyFile: key, name: null), sequence: number!.Value, tree: tree, validity: ReleaseSigner.DefaultValidity).ConfigureAwait(continueOnCapturedContext: false);
        });
        return command;
    }
}
