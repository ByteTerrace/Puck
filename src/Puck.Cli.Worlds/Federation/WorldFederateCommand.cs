using System.CommandLine;
using System.Net;
using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.Abstractions.Documents;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Transpiler.Decompiler;

namespace Puck.Cli.Automation;

/// <summary><c>puck world federate</c> — stages several worlds as authorities that trust each other: one federation key
/// and one delta per world, and the command line that boots each.</summary>
public static class WorldFederateCommand {
    private const string Verb = "world federate";

    // One staged world: the entry it stands over, where it listens, the subject it signs as and its own key.
    private sealed record Member(string Name, string Entry, WorldDefinition Definition, string Endpoint, string Subject, FederationIdentity Identity);

    private static int Run(IReadOnlyList<string> worlds, string output) {
        var members = new List<Member>(capacity: worlds.Count);

        if (worlds.Count < 2) {
            return CliExit.Refuse(verb: Verb, what: "worlds", why: "federating needs at least two <world>@<ip:port> arguments.");
        }

        foreach (var spec in worlds) {
            var split = spec.LastIndexOf(value: '@');

            if ((split <= 0) || !IPEndPoint.TryParse(s: spec[(split + 1)..], result: out var endpoint)) {
                return CliExit.Refuse(verb: Verb, what: spec, why: "is not <world>@<ip:port>.");
            }
            if (!CliWorldDocuments.TryLoad(path: spec[..split], definition: out var definition, fullPath: out var entry, reason: out var reason)) {
                return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: entry), why: reason);
            }

