using System.CommandLine;
using System.Runtime.CompilerServices;

namespace Puck.Cli;

/// <summary>
/// A retired <c>puck</c> verb or sub-verb and what replaced it, so callers arriving with stale commands are refused with
/// the current command rather than an unexplained unknown-verb error.
/// </summary>
/// <param name="Retired">The retired command path tokens after <c>puck</c>, such as <c>["docs", "links"]</c>.</param>
/// <param name="Replacement">The replacement command path tokens after <c>puck</c>, or <see langword="null"/> when the
/// verb was removed without a direct replacement.</param>
/// <param name="Note">Optional short guidance printed after the replacement or removal sentence.</param>
/// <param name="StandaloneFlags">For an old subcommand which is now a valid query term, reserve only the
/// standalone invocation and its listed flags. Separate a literal term with <c>--</c>.</param>
public sealed record CliRetiredVerb(string[] Retired, string[]? Replacement, string? Note = null, string[]? StandaloneFlags = null);
/// <summary>A command line that reached a retired verb: what it typed and what replaced it.</summary>
/// <param name="Command">The retired command, such as <c>puck docs links</c>.</param>
/// <param name="Replacement">The live command that replaced it, extended along any subcommands the caller typed that
/// the replacement still holds, or <see langword="null"/> when the verb was removed.</param>
/// <param name="Note">The retirement's guidance, if any.</param>
public readonly record struct CliRetiredMatch(string Command, string? Replacement, string? Note);
/// <summary>
/// First-guess guidance for <c>puck</c> invocations: retired-verb refusals pointing to their replacements, and hints
/// for misspelled or foreign options and subcommands.
/// </summary>
public static class CliGuidance {
    [SideTable(reason: "attaches the retired-verb registry to the composed RootCommand")]
    private static readonly ConditionalWeakTable<RootCommand, IReadOnlyList<CliRetiredVerb>> RetiredTables = [];
    [SideTable(reason: "attaches per-command foreign-option hints")]
    private static readonly ConditionalWeakTable<Command, Dictionary<string, string>> OptionHints = [];
    [SideTable(reason: "attaches per-command foreign-subcommand hints")]
    private static readonly ConditionalWeakTable<Command, Dictionary<string, string>> SubcommandHints = [];
    private static readonly (string[] Foreign, string Target, string Hint)[] CrossVerbOptionHints = [
        (["-o", "--out", "--out-dir", "--output-directory", "--output-file"], "--output", "Use '--output' instead."),
        (["--verify", "--dry-run", "--what-if"], "--check", "Use '--check' instead."),
        (["--concurrency", "-j"], "--jobs", "Use '--jobs' instead."),
        (["--timeout"], "--timeout-seconds", "Use '--timeout-seconds' instead."),
        (["--timeout"], "--wait", "Use '--wait' (seconds) instead."),
        (["--files"], "--file-list", "Use '--file-list' instead."),
        (["--format"], "--json", "Use '--json' for machine-readable output."),
        (["--limit"], "--max-results", "Use '-M' / '--max-results' instead."),
        (["--limit"], "--top", "Use '--top' instead."),
        (["-q"], "--quiet", "Use '--quiet' instead."),
        (["-i"], "--ignore-case", "Use '--ignore-case' instead."),
        (["-n"], "--name", "Use '--name' instead."),
        (["-V"], "--version", "Use '--version' instead."),
    ];

