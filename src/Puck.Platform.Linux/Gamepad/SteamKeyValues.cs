using System.Text;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>Reads one value from a file in Valve's KeyValues text format: quoted keys, each with a quoted value or a block
/// in braces.</summary>
internal static class SteamKeyValues {
    /// <summary>Finds a value by the keys that lead to it.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="path">The keys from the outermost in, matched without regard to case, as Steam does.</param>
    /// <returns>The value, or <see langword="null"/> when no such value exists.</returns>
    public static string? Find(string text, params ReadOnlySpan<string> path) {
        var position = 0;
        var depth = 0;
        var matched = 0;
        string? key = null;

        while (TryReadToken(text: text, position: ref position, isQuoted: out var isQuoted, token: out var token)) {
            if (isQuoted) {
                if (key is null) {
                    key = token;
                } else {
                    if (
                        (matched == depth) &&
                        (matched == (path.Length - 1)) &&
                        Matches(key: key, name: path[matched])
                    ) {
                        return token;
                    }

                    key = null;
                }
            } else if (token == "{") {
                if (
                    (matched == depth) &&
                    (matched < (path.Length - 1)) &&
                    (key is not null) &&
                    Matches(key: key, name: path[matched])
                ) {
                    ++matched;
                }

                ++depth;
                key = null;
            } else if (token == "}") {
                --depth;

                // The block that matched has ended without the value.
                if (matched > depth) {
                    return null;
                }

                key = null;
            }
        }

        return null;
    }

    private static bool Matches(string key, string name) => string.Equals(a: key, b: name, comparisonType: StringComparison.OrdinalIgnoreCase);
    private static bool TryReadToken(string text, ref int position, out string token, out bool isQuoted) {
        isQuoted = false;
        token = string.Empty;

        while (position < text.Length) {
            var current = text[position];

            if (char.IsWhiteSpace(c: current) || (current == '\uFEFF')) {
                ++position;
            } else if (current is '{' or '}') {
                ++position;
                token = ((current == '{') ? "{" : "}");

                return true;
            } else if (current == '"') {
                var value = new StringBuilder();

                for (++position; ((position < text.Length) && (text[position] != '"')); ++position) {
                    if ((text[position] == '\\') && ((position + 1) < text.Length)) {
                        ++position;
                    }

                    _ = value.Append(value: text[position]);
                }

                ++position;
                isQuoted = true;
                token = value.ToString();

                return true;
            } else {
                // A comment or a bare word; neither appears where a value is looked for.
                while ((position < text.Length) && (text[position] != '\n')) {
                    ++position;
                }
            }
        }

        return false;
    }
}
