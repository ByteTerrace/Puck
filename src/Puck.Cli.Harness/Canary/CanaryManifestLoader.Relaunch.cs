using System.Text.Json;

namespace Puck.Cli.Canary;

public static partial class CanaryManifestLoader {
    // A relaunch names either a saved file inside the leg's run directory (world.save {run}/<name>) or a source fixture
    // inside the repository. Naming neither boots the leg's own world again.
    private static CanaryRelaunch ReadRelaunch(JsonElement element, string context, string repositoryRoot, string canaryDirectory) {
        var row = CliStrictJson.RequireObject(
            context: context,
            element: element,
            refusal: Refusal
        );

        CliStrictJson.RequireOnlyMembers(
            element: row,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "commands",
            "script",
            "sourceWorld",
            "world"
        );

        var world = (row.TryGetProperty(propertyName: "world", value: out _)
            ? CliStrictJson.ReadRequiredString(
                context: context,
                element: row,
                member: "world",
                refusal: Refusal
            )
            : null);

        if (
            (world is not null) &&
            ((world.IndexOfAny(anyOf: ['/', '\\']) >= 0) ||
            (world is "." or "..") ||
            string.IsNullOrWhiteSpace(value: world))
        ) {
            throw new CanaryManifestRefusal(message: $"{context} world '{world}' must be a bare file name the first boot writes into the leg's run directory.");
        }

        var scriptPath = ResolveFile(
            basePath: canaryDirectory,
            containmentRoot: repositoryRoot,
            context: $"{context} script",
            rawPath: CliStrictJson.ReadRequiredString(
                context: context,
                element: row,
                member: "script",
                refusal: Refusal
            )
        );

        var sourceWorld = (row.TryGetProperty(propertyName: "sourceWorld", value: out _)
            ? ResolveFile(basePath: repositoryRoot, containmentRoot: repositoryRoot, context: $"{context} sourceWorld",
                rawPath: CliStrictJson.ReadRequiredString(context: context, element: row, member: "sourceWorld", refusal: Refusal))
            : null);

        if ((world is not null) && (sourceWorld is not null)) {
            throw new CanaryManifestRefusal(message: $"{context} names both a saved world and a sourceWorld; choose one.");
        }

        return new CanaryRelaunch(
            Commands: ReadCommands(
                context: context,
                element: row,
                scriptPath: scriptPath
            ),
            ScriptPath: scriptPath,
            WorldSourcePath: sourceWorld,
            WorldFileName: world
        );
    }
}
