using System.Text.Json;

namespace Puck.Cli.Canary;

public static partial class CanaryManifestLoader {
    private static CanaryLeg ReadLeg(JsonElement element, string id, string name, string repositoryRoot, string canaryDirectory) {
        var context = $"canary '{id}' {name} leg";

        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "commands",
            "entry",
            "expect",
            "relaunch",
            "runSchedule",
            "script",
            "world"
        );

        var worldPath = ResolveFile(
            basePath: repositoryRoot,
            containmentRoot: repositoryRoot,
            context: $"{context} world",
            rawPath: CliStrictJson.ReadRequiredString(context: context, element: element, member: "world", refusal: Refusal)
        );
        var scriptPath = ResolveFile(
            basePath: canaryDirectory,
            containmentRoot: repositoryRoot,
            context: $"{context} script",
            rawPath: CliStrictJson.ReadRequiredString(context: context, element: element, member: "script", refusal: Refusal)
        );

        return new CanaryLeg(
            Assertions: ReadAssertions(context: context, element: element),
            Commands: ReadCommands(context: context, element: element, scriptPath: scriptPath),
            Entry: ReadEntry(context: context, element: element, worldPath: worldPath),
            Name: name,
            Relaunch: (element.TryGetProperty(propertyName: "relaunch", value: out var relaunch)
                ? ReadRelaunch(canaryDirectory: canaryDirectory, context: $"{context} relaunch", element: relaunch, repositoryRoot: repositoryRoot)
                : null),
            RunSchedule: ReadFlag(context: context, element: element, member: "runSchedule"),
            ScriptPath: scriptPath,
            WorldPath: worldPath
        );
    }
    // The declared world a composition source boots in place of its entry: only a .puck source declares several.
    private static string? ReadEntry(JsonElement element, string context, string worldPath) {
        if (!element.TryGetProperty(propertyName: "entry", value: out var entry)) {
            return null;
        }
        if ((entry.ValueKind != JsonValueKind.String) || string.IsNullOrWhiteSpace(value: entry.GetString())) {
            throw new CanaryManifestRefusal(message: $"{context} entry must be a non-empty world name.");
        }
        if (!worldPath.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: ".puck")) {
            throw new CanaryManifestRefusal(message: $"{context} entry names a declared world of a composition source, and its world is not a .puck source.");
        }

        return entry.GetString();
    }
    // An optional boolean member: absent is false.
    private static bool ReadFlag(JsonElement element, string context, string member) => (element.TryGetProperty(propertyName: member, value: out var flag) && (flag.ValueKind switch {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new CanaryManifestRefusal(message: $"{context} {member} must be true or false."),
    }));
}
