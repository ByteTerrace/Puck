using System.CommandLine;
using Puck.Cli.Automation;
using Puck.World;

namespace Puck.Cli.Assemble;

/// <summary>
/// The one way a runnable World folder is assembled from authored worlds. Each entry (a package folder whose manifest
/// names its world, or a world source or document inside one) is composed with the engine's own composer, every file the
/// composition reads is recorded, and the packages those files lie in ship whole into the folder's <c>worlds/</c> in their
/// authored layout, compiled (<see cref="LayTree"/>); the products the composed worlds reference (the AGB BIOS, the Rust
/// guests, a map's ground, the specialized shading kernels) are prewarmed into the folder's shipping cache
/// (<see cref="Plan.Prewarm"/>). <c>puck assemble worlds</c>, <c>assemble player</c> and <c>assemble host</c> all build
/// their worlds through this type, so a package no entry reads never reaches a folder.
/// </summary>
public static partial class WorldAssembly {
    /// <summary>The directory of an assembled folder the packages are laid out in.</summary>
    public const string WorldsDirectoryName = "worlds";
    private const string Verb = "assemble worlds";

    /// <summary>What one assembly ships: the compositions of its entries and the union of the packages they read.</summary>
    /// <param name="Tree">The authored worlds directory the packages stand in, which the folder's <c>worlds/</c>
    /// mirrors.</param>
    /// <param name="Compositions">Each entry's composition, in the order the entries were named.</param>
    /// <param name="Shipment">The packages, sources and loose files the compositions read.</param>
    public sealed record Plan(string Tree, IReadOnlyList<ComposedWorlds.Composition> Compositions, WorldShipment Shipment) {
        /// <summary>Lays the shipment out into the folder's <c>worlds/</c> (<see cref="WorldShipment.Lay"/>).</summary>
        /// <param name="folder">The assembled folder.</param>
        /// <param name="verb">The verb narrating the assembly.</param>
        /// <exception cref="InvalidOperationException">A source did not compile; its errors are on standard error.</exception>
        public void Lay(string folder, string verb) => Shipment.Lay(destination: Path.Combine(path1: folder, path2: WorldsDirectoryName), tree: Tree, verb: verb);
        /// <summary>Prewarms into the folder's shipping cache every derived product the composed worlds reference: the AGB
        /// BIOS when a machine takes it (needs clang and ld.lld on a miss), each Rust guest an addon names (needs Rust with
        /// wasm32-unknown-unknown on a miss), the ground of each world that shows its map when <paramref name="maps"/>, and
        /// the specialized shading kernels of every declared program set.</summary>
        /// <param name="folder">The assembled folder: the engine's executable directory.</param>
        /// <param name="maps">Whether a map's ground is derived: a folder that presents does, a silo's does not.</param>
        public void Prewarm(string folder, bool maps) {
            var guests = Compositions.SelectMany(selector: static composed => composed.Needs.Guests).DistinctBy(keySelector: static build => build.Outputs[0], comparer: StringComparer.Ordinal).ToArray();
            var shown = (maps
                ? Compositions.SelectMany(selector: static composed => composed.Needs.Maps).DistinctBy(keySelector: static definition => definition.DocumentId, comparer: StringComparer.Ordinal).ToArray()
                : []);

            WorldDerivedProducts.Prepare(agbBios: Compositions.Any(predicate: static composed => composed.Needs.AgbBios), guests: guests, maps: shown, output: folder);
            ComposedWorlds.PrepareShading(output: folder, sets: [.. Compositions.SelectMany(selector: static composed => composed.ShadeSets)]);
        }
    }

