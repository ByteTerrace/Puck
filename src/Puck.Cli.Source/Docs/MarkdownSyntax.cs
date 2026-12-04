using System.Text.RegularExpressions;

namespace Puck.Cli.Docs;

/// <summary>Shared Markdown syntax patterns and generated-section comment markers used across CLI verbs.</summary>
public static partial class MarkdownSyntax {
    /// <summary>The closing HTML comment marker of a generated section.</summary>
    public const string GeneratedSectionEnd = "<!-- /GENERATED -->";

    /// <summary>Builds the opening HTML comment marker of a generated section named <paramref name="source"/>.</summary>
    /// <param name="source">The generating verb or source label.</param>
    /// <returns>The opening marker (<c>&lt;!-- GENERATED: … --&gt;</c>).</returns>
    public static string GeneratedSectionBegin(string source) => $"<!-- GENERATED: {source} -->";

    /// <summary>Matches a CommonMark ATX heading: up to three spaces of indent, one to six <c>#</c> characters, and
    /// optional heading text (group 1) without a trailing closing <c>#</c> run.</summary>
    /// <returns>The compiled heading pattern.</returns>
    [GeneratedRegex(pattern: @"^ {0,3}#{1,6}(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$")]
    public static partial Regex AtxHeading();

    /// <summary>Matches an unordered or ordered Markdown list bullet prefix, capturing leading indentation in group
    /// <c>indent</c>.</summary>
    /// <returns>The compiled list bullet pattern.</returns>
    [GeneratedRegex(pattern: @"^(?<indent>\s*)(?:[-+*]|\d+[.)])\s+")]
    public static partial Regex Bullet();

    /// <summary>Matches a single-backtick inline code span, capturing its content in group 1.</summary>
    /// <returns>The compiled code-span pattern.</returns>
    [GeneratedRegex(pattern: @"`([^`]+)`")]
    public static partial Regex Backticked();

    /// <summary>Matches Markdown emphasis delimiters (<c>*</c> runs and non-intraword <c>_</c> runs) that render as no
    /// text while leaving <c>snake_case</c> underscores intact.</summary>
    /// <returns>The compiled emphasis delimiter pattern.</returns>
    [GeneratedRegex(pattern: @"\*+|(?<![\p{L}\p{N}])_+|_+(?![\p{L}\p{N}])")]
    public static partial Regex EmphasisDelimiter();

    /// <summary>Matches the opening line of a generated section (<c>&lt;!-- GENERATED … --&gt;</c>).</summary>
    /// <returns>The compiled generated-section open pattern.</returns>
    [GeneratedRegex(pattern: @"^\s*<!--\s*GENERATED\b", options: RegexOptions.IgnoreCase)]
    public static partial Regex GeneratedSectionOpen();

    /// <summary>Matches the closing marker of a generated section (<see cref="GeneratedSectionEnd"/>).</summary>
    /// <returns>The compiled generated-section close pattern.</returns>
    [GeneratedRegex(pattern: @"<!--\s*/GENERATED\s*-->", options: RegexOptions.IgnoreCase)]
    public static partial Regex GeneratedSectionClose();
}