            members.Add(item: new Member(
                Definition: definition,
                Endpoint: endpoint.ToString(),
                Entry: entry,
                Identity: FederationIdentity.Generate(),
                Name: WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: entry)),
                Subject: WorldDefinitionLoader.FederationSubject(definition: definition)
            ));
        }

        // A subject names one world to its peers, an endpoint one process, and a document name one output directory.
        foreach (var (shared, group) in ((string What, IEnumerable<IGrouping<string, Member>> Groups)[])[
            ("host.authorityNamespace", members.GroupBy(keySelector: static member => member.Subject, comparer: StringComparer.Ordinal)),
            ("endpoint", members.GroupBy(keySelector: static member => member.Endpoint, comparer: StringComparer.Ordinal)),
            ("document name", members.GroupBy(keySelector: static member => member.Name, comparer: StringComparer.OrdinalIgnoreCase)),
        ]) {
            if (group.FirstOrDefault(predicate: static each => each.Count() > 1) is { } clash) {
                return CliExit.Refuse(verb: Verb, what: $"{shared} '{clash.Key}'", why: $"is shared by {string.Join(separator: ", ", values: clash.Select(selector: static member => CliPaths.ToDisplay(fullPath: member.Entry)))}; each world needs its own.");
            }
        }

        var root = Path.GetFullPath(path: output);
        var repository = RepositoryPaths.RequireRoot();

        foreach (var member in members) {
            var directory = Path.Combine(path1: root, path2: member.Name);
            var peers = members.Where(predicate: other => !ReferenceEquals(objA: other, objB: member)).ToArray();
            var key = Path.Combine(path1: directory, path2: "federation.key");
            var deltaFile = Path.Combine(path1: directory, path2: "delta.json");
            var entries = new List<WorldAdmissionEntry>(collection: (member.Definition.Admission ?? []));

            // Each peer's process proves as its own subject, so this world pins that peer's key under it, at the endpoint
            // a traveller's way back to that peer is dialled.
            entries.AddRange(collection: peers.Select(selector: peer => peer.Identity.Pin(endpoint: peer.Endpoint, subject: peer.Subject)));

            var delta = (JsonObject)WorldDecompiler.WithoutNulls(node: new JsonObject {
                [WorldDocumentBasis.ImportsMemberName] = new JsonArray {
                    new JsonObject {
                        [WorldImport.DocumentMemberName] = WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: member.Entry)),
                        [WorldImport.DefaultsMemberName] = true,
                    },
                },
                ["host"] = new JsonObject {
                    ["authority"] = member.Endpoint,
                    ["authorityNamespace"] = member.Subject,
                    ["listen"] = member.Endpoint,
                },
                ["admission"] = FederationStaging.AdmissionNode(entries: entries),
            })!;

            _ = Directory.CreateDirectory(path: directory);
            File.WriteAllBytes(path: key, bytes: member.Identity.Pkcs8);
            File.WriteAllBytes(path: deltaFile, bytes: CanonicalJsonDocument.Serialize(node: delta));

            // A document that names a peer's world reaches it as a world standing at the peer's endpoint, under the
            // namespace the peer signs as, which is how a crossing finds it on another host. One that names this world
            // again reaches the file this world is staged at, so it is staged as this world's own delta makes it.
            var document = FederationStaging.StageDelta(
                delta: delta,
                directory: StagedDirectory(root: directory, entry: member.Entry, repository: repository),
                entry: member.Entry,
                reached: (_, resolved, tree) => {
                    var host = ((tree["host"] as JsonObject) ?? new JsonObject());

                    if (SameDocument(a: member.Entry, b: resolved)) {
                        host["authority"] = member.Endpoint;
                        host["authorityNamespace"] = member.Subject;
                        host["listen"] = member.Endpoint;
                        tree["admission"] = delta["admission"]!.DeepClone();
                    } else if (peers.FirstOrDefault(predicate: peer => SameDocument(a: peer.Entry, b: resolved)) is { } peer) {
                        host["authority"] = peer.Endpoint;
                        host["authorityNamespace"] = peer.Subject;
                    } else {
                        return null;
                    }

                    tree["host"] = host;

                    return null;
                }
            );
            var command = new List<string> { "dotnet", "run", "--project", PuckPaths.Slashed(path: Path.Combine(path1: repository, path2: "src", path3: "Puck.World")), "-c", "Release", "--" };

            command.AddRange(collection: new WorldBootArguments(World: document) { Headless = true, StateDirectory = Path.Combine(path1: directory, path2: "state") }.Build());
            command.AddRange(collection: ["--listen", member.Endpoint, "--federation-key-file", key]);
            Console.WriteLine(value: $"{member.Name}: signs as '{member.Subject}', listens at {member.Endpoint}");
            Console.WriteLine(value: $"  {string.Join(separator: ' ', values: command.Select(selector: Quoted))}");
        }

        return 0;
    }

    // A staged document sits where its source sits in the tree (its directory relative to the repository, else to its
    // drive), so the references it names beside or above it land inside this world's own directory, never in another's.
    private static string StagedDirectory(string root, string entry, string repository) {
        var source = Path.GetDirectoryName(path: entry)!;
        var relative = Path.GetRelativePath(relativeTo: repository, path: source);

        return Path.Combine(
            path1: root,
            path2: "tree",
            path3: (relative.StartsWith(value: "..", comparisonType: StringComparison.Ordinal)
                ? Path.GetRelativePath(relativeTo: Path.GetPathRoot(path: source)!, path: source)
                : relative)
        );
    }

    // The paths a document names resolve from its own directory, so one source and its compiled document are one world.
    private static bool SameDocument(string a, string b) => CliPaths.Same(left: Stem(path: a), right: Stem(path: b));

    private static string Stem(string path) => Path.Combine(
        path1: Path.GetDirectoryName(path: Path.GetFullPath(path: path))!,
        path2: WorldDocumentName.OfCarrierFile(path: Path.GetFileName(path: path))
    );

    private static string Quoted(string argument) =>
        (argument.AsSpan().IndexOfAny(value0: ' ', value1: '\t') >= 0) ? $"\"{PuckPaths.Slashed(path: argument)}\"" : PuckPaths.Slashed(path: argument);

    /// <summary>Creates the <c>world federate</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var worldsArgument = new Argument<string[]>(name: "world@ip:port") {
            Arity = ArgumentArity.OneOrMore,
            Description = "A world (an asset package folder, a .puck source or a .world.json document) and the endpoint it listens at, such as worlds/moon/moon.puck@127.0.0.1:7801. Give each world that is to trust the others.",
        };
        var outputOption = CliOptions.Output(
            description: "The directory each world's key, delta and staged documents are written to, one subdirectory per world. Keys are private: use a scratch directory outside the repository.",
            required: true
        );
        var command = new Command(
            description: "Stage several worlds as authorities that trust each other: a federation key and a delta per world pinning every other world's key under the subject it signs as, the reference each world's documents make to another resolved to that world at its endpoint, and the command line that boots each.",
            name: "federate"
        ) { worldsArgument, outputOption };

        command.SetAction(action: parseResult => Run(
            output: parseResult.GetRequiredValue(option: outputOption),
            worlds: parseResult.GetRequiredValue(argument: worldsArgument)
        ));
        return command;
    }
}
