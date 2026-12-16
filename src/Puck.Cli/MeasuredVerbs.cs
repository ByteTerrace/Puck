using System.CommandLine;
using System.Text.Json;

namespace Puck.Cli;

/// <summary>The commands <c>puck measure</c> runs, read from the verbs' own tree: a filed command is parsed as its verb
/// parses it, and the <see cref="MeasuredCommand"/> it reaches supplies the lane contract measure runs it by, so a lane is
/// named in one place and a renamed or retired one is refused by name rather than run wrongly.</summary>
/// <param name="verbs">The verbs whose measured commands a request may name, made afresh for each parse.</param>
public sealed class MeasuredVerbs(Func<IEnumerable<Command>> verbs) {
    /// <summary>Gets the path of every measured command the verbs hold, such as <c>bench route</c>.</summary>
    /// <returns>The paths, in tree order.</returns>
    public IReadOnlyList<string> Lanes() => [.. Lanes(command: Root(), path: [])];

    /// <summary>Parses a command as its verb parses it.</summary>
    /// <param name="arguments">The command, without <c>puck</c>.</param>
    /// <returns>The measured command it reaches and the parse.</returns>
    /// <exception cref="ArgumentException">The command does not parse, or reaches a command that is not measured.</exception>
    public (MeasuredCommand Command, ParseResult Parse) Resolve(string[] arguments) {
        var root = Root();
        var parse = root.Parse(args: arguments);

        if (CliRoot.UsageErrors(result: parse) is { Length: > 0 } errors) {
            throw new ArgumentException(message: $"'{string.Join(separator: ' ', value: arguments)}' does not parse as a measured command: {string.Join(separator: "; ", value: errors)}");
        }
        if (parse.CommandResult.Command is not MeasuredCommand measured) {
            throw new ArgumentException(message: $"puck {PathOf(command: parse.CommandResult)} times no World build a before/after pair can run; the measured commands are {string.Join(separator: ", ", values: Lanes(command: root, path: []))}.");
        }

        return (measured, parse);
    }

    /// <summary>Checks a command a timing question is filed over and returns it as it will run: its own replication
    /// pinned to one (a count above one is refused), and the arguments its figure set needs appended. Every console line
    /// it carries is checked against the World's console grammar, and every metric pointer against what its report
    /// holds.</summary>
    /// <param name="arguments">The command, without <c>puck</c>.</param>
    /// <param name="figures">The figure set the question reads, or <see langword="null"/>.</param>
    /// <param name="metrics">The JSON pointers the question reads.</param>
    /// <returns>The command to freeze.</returns>
    /// <exception cref="ArgumentException">The command cannot be measured as filed.</exception>
    /// <exception cref="InvalidDataException">A pointer names nothing the command's report holds.</exception>
    public string[] File(string[] arguments, string? figures, IReadOnlyList<string> metrics) {
        var (command, parse) = Resolve(arguments: arguments);
        var path = PathOf(command: parse.CommandResult);
        string[] filed = [.. arguments];

        foreach (var supplied in new[] { MeasuredCommand.ArtifactOption, MeasuredCommand.OutputOption }) {
            var option = (command.Options.FirstOrDefault(predicate: option => (option.Name == supplied)) ?? throw new ArgumentException(message: $"puck {path} takes no {supplied}, which a measured command reads its build and writes its report by."));

            if (parse.GetResult(option: option) is { Implicit: false }) {
                throw new ArgumentException(message: $"The measurement runner supplies {MeasuredCommand.ArtifactOption} and {MeasuredCommand.OutputOption}.");
            }
        }
        if (command.Lane.Replication is { } replication) {
            if (parse.GetResult(option: replication) is { Implicit: false }) {
                if (parse.GetValue(option: replication) is var count and not 1) {
                    throw new ArgumentException(message: $"{replication.Name} {count} replicates inside every pair, so the window pays it twice over. Replication is `puck measure run --repeats` (ABAB pairs); pass {replication.Name} 1 or omit it.");
                }
            } else {
                filed = [.. filed, replication.Name, "1"];
            }
        }
        foreach (var option in command.Lane.ConsoleLines) {
            foreach (var line in (parse.GetResult(option: option)?.Tokens.Select(selector: static token => token.Value) ?? [])) {
                if (string.IsNullOrWhiteSpace(value: line) || line.Contains(value: '\n') || line.Contains(value: '\r')) {
                    throw new ArgumentException(message: $"each {option.Name} must be one nonempty single-line console command.");
                }
                Puck.World.WorldConsoleVerbCatalog.ValidateLine(line: line.Trim());
            }
        }
        if (figures is not null) {
            if (!command.Lane.Figures.TryGetValue(key: figures, value: out var set)) {
                throw new ArgumentException(message: $"--figures {figures}: puck {path} reads {((command.Lane.Figures.Count == 0) ? "no figure set" : string.Join(separator: " or ", values: command.Lane.Figures.Keys))}.");
            }
            filed = [.. filed, .. set.Arguments(arg: parse)];
        }

        var (final, finalParse) = Resolve(arguments: filed);

        foreach (var pointer in metrics) {
            final.Lane.Pointer(arg1: finalParse, arg2: pointer);
        }

        return filed;
    }

    /// <summary>Gets the options of a command whose values are World console lines, every spelling of each.</summary>
    /// <param name="arguments">The command, without <c>puck</c>.</param>
    /// <returns>The spellings.</returns>
    public IReadOnlyCollection<string> ConsoleLineOptions(string[] arguments) =>
        [.. Resolve(arguments: arguments).Command.Lane.ConsoleLines.SelectMany(selector: static option => option.Aliases.Prepend(element: option.Name))];

    /// <summary>Reads a figure set from one report of a command.</summary>
    /// <param name="arguments">The command as it ran.</param>
    /// <param name="figures">The figure set.</param>
    /// <param name="report">The command's report.</param>
    /// <returns>Each figure by name, and the chapters that carry them when the report has chapters.</returns>
    /// <exception cref="InvalidDataException">The command reads no such set, or the report holds none of it.</exception>
    public (Dictionary<string, double> Figures, MeasurementChapter[]? Chapters) Figures(string[] arguments, string figures, JsonElement report) {
        var (command, parse) = Resolve(arguments: arguments);

        return (command.Lane.Figures.TryGetValue(key: figures, value: out var set)
            ? set.Read(arg1: parse, arg2: report)
            : throw new InvalidDataException(message: $"puck {PathOf(command: parse.CommandResult)} reads no figure set {figures}."));
    }

    private RootCommand Root() => CliRoot.Compose(description: "The commands puck measure runs.", verbs: verbs());

    private static IEnumerable<string> Lanes(Command command, List<string> path) {
        foreach (var subcommand in command.Subcommands) {
            path.Add(item: subcommand.Name);
            if (subcommand is MeasuredCommand) {
                yield return string.Join(separator: ' ', values: path);
            }
            foreach (var lane in Lanes(command: subcommand, path: path)) {
                yield return lane;
            }
            path.RemoveAt(index: (path.Count - 1));
        }
    }

    // The command path below the root, as a caller types it.
    private static string PathOf(System.CommandLine.Parsing.CommandResult command) {
        var names = new List<string>();

        for (var current = command; (current.Parent is System.CommandLine.Parsing.CommandResult parent); current = parent) {
            names.Insert(index: 0, item: current.Command.Name);
        }

        return ((names.Count == 0) ? "(no command)" : string.Join(separator: ' ', values: names));
    }
}