    /// <summary>Registers guidance on <paramref name="command"/> for foreign or expected option spellings that do not
    /// exist on this command.</summary>
    /// <param name="command">The command to attach the hints to.</param>
    /// <param name="hint">The hint text printed when one of <paramref name="foreignOptions"/> is typed.</param>
    /// <param name="foreignOptions">Option tokens (with leading dashes) that trigger <paramref name="hint"/>.</param>
    /// <returns><paramref name="command"/>.</returns>
    public static Command HintOption(this Command command, string hint, params string[] foreignOptions) {
        var map = OptionHints.GetValue(key: command, createValueCallback: static _ => new Dictionary<string, string>(comparer: StringComparer.Ordinal));

        foreach (var token in foreignOptions) {
            map[token] = hint;
        }

        return command;
    }
    /// <summary>Registers guidance on <paramref name="command"/> for foreign or expected subcommand names that do not
    /// exist on this command.</summary>
    /// <param name="command">The command to attach the hints to.</param>
    /// <param name="hint">The hint text printed when one of <paramref name="foreignSubcommands"/> is typed.</param>
    /// <param name="foreignSubcommands">Subcommand names that trigger <paramref name="hint"/>.</param>
    /// <returns><paramref name="command"/>.</returns>
    public static Command HintSubcommand(this Command command, string hint, params string[] foreignSubcommands) {
        var map = SubcommandHints.GetValue(key: command, createValueCallback: static _ => new Dictionary<string, string>(comparer: StringComparer.Ordinal));

        foreach (var name in foreignSubcommands) {
            map[name] = hint;
        }

        return command;
    }

    /// <summary>Foreign spellings and their exact advice for a projected command.</summary>
    public static Dictionary<string, string>? Hints(Command command, bool options) =>
        ((options ? OptionHints : SubcommandHints).TryGetValue(key: command, value: out var hints) ? new(hints, StringComparer.Ordinal) : null);

    internal static void RegisterRetired(RootCommand root, IReadOnlyList<CliRetiredVerb> retired) =>
        RetiredTables.AddOrUpdate(key: root, value: retired);

    /// <summary>Whether <paramref name="root"/> carries a retired-verb registry. Only the complete <c>puck</c> tree does,
    /// since every replacement it names must resolve there; a partial composition (one extension's own verbs) does
    /// not, so it cannot judge which commands exist.</summary>
    /// <param name="root">The composed root command.</param>
    /// <returns><see langword="true"/> when <paramref name="root"/> was composed with retired verbs.</returns>
    public static bool IsCompleteTree(RootCommand root) => RetiredTables.TryGetValue(key: root, value: out _);
    /// <summary>Checks whether <paramref name="args"/> invokes a retired verb registered on <paramref name="root"/>, and
    /// formats the refusal naming its replacement.</summary>
    /// <param name="args">The raw command-line arguments.</param>
    /// <param name="root">The composed root command.</param>
    /// <param name="message">The refusal message when a retired verb matched.</param>
    /// <returns><see langword="true"/> when <paramref name="args"/> targets a retired verb; otherwise
    /// <see langword="false"/>.</returns>
    public static bool TryMatchRetired(string[] args, RootCommand root, out string message) {
        if (!TryRetired(args: args, match: out var match, root: root)) {
            message = string.Empty;
            return false;
        }

        var note = (string.IsNullOrWhiteSpace(value: match.Note) ? string.Empty : $" {match.Note}");

        message = ((match.Replacement is { } replacement)
            ? $"{match.Command} was replaced by '{replacement}'.{note}\nRun '{replacement} --help' for usage."
            : $"{match.Command} was removed.{note}");
        return true;
    }
    /// <summary>Resolves the retired verb <paramref name="args"/> invokes on <paramref name="root"/>, if any: the longest
    /// registered retired path it starts with, and the live command that replaced it.</summary>
    /// <param name="args">The command-line arguments after the tool name.</param>
    /// <param name="root">The composed root command.</param>
    /// <param name="match">The retired command and its replacement when one matched.</param>
    /// <returns><see langword="true"/> when <paramref name="args"/> targets a retired verb; otherwise
    /// <see langword="false"/>.</returns>
    public static bool TryRetired(string[] args, RootCommand root, out CliRetiredMatch match) {
        match = default;

        if (!RetiredTables.TryGetValue(key: root, value: out var retired) || (retired.Count == 0)) {
            return false;
        }

        CliRetiredVerb? best = null;

        foreach (var entry in retired) {
            if ((entry.Retired.Length > (best?.Retired.Length ?? 0)) &&
                args.AsSpan().StartsWith(value: entry.Retired) &&
                IsRetiredPath(args: args, entry: entry, root: root)) {
                best = entry;
            }
        }

        if (best is null) {
            return false;
        }

        var oldCommand = $"{CliHelp.ToolName} {string.Join(separator: ' ', values: best.Retired)}";
        string? newCommand = null;

        if (best.Replacement is { } replacement) {
            // A renamed group can keep its children (world release status -> deployment status).
            // Extend the answer only along visible, registered subcommands, never through an operand.
            Command? target = root;

            foreach (var name in replacement) {
                target = target?.Subcommands.FirstOrDefault(predicate: sub => (sub.Name == name));
            }

            newCommand = $"{CliHelp.ToolName} {string.Join(separator: ' ', values: replacement)}";

            for (var i = best.Retired.Length; ((i < args.Length) && (target is not null)); i++) {
                var token = args[i];

                target = target.Subcommands.FirstOrDefault(predicate: sub => (!sub.Hidden && (sub.Name == token)));
                if (target is not null) {
                    newCommand += $" {target.Name}";
                }
            }
        }

        match = new CliRetiredMatch(Command: oldCommand, Note: best.Note, Replacement: newCommand);
        return true;
    }

