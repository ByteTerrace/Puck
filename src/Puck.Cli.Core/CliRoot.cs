using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Puck.Cli;

/// <summary>
/// The invocation every <c>puck</c> root shares: a root composes its verbs through <see cref="Compose"/>, and the process
/// entry point and in-process invocations both go through <see cref="Invoke(string[], RootCommand)"/> or
/// <see cref="InvokeAsync(string[], RootCommand)"/>.
/// </summary>
public static class CliRoot {
    /// <summary>Composes a root command over <paramref name="verbs"/>.</summary>
    /// <param name="description">The root's description.</param>
    /// <param name="verbs">The verbs the root holds.</param>
    /// <param name="retired">Optional retired-verb registry for refusing renamed or removed verbs with their
    /// replacements.</param>
    /// <returns>The root command: its verbs in ordinal name order, its help naming the tool <see cref="CliHelp.ToolName"/>,
    /// and every action guarded by <see cref="CliExit.Guard"/>.</returns>
    public static RootCommand Compose(string description, IEnumerable<Command> verbs, IReadOnlyList<CliRetiredVerb>? retired = null) {
        var root = new RootCommand(description: description);

        // The listing reads in name order however the caller keeps its list.
        foreach (var verb in verbs.OrderBy(
            comparer: StringComparer.Ordinal,
            keySelector: static verb => verb.Name
        )) {
            root.Subcommands.Add(item: verb);
        }

        if (retired is { Count: > 0 }) {
            CliGuidance.RegisterRetired(retired: retired, root: root);
        }

        CliHelp.Install(root: root);
        CliExit.Guard(command: root);
        GuardValidators(command: root);

        return root;
    }
    /// <summary>Wraps every command, option and argument validator in <paramref name="command"/>'s tree so that one
    /// reading a value whose parse already failed yields to that parse error instead of throwing out of the parser. The
    /// parser runs a symbol's validators before it converts the symbol's tokens, so a validator's read is the conversion,
    /// and a failed conversion records its own usage error before it throws. A validator already wrapped is not wrapped
    /// twice.</summary>
    /// <param name="command">The root of the tree to guard.</param>
    public static void GuardValidators(Command command) {
        Guard(validators: command.Validators);

        foreach (var option in command.Options) {
            Guard(validators: option.Validators);
        }

        foreach (var argument in command.Arguments) {
            Guard(validators: argument.Validators);
        }

        foreach (var subcommand in command.Subcommands) {
            GuardValidators(command: subcommand);
        }
    }

    private static void Guard<TResult>(List<Action<TResult>> validators) where TResult : SymbolResult {
        for (var index = 0; (index < validators.Count); index++) {
            if (validators[index].Target is not GuardedValidator<TResult>) {
                validators[index] = new GuardedValidator<TResult>(inner: validators[index]).Validate;
            }
        }
    }

    private sealed class GuardedValidator<TResult>(Action<TResult> inner) where TResult : SymbolResult {
        public void Validate(TResult result) {
            try {
                inner(obj: result);
            } catch (InvalidOperationException) when (Failed(result: result)) {
                // The failed conversion already recorded its usage error; the parser reports it.
            }
        }

        private static bool Failed(SymbolResult result) => (result.Errors.Any() || ((result is CommandResult command) && command.Children.Any(predicate: static child => child.Errors.Any())));
    }

