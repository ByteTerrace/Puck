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
    /// <returns>The root command: its verbs in ordinal name order, its help naming the tool <see cref="CliHelp.ToolName"/>,
    /// and every action guarded by <see cref="CliExit.Guard"/>.</returns>
    public static RootCommand Compose(string description, IEnumerable<Command> verbs) {
        var root = new RootCommand(description: description);

        // The listing reads in name order however the caller keeps its list.
        foreach (var verb in verbs.OrderBy(
            comparer: StringComparer.Ordinal,
            keySelector: static verb => verb.Name
        )) {
            root.Subcommands.Add(item: verb);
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
    // The parser hands a misspelled option to whichever value slot is still open, so a token that
    // looks like an option is refused unless it follows "--", is a number or a negative list of them, or reaches an
    // argument that forwards its tokens to another tool (CliOptions.Forwarded).
    private static IEnumerable<string> TokenErrors(ParseResult result) {
        var escaped = result.Tokens.SkipWhile(predicate: token => (token.Type != TokenType.DoubleDash)).Skip(count: 1).Select(selector: token => token.Value).ToList();
        var values = result.CommandResult.Children.Where(predicate: static child => (child is not ArgumentResult { Argument: CliForwardedArgument })).SelectMany(selector: child => child.Tokens).Select(selector: token => token.Value)
            .Where(predicate: static value => (value.StartsWith(value: '-') && (value.Length > 1) && !LeadsWithNumber(value: value)));

        foreach (var value in values) {
            if (!escaped.Remove(item: value)) { yield return $"Unrecognized option '{value}'."; }
        }

        // A program to run takes only what follows "--": whatever reached it before that is a mistyped option of the
        // verb or a missing separator, and running it would start the wrong program after every lease and admission wait.
        var separated = result.Tokens.SkipWhile(predicate: token => (token.Type != TokenType.DoubleDash)).Skip(count: 1).Count();

        foreach (var command in result.CommandResult.Children.OfType<ArgumentResult>().Where(predicate: static child => (child.Argument is CliForwardedArgument { AfterSeparator: true }))) {
            if (command.Tokens.Count > separated) {
                var first = command.Tokens[0].Value;

                yield return ((first.StartsWith(value: '-') && (first.Length > 1))
                    ? $"Unrecognized option '{first}'."
                    : $"The command to run follows a literal '--', as in '-- {first}'.");
            }
        }
    }

    /// <summary>Gets every usage error of a parse: the parser's own and every token that looks like an option the verb
    /// does not take, as <see cref="Parse"/> prints them.</summary>
    /// <param name="result">The parse.</param>
    /// <returns>Each error's message; empty for a parse a verb can run.</returns>
    public static string[] UsageErrors(ParseResult result) => [.. result.Errors.Select(selector: static error => error.Message).Concat(second: TokenErrors(result: result))];
    // A usage error exits 2, so verbs keep 1 for a failed check and 0 for success.
    /// <summary>Parses <paramref name="args"/>, printing every usage error and the help hint for the command it reached.</summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="root">The root command.</param>
    /// <returns>The parse result, or <see langword="null"/> when the arguments are a usage error.</returns>
    public static ParseResult? Parse(string[] args, RootCommand root) {
        var result = root.Parse(args: args);
        var errors = UsageErrors(result: result);

        if (
            (result.Action is not ParseErrorAction) &&
            (errors.Length == 0)
        ) { return result; }
        foreach (var error in errors) { Console.Error.WriteLine(value: error); }
        var path = new List<string>();

        for (var command = result.CommandResult; (command.Parent is CommandResult parent); command = parent) {
            path.Insert(
                index: 0,
                item: command.Command.Name
            );
        }
        Console.Error.WriteLine(value: $"Run '{CliHelp.ToolName} {string.Concat(values: path.Select(selector: name => (name + " ")))}--help' for usage.");
        return null;
    }
}
