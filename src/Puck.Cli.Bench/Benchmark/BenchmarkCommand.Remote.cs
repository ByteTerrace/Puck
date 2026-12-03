using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.Abstractions.Documents;
using Puck.Cli.Canary;
using Puck.Cli.Sweep;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Transpiler.Composition;
using Puck.World.Transpiler.Decompiler;

namespace Puck.Cli.Bench;

public static partial class BenchmarkCommand {
    // The namespace a staged pair's authority proves when its world authors none: the client names it as the authority it
    // expects at the endpoint. The client signs under its own subject, the authority's namespace joined to this suffix, and
    // the authority's admission pins the pair's key under that subject, so the two never share a namespace.
    private const string PairNamespace = "benchmark-pair";
    private const string ClientSubjectSuffix = "-client";
    // The one account an issuing pair's authority lists and its client signs in as.
    private const string AccountSubject = "benchmark";

    // The seeded delivery jitter a remote leg's processes boot with (--peer-jitter-ms and --peer-jitter-seed). Each side
    // derives its own seed from the run's seed and its name, so the two directions' schedules differ yet both reproduce.
    private readonly record struct PeerJitter(int Milliseconds, ulong Seed) {
        public static PeerJitter None => default;

        public string[] Arguments(string side) {
            if (Milliseconds <= 0) {
                return [];
            }

            var seed = Puck.Maths.ProbeHash.Create();

            seed.Add(value: Seed);
            seed.Add(value: side);

            return ["--peer-jitter-ms", Milliseconds.ToString(provider: CultureInfo.InvariantCulture), "--peer-jitter-seed", seed.Value.ToString(provider: CultureInfo.InvariantCulture)];
        }
    }