    /// <summary>Parses and runs <paramref name="args"/> against <paramref name="root"/>.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="root">The root command.</param>
    /// <returns>The verb's exit code, or <see cref="CliExit.Refused"/> for a usage error.</returns>
    public static int Invoke(string[] args, RootCommand root) => (Parse(
        args: args,
        root: root
    )?.Invoke(configuration: Invocation()) ?? CliExit.Refused);
    /// <summary>Parses and runs <paramref name="args"/> against <paramref name="root"/>.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="root">The root command.</param>
    /// <returns>The verb's exit code, or <see cref="CliExit.Refused"/> for a usage error.</returns>
    public static async Task<int> InvokeAsync(string[] args, RootCommand root) => ((Parse(
        args: args,
        root: root
    ) is { } result)
        ? await result.InvokeAsync(configuration: Invocation())
        : CliExit.Refused
    );
    // Ctrl+C and SIGTERM cancel the verb's token and the process waits for the verb: a host's own shutdown
    // lifecycle (the silo allows ShutdownSeconds + 5) is the only deadline, never the parser's two-second default.
    // CliExit.Guard maps every exception an action throws, so the parser's own handler never sees one.
    /// <summary>The invocation configuration every root runs its verbs under.</summary>
    /// <returns>A configuration with the parser's exception handler off and no process-termination deadline.</returns>
    public static InvocationConfiguration Invocation() => new() { EnableDefaultExceptionHandler = false, ProcessTerminationTimeout = Timeout.InfiniteTimeSpan };

    // A dashed token is a value, not an option, when it is a number or a negative list such as "-280,352,280": no option
    // name starts with a digit or a decimal point after its dash.
    private static bool LeadsWithNumber(string value) => (
        double.TryParse(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            result: out _,
            s: value,
            style: System.Globalization.NumberStyles.Float
        ) ||
        (value is ['-', (>= '0' and <= '9') or '.', ..])
    );
    private static string CommandPrefix(CommandResult commandResult) {
        var names = new List<string>();

        for (var current = commandResult; (current.Parent is CommandResult parent); current = parent) {
            names.Insert(index: 0, item: current.Command.Name);
        }

        return ((names.Count == 0)
            ? CliHelp.ToolName
            : $"{CliHelp.ToolName} {string.Join(separator: ' ', values: names)}");
    }
    private static bool TryExtractUnrecognized(string message, out string token) {
        const string Prefix = "Unrecognized command or argument '";
        const string Suffix = "'.";

        if (
            message.StartsWith(comparisonType: StringComparison.Ordinal, value: Prefix) &&
            message.EndsWith(comparisonType: StringComparison.Ordinal, value: Suffix)
        ) {
            var inner = message[Prefix.Length..^Suffix.Length];

            if (!inner.Contains(comparisonType: StringComparison.Ordinal, value: "', '")) {
                token = inner;

                return true;
            }
        }

        token = string.Empty;

        return false;
    }
    private static string UnknownOption(Command command, string token) {
        var hint = CliGuidance.OptionHint(command: command, token: token);

        return (string.IsNullOrEmpty(value: hint)
            ? $"Unrecognized option '{token}'."
            : $"Unrecognized option '{token}'. {hint}");
    }
    // The parser hands a misspelled option to whichever value slot is still open, so a token that
    // looks like an option is refused unless it follows "--", is a number or a negative list of them, or reaches an
    // argument that forwards its tokens to another tool or an explicit verbatim value (search -e).
    private static IEnumerable<string> TokenErrors(ParseResult result, Command command) {
        var escaped = result.Tokens.SkipWhile(predicate: token => (token.Type != TokenType.DoubleDash)).Skip(count: 1).Select(selector: token => token.Value).ToList();
        var values = result.CommandResult.Children.Where(predicate: static child => (child is not (ArgumentResult { Argument: CliForwardedArgument } or OptionResult { Option: CliVerbatimOption }))).SelectMany(selector: child => child.Tokens).Select(selector: token => token.Value)
            .Where(predicate: static value => (value.StartsWith(value: '-') && (value.Length > 1) && !LeadsWithNumber(value: value)));

        foreach (var value in values) {
            if (!escaped.Remove(item: value)) {
                yield return UnknownOption(command: command, token: value);
            }
        }

        // A program to run takes only what follows "--": whatever reached it before that is a mistyped option of the
        // verb or a missing separator, and running it would start the wrong program after every lease and admission wait.
        var separated = result.Tokens.SkipWhile(predicate: token => (token.Type != TokenType.DoubleDash)).Skip(count: 1).Count();

        foreach (var forwarded in result.CommandResult.Children.OfType<ArgumentResult>().Where(predicate: static child => (child.Argument is CliForwardedArgument { AfterSeparator: true }))) {
            if (forwarded.Tokens.Count > separated) {
                var first = forwarded.Tokens[0].Value;

                if (first.StartsWith(value: '-') && (first.Length > 1)) {
                    yield return UnknownOption(command: command, token: first);
                } else {
                    yield return $"The command to run follows a literal '--', as in '-- {first}'.";
                }
            }
        }
    }