    /// <summary>Resolves each entry to the world it names and the worlds directory its package stands in, composing
    /// nothing.</summary>
    /// <param name="entries">Each entry: a package folder (its manifest names the world), or a world source or document
    /// inside one.</param>
    /// <param name="tree">The authored worlds directory the packages stand in, or <see langword="null"/> for the directory
    /// the first entry's package stands in.</param>
    /// <param name="resolved">Each entry's world, in order.</param>
    /// <param name="root">The worlds directory.</param>
    /// <param name="refusal">Why an entry names nothing an assembly can ship, or empty.</param>
    /// <returns><see langword="true"/> when every entry names a world in a package.</returns>
    public static bool TryResolve(IReadOnlyList<string> entries, string? tree, out IReadOnlyList<string> resolved, out string root, out string refusal) {
        ArgumentNullException.ThrowIfNull(argument: entries);

        var directory = ((tree is null) ? null : Path.GetFullPath(path: tree));
        var worlds = new List<string>();

        resolved = worlds;
        root = string.Empty;
        foreach (var named in entries) {
            var primary = Path.GetFullPath(path: named);

            if (!ComposedWorlds.TryResolvePrimary(entry: out var entry, primary: primary, reason: out var reason)) {
                refusal = $"{CliPaths.ToDisplay(fullPath: primary)} {reason}";
                return false;
            }
            if (!WorldPackageManifest.TryFindRoot(manifest: out _, path: entry, root: out var package)) {
                refusal = $"{CliPaths.ToDisplay(fullPath: primary)} lies in no asset package: an assembled folder ships packages, so the entry is in a folder holding a manifest.json.";
                return false;
            }
            directory ??= Path.GetDirectoryName(path: Path.TrimEndingDirectorySeparator(path: package))!;
            worlds.Add(item: entry);
        }
        if (directory is null) {
            refusal = "names no entry, so there is nothing to compose.";
            return false;
        }
        root = directory;
        refusal = string.Empty;
        return true;
    }
    /// <summary>Plans an assembly of resolved entries (<see cref="TryResolve"/>): composes each and unions the packages
    /// the compositions read.</summary>
    /// <param name="resolved">Each entry's world.</param>
    /// <param name="root">The worlds directory the packages stand in.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="InvalidDataException">An entry does not compose, or a composition reads a file outside the tree a
    /// folder would have to ship.</exception>
    public static Plan PlanOf(IReadOnlyList<string> resolved, string root) {
        var compositions = resolved.Select(selector: static entry => ComposedWorlds.Compose(primary: entry)).ToArray();

        return new Plan(Compositions: compositions, Shipment: WorldShipment.Union(shipments: [.. compositions.Select(selector: composed => WorldShipment.Of(composed: composed, tree: root))]), Tree: root);
    }
    /// <summary>Plans an assembly: resolves and composes each entry, and unions the packages the compositions read.</summary>
    /// <param name="entries">Each entry (<see cref="TryResolve"/>).</param>
    /// <param name="tree">The worlds directory, or <see langword="null"/> for the first entry's.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="refusal">Why an entry names nothing an assembly can ship, or empty.</param>
    /// <returns><see langword="true"/> when every entry names a world in a package.</returns>
    /// <exception cref="InvalidDataException">An entry does not compose, or a composition reads a file outside the
    /// tree.</exception>
    public static bool TryPlan(IReadOnlyList<string> entries, string? tree, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out Plan? plan, out string refusal) {
        plan = (TryResolve(entries: entries, refusal: out refusal, resolved: out var resolved, root: out var root, tree: tree) ? PlanOf(resolved: resolved, root: root) : null);
        return (plan is not null);
    }

