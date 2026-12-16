using System.CommandLine;
using System.Text.Json;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Puck.Cli.Analysis;

// The `puck anatomy` verb: what a type holds, which members use it, and which of its state works together. It reads the
// whole project graph with the compiler, so a type cut into forty files is measured as one. Exit 0 when every named type
// was found, 1 when one was not, 2 on a usage error or a workspace failure.
public static class AnatomyCommand {
    private const int ListedMembers = 8;
    // A member that uses this share of a type's state, and at least this many pieces, handles the type whole; one that
    // handles most of it but not all is where a field was added and missed, or was left out on purpose.
    private const double WholeShare = 0.4;
    private const int WholeLeast = 3;

    private static List<AnatomyHandler> Whole(AnatomyType type) => [.. type.Handlers.Values
        .Where(predicate: handler => (handler.State.Count >= Math.Max(val1: WholeLeast, val2: (type.State.Count * WholeShare))))
        .OrderByDescending(keySelector: static handler => handler.State.Count)
        .ThenBy(comparer: StringComparer.Ordinal, keySelector: static handler => handler.Path)
        .ThenBy(keySelector: static handler => handler.Line)];

    private static string Place(AnatomyMember member) => $"{member.Name} ({Path.GetFileName(path: member.Path)}:{member.Line})";
    private static void Describe(AnatomyType type, TextWriter output) {
        var parted = AnatomyGroups.Of(type: type);
        var writable = type.State.Count(predicate: static state => !state.Fixed);

        output.WriteLine(value: $"{type.Name}  {type.Kind}  {type.Project}");
        output.WriteLine(value: $"  {type.Files.Count} files, {type.Lines} lines of code, {type.Members.Count(predicate: static member => !member.Construction)} members");
        output.WriteLine(value: $"  {type.State.Count} pieces of state, {writable} of them writable after construction");
        output.WriteLine(value: $"  used by {type.UsedBy.Count} types, uses {type.Uses.Count}");
        if (parted.Shared.Count > 0) { output.WriteLine(value: $"  shared by most members: {string.Join(separator: ", ", values: parted.Shared)}"); }
        if (parted.Unused.Count > 0) { output.WriteLine(value: $"  used only while constructing, or from outside: {string.Join(separator: ", ", values: parted.Unused)}"); }

        var whole = Whole(type: type);

        if (whole.Count > 0) {
            output.WriteLine();
            output.WriteLine(value: $"  handled whole or mostly by {whole.Count} members: state added to it probably belongs in each");
            foreach (var handler in whole) {
                var missing = type.State.Select(selector: static state => state.Name).Where(predicate: name => !handler.State.Contains(item: name)).ToList();

                output.WriteLine(value: $"    {handler.State.Count}/{type.State.Count}  {handler.Name}  {handler.Path}:{handler.Line}{((missing.Count is > 0 and <= 10) ? $"  without {string.Join(separator: ", ", values: missing)}" : ((missing.Count > 10) ? $"  without {missing.Count} of them" : ""))}");
            }
        }

        var number = 0;

        foreach (var group in parted.Groups.Where(predicate: static group => (group.State.Count >= 3))) {
            var outside = group.Members.SelectMany(selector: member => (type.ReachedBy.TryGetValue(key: member.Id, value: out var users) ? users : [])).GroupBy(keySelector: static user => user, comparer: StringComparer.Ordinal).OrderByDescending(keySelector: static users => users.Count()).Select(selector: static users => users.Key).ToList();

            output.WriteLine();
            output.WriteLine(value: $"  group {++number}: {group.State.Count} pieces of state, {group.Members.Count} members of its own ({group.Lines} lines), {group.Ties} ties to the rest");
            output.WriteLine(value: $"    state: {string.Join(separator: ", ", values: group.State)}");
            if (group.Members.Count > 0) { output.WriteLine(value: $"    its own: {string.Join(separator: ", ", values: group.Members.Take(count: ListedMembers).Select(selector: Place))}{((group.Members.Count > ListedMembers) ? $", and {group.Members.Count - ListedMembers} more" : "")}"); }
            if (group.Bridges.Count > 0) { output.WriteLine(value: $"    shared: {string.Join(separator: ", ", values: group.Bridges.Take(count: ListedMembers).Select(selector: Place))}{((group.Bridges.Count > ListedMembers) ? $", and {group.Bridges.Count - ListedMembers} more" : "")}"); }
            if (group.Needs.Count > 0) { output.WriteLine(value: $"    needs: {string.Join(separator: ", ", values: group.Needs)}"); }
            if (group.CallsOut.Count > 0) { output.WriteLine(value: $"    calls: {string.Join(separator: ", ", values: group.CallsOut.Take(count: ListedMembers))}{((group.CallsOut.Count > ListedMembers) ? $", and {group.CallsOut.Count - ListedMembers} more" : "")}"); }
            if (group.CalledBy.Count > 0) { output.WriteLine(value: $"    called inside by: {string.Join(separator: ", ", values: group.CalledBy.Take(count: ListedMembers))}{((group.CalledBy.Count > ListedMembers) ? $", and {group.CalledBy.Count - ListedMembers} more" : "")}"); }
            if (group.ReadBy.Count > 0) { output.WriteLine(value: $"    state used directly by: {string.Join(separator: ", ", values: group.ReadBy.Take(count: ListedMembers))}{((group.ReadBy.Count > ListedMembers) ? $", and {group.ReadBy.Count - ListedMembers} more" : "")}"); }
            if (outside.Count > 0) { output.WriteLine(value: $"    called by: {string.Join(separator: ", ", values: outside.Take(count: ListedMembers))}{((outside.Count > ListedMembers) ? $", and {outside.Count - ListedMembers} more" : "")}"); }
        }
    }
    private static object Detail(AnatomyType type) {
        var parted = AnatomyGroups.Of(type: type);