    /// <summary>Gets the usage errors as <see cref="Parse"/> prints them. A token in the wrong slot makes
    /// the parser's subsequent arity and value diagnostics unreliable, so name those tokens first.</summary>
    /// <param name="result">The parse.</param>
    /// <returns>Each error's message; empty for a parse a verb can run.</returns>
    public static string[] UsageErrors(ParseResult result) {
        var cmd = result.CommandResult.Command;
        var prefix = CommandPrefix(commandResult: result.CommandResult);
        var hasUnrecognizedSubcommand = ((cmd.Subcommands.Count > 0) && result.Errors.Any(predicate: error =>
            (TryExtractUnrecognized(message: error.Message, token: out var token) &&
            (!token.StartsWith(value: '-') || (token.Length <= 1) || LeadsWithNumber(value: token)))));
        var errors = new List<string>();
        var tokenErrors = TokenErrors(command: cmd, result: result).ToList();

        foreach (var error in result.Errors) {
            if (string.Equals(a: error.Message, b: "Required command was not provided.", comparisonType: StringComparison.Ordinal)) {
                if (hasUnrecognizedSubcommand) {
                    continue;
                }

                var available = CliGuidance.AvailableSubcommands(command: cmd);

                errors.Add(item: (string.IsNullOrEmpty(value: available)
                    ? error.Message
                    : $"{error.Message} {available}"));
                continue;
            }

            if (TryExtractUnrecognized(message: error.Message, token: out var token)) {
                if (token.StartsWith(value: '-') && (token.Length > 1) && !LeadsWithNumber(value: token)) {
                    tokenErrors.Add(item: UnknownOption(command: cmd, token: token));
                    continue;
                }

                if (cmd.Subcommands.Count > 0) {
                    var hint = CliGuidance.SubcommandHint(command: cmd, commandPrefix: prefix, token: token);

                    errors.Add(item: (string.IsNullOrEmpty(value: hint)
                        ? $"Unrecognized command '{token}'."
                        : $"Unrecognized command '{token}'. {hint}"));
                    continue;
                }
            }

            errors.Add(item: error.Message);
        }

        // For "references --symbol WorldPlacement" the parser treats --symbol as the name and
        // accuses WorldPlacement of being an extra operand. Only the option is wrong.
        return ((tokenErrors.Count > 0) ? [.. tokenErrors] : [.. errors]);
    }
    /// <summary>Rejects retired or unknown command paths before deciding which image can execute them.</summary>
    public static bool AcceptsPath(RootCommand root, string[] args) {
        if (!CliGuidance.TryMatchRetired(args: args, message: out var message, root: root) &&
            !CliGuidance.TryUnknownCommand(args: args, message: out message, root: root)) { return true; }
        Console.Error.WriteLine(value: message);
        return false;
    }

    /// <summary>Parses <paramref name="args"/>, printing every usage error and the help hint for the command it reached.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="root">The root command.</param>
    /// <returns>The parse result, or <see langword="null"/> when the arguments are a usage error.</returns>
    public static ParseResult? Parse(string[] args, RootCommand root) {
        if (!AcceptsPath(root: root, args: args)) { return null; }
        return Validate(result: root.Parse(args: args));
    }

    /// <summary>Reports usage errors after routing, once the command that owns validation is known.</summary>
    public static ParseResult? Validate(ParseResult result) {
        var errors = UsageErrors(result: result);

        if (
            (result.Action is not ParseErrorAction) &&
            (errors.Length == 0)
        ) { return result; }
        foreach (var error in errors) { Console.Error.WriteLine(value: error); }
        Console.Error.WriteLine(value: $"Run '{CommandPrefix(commandResult: result.CommandResult)} --help' for usage.");
        return null;
    }
}
