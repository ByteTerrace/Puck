using System.CommandLine;

namespace Puck.Cli.Analysis;

// The `puck anatomy` verb: what a type holds, which members use it, and which of its state works together, answered by
// AnatomyIndex through CodeQueries. A type cut into forty files is measured as one. Exit 0 when every named type was found,
// 1 when one was not, 2 on a usage error, a path given for a name, or projects that did not load.
public static class AnatomyCommand {
    private const string Verb = "anatomy";

    private static async Task<int> RunAsync(string[] names, string configuration, string? projectPath, string? output, int detail, bool allowPartial, bool inProcess, CancellationToken cancellationToken) {
        var start = Directory.GetCurrentDirectory();

        if ((names.Length == 0) && (output is null)) { return CodeAnswer.Refuse(message: "name a type, or pass --output to write every type.").Write(quiet: false, verb: Verb); }
        foreach (var name in names) {
            if (CodeQueries.RefusePath(name: name, start: start, verb: Verb) is { } path) { return CodeAnswer.Refuse(message: path).Write(quiet: false, verb: Verb); }
        }
        if (CodeQueries.Choose(project: projectPath, refusal: out var refusal, solution: null, start: start) is not { } target) { return CodeAnswer.Refuse(message: refusal).Write(quiet: false, verb: Verb); }
        var answer = await CodeQueries.AskAsync(cancellationToken: cancellationToken, inProcess: inProcess, query: new CodeQuery(AllowPartial: allowPartial, Base: start, Configuration: configuration, Solution: target.Path) {
            Anatomy = new AnatomyQuery { Detail = detail, Every = (output is not null), Names = names },
            Project = target.Project,
        });

        if ((output is not null) && (answer.Document is { } document)) { Puck.Confinement.AtomicFile.WriteAllText(contents: (string.Join(separator: '\n', values: document) + "\n"), path: Path.GetFullPath(path: output)); }
        return answer.Write(quiet: false, verb: Verb);
    }

    public static Command Create() {
        var allowPartialOption = new Option<bool>(name: "--allow-partial") { Description = "Answer after a workspace load failure, accepting an incomplete answer." };
        var configurationOption = CliOptions.Configuration(description: "The build configuration the design-time load runs under.");
        var detailOption = CliOptions.Count(defaultValue: 20, description: "With --output, write groups and every piece of state for types that hold at least this many.", minimum: 0, name: "--detail");
        var inProcessOption = CodeQueries.InProcessOption();
        var namesArgument = new Argument<string[]>(name: "type") { Arity = ArgumentArity.ZeroOrMore, Description = "The types to describe, by simple name, or Outer.Nested for a nested one." };
        var outputOption = new Option<string?>(name: "--output") { Description = "Write every type to this JSON file, one per line." };
        var projectOption = new Option<string?>(name: "--project") { Description = "Read one project instead of everything under src." };
        var command = new Command(description: "Describe what a type holds, which members use it, and which of its state works together.", name: "anatomy") {
            namesArgument,
            allowPartialOption,
            configurationOption,
            detailOption,
            inProcessOption,
            outputOption,
            projectOption,
        };

        command.SetAction(action: (result, cancellationToken) => RunAsync(
            allowPartial: result.GetValue(option: allowPartialOption),
            cancellationToken: cancellationToken,
            configuration: result.GetValue(option: configurationOption)!,
            detail: result.GetValue(option: detailOption),
            inProcess: result.GetValue(option: inProcessOption),
            names: (result.GetValue(argument: namesArgument) ?? []),
            output: result.GetValue(option: outputOption),
            projectPath: result.GetValue(option: projectOption)
        ));

        return command;
    }
}
