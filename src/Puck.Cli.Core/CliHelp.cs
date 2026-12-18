using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.Runtime.CompilerServices;

namespace Puck.Cli;

/// <summary>
/// The help every <c>puck</c> command prints: System.CommandLine's own rendering, with usage naming the tool
/// <see cref="ToolName"/>, and a command's detail (its modes, exit codes, and examples) printed only in that
/// command's own help, so the root listing keeps one line per verb.
/// </summary>
public static class CliHelp {
    /// <summary>The name usage and help print for the tool, whatever file the process was started from.</summary>
    public const string ToolName = "puck";

    [SideTable(reason: "attaches the detail text its author wrote to each command")]
    private static readonly ConditionalWeakTable<Command, Func<string>> Details = [];
    [SideTable(reason: "attaches leading example invocations to each command")]
    private static readonly ConditionalWeakTable<Command, string[]> ExampleTable = [];
    [SideTable(reason: "attaches the words for a default an option reads from the machine it runs on")]
    private static readonly ConditionalWeakTable<Option, string> DescribedDefaults = [];

    /// <summary>Names in words the default of <paramref name="option"/>, whose value the machine decides (such as a share
    /// of its logical processors). The words end the option's description, and help prints them in place of this
    /// machine's value, so the generated command contract, the tools' help and the engine's help read the same on every
    /// machine.</summary>
    /// <typeparam name="T">The option's type.</typeparam>
    /// <param name="option">The option.</param>
    /// <param name="description">The default in words, such as <c>a quarter of the logical processors</c>.</param>
    /// <returns><paramref name="option"/>.</returns>
    public static T DescribedDefault<T>(this T option, string description) where T : Option {
        DescribedDefaults.AddOrUpdate(key: option, value: description);
        option.Description = $"{option.Description} Default: {description}.";

        return option;
    }

    // Help appends an option's default value to its row as "[default: value]", wrapped with the description. For an
    // option whose default the machine decides, the description already says it in words, so the value goes: from
    // "[default:" through its "]", on whichever of the row's lines it falls, and any line that leaves empty.
    private static string[] WithoutMachineDefaults(Command command, string[] lines) {
        var described = command.Options.Where(predicate: static option => (DescribedDefaultOf(option: option) is not null)).ToArray();

        if (described.Length == 0) { return lines; }
        var kept = new List<string>(capacity: lines.Length);
        var inRow = false;
        var stripping = false;

        foreach (var original in lines) {
            var line = original;
            var trimmed = line.TrimStart();

            // A row starts at its option's first column; its description continues on deeper-indented lines.
            if ((trimmed.Length == 0) || !line.StartsWith(value: ' ') || trimmed.StartsWith(value: '-')) {
                inRow = described.Any(predicate: option => option.Aliases.Prepend(element: option.Name).Any(predicate: name =>
                    (trimmed.StartsWith(comparisonType: StringComparison.Ordinal, value: name) && ((trimmed.Length == name.Length) || (trimmed[name.Length] is ' ' or ',')))));
            }
            if (inRow || stripping) {
                var at = (stripping ? (line.Length - trimmed.Length) : line.IndexOf(comparisonType: StringComparison.Ordinal, value: "[default:"));

                if (at >= 0) {
                    var close = line.IndexOf(startIndex: at, value: ']');

                    stripping = (close < 0);
                    line = (line[..at] + (stripping ? "" : line[(close + 1)..])).TrimEnd();
                    if (line.Trim().Length == 0) { continue; }
                }
            }
            kept.Add(item: line);
        }
        return [.. kept];
    }