    // System.CommandLine can skip a bad command name, bind a later operand as the verb and diagnose the
    // earlier tokens against that unrelated verb. Stop at the first unknown name in a command-only path.
    internal static bool TryUnknownCommand(RootCommand root, string[] args, out string message) {
        Command current = root;

        message = string.Empty;

        for (var i = 0; (i < args.Length); i++) {
            var token = args[i];

            if ((current.Subcommands.Count == 0) || (current.Arguments.Count != 0) || token.StartsWith(value: '-') || token.StartsWith(value: '[')) {
                break;
            }
            if (current.Subcommands.FirstOrDefault(predicate: sub => ((sub.Name == token) || sub.Aliases.Contains(item: token))) is { } child) {
                current = child;
                continue;
            }

            var prefix = string.Join(separator: ' ', values: new[] { CliHelp.ToolName }.Concat(second: args.Take(count: i)));
            var hint = SubcommandHint(command: current, commandPrefix: prefix, token: token);

            if ((i == 0) && (token == "help") && (args.Length > 1)) {
                var path = args[1..];

                if (TryMatchRetired(args: path, message: out message, root: root)) {
                    return true;
                }
                Command? target = root;

                foreach (var name in path) {
                    target = target?.Subcommands.FirstOrDefault(predicate: sub => (!sub.Hidden && (sub.Name == name)));
                }
                if (target is not null) {
                    message = $"Run '{prefix} {string.Join(separator: ' ', values: path)} --help' for usage.";
                    return true;
                }
            }
            message = $"Unrecognized command '{token}'.";
            if (hint.Length > 0) {
                message += $" {hint}";
            }
            message += $"\nRun '{prefix} --help' for usage.";
            return true;
        }
        return false;
    }

    // An active leaf owns its operands except for a specifically reserved standalone invocation.
    private static bool IsRetiredPath(RootCommand root, CliRetiredVerb entry, string[] args) {
        Command current = root;

        foreach (var token in entry.Retired) {
            var next = current.Subcommands.FirstOrDefault(predicate: sub => string.Equals(a: sub.Name, b: token, comparisonType: StringComparison.Ordinal));

            if (next is null) {
                return ((current.Subcommands.Count > 0) ||
                    ((entry.StandaloneFlags is { } flags) && args.Skip(count: entry.Retired.Length).All(predicate: flags.Contains)));
            }

            current = next;
        }

        return false;
    }

