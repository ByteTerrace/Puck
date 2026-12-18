using System.CommandLine;
using System.CommandLine.Completions;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Puck.Cli;

/// <summary>A generated projection of the engine's commands. Values and validators belong to the executable
/// command. The tools image needs the command paths, argument slots, option spellings, help and hints.</summary>
public sealed record EngineCommands(EngineCommands.Verb[] Verbs) {
    private const string FileName = "src/Puck.Cli.Tools/EngineCommands.generated.json";

    public sealed record Slot(string Name, string? Description, string? HelpName, int Min, int Max, bool Hidden, bool Flag,
        string? Default, string[]? Aliases = null, bool Required = false, bool Multiple = false, bool Recursive = false) {
        private static string? Display(object? value) => value switch {
            null => null,
            Array { Length: 0 } => null,
            Array array => string.Join(separator: "|", values: array.Cast<object>()),
            _ => Convert.ToString(value: value, provider: System.Globalization.CultureInfo.InvariantCulture)
        };
        // System.CommandLine uses the accepted values as the usage label when no explicit label is set.
        private static string? Label(Symbol symbol, string? name) {
            if (name is not null) { return name; }
            var choices = string.Join(separator: '|', values: symbol.GetCompletions(context: CompletionContext.Empty).Select(selector: static item => item.Label));

            return ((choices.Length == 0) ? null : choices);
        }

        internal static Slot Describe(Argument argument) => new(
            Name: argument.Name, Description: argument.Description, HelpName: Label(symbol: argument, name: argument.HelpName),
            Min: argument.Arity.MinimumNumberOfValues, Max: argument.Arity.MaximumNumberOfValues, Hidden: argument.Hidden,
            Flag: (argument.ValueType == typeof(bool)), Default: (argument.HasDefaultValue ? Display(value: argument.GetDefaultValue()) : null));
        internal static Slot Describe(Option option) => new(
            Name: option.Name, Description: option.Description, HelpName: ((option.ValueType == typeof(bool)) ? option.HelpName : Label(symbol: option, name: option.HelpName)),
            Min: option.Arity.MinimumNumberOfValues, Max: option.Arity.MaximumNumberOfValues, Hidden: option.Hidden,
            Flag: (option.ValueType == typeof(bool)), Default: ((option.HasDefaultValue && (CliHelp.DescribedDefaultOf(option: option) is null)) ? Display(value: option.GetDefaultValue()) : null),
            Aliases: [.. option.Aliases], Required: option.Required, Multiple: option.AllowMultipleArgumentsPerToken, Recursive: option.Recursive);
        internal Option CreateOption() {
            Option option = (Flag ? new Option<bool>(name: Name, aliases: Aliases!) {
                DefaultValueFactory = ((Default is null) ? null : _ => bool.Parse(value: Default)),
            } : ((Max > 1) ? new Option<string[]>(name: Name, aliases: Aliases!) {
                DefaultValueFactory = ((Default is null) ? null : _ => [Default]),
            } : new Option<string>(name: Name, aliases: Aliases!) {
                DefaultValueFactory = ((Default is null) ? null : _ => Default),
            }));

            option.Arity = new ArgumentArity(minimumNumberOfValues: Min, maximumNumberOfValues: Max);
            option.Description = Description;
            option.HelpName = HelpName;
            option.Hidden = Hidden;
            option.AllowMultipleArgumentsPerToken = Multiple;
            option.Required = Required;
            option.Recursive = Recursive;
            return option;
        }
        // System.CommandLine converts a slot's values while it parses, and several values convert only to an array.
        internal Argument CreateArgument() {
            Argument argument = ((Max > 1) ? new Argument<string[]>(name: Name) {
                DefaultValueFactory = ((Default is null) ? null : _ => [Default]),
            } : new Argument<string>(name: Name) {
                DefaultValueFactory = ((Default is null) ? null : _ => Default),
            });

            argument.Arity = new ArgumentArity(minimumNumberOfValues: Min, maximumNumberOfValues: Max);
            argument.Description = Description;
            argument.HelpName = HelpName;
            argument.Hidden = Hidden;
            return argument;
        }
    }
    public sealed record Verb(string Name, string? Description, string? Detail, string[]? Examples, bool Hidden, bool Runs,
        string[] Aliases, Slot[] Arguments, Slot[] Options, Dictionary<string, string>? OptionHints,
        Dictionary<string, string>? SubcommandHints, Verb[] Children) {
        internal static Verb Describe(Command command) => new(
            Name: command.Name, Description: command.Description, Detail: CliHelp.DetailOf(command: command)?.ReplaceLineEndings(replacementText: "\n"),
            Examples: CliHelp.ExamplesOf(command: command)?.ToArray(), Hidden: command.Hidden, Runs: (command.Action is not null),
            Aliases: [.. command.Aliases], Arguments: [.. command.Arguments.Select(selector: Slot.Describe)],
            Options: [.. command.Options.Select(selector: Slot.Describe)], OptionHints: CliGuidance.Hints(command: command, options: true),
            SubcommandHints: CliGuidance.Hints(command: command, options: false), Children: [.. command.Subcommands.Select(selector: Describe)]);
        internal Command Create() {
            var command = new EngineVerb(name: Name, description: Description, runs: Runs) { Hidden = Hidden };

            if (Detail is not null) { _ = command.Detail(detail: Detail); }
            if (Examples is not null) { _ = command.Examples(examples: Examples); }
            foreach (var alias in Aliases) { command.Aliases.Add(item: alias); }
            foreach (var slot in Arguments) { command.Arguments.Add(item: slot.CreateArgument()); }
            foreach (var slot in Options) { command.Options.Add(item: slot.CreateOption()); }
            foreach (var (token, hint) in (OptionHints ?? [])) { _ = command.HintOption(hint: hint, foreignOptions: token); }
            foreach (var (token, hint) in (SubcommandHints ?? [])) { _ = command.HintSubcommand(hint: hint, foreignSubcommands: token); }
            foreach (var child in Children) { command.Subcommands.Add(item: child.Create()); }
            return command;
        }
    }

    public static EngineCommands Describe(IEnumerable<Command> verbs) => new(Verbs: [.. verbs.Select(selector: Verb.Describe)]);
    public static EngineCommands Load() {
        using var stream = typeof(EngineCommands).Assembly.GetManifestResourceStream(name: "EngineCommands")!;

        return JsonSerializer.Deserialize(utf8Json: stream, jsonTypeInfo: CommandJson.Default.EngineCommands)!;
    }
    public string Render() => (JsonSerializer.Serialize(value: this, jsonTypeInfo: CommandJson.Default.EngineCommands).ReplaceLineEndings(replacementText: "\n") + "\n");
    public static CliGeneratedProduct Product(Func<EngineCommands> read) {
        int Run(bool check) {
            if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root)) { return CliExit.Refused; }
            return (CliGeneratedFile.WriteOrCheck(check: check, detail: "", relativePath: FileName, repositoryRoot: root,
                source: "the engine command tree", text: read().Render(), verb: "generate cli") ? CliExit.Success : CliExit.Failed);
        }

        return new CliGeneratedProduct(Create: () => CliOptions.CheckVerb(
            checkDescription: "Compare the tools contract with the engine commands without writing it.",
            description: "Export the engine command tree for the checkout tools.",
            name: "cli", run: Run), Run: Run);
    }
}

internal sealed class EngineVerb(string name, string? description, bool runs) : Command(name: name, description: description) {
    public bool Runs { get; } = runs;
}
[JsonSerializable(type: typeof(EngineCommands))]
[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
internal sealed partial class CommandJson : JsonSerializerContext;
