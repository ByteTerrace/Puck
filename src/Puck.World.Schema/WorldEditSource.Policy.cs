using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.World;

internal sealed partial class WorldEditSource {
    // Host and population are coarse setup inputs. The draw sites (backend and census),
    // placement expansion and settlement do not consume presentation and timeout settings.
    // Allow the ordinary parser to read those sections, then compare everything else.
    private static readonly WorldDocumentInputs PolicySections =
        WorldDocumentInputs.Of(WorldDocumentInput.Host, WorldDocumentInput.Bodies);

    private static bool SameSetup(WorldDefinition before, WorldDefinition after, WorldDocumentInputs changed) {
        if (changed.Contains(WorldDocumentInput.Host)) {
            if (before.HostRaw is not { } host || after.HostRaw is not { } next ||
                (host with {
                    Title = next.Title,
                    Fullscreen = next.Fullscreen,
                    Width = next.Width,
                    Height = next.Height,
                    TargetHertz = next.TargetHertz,
                    ExitAfterSeconds = next.ExitAfterSeconds,
                }) != next) { return false; }
        }
        if (changed.Contains(WorldDocumentInput.Bodies)) {
            if (before.PopulationRaw is not { } bodies || after.PopulationRaw is not { } next) { return false; }
            var policy = bodies with {
                ReconnectGraceSeconds = next.ReconnectGraceSeconds,
                SleepAfterSeconds = next.SleepAfterSeconds,
            };
            // The population is a struct containing lists. Compare their canonical contents,
            // including the complete arrival and placement policy, across a fresh parse.
            var expected = WorldDefinitionSerialization.Serialize(new WorldDefinition { PopulationRaw = policy });
            var actual = WorldDefinitionSerialization.Serialize(new WorldDefinition { PopulationRaw = next });
            if (!expected.AsSpan().SequenceEqual(actual)) { return false; }
        }
        return true;
    }

    // When a defaults import also writes the section, a value the root explicitly replaced
    // can change in place. Keep just the two small sections. Every other field, including
    // omitted defaults and their order, comes from the proved composition.
    private sealed record Overlay(byte[] Own, byte[] Merged) {
        private const int Limit = 32 * 1024;

        public static Overlay? Capture(string name, ReadOnlySpan<byte> own, WorldComposedDocument image) {
            if (name is not ("host" or "bodies") || own.Length > Limit ||
                (image.Layers?.Composed ?? image.CachedLayers?.Composed) is not { } members) { return null; }
            foreach (var member in members) {
                if (member.Name == name && member.Length <= Limit) {
                    return new(own.ToArray(), image.ComposedJson.AsSpan(member.Start, member.Length).ToArray());
                }
            }
            return null;
        }

        private static bool IsSetting(string section, string field, JsonValueKind kind) => (section, field, kind) switch {
            ("host", "width" or "height" or "targetHertz" or "exitAfterSeconds", JsonValueKind.Number) => true,
            ("host", "title", JsonValueKind.String) => true,
            ("host", "fullscreen", JsonValueKind.True or JsonValueKind.False) => true,
            ("bodies", "reconnectGraceSeconds" or "sleepAfterSeconds", JsonValueKind.Number) => true,
            _ => false,
        };

        public byte[]? Apply(string name, ReadOnlySpan<byte> value) {
            if (value.Length > Limit || WorldDefinitionFileSource.MembersOf(Own) is not { } before ||
                WorldDefinitionFileSource.MembersOf(value) is not { } after || before.Length != after.Length ||
                JsonNode.Parse(Merged) is not JsonObject merged) { return null; }
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < before.Length; i++) {
                var old = before[i];
                var item = after[i];
                if (old.Name != item.Name || !names.Add(item.Name)) { return null; }
                var original = Own.AsSpan(old.Start, old.Length);
                var replacement = value.Slice(item.Start, item.Length);
                if (original.SequenceEqual(replacement)) { continue; }
                if (merged[item.Name] is not JsonValue previous || !IsSetting(name, item.Name, previous.GetValueKind()) ||
                    !original.SequenceEqual(WorldDefinitionFileSource.Compact(previous)) ||
                    JsonNode.Parse(replacement) is not JsonValue next || !IsSetting(name, item.Name, next.GetValueKind())) { return null; }
                merged[item.Name] = next;
            }
            return WorldDefinitionFileSource.Compact(merged);
        }
    }
}