    /// <summary>Returns guidance for an unrecognized option <paramref name="token"/> on <paramref name="command"/>:
    /// a per-command foreign-option hint, a cross-verb option mapping when <paramref name="command"/> carries the target
    /// option, or the nearest option spelling.</summary>
    /// <param name="command">The command being parsed.</param>
    /// <param name="token">The option token that failed to match.</param>
    /// <returns>A short hint sentence, or <see cref="string.Empty"/> when nothing matches closely.</returns>
    public static string OptionHint(Command command, string token) {
        var lookup = ((token.IndexOf(value: '=') is > 0 and var eq)
            ? token[..eq]
            : token);

        if (OptionHints.TryGetValue(key: command, value: out var custom) && custom.TryGetValue(key: lookup, value: out var customHint)) {
            return customHint;
        }

        foreach (var (foreign, target, hint) in CrossVerbOptionHints) {
            if (foreign.Contains(value: lookup, comparer: StringComparer.Ordinal) && HasVisibleOption(command: command, spelling: target)) {
                return hint;
            }
        }

        return NearestOptionHint(command: command, token: lookup);
    }
    /// <summary>Returns guidance for an unrecognized subcommand <paramref name="token"/> on <paramref name="command"/>.</summary>
    /// <param name="command">The command carrying subcommands.</param>
    /// <param name="token">The unrecognized token.</param>
    /// <param name="commandPrefix">The display prefix of <paramref name="command"/> (such as <c>"puck"</c> or
    /// <c>"puck lease"</c>).</param>
    /// <returns>A hint naming a close subcommand or listing available subcommands on non-root commands.</returns>
    public static string SubcommandHint(Command command, string token, string commandPrefix) {
        if (SubcommandHints.TryGetValue(key: command, value: out var custom) && custom.TryGetValue(key: token, value: out var customHint)) {
            return customHint;
        }

        var typed = token.ToLowerInvariant();
        string? best = null;
        var bestDist = int.MaxValue;
        var bestIsPrefix = false;

        foreach (var subcommand in command.Subcommands.Where(predicate: static s => !s.Hidden)) {
            var candidate = subcommand.Name;
            var dist = DamerauLevenshtein(source: typed, target: candidate.ToLowerInvariant());
            var isPrefix = ((typed.Length >= 3) && candidate.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: typed));

            if ((dist > EditLimit(typed: typed)) && !isPrefix) {
                continue;
            }

            if (IsBetterCandidate(best: best, bestDist: bestDist, bestIsPrefix: bestIsPrefix, candidate: candidate, dist: dist, isPrefix: isPrefix)) {
                best = candidate;
                bestDist = dist;
                bestIsPrefix = isPrefix;
            }
        }

        if (best is not null) {
            return $"Did you mean '{commandPrefix} {best}'?";
        }

