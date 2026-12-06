using System.Text.Json.Nodes;

namespace Puck.World.Transpiler.Decompiler;

public static partial class WorldDecompiler {
    /// <summary>Returns the unit suffix a field's numeric value prints with, or <see langword="null"/> when it
    /// prints bare. The unit comes from the model's schema metadata (<see cref="WorldCallArguments.MemberUnit"/>) —
    /// the same metadata the emitter converts against — so a field that reads as degrees or seconds on the way in
    /// prints that way on the way out.</summary>
    /// <remarks>Only identity-conversion units are printed: a suffix the emitter would scale by would round-trip a
    /// different number than the document holds.</remarks>
    private static string? UnitSuffixFor(Type? holder, string fieldKey, JsonValue value) {
        if (
            (holder is null) ||
            value.TryGetValue<string>(value: out _) ||
            value.TryGetValue<bool>(value: out _)
        ) {
            return null;
        }

        return WorldCallArguments.MemberUnit(member: fieldKey, owner: holder) switch {
            "deg" => "deg",
            "s" => "s",
            _ => null,
        };
    }
}
