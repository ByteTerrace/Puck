using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Cli.Docs;

/// <summary>Deterministic checks for root <c>AGENTS.md</c> and <c>.claude/skills/*/SKILL.md</c> files: keeps
/// <c>AGENTS.md</c> safely under every harness's truncation ceiling, validates skill frontmatter and names, enforces
/// per-skill and aggregate catalog description caps so negative trigger boundaries are never truncated, and flags
/// unlinked files under <c>references/</c>.</summary>
public static partial class DocsSkills {
    public const int MaxAgentsBytes = 16_000;
    public const int MaxAgentsLines = 180;
    public const int MaxDescriptionChars = 240;
    public const int MaxCatalogDescriptionChars = 3_600;

    [GeneratedRegex(pattern: "^[a-z0-9]+(-[a-z0-9]+)*$", options: RegexOptions.CultureInvariant)]
    private static partial Regex KebabName();

    /// <summary>Checks root <c>AGENTS.md</c> size and line budgets.</summary>
    internal static IEnumerable<(string Category, string Message)> CheckAgentsFile(string document, string[] lines, long byteLength) {
        if (byteLength > MaxAgentsBytes) {
            yield return ("agents", $"{document}:1: AGENTS.md is {byteLength} bytes (limit {MaxAgentsBytes} bytes; keep well under Antigravity's 24 KB and Codex's 32 KiB caps)");
        }

        if (lines.Length > MaxAgentsLines) {
            yield return ("agents", $"{document}:1: AGENTS.md has {lines.Length} lines (limit {MaxAgentsLines} lines; move domain playbooks to skills and deep reference to docs/)");
        }
    }
    /// <summary>Checks one <c>.claude/skills/&lt;name&gt;/SKILL.md</c> file and returns its parsed description length
    /// (for aggregate catalog budgeting) along with any findings.</summary>
    internal static (int DescriptionLength, List<(string Category, string Message)> Findings) CheckSkillFile(
        string document,
        string skillDirectory,
        string[] lines
    ) {
        var findings = new List<(string Category, string Message)>();
        var folderName = Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: skillDirectory));

        if (!TryParseFrontmatter(lines: lines, name: out var name, description: out var description, bodyStartLine: out var bodyStartLine, error: out var error)) {
            findings.Add(item: ("skill", $"{document}:1: {error}"));

            return (0, findings);
        }

        if (string.IsNullOrWhiteSpace(value: name)) {
            findings.Add(item: ("skill", $"{document}:1: frontmatter is missing required 'name'"));
        } else {
            if (!KebabName().IsMatch(input: name)) {
                findings.Add(item: ("skill", $"{document}:1: skill name '{name}' must be lowercase kebab-case"));
            }

            if (!string.Equals(a: name, b: folderName, comparisonType: StringComparison.Ordinal)) {
                findings.Add(item: ("skill", $"{document}:1: frontmatter name '{name}' does not match directory '{folderName}'"));
            }
        }

        var descriptionLength = 0;

        if (string.IsNullOrWhiteSpace(value: description)) {
            findings.Add(item: ("skill", $"{document}:1: frontmatter is missing required 'description'"));
        } else {
            descriptionLength = description.Length;
            if (descriptionLength > MaxDescriptionChars) {
                findings.Add(item: ("skill", $"{document}:1: skill description is {descriptionLength} chars (limit {MaxDescriptionChars} so harnesses that truncate around 250 chars never drop negative boundaries)"));
            }
        }

        if (!lines.Skip(count: bodyStartLine).Any(predicate: static line => !string.IsNullOrWhiteSpace(value: line))) {
            findings.Add(item: ("skill", $"{document}:{Math.Min(val1: lines.Length, val2: (bodyStartLine + 1))}: skill body is empty"));
        }

        var referencesDirectory = Path.Combine(path1: skillDirectory, path2: "references");

        if (Directory.Exists(path: referencesDirectory)) {
            var body = string.Join(separator: '\n', values: lines.Skip(count: bodyStartLine));

            foreach (var referencePath in Directory.EnumerateFiles(path: referencesDirectory, searchPattern: "*.md", searchOption: SearchOption.TopDirectoryOnly).Order(comparer: StringComparer.OrdinalIgnoreCase)) {
                var fileName = Path.GetFileName(path: referencePath);
                var expectedToken = $"references/{fileName}";

                if (!body.Contains(value: expectedToken, comparisonType: StringComparison.Ordinal)) {
                    findings.Add(item: ("skill", $"{document}:1: unlinked reference file '{expectedToken}' under {folderName}/references/"));
                }
            }
        }

        return (descriptionLength, findings);
    }
    /// <summary>Returns whether a repository-relative path is a skill's entry <c>SKILL.md</c>.</summary>
    internal static bool IsSkillEntry(string relativePath) {
        var segments = relativePath.Split(separator: '/');

        return ((segments.Length == 4) &&
            string.Equals(a: segments[0], b: ".claude", comparisonType: StringComparison.Ordinal) &&
            string.Equals(a: segments[1], b: "skills", comparisonType: StringComparison.Ordinal) &&
            string.Equals(a: segments[3], b: "SKILL.md", comparisonType: StringComparison.Ordinal));
    }
    /// <summary>Checks the aggregate description budget across all checked skills.</summary>
    internal static (string Category, string Message)? CheckCatalogBudget(int totalDescriptionChars, int skillCount) =>
        ((totalDescriptionChars > MaxCatalogDescriptionChars)
            ? ("skill", $".claude/skills: aggregate description catalog across {skillCount} skills is {totalDescriptionChars} chars (limit {MaxCatalogDescriptionChars})")
            : null);

    private static bool TryParseFrontmatter(
        string[] lines,
        out string? name,
        out string? description,
        out int bodyStartLine,
        out string error
    ) {
        name = null;
        description = null;
        bodyStartLine = 0;
        error = string.Empty;

        if ((lines.Length < 3) || (lines[0].Trim() != "---")) {
            error = "SKILL.md must open with YAML frontmatter ('---')";

            return false;
        }

        var closing = -1;

        for (var index = 1; (index < lines.Length); index++) {
            if (lines[index].Trim() == "---") {
                closing = index;

                break;
            }
        }

        if (closing < 0) {
            error = "YAML frontmatter is missing its closing '---'";

            return false;
        }

        bodyStartLine = (closing + 1);
        var i = 1;

        while (i < closing) {
            var line = lines[i];

            if (string.IsNullOrWhiteSpace(value: line) || line.TrimStart().StartsWith(value: '#')) {
                i++;

                continue;
            }

            var colon = line.IndexOf(value: ':');

            if (colon <= 0) {
                error = $"malformed frontmatter line {i + 1}: '{line}'";

                return false;
            }

            var key = line[..colon].Trim();
            var rawValue = line[(colon + 1)..].Trim();

            if (rawValue is ">" or ">-" or "|" or "|-") {
                var folded = rawValue.StartsWith(value: '>');
                var builder = new StringBuilder();

                i++;
                while ((i < closing) && ((lines[i].Length == 0) || char.IsWhiteSpace(c: lines[i][0]))) {
                    var part = lines[i].Trim();

                    if (part.Length > 0) {
                        if (builder.Length > 0) {
                            builder.Append(value: (folded ? ' ' : '\n'));
                        }

                        builder.Append(value: part);
                    }

                    i++;
                }

                AssignField(key: key, value: builder.ToString(), name: ref name, description: ref description);

                continue;
            }

            AssignField(key: key, value: Unquote(value: rawValue), name: ref name, description: ref description);
            i++;
        }

        return true;
    }
    private static void AssignField(string key, string value, ref string? name, ref string? description) {
        if (string.Equals(a: key, b: "name", comparisonType: StringComparison.Ordinal)) {
            name = value;
        } else if (string.Equals(a: key, b: "description", comparisonType: StringComparison.Ordinal)) {
            description = value;
        }
    }
    private static string Unquote(string value) {
        if ((value.Length >= 2) && (((value[0] == '"') && (value[^1] == '"')) || ((value[0] == '\'') && (value[^1] == '\'')))) {
            return value[1..^1];
        }

        return value;
    }
}
