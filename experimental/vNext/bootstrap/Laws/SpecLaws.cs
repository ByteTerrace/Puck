using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>What the specs' tables say against what the code says.</summary>
public static partial class SpecLaws {
    [GeneratedRegex(@"^\| `([A-Z]{3}[0-9]{2})` \| `(.*?)`", RegexOptions.Multiline)] private static partial Regex Row();
    [GeneratedRegex("\"([A-Z]{3}[0-9]{2})\",\\s*(?=\\$?\")")] private static partial Regex Given();
    [GeneratedRegex(@"\{[^{}]*\}")] private static partial Regex Hole();

    /// <summary>A string literal's text from <paramref name="at"/>, each interpolation as <c>{}</c>, and where it ends.</summary>
    static string Literal(string source, ref int at) {
        var holes = source[at] == '$';
        at += holes ? 2 : 1;
        var text = new StringBuilder();
        while (source[at] != '"') {
            if (source[at] == '\\') {
                text.Append(source[at + 1] switch { 'n' => '\n', 't' => '\t', var c => c });
                at += 2;
            } else if (holes && source[at] == '{' && source[at + 1] != '{') {
                for (var deep = 0; deep > 0 || source[at] != '}';) {
                    if (source[at] == '"' || (source[at] == '$' && source[at + 1] == '"')) {
                        Literal(source, ref at);
                        continue;
                    }
                    deep += source[at] switch { '{' => 1, '}' => -1, _ => 0 };
                    if (deep == 0) {
                        break;
                    }
                    at++;
                }
                text.Append("{}");
                at++;
            } else {
                at += holes && source[at] is '{' or '}' ? 1 : 0;
                text.Append(source[at++]);
            }
        }
        at++;
        return text.ToString();
    }

    /// <summary>
    /// Where the formats refuse a code in one way, a spec's table gives that text word for word, with a hole wherever the code has one. A code
    /// refused in several ways has a text for each, and its row says what they share. Every code the formats refuse is in some spec.
    /// </summary>
    [Law("spec/refusal-texts")]
    public static void Refusals() {
        var specs = Directory.GetFiles(Paths.Spec, "*.md").ToDictionary(f => Path.GetFileName(f)!, f => File.ReadAllText(f).ReplaceLineEndings("\n"), StringComparer.Ordinal);
        var rows = specs.SelectMany(s => Row().Matches(s.Value).Select(m => (Spec: s.Key, Code: m.Groups[1].Value, Text: Hole().Replace(m.Groups[2].Value, "{}")))).ToLookup(r => r.Code, StringComparer.Ordinal);
        var given = new List<(string Code, string Text, string At)>();
        foreach (var file in Directory.GetFiles(Path.Combine(Paths.Root, "bootstrap", "Formats"), "*.cs")) {
            var source = File.ReadAllText(file);
            foreach (Match m in Given().Matches(source)) {
                var at = m.Index + m.Length;
                given.Add((m.Groups[1].Value, Literal(source, ref at), $"{Path.GetFileName(file)}:{source.AsSpan(0, m.Index).Count('\n') + 1}"));
            }
        }
        var compared = 0;
        foreach (var code in given.GroupBy(g => g.Code, StringComparer.Ordinal)) {
            Assert.True(specs.Values.Any(s => s.Contains($"`{code.Key}`", StringComparison.Ordinal)) || rows.Contains(code.Key), $"{code.First().At} refuses {code.Key}, which no spec names");
            // A few words are the part a reader's own sentence takes, such as "image" in "image ends inside ...": a way of its own.
            if (rows.Contains(code.Key) && code.First().Text.Length > 24 && code.Select(g => g.Text).Distinct(StringComparer.Ordinal).Count() == 1) {
                Assert.True(rows[code.Key].Any(r => r.Text == code.First().Text), $"{code.First().At} and spec/{rows[code.Key].First().Spec} give {code.Key} two texts:\n  {code.First().Text}\n  {rows[code.Key].First().Text}");
                compared++;
            }
        }
        Assert.True(compared > 50, $"{compared} codes compared");
    }
}