        return new {
            groups = parted.Groups.Select(selector: group => new {
                bridges = group.Bridges.Select(selector: static member => new { file = member.Path, line = member.Line, lines = member.Lines, name = member.Name }),
                leaks = Math.Round(digits: 3, value: group.Leaks),
                members = group.Members.Select(selector: member => new { callers = (type.ReachedBy.TryGetValue(key: member.Id, value: out var users) ? users : []), file = member.Path, line = member.Line, lines = member.Lines, name = member.Name }),
                calledBy = group.CalledBy,
                callsOut = group.CallsOut,
                needs = group.Needs,
                readBy = group.ReadBy,
                state = group.State,
                ties = group.Ties,
            }),
            shared = parted.Shared,
            state = type.State.OrderBy(comparer: StringComparer.Ordinal, keySelector: static state => state.Name).Select(selector: state => new {
                file = state.Path,
                line = state.Line,
                name = state.Name,
                outside = (type.StateReachedBy.TryGetValue(key: state.Name, value: out var users) ? users : []),
                readers = type.Members.Count(predicate: member => ((member.Touches.GetValueOrDefault(key: state.Name) & AnatomyUse.Read) != 0)),
                type = state.Type,
                writable = !state.Fixed,
                writers = type.Members.Where(predicate: member => (!member.Construction && ((member.Touches.GetValueOrDefault(key: state.Name) & AnatomyUse.Write) != 0))).Select(selector: static member => member.Name).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal),
            }),
            unused = parted.Unused,
        };
    }
    private static void Write(AnatomyIndex index, string file, int detail) {
        var types = index.Types.Values.OrderBy(comparer: StringComparer.Ordinal, keySelector: static type => type.Id).ToList();

        using var stream = new StreamWriter(path: file);

        stream.NewLine = "\n";
        stream.WriteLine(value: "[");
        for (var position = 0; (position < types.Count); position++) {
            var type = types[position];

            stream.WriteLine(value: (JsonSerializer.Serialize(value: new {
                detail = (((type.State.Count >= detail) && (type.Kind != "interface")) ? Detail(type: type) : null),
                files = type.Files,
                id = type.Id,
                kind = type.Kind,
                lines = type.Lines,
                members = type.Members.Count(predicate: static member => !member.Construction),
                name = type.Name,
                outer = type.Outer,
                project = type.Project,
                state = type.State.Count,
                usedBy = type.UsedBy.Where(predicate: index.Types.ContainsKey),
                uses = type.Uses.Where(predicate: index.Types.ContainsKey),
                whole = Whole(type: type).Select(selector: handler => new { file = handler.Path, line = handler.Line, name = handler.Name, state = handler.State.Count, without = type.State.Select(selector: static state => state.Name).Where(predicate: name => !handler.State.Contains(item: name)) }),
                writable = type.State.Count(predicate: static state => !state.Fixed),
            }) + ((position == (types.Count - 1)) ? "" : ",")));
        }
        stream.WriteLine(value: "]");
    }
    private static async Task<int> RunAsync(string[] names, string configuration, string? projectPath, string? output, int detail, int workers, bool allowPartial, CancellationToken cancellationToken) {
        if ((names.Length == 0) && (output is null)) {
            Console.Error.WriteLine(value: "anatomy: name a type, or pass --output to write every type.");

            return 2;
        }

        var target = ((projectPath is null) ? null : Path.GetFullPath(path: projectPath));
        var root = ((target is null) ? RepositoryPaths.FindRoot() : Path.GetDirectoryName(path: target));

        if ((root is null) || ((target is not null) && !File.Exists(path: target))) {
            Console.Error.WriteLine(value: ((target is null) ? "anatomy: run it inside the repository, or name a project." : $"anatomy: not found: {CliPaths.ToDisplay(fullPath: target)}"));

            return 2;
        }

        using var workspace = new AnalysisWorkspace(configuration: configuration, verb: "anatomy");
        var solution = await workspace.OpenAsync(project: (target is not null), target: (target ?? Path.Combine(path1: root, path2: "Puck.slnx")));

        if (workspace.Failed && !allowPartial) {
            Console.Error.WriteLine(value: "anatomy: the workspace reported a load failure; restore the solution, or pass --allow-partial to accept an incomplete answer.");

            return 2;
        }
        foreach (var projectId in solution.ProjectIds) {
            foreach (var reference in solution.GetProject(projectId: projectId)!.AnalyzerReferences.OfType<UnresolvedAnalyzerReference>().ToList()) {
                solution = solution.RemoveAnalyzerReference(analyzerReference: reference, projectId: projectId);
            }
        }

        var index = await AnatomyIndex.ReadAsync(cancellationToken: cancellationToken, root: root, solution: solution, under: ((target is null) ? "src/" : string.Empty), workers: workers);

        if (output is not null) { Write(detail: detail, file: output, index: index); }

        var missing = 0;

        foreach (var name in names) {
            var found = index.Types.Values.Where(predicate: type => ((type.Name == name) || type.Name.EndsWith(value: ("." + name), comparisonType: StringComparison.Ordinal))).OrderByDescending(keySelector: static type => type.State.Count).ToList();

            if (found.Count == 0) {
                Console.Error.WriteLine(value: $"anatomy: no type named {name} is declared there.");
                missing++;
            }
            foreach (var type in found) { Describe(output: Console.Out, type: type); }
        }

        return ((missing == 0) ? 0 : 1);
    }

    public static Command Create() {
        var allowPartialOption = new Option<bool>(name: "--allow-partial") { Description = "Answer after a workspace load failure, accepting an incomplete answer." };
        var configurationOption = CliOptions.Configuration(description: "The build configuration the design-time load runs under.");
        var detailOption = new Option<int>(name: "--detail") { DefaultValueFactory = static _ => 20, Description = "With --output, write groups and every piece of state for types that hold at least this many." };
        var namesArgument = new Argument<string[]>(name: "type") { Arity = ArgumentArity.ZeroOrMore, Description = "The types to describe, by simple name, or Outer.Nested for a nested one." };
        var outputOption = new Option<string?>(name: "--output") { Description = "Write every type to this JSON file, one per line." };
        var projectOption = new Option<string?>(name: "--project") { Description = "Read one project instead of everything under src." };
        var workersOption = new Option<int>(name: "--workers") { DefaultValueFactory = static _ => Math.Max(val1: 1, val2: (Environment.ProcessorCount / 4)), Description = "How many projects to read at once." };
        var command = new Command(description: "Describe what a type holds, which members use it, and which of its state works together.", name: "anatomy") {
            namesArgument,
            allowPartialOption,
            configurationOption,
            detailOption,
            outputOption,
            projectOption,
            workersOption,
        };

        command.SetAction(action: (result, cancellationToken) => RunAsync(
            allowPartial: result.GetValue(option: allowPartialOption),
            cancellationToken: cancellationToken,
            configuration: result.GetValue(option: configurationOption)!,
            detail: result.GetValue(option: detailOption),
            names: (result.GetValue(argument: namesArgument) ?? []),
            output: result.GetValue(option: outputOption),
            projectPath: result.GetValue(option: projectOption),
            workers: result.GetValue(option: workersOption)
        ));

        return command;
    }
}