        return ((command is RootCommand) ? string.Empty : AvailableSubcommands(command: command));
    }
    /// <summary>Lists the visible subcommands of <paramref name="command"/> when it is a non-root group command.</summary>
    /// <param name="command">The command to inspect.</param>
    /// <returns>A sentence listing available subcommands, or <see cref="string.Empty"/> for the root or a leaf.</returns>
    public static string AvailableSubcommands(Command command) {
        if (command is RootCommand) {
            return string.Empty;
        }

        var visible = command.Subcommands
            .Where(predicate: static s => !s.Hidden)
            .Select(selector: static s => s.Name)
            .Order(comparer: StringComparer.Ordinal)
            .ToArray();

        return ((visible.Length == 0)
            ? string.Empty
            : $"Available subcommands: {string.Join(separator: ", ", values: visible)}.");
    }

    private static bool HasVisibleOption(Command command, string spelling) =>
        command.Options.Any(predicate: option => (!option.Hidden && (string.Equals(a: option.Name, b: spelling, comparisonType: StringComparison.Ordinal) || option.Aliases.Any(predicate: alias => string.Equals(a: alias, b: spelling, comparisonType: StringComparison.Ordinal)))));
    private static string NearestOptionHint(Command command, string token) {
        var candidates = command.Options
            .Where(predicate: static option => !option.Hidden)
            .SelectMany(selector: static option => option.Aliases.Prepend(element: option.Name))
            .Where(predicate: static spelling => !string.Equals(a: spelling, b: "-?", comparisonType: StringComparison.Ordinal))
            .Distinct(comparer: StringComparer.Ordinal)
            .ToList();

        // A short option's other case is another option (rg -S/-s, grep -L/-l, -N/-n), never its typo, so only a
        // registered hint answers one.
        if ((token.Length == 2) && token.StartsWith(value: '-') && (token[1] != '-')) {
            return string.Empty;
        }

        var typedBody = token.TrimStart(trimChar: '-').ToLowerInvariant();

        if (typedBody.Length == 0) {
            return string.Empty;
        }

        string? best = null;
        var bestDist = int.MaxValue;
        var bestIsPrefix = false;

        foreach (var candidate in candidates) {
            var candidateBody = candidate.TrimStart(trimChar: '-');

            if (candidateBody.Length <= 1) {
                continue;
            }

            var dist = DamerauLevenshtein(source: typedBody, target: candidateBody.ToLowerInvariant());
            var isPrefix = ((typedBody.Length >= 4) && candidateBody.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: typedBody));

            if ((dist > EditLimit(typed: typedBody)) && !isPrefix) {
                continue;
            }

            if (IsBetterCandidate(best: best, bestDist: bestDist, bestIsPrefix: bestIsPrefix, candidate: candidate, dist: dist, isPrefix: isPrefix)) {
                best = candidate;
                bestDist = dist;
                bestIsPrefix = isPrefix;
            }
        }

        return ((best is null) ? string.Empty : $"Did you mean '{best}'?");
    }
    // A suggestion corrects a typo; it never names a neighbour. One edit per three typed letters (one to three) keeps
    // 'formt' -> 'format' and 'serach' -> 'search' while 'find' is not answered with 'lint' or '--sort' with '--not'.
    private static int EditLimit(string typed) => Math.Clamp(max: 3, min: 1, value: (typed.Length / 3));
    private static bool IsBetterCandidate(string? best, int bestDist, bool bestIsPrefix, string candidate, int dist, bool isPrefix) {
        if (best is null) {
            return true;
        }
        if (dist != bestDist) {
            return (dist < bestDist);
        }
        if (isPrefix != bestIsPrefix) {
            return isPrefix;
        }
        if (candidate.Length != best.Length) {
            return (candidate.Length < best.Length);
        }

        return (string.CompareOrdinal(strA: candidate, strB: best) < 0);
    }
    private static int DamerauLevenshtein(string source, string target) {
        var n = source.Length;
        var m = target.Length;

        if (n == 0) { return m; }
        if (m == 0) { return n; }

        var d = new int[(n + 1), (m + 1)];

        for (var i = 0; (i <= n); i++) { d[i, 0] = i; }
        for (var j = 0; (j <= m); j++) { d[0, j] = j; }

        for (var i = 1; (i <= n); i++) {
            for (var j = 1; (j <= m); j++) {
                var cost = ((source[(i - 1)] == target[(j - 1)]) ? 0 : 1);
                var min = Math.Min(
                    val1: Math.Min(val1: (d[(i - 1), j] + 1), val2: (d[i, (j - 1)] + 1)),
                    val2: (d[(i - 1), (j - 1)] + cost)
                );

                if (
                    (i > 1) && (j > 1) &&
                    (source[(i - 1)] == target[(j - 2)]) &&
                    (source[(i - 2)] == target[(j - 1)])
                ) {
                    min = Math.Min(val1: min, val2: (d[(i - 2), (j - 2)] + cost));
                }

                d[i, j] = min;
            }
        }

        return d[n, m];
    }
}
