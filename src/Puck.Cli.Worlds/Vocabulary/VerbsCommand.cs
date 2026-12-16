using System.CommandLine;
using System.Text.Json;
using Puck.World;

namespace Puck.Cli.Vocabulary;

// The `puck generate verbs` verb: boots this checkout's Puck.World over the official world headless and windowed, reads each
// boot's `world.affordances` manifest, and writes the union of the engine verbs (never the world's authored commands)
// as the console verb catalog Puck.World.Vocabulary embeds, or under --check compares. Some modules register only in
// a rendered World, so neither boot alone holds every verb; the catalog marks those `"rendered": true`.
// --headless-only boots headless alone and keeps only the catalogued verbs marked rendered, so a host without a free
// GPU still sees a headless verb the engine dropped, added or changed; a rendered verb's own change waits for a full run.
// Exit 0 wrote or matched, 1 check found drift, 2 a boot failed, a usage error or a missing repository root.
public static class VerbsCommand {
    private const string RelativePath = "src/Puck.World.Vocabulary/Assets/puck.console.verbs.json";
    private const string Verb = "generate verbs";
    private const string ProductName = "verbs";

    /// <summary>The catalog a headless boot stands for: the verbs it registered, and from the catalog it replaces only
    /// the verbs marked as registered by a rendered World alone, which stay marked. A catalogued verb not so marked
    /// that the boot lacks is dropped, so a check sees it gone.</summary>
    /// <param name="booted">The verbs the headless boot registered, by name.</param>
    /// <param name="existing">The catalog being replaced, if there is one.</param>
    /// <param name="renderedOnly">Receives the names that stay marked rendered.</param>
    public static void KeepRendered(Dictionary<string, Puck.Commands.CommandMetadata> booted, System.Text.Json.JsonDocument? existing, ISet<string> renderedOnly) {
        if (existing is null) { return; }
        var rendered = WorldConsoleVerbCatalog.RenderedOnly(json: existing);

        foreach (var (name, verb) in WorldConsoleVerbCatalog.Parse(json: existing)) {
            // Compiled binding handles are internal destinations, never authored console vocabulary.
            if (!rendered.Contains(item: name) || name.StartsWith(comparisonType: StringComparison.Ordinal, value: "channel.logical.")) { continue; }
            if (booted.TryAdd(key: name, value: verb)) { _ = renderedOnly.Add(item: name); }
        }
    }

    private static int Run(bool check, bool headlessOnly, string? worldArtifact, string? cacheDirectory) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return CliExit.Refused;
        }

        using var run = RunDirectory.Create(prefix: "puck-verbs-");
        var runDirectory = run.Path;
        if (!WorldConsoleVerbs.TryEnumerate(repositoryRoot: repositoryRoot, runDirectory: runDirectory,
            verb: Verb, verbs: out var rows, renderedOnly: out var renderedOnly, error: out var error, headlessOnly: headlessOnly,
            worldArtifact: worldArtifact, cacheDirectory: cacheDirectory)) {
            return run.Conclude(exitCode: CliExit.Refuse(verb: Verb, what: "the World boot", why: error));
        }
        var verbs = rows.Values.Select(selector: WorldConsoleVerbCatalog.ReadVerb)
            .ToDictionary(keySelector: static metadata => metadata.Name, comparer: StringComparer.Ordinal);

        if (headlessOnly) {
            var path = Path.Combine(path1: repositoryRoot, path2: RelativePath);

            using var existing = (File.Exists(path: path) ? JsonDocument.Parse(json: File.ReadAllText(path: path)) : null);

            KeepRendered(booted: verbs, existing: existing, renderedOnly: renderedOnly);
        }

        return run.Conclude(exitCode: (CliGeneratedFile.WriteOrCheck(
            check: check,
            detail: $" ({verbs.Count} verbs, {renderedOnly.Count} only in a rendered World{(headlessOnly ? ", carried from the catalog unchecked" : string.Empty)})",
            relativePath: RelativePath,
            repositoryRoot: repositoryRoot,
            source: (headlessOnly ? "the headless World's world.affordances and the catalog's rendered-only verbs" : "the headless and windowed Worlds' world.affordances"),
            text: WorldConsoleVerbCatalog.Render(renderedOnly: renderedOnly, verbs: verbs.Values),
            verb: Verb
        )
            ? CliExit.Success
            : CliExit.Failed));
    }

    /// <summary>The <c>puck generate verbs</c> product: it builds and boots a World, so it runs only by name.</summary>
    public static CliGeneratedProduct Product { get; } = new(
        Builds: true,
        Create: Create,
        Run: static check => Run(cacheDirectory: null, check: check, headlessOnly: false, worldArtifact: null)
    );

    private static Command Create() {
        var worldArtifact = new Option<string?>(name: "--world-artifact") { Description = "Use this already-built Puck.World.dll instead of building the checkout." };
        var cacheDirectory = new Option<string?>(name: "--cache-dir") { Description = "The device-cache root for both World boots; absent uses the per-user store." };
        var check = CliOptions.Check(description: "Boot, regenerate in memory and compare against src/Puck.World.Vocabulary/Assets/puck.console.verbs.json; write nothing, and exit 1 naming the first differing line.");
        var headlessOnly = new Option<bool>(name: "--headless-only") {
            Description = "Boot headless alone (no GPU) and keep only the catalogued verbs marked as registered by a rendered World alone; a headless verb the engine dropped is drift. A rendered verb's own change waits for a full run.",
        };
        var command = new Command(
            description: "Generate or check the console verb catalog authored commands are validated against.",
            name: ProductName
        ) { check, headlessOnly, worldArtifact, cacheDirectory };

        command.SetAction(action: parseResult => Run(check: parseResult.GetValue(option: check), headlessOnly: parseResult.GetValue(option: headlessOnly), worldArtifact: parseResult.GetValue(option: worldArtifact), cacheDirectory: parseResult.GetValue(option: cacheDirectory)));

        return command.Detail(detail: """
            Builds this checkout's Puck.World (Release), or uses --world-artifact <Puck.World.dll>,
            boots it over the official world (worlds/official) headless and
            then windowed (a GPU leg), and reads each boot's world.affordances manifest: every
            registered verb with its bindability and audience. The union of the engine's verbs,
            never the world's authored commands, is written as the catalog Puck.World.Vocabulary
            embeds (WorldConsoleVerbCatalog). `puck compile` (and `puck lint`) checks a document's
            `commands` rows against it where no World runs, refusing an engine-verb name, an
            operator or unbindable line and a line calling a verb no boot shape registers; a live
            registry reads it so a line naming a verb only a rendered World registers passes a
            headless boot and is refused at dispatch there instead. Regenerate after adding,
            renaming or changing the bindability or audience of a console verb.

            A verb only the windowed boot registers is marked "rendered": true, so --headless-only can
            keep those and still see a headless verb the engine dropped, added or changed.

            Exit codes: 0 written or matched; 1 the check found drift; 2 a boot failed or no checkout.

            Written to: src/Puck.World.Vocabulary/Assets/puck.console.verbs.json.
            --cache-dir names the device-cache root both boots use instead of the per-user store.
            """);
    }
}