    /// <summary>A world staged for a leg: a delta over the world's entry, composed with the world's entry and every
    /// document its references reach into the run's own directory (<see cref="WorldStaging.TryStageReaching"/>), so
    /// nothing is written beside the entry. For a remote authority and its client on one
    /// machine the delta names the pair's namespace, admits one remote player for each seat and pins the authority's and the
    /// client's own federation keys under their own subjects, each process booting with its own key file; the authority
    /// listens on a free loopback port. For a leg on
    /// several seats it seats that many local players at boot.</summary>
    /// <param name="Document">The staged world the leg's processes boot: the delta composed over the entry.</param>
    /// <param name="Delta">The delta as authored, a JSON document naming the entry as its basis, which a client on another
    /// machine stages over its own copy of the world (<see cref="Join"/>).</param>
    /// <param name="KeyFile">The federation key a pair's authority signs with, or empty for a leg with no pair.</param>
    /// <param name="ClientKeyFile">The federation key a pair's client signs with, which the authority's admission pins
    /// under <paramref name="ClientSubject"/>, or empty when the client signs in through an issuer or the leg has no
    /// pair.</param>
    /// <param name="Endpoint">The loopback endpoint a pair's authority listens on and its client connects to, or empty
    /// for a leg with no pair.</param>
    /// <param name="IssuerFile">The issuer configuration an issuing pair's authority runs, or empty when the client
    /// signs with its own key instead.</param>
    /// <param name="AuthenticationFile">The sign-in configuration an issuing pair's client joins with, or empty.</param>
    /// <param name="Namespace">The authority namespace a pair's authority proves at its handshake, which its client
    /// names beside the endpoint, or empty for a leg with no pair.</param>
    /// <param name="ClientSubject">The subject a pair's client signs under, which the authority's admission names and
    /// is never <paramref name="Namespace"/>, or empty for a leg with no pair.</param>
    private sealed record RemotePair(string Document, string Delta, string KeyFile, string Endpoint, string IssuerFile = "", string AuthenticationFile = "", string Namespace = "", string ClientSubject = "", string ClientKeyFile = "") {
        /// <summary>Stages a leg's world from a world: its package folder, <c>.puck</c> source or document.</summary>
        /// <param name="directory">The directory the keys, the delta and the staged world are written to.</param>
        /// <param name="world">The world.</param>
        /// <param name="seats">The local seats the staged world seats at boot; one stages none beyond the world's
        /// own.</param>
        /// <param name="pair">Whether the leg plays against a listening authority started on this machine.</param>
        /// <param name="issued">Whether the pair's client signs in through the authority's issuer, as a hosted world's
        /// player does, rather than signing with a key of its own: the authority runs an issuer with the engine's account
        /// sign-in, and the staged document pins no client key, so only the issuer's vouching admits the client.</param>
        /// <param name="listen">The endpoint the pair's authority binds, such as <c>0.0.0.0:7825</c> for a pair across a
        /// network; null picks a free loopback port.</param>
        /// <returns>The staged world.</returns>
        /// <exception cref="InvalidOperationException">The world's package names no entry this verb can stage over, or the
        /// delta does not compose over it.</exception>
        public static RemotePair Stage(string directory, string world, int seats = 1, bool pair = true, bool issued = false, string? listen = null) {
            _ = Directory.CreateDirectory(path: directory);

            if (!CliWorldDocuments.TryLoad(path: world, definition: out var basisDefinition, fullPath: out var full, reason: out var reason)) {
                throw new InvalidOperationException(message: $"the remote pair stages over the world's entry, and {PuckPaths.Normalize(path: world)} did not load: {reason}");
            }

            var identity = CanaryCommand.GenerateFederationIdentity();
            var clientIdentity = CanaryCommand.GenerateFederationIdentity();
            var endpoint = (listen ?? string.Create(provider: CultureInfo.InvariantCulture, handler: $"127.0.0.1:{CanaryCommand.GetFreeLoopbackPort()}"));
            var key = Path.Combine(path1: directory, path2: "federation.key");
            var clientKey = Path.Combine(path1: directory, path2: "client.key");
            var basis = WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: full));
            var localSeats = Math.Max(val1: basisDefinition.Population.LocalSeats, val2: seats);
            var networkPlayers = (pair ? Math.Max(val1: basisDefinition.Population.NetworkPlayers, val2: seats) : basisDefinition.Population.NetworkPlayers);
            var delta = new JsonObject {
                ["basis"] = basis,
            };
            var bodies = new JsonObject();
            var authoredNamespace = ((basisDefinition.Host.AuthorityNamespace is { Length: > 0 } declared) ? declared : null);
            // The namespace a pair's authority proves at its handshake: the world's own, or the pair's when it authors none.
            var proved = (pair ? (authoredNamespace ?? PairNamespace) : string.Empty);
            var clientSubject = (pair ? (proved + ClientSubjectSuffix) : string.Empty);

            if (networkPlayers > basisDefinition.Population.NetworkPlayers) {
                bodies["networkPlayers"] = networkPlayers;
                if (basisDefinition.Population.Capacity < (localSeats + networkPlayers)) {
                    bodies["capacity"] = (localSeats + networkPlayers);
                }
            }
            if (seats > 1) {
                if (localSeats > basisDefinition.Population.LocalSeats) {
                    bodies["localSeats"] = localSeats;
                }

                // A leg on several seats seats them all at boot: a World started with no devices joins none on demand.
                bodies["seatActivation"] = new JsonArray(items: [.. Enumerable.Range(start: 0, count: localSeats)
                    .Select(selector: index => (JsonNode?)JsonValue.Create(value: ((index < seats)
                        ? "Eager"
                        : ((basisDefinition.Population.SeatActivation is { Count: var existingCount } existing && (index < existingCount))
                            ? existing[index].ToString()
                            : "OnDemand"))))]);
            }

            var subject = string.Empty;