    /// <summary>Assembles the hosted documents a silo stores: the entry composed with every neighbour it references,
    /// one validated document per canonical world name written into <paramref name="folder"/>, with the derived products
    /// they reference prewarmed into its shipping cache.</summary>
    /// <param name="entry">The primary world: a package folder, or a world source or document.</param>
    /// <param name="folder">The directory that receives the documents.</param>
    /// <returns>0 assembled; 2 the entry names no world.</returns>
    /// <exception cref="InvalidDataException">The entry or a neighbour does not compose or validate.</exception>
    public static int AssembleHosted(string entry, string folder) {
        var primary = Path.GetFullPath(path: entry);

        if (!ComposedWorlds.TryResolvePrimary(entry: out var resolved, primary: primary, reason: out var refusal)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: primary), why: refusal);
        }
        WriteHosted(composed: ComposedWorlds.Compose(primary: resolved), folder: Path.GetFullPath(path: folder));
        return CliExit.Success;
    }
    // Writes a composition's hosted documents and prewarms what they reference.
    private static void WriteHosted(ComposedWorlds.Composition composed, string folder) {
        ComposedWorlds.WriteDocuments(composed: composed, output: folder);
        new Plan(Compositions: [composed], Shipment: new WorldShipment(Files: [], Packages: [], Sources: []), Tree: folder).Prewarm(folder: folder, maps: true);
        Console.WriteLine(value: $"{Verb}: wrote {composed.Worlds.Count} hosted world document(s) into {CliPaths.ToDisplay(fullPath: folder)}, with {composed.PrimaryName} as the primary world.");
    }

    // Every argument is resolved and every entry composed before the lease is waited for, so a refusal or a world that
    // does not compose is reported at once; the build work (compiling the packages, the kernels, the derived products)
    // runs under the lease.
    private static int Run(IReadOnlyList<string> entries, string? tree, string folder, bool hosted, bool check, int waitSeconds, CancellationToken cancellationToken) {
        var output = Path.GetFullPath(path: folder);

        if (hosted && ((entries.Count != 1) || (tree is not null) || check)) {
            return CliExit.Refuse(verb: Verb, what: "--hosted", why: "writes one entry's hosted documents, so it takes exactly one entry and no --tree or --check.");
        }
        if ((entries.Count == 0) && (tree is null)) {
            return CliExit.Refuse(verb: Verb, what: "the selection", why: "names no entry and no --tree, so there is nothing to assemble.");
        }
        if ((entries.Count == 0) && !Directory.Exists(path: tree)) {
            return CliExit.Refuse(verb: Verb, what: $"--tree {CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: tree!))}", why: "is not a directory.");
        }

        var root = ((tree is null) ? string.Empty : Path.GetFullPath(path: tree));
        ComposedWorlds.Composition? composed = null;
        Plan? plan = null;

        try {
            if (hosted) {
                var primary = Path.GetFullPath(path: entries[0]);

                if (!ComposedWorlds.TryResolvePrimary(entry: out var resolved, primary: primary, reason: out var unhosted)) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: primary), why: unhosted);
                }
                composed = ComposedWorlds.Compose(primary: resolved);
            } else if (entries.Count > 0) {
                if (!TryResolve(entries: entries, refusal: out var refusal, resolved: out var resolved, root: out root, tree: tree)) {
                    return CliExit.Refuse(verb: Verb, what: "the entries", why: refusal);
                }
                plan = PlanOf(resolved: resolved, root: root);
                Console.WriteLine(value: $"{Verb}: the entries read {plan.Shipment.Packages.Count} package(s) ({string.Join(separator: ", ", values: plan.Shipment.Packages.Select(selector: static package => Path.GetFileName(path: package)))}) and {plan.Shipment.Files.Count} loose file(s); compiling {plan.Shipment.Sources.Count} source(s).");
            }
        } catch (InvalidDataException exception) {
            Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
            return CliExit.Failed;
        }
        if (!AssembleLease.TryHold(cancellationToken: cancellationToken, hold: out var hold, verb: Verb, waitSeconds: waitSeconds)) {
            return CliExit.Refused;
        }

        using (hold) {
            var worlds = Path.Combine(path1: output, path2: WorldsDirectoryName);

            try {
                if (composed is not null) {
                    WriteHosted(composed: composed, folder: output);
                    return CliExit.Success;
                }
                if (plan is null) {
                    var sources = TreeSources(root: root).ToArray();

                    return (check
                        ? CheckTree(destination: worlds, paths: sources, tree: root)
                        : LayTree(destination: worlds, paths: sources, tree: root));
                }
                if (check) {
                    return CheckTree(copy: plan.Shipment.Copy, destination: worlds, paths: plan.Shipment.Sources, tree: plan.Tree);
                }
                plan.Lay(folder: output, verb: Verb);
                plan.Prewarm(folder: output, maps: true);
            } catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException) {
                Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
                return CliExit.Failed;
            }
        }
        Console.WriteLine(value: $"{Verb}: {CliPaths.ToDisplay(fullPath: output)} holds the worlds and their derived products.");
        return CliExit.Success;
    }

    /// <summary>Creates the <c>assemble worlds</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var entries = new Argument<string[]>(name: "entries") { Arity = ArgumentArity.ZeroOrMore, Description = "Each world the folder ships: an asset package folder such as worlds/official (its manifest names the entry), or a .puck source or .world.json document inside one. The folder ships the packages the entries read, each whole, and no other." };
        var output = CliOptions.Output(description: "The World folder: the packages land in its worlds/ and the derived products in its shipping cache (derived/). Anything else it holds stays.", required: true);
        var tree = new Option<string?>(name: "--tree") { Description = "The authored worlds directory the packages stand in; absent, the directory the first entry's package stands in. With no entry, every world source and document under it is compiled and every other file copied, and nothing is prewarmed." };
        var hosted = new Option<bool>(name: "--hosted") { Description = "Write the one entry's hosted documents instead: the entry composed with every neighbour it references, one validated document per canonical world name in --output, as a silo stores them, with their derived products." };
        var check = new Option<bool>(name: "--check") { Description = "Lay the worlds out into a scratch directory and compare it with --output's worlds/ instead of writing: exit 1 naming every file a fresh run writes that it lacks or holds with other bytes, and every document, compiled world or stored package it holds that the run does not write." };
        var wait = HeavyLease.WaitOption();
        var command = new Command(
            description: "Assemble a runnable World folder's worlds: compose the entries, compile the packages they read into worlds/, and prewarm the products they reference.",
            name: "worlds"
        ) { entries, output, tree, hosted, check, wait };

        command.Detail(detail: """
            Each entry is composed with the engine's own composer, recording every file the composition reads; the packages
            those files lie in (the nearest manifest.json at or above each) ship whole into <output>/worlds/ in their
            authored layout: every world source compiled and validated into its documents with each compiled world (.puckb)
            beside them, every pipeline a compiled world names packaged into the store (worlds/packages/), and every other
            file copied. Every document, compiled world and stored package under worlds/ the run did not write is removed.
            The AGB BIOS, the Rust guests, each shown map's ground and the specialized shading kernels the composed worlds
            reference are then prewarmed into <output>/derived/ (the BIOS needs clang and ld.lld, a guest Rust with
            wasm32-unknown-unknown, when the cache misses). assemble player and assemble host build their worlds the same
            way. The work runs under the heavy lease.

            Exit codes: 0 assembled (or --check found the folder exactly what a fresh run writes); 1 an entry did not
            compose, a source did not compile or validate, or --check found a difference; 2 a refusal (an entry that names
            no world or lies in no package, an output inside the tree, the lease not granted within --wait).
            """);
        command.SetAction(action: (parse, cancellationToken) => Task.FromResult(result: Run(
            cancellationToken: cancellationToken,
            check: parse.GetValue(option: check),
            entries: (parse.GetValue(argument: entries) ?? []),
            folder: parse.GetRequiredValue(option: output),
            hosted: parse.GetValue(option: hosted),
            tree: parse.GetValue(option: tree),
            waitSeconds: parse.GetValue(option: wait)
        )));
        return command;
    }
}