    /// <summary>Gets the words <see cref="DescribedDefault"/> gave <paramref name="option"/>'s default, or
    /// <see langword="null"/>.</summary>
    /// <param name="option">The option to read.</param>
    /// <returns>The described default, or <see langword="null"/> when its default is a fixed value or it has none.</returns>
    public static string? DescribedDefaultOf(Option option) => (DescribedDefaults.TryGetValue(key: option, value: out var described) ? described : null);
    /// <summary>Attaches working example invocations printed at the top of <paramref name="command"/>'s own help,
    /// before <c>Usage:</c>.</summary>
    /// <param name="command">The command the examples belong to.</param>
    /// <param name="examples">Complete <c>puck ...</c> invocations.</param>
    /// <returns><paramref name="command"/>.</returns>
    public static Command Examples(this Command command, params string[] examples) {
        ExampleTable.AddOrUpdate(key: command, value: examples);

        return command;
    }
    /// <summary>Gets the examples attached to <paramref name="command"/>, or <see langword="null"/>.</summary>
    /// <param name="command">The command to read.</param>
    /// <returns>The example invocations, or <see langword="null"/> when none were attached.</returns>
    public static IReadOnlyList<string>? ExamplesOf(Command command) => (ExampleTable.TryGetValue(
        key: command,
        value: out var examples
    )
        ? examples
        : null
    );
    /// <summary>Attaches the detail <paramref name="command"/>'s own help prints after its options, under
    /// <c>Details:</c>.</summary>
    /// <param name="command">The command the detail belongs to.</param>
    /// <param name="detail">The detail text; its lines print indented by two spaces.</param>
    /// <returns><paramref name="command"/>.</returns>
    public static Command Detail(this Command command, string detail) => Detail(command: command, detail: () => detail);
    /// <summary>Attaches a detail <paramref name="command"/>'s own help computes when it prints, so a list the code
    /// holds is read from the code and costs nothing on any other invocation.</summary>
    /// <param name="command">The command the detail belongs to.</param>
    /// <param name="detail">Produces the detail text; its lines print indented by two spaces.</param>
    /// <returns><paramref name="command"/>.</returns>
    public static Command Detail(this Command command, Func<string> detail) {
        Details.AddOrUpdate(
            key: command,
            value: detail
        );

        return command;
    }
    /// <summary>Gets the detail attached to <paramref name="command"/>, or <see langword="null"/>.</summary>
    /// <param name="command">The command to read.</param>
    /// <returns>The detail text, or <see langword="null"/> when none was attached.</returns>
    public static string? DetailOf(Command command) => (Details.TryGetValue(
        key: command,
        value: out var detail
    )
        ? detail()
        : null
    );
    /// <summary>Replaces the help action of <paramref name="root"/>'s help option with one that names the tool
    /// <see cref="ToolName"/> and prints attached detail.</summary>
    /// <param name="root">The root command.</param>
    public static void Install(RootCommand root) {
        foreach (var option in root.Options) {
            if (option.Action is HelpAction help) {
                option.Action = new ToolNamedHelpAction(inner: help);
            }
        }
    }

    // System.CommandLine names the root after the file the process started from, so `dotnet Puck.Cli.dll` and the
    // tool shim print `Puck.Cli` where a caller types `puck`, and RootCommand's name cannot be set. The default help
    // renders into a buffer and each usage line's leading executable name is replaced by the tool's.
    private sealed class ToolNamedHelpAction(HelpAction inner) : SynchronousCommandLineAction {
        public override bool ClearsParseErrors => inner.ClearsParseErrors;

        public override int Invoke(ParseResult parseResult) {
            var configuration = parseResult.InvocationConfiguration;
            var output = configuration.Output;
            var buffer = new StringWriter();

            configuration.Output = buffer;

            int code;

            try {
                code = inner.Invoke(parseResult: parseResult);
            } finally {
                configuration.Output = output;
            }

            var prefix = ("  " + RootCommand.ExecutableName);
            var lines = WithoutMachineDefaults(command: parseResult.CommandResult.Command, lines: buffer.ToString().ReplaceLineEndings(replacementText: "\n").TrimEnd(trimChar: '\n').Split('\n'));
            var inUsage = false;

            if (ExamplesOf(command: parseResult.CommandResult.Command) is { Count: > 0 } examples) {
                output.Write(value: "Examples:\n");
                foreach (var example in examples) {
                    output.Write(value: $"  {example}\n");
                }
                output.Write(value: "\n");
            }

            foreach (var line in lines) {
                var text = line;

                if (
                    (text.Length == 0) ||
                    !text.StartsWith(value: ' ')
                ) {
                    inUsage = string.Equals(
                        a: text,
                        b: "Usage:",
                        comparisonType: StringComparison.Ordinal
                    );

                } else if (
                    inUsage &&
                    text.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: prefix
                ) &&
                    ((text.Length == prefix.Length) || (text[prefix.Length] == ' '))
                ) {
                    text = (("  " + ToolName) + text[prefix.Length..]);
                }

                output.Write(value: (text + "\n"));
            }

            if (DetailOf(command: parseResult.CommandResult.Command) is { } detail) {
                output.Write(value: "\nDetails:\n");

                foreach (var line in detail.ReplaceLineEndings(replacementText: "\n").TrimEnd(trimChar: '\n').Split('\n')) {
                    output.Write(value: ((line.Length == 0)
                        ? "\n"
                        : (("  " + line) + "\n")
                    ));
                }
            }

            output.Write(value: "\n");

            return code;
        }
    }
}