            if (pair) {
                if (authoredNamespace is null) {
                    delta["host"] = new JsonObject { ["authorityNamespace"] = PairNamespace };
                }
                if (bodies.Count > 0) {
                    delta["bodies"] = bodies;
                }

                var entries = new List<WorldAdmissionEntry>(collection: (basisDefinition.Admission ?? []));
                // Each arrival kind is admitted by one federated row: a world that authors one keeps it, with the
                // controls its visitor row grants, and the pair adds the kinds it lacks.
                var admitsVisitor = entries.Any(predicate: static entry =>
                    (entry.Mode == WorldAdmissionTrustMode.FederatedAuthority) &&
                    entry.AdmitsArrival(kind: WorldAdmissionArrival.Visitor));
                var admitsSession = entries.Any(predicate: static entry =>
                    (entry.Mode == WorldAdmissionTrustMode.FederatedAuthority) &&
                    entry.AdmitsArrival(kind: WorldAdmissionArrival.Session));

                if (!admitsSession) {
                    entries.Add(item: new WorldAdmissionEntry(
                        Domain: WorldAdmissionEntry.AnyAuthority,
                        Mode: WorldAdmissionTrustMode.FederatedAuthority,
                        Grants: [new WorldAdmissionGrant(Capability: WorldCapability.Observe, Subject: GrantSubject.All, Budget: 64)],
                        Disclosure: WorldDisclosureTier.Replica,
                        Admits: WorldAdmissionArrival.Session));
                }
                if (!admitsVisitor) {
                    entries.Add(item: new WorldAdmissionEntry(
                        Domain: WorldAdmissionEntry.AnyAuthority,
                        Mode: WorldAdmissionTrustMode.FederatedAuthority,
                        Grants: [
                            new WorldAdmissionGrant(Capability: WorldCapability.Drive, Exclusive: true, Budget: 8),
                            new WorldAdmissionGrant(Capability: WorldCapability.Observe, Budget: 64),
                        ],
                        Disclosure: WorldDisclosureTier.Presentation,
                        Admits: WorldAdmissionArrival.Visitor));
                }
                if (!issued) {
                    // The one document is read by both processes, each trusting the other's claim: the authority's key is
                    // pinned under its namespace (the client verifies the authority) and the client's own key under the
                    // client's subject (the authority verifies the client).
                    foreach (var (signer, pinned) in new[] { (identity, proved), (clientIdentity, clientSubject) }) {
                        entries.Add(item: new WorldAdmissionEntry(
                            Domain: signer.Domain,
                            Mode: WorldAdmissionTrustMode.SignsDirectly,
                            Grants: [],
                            Subject: pinned,
                            Algorithm: "ecdsa-p256-sha256",
                            PublicKey: signer.PublicKeyBase64));
                    }
                    File.WriteAllBytes(path: clientKey, bytes: clientIdentity.Pkcs8);
                }
                delta["admission"] = JsonSerializer.SerializeToNode(
                    value: (IReadOnlyList<WorldAdmissionEntry>)entries,
                    jsonTypeInfo: WorldJsonContext.Default.For<IReadOnlyList<WorldAdmissionEntry>>());
                File.WriteAllBytes(path: key, bytes: identity.Pkcs8);
            } else if (bodies.Count > 0) {
                delta["bodies"] = bodies;
            }
            var authored = (JsonObject)WorldDecompiler.WithoutNulls(node: delta)!;
            var deltaFile = Path.Combine(path1: directory, path2: BundleDelta);

            File.WriteAllBytes(path: deltaFile, bytes: CanonicalJsonDocument.Serialize(node: authored));

            var document = StageDelta(delta: authored, directory: directory, entry: full);

            if (pair && issued) {
                var (issuerFile, authenticationFile) = StageIssuer(directory: directory, transportKey: identity.PublicKeyBase64);

                return new RemotePair(Document: document, Delta: deltaFile, Endpoint: endpoint, KeyFile: key, IssuerFile: issuerFile, AuthenticationFile: authenticationFile, Namespace: proved, ClientSubject: clientSubject);
            }
            return new RemotePair(Document: document, Delta: deltaFile, Endpoint: (pair ? endpoint : string.Empty), KeyFile: (pair ? key : string.Empty), Namespace: proved, ClientSubject: clientSubject, ClientKeyFile: (pair ? clientKey : string.Empty));
        }

        /// <summary>Stages the client half of a pair an authority on another machine serves (`serve`): the
        /// bundle's delta over this machine's copy of the world, which it names as its basis, composed into
        /// <paramref name="directory"/> with the client's own key from the bundle.</summary>
        /// <param name="bundle">The directory `serve` wrote, copied to this machine.</param>
        /// <param name="world">This machine's copy of the world the authority serves.</param>
        /// <param name="directory">The directory the staged world is written to.</param>
        /// <returns>The staged pair, with no endpoint: the caller names where the authority is reached.</returns>
        /// <exception cref="InvalidOperationException">The bundle is not a pair bundle, the world did not load or the
        /// delta does not compose over it.</exception>
        public static RemotePair Join(string bundle, string world, string directory) {
            var key = Path.Combine(path1: bundle, path2: BundleClientKey);
            var source = Path.Combine(path1: bundle, path2: BundleDelta);
            var manifest = Path.Combine(path1: bundle, path2: BundleManifest);

            if (!File.Exists(path: key) || !File.Exists(path: source) || !File.Exists(path: manifest)) {
                throw new InvalidOperationException(message: $"{PuckPaths.Normalize(path: bundle)} is not a pair bundle: it needs {BundleManifest}, {BundleDelta} and {BundleClientKey}, as `{Verb} serve` writes them");
            }
            if (!CliWorldDocuments.TryLoad(path: world, definition: out _, fullPath: out var full, reason: out var reason)) {
                throw new InvalidOperationException(message: $"the pair's delta stages over the world's entry, and {PuckPaths.Normalize(path: world)} did not load: {reason}");
            }

            var named = (JsonNode.Parse(json: File.ReadAllText(path: manifest)) as JsonObject);
            var proved = (named?["namespace"]?.GetValue<string>()) ?? throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: manifest)} names no namespace");
            var clientSubject = (named!["client"]?.GetValue<string>()) ?? throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: manifest)} names no client subject");
            var delta = (JsonNode.Parse(utf8Json: File.ReadAllBytes(path: source)) as JsonObject) ?? throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: source)} is not a JSON object");

            return new RemotePair(Document: StageDelta(delta: delta, directory: directory, entry: full), Delta: source, Endpoint: string.Empty, KeyFile: string.Empty, Namespace: proved, ClientSubject: clientSubject, ClientKeyFile: key);
        }

        // Composes a delta over the entry it names as its basis and stages the result, with every document its references
        // reach, under the directory's own subdirectory. The delta resolves its basis from the entry's directory, so the
        // staged world needs nothing beside the entry and nothing is written there.
        private static string StageDelta(JsonObject delta, string directory, string entry) {
            var name = WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: entry));

            if (!WorldStaging.TryStageReaching(
                catalog: CliWorldVocabulary.EnsureInstalled(),
                directory: Path.Combine(path1: directory, path2: StagedWorlds),
                name: name,
                path: out var staged,
                reason: out var reason,
                sourceDirectory: Path.GetDirectoryName(path: entry)!,
                world: delta
            )) {
                throw new InvalidOperationException(message: $"the pair's delta does not compose over {PuckPaths.Normalize(path: entry)}: {reason}");
            }

            return staged;
        }

        // Writes the issuing pair's two configurations: the authority's issuer (a fresh root and one account the engine's
        // account sign-in lists) and the client's sign-in as that account, pinned to the authority's transport key.
        private static (string IssuerFile, string AuthenticationFile) StageIssuer(string directory, string transportKey) {
            var root = CanaryCommand.GenerateFederationIdentity();
            var account = CanaryCommand.GenerateFederationIdentity();
            var rootFile = Path.Combine(path1: directory, path2: "issuer-root.key");
            var accountFile = Path.Combine(path1: directory, path2: "account.key");
            var issuerFile = Path.Combine(path1: directory, path2: "issuer.json");
            var authenticationFile = Path.Combine(path1: directory, path2: "authentication.json");
            var signIn = Puck.World.Server.WorldAccountSignIn.Provider.Type;

            File.WriteAllBytes(path: rootFile, bytes: root.Pkcs8);
            File.WriteAllBytes(path: accountFile, bytes: account.Pkcs8);
            CliFiles.WriteJson(path: issuerFile, value: new JsonObject {
                ["keyFile"] = PuckPaths.Slashed(path: rootFile),
                ["signIn"] = new JsonObject {
                    ["type"] = signIn,
                    ["settings"] = new JsonObject { ["accounts"] = new JsonObject { [AccountSubject] = account.PublicKeyBase64 } },
                },
            });
            CliFiles.WriteJson(path: authenticationFile, value: new JsonObject {
                ["type"] = signIn,
                ["settings"] = new JsonObject { ["subject"] = AccountSubject, ["keyFile"] = PuckPaths.Slashed(path: accountFile) },
                ["remoteKeyHash"] = Puck.Attestation.KeyId.ComputeKeyHash(subjectPublicKeyInfo: Convert.FromBase64String(s: transportKey)),
            });
            return (issuerFile, authenticationFile);
        }
    }

    // The delta's file in the run directory and in a serve bundle, and the run directory's subdirectory the delta is
    // composed and staged into with the documents its references reach.
    private const string BundleDelta = "pair.delta.json";
    private const string StagedWorlds = "world";
    private const string BundleManifest = "pair.json";
    private const string BundleClientKey = "client.key";

    // Serves a pair's authority to another machine: stages the world as RemotePair.Stage does, binding the given address,
    // writes the client's half into the bundle directory (its delta, its manifest and its own key) and keeps the headless
    // authority up until the wait ends or the verb is interrupted.
    private static int Serve(Option<string> worldOption, Option<string> listenOption, Option<string> bundleOption, Option<int> seatsOption, Option<int> timeoutOption, ParseResult parse, CancellationToken token) {
        var root = RepositoryPaths.RequireRoot();
        var world = Path.GetFullPath(path: parse.GetValue(worldOption)!);
        var listen = parse.GetValue(listenOption)!;
        var bundle = Path.GetFullPath(path: parse.GetValue(bundleOption)!);
        var seconds = parse.GetValue(timeoutOption);

        if (!System.Net.IPEndPoint.TryParse(s: listen, result: out var endpoint)) {
            return CliExit.Refuse($"{Verb} serve", "--listen", $"'{listen}' is not an ip:port.");
        }

        var directory = Path.GetFullPath(path: Path.Combine(path1: "artifacts/benchmark", path2: Guid.NewGuid().ToString(format: "N")));

        _ = Directory.CreateDirectory(path: directory);

        if (!WorldLaunch.TryResolve(Verb, root, directory, null, false, out var build, out var error)) {
            return CliExit.Refuse($"{Verb} serve", "build", error);
        }

        using var held = build;
        var pair = RemotePair.Stage(directory: directory, world: world, seats: parse.GetValue(seatsOption), listen: listen);

        _ = Directory.CreateDirectory(path: bundle);
        File.Copy(sourceFileName: pair.Delta, destFileName: Path.Combine(path1: bundle, path2: BundleDelta), overwrite: true);
        // The bundle carries only the client's key: the authority's stays with the authority.
        File.Copy(sourceFileName: pair.ClientKeyFile, destFileName: Path.Combine(path1: bundle, path2: BundleClientKey), overwrite: true);
        CliFiles.WriteJson(path: Path.Combine(path1: bundle, path2: BundleManifest), value: new JsonObject { ["namespace"] = pair.Namespace, ["client"] = pair.ClientSubject, ["listen"] = listen });

        // The authority's calls keep the backstop's grace past the serve and are unlinked from an interrupt, because the closing
        // tick-window read runs after the serve has ended and a call under a passed budget is refused unread (SweepWorld.Run).
        // The serve's own wait starts once the authority listens, so admission and boot spend none of it.
        using var budget = new SuiteBudget(TimeSpan.FromSeconds(seconds: WorldLaunch.Backstop(TimeSpan.FromSeconds(seconds: seconds))));
        using var authority = BootAuthority(build: build, budget: budget, directory: Path.Combine(path1: directory, path2: "authority"), pair: pair, allowanceSeconds: seconds, jitter: PeerJitter.None);
        using var serving = new SuiteBudget(TimeSpan.FromSeconds(seconds: seconds), token);

        Console.WriteLine(value: $"{Verb} serve: the authority for {PuckPaths.Normalize(path: world)} listens on {endpoint} for {seconds} s; its logs are in {PuckPaths.Normalize(path: directory)}");
        Console.WriteLine(value: $"{Verb} serve: copy {PuckPaths.Normalize(path: bundle)} to the client machine, then there run: puck {Verb} --world <its copy of the world> --remote <this machine's address>:{endpoint.Port} --pair-bundle <the copy> --route <route>");

        if (!BeginAuthorityWindow(authority: authority)) {
            return CliExit.Refuse($"{Verb} serve", "authority", "it opened no tick window (host.frames ticks begin), so the serve could report no authority figures");
        }

        _ = serving.Token.WaitHandle.WaitOne();

        return WriteServedWindow(authority: authority, directory: directory)
            ? CliExit.Success
            : CliExit.Refuse($"{Verb} serve", "authority", $"it answered no tick window when the serve ended (host.frames ticks end){((budget.Reason is { } over) ? $": {over}" : "")}; see its logs in {PuckPaths.Normalize(path: directory)}");
    }
    // Writes the served authority's own tick window, from its boot to the end of the serve, beside its logs: the ticks
    // it ran, the steps it shed, a tick's cost, and its clock against wall time (the ticks the window's wall seconds owe
    // at the world's rate, less those it ran). False when the authority answers no window.
    private static bool WriteServedWindow(SweepWorld authority, string directory) {
        void Print(string line) => Console.Write(value: line);

        if (EndAuthorityWindow(authority: authority, name: "the serve", print: Print) is not { } window) {
            return false;
        }

        var rate = ((authority.Run("world.rate", 10) is { Ok: true } answer) && (System.Text.RegularExpressions.Regex.Match(input: answer.Output, pattern: @"rateHz (\d+)") is { Success: true } match))
            ? int.Parse(s: match.Groups[1].Value, provider: CultureInfo.InvariantCulture)
            : 0;

        if (rate > 0) {
            var owed = (BenchmarkSummary.Number(window["seconds"]) * rate);

            window["rateHz"] = rate;
            window["wallTicks"] = owed;
            window["behindWallTicks"] = (owed - BenchmarkSummary.Number(window["ticks"]));
            Console.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Verb} serve: at {rate} Hz the window's wall time owed {owed:0} ticks; the authority ran {(owed - BenchmarkSummary.Number(window["behindWallTicks"])):0}, {BenchmarkSummary.Number(window["behindWallTicks"]):0} behind"));
        }

        var path = Path.Combine(path1: directory, path2: "authority-window.json");

        CliFiles.WriteJson(path: path, value: window);
        Console.WriteLine(value: $"{Verb} serve: the authority's tick window is in {PuckPaths.Normalize(path: path)}");

        return true;
    }

    // Boots the pair's authority, headless and listening, and waits until it has bound its endpoint. It outlives the
    // measured World by the same backstop, so it never exits under a play still running against it.
    private static SweepWorld BootAuthority(WorldBuild build, SuiteBudget budget, string directory, RemotePair pair, int allowanceSeconds, PeerJitter jitter) {
        _ = Directory.CreateDirectory(path: directory);

        var request = new WorldLaunchRequest(Verb, build.Path) {
            Arguments = [
                "--listen", pair.Endpoint, "--federation-key-file", pair.KeyFile,
                .. ((pair.IssuerFile.Length > 0) ? new[] { "--issuer-config-file", pair.IssuerFile } : []),
                .. jitter.Arguments(side: "authority")],
            ExitAfterSeconds = WorldLaunch.Backstop(TimeSpan.FromSeconds(allowanceSeconds)),
            Shape = WorldShape.Headless,
            StateDirectory = Path.Combine(directory, "state"),
            World = pair.Document,
        };

        if (!SweepWorld.TryBoot(request, directory, BootTimeout, budget, out var authority, out var error)) {
            throw new InvalidOperationException($"the remote authority did not boot: {error}; its log is in {PuckPaths.Normalize(path: directory)}");
        }

        return authority!;
    }

    // Waits until the seat's authority route names a remote authority and its latest delivery holds the seat's body, so a
    // route armed after it plays against that authority; refuses, naming the last topology the World read, once the wait
    // passes its bound.
    private static void WaitForRemote(SweepWorld? authority, SuiteBudget budget, SweepWorld live, string clientLog, Action<string> print, int seats = 1) {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = string.Empty;
        var command = ((seats > 1) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"world.benchmark topology {seats}") : "world.benchmark topology");

        while (clock.Elapsed < RemoteTimeout) {
            if (budget.Expired) {
                throw new TimeoutException($"{budget.Reason}; the seat's body never reached the remote authority");
            }
            // A transfer the remote authority refused never turns the seat remote, so its refusal ends the wait at once.
            if (RefusedTransfer(log: clientLog) is { } refused) {
                throw new InvalidOperationException($"the remote authority refused the seat's transfer: {refused}");
            }

            var topology = live.Run(command, 30);

            if (!topology.Ok) {
                throw new InvalidOperationException($"the World cannot read its seat's topology: {topology.Output}");
            }

            last = topology.Output;
            var jsonStart = last.IndexOf(value: '{');
            var jsonEnd = last.LastIndexOf(value: '}');
            var node = (((jsonStart >= 0) && (jsonEnd > jsonStart)) ? (JsonNode.Parse(json: last[jsonStart..(jsonEnd + 1)]) as JsonObject) : null);

            if ((node?["kind"]?.GetValue<string>() == "remote") && (node["bodyDelivered"]?.GetValue<bool>() == true)) {
                print($"{Verb}: {last}\n");

                return;
            }
            _ = budget.Token.WaitHandle.WaitOne(PollInterval);
        }

        var listen = authority?.Run("world.rate", 10).Output;

        throw new InvalidOperationException($"the seat's body was not handed to the remote authority within {RemoteTimeout.TotalSeconds:0} s: the World's last topology was {last}{((listen is null) ? string.Empty : $"; the authority answers world.rate with {listen}")}");
    }

    // Opens a window over the ticks of the remote authority this verb started (host.frames ticks begin), so its own tick
    // accounting covers the span the route plays. False with no such authority or no answer.
    private static bool BeginAuthorityWindow(SweepWorld? authority) => (authority?.Run("host.frames ticks begin", 10).Ok == true);
    // Closes the authority's tick window and reads what it held: the ticks it completed and their rate, the steps it shed,
    // the cost of a tick and the frame thread's named tick parts (HostTickWindow.Describe). Null with no authority or no
    // readable answer.
    private static JsonObject? EndAuthorityWindow(SweepWorld? authority, string name, Action<string> print) {
        if (authority?.Run("host.frames ticks end", 10) is not { Ok: true } answer) {
            return null;
        }

        var jsonStart = answer.Output.IndexOf(value: '{');
        var jsonEnd = answer.Output.LastIndexOf(value: '}');

        if ((jsonStart < 0) || (jsonEnd <= jsonStart) || (JsonNode.Parse(json: answer.Output[jsonStart..(jsonEnd + 1)]) is not JsonObject window)) {
            return null;
        }

        var tick = window["tickMs"];

        print(string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Verb}: the remote authority completed {window["ticks"]} ticks over {name} in {BenchmarkSummary.Number(window["seconds"]):0.0} s ({BenchmarkSummary.Number(window["ticksPerSecond"]):0.0} a second, {window["shed"]} shed); a tick cost mean {BenchmarkSummary.Number(tick?["mean"]):0.00}, p99 {BenchmarkSummary.Number(tick?["p99"]):0.00}, max {BenchmarkSummary.Number(tick?["max"]):0.00} ms\n"));

        return window;
    }
    // The first transfer refusal the client's standard error names, or null.
    private static string? RefusedTransfer(string log) {
        if (!File.Exists(path: log)) { return null; }

        using var stream = new FileStream(path: log, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream: stream);

        while (reader.ReadLine() is { } line) {
            if (line.StartsWith(value: "[world.transfer: ", comparisonType: StringComparison.Ordinal) && line.Contains(value: "refused reservation", comparisonType: StringComparison.Ordinal)) {
                return ((line.Length <= 600) ? line : (line[..600] + "..."));
            }
        }

        return null;
    }
}
