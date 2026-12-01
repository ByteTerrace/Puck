using System.CommandLine;
using Puck.Cli.Format;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Modules;
using Puck.Transpiler.Parsing;

namespace Puck.Cli.Transpiler;

public static class EvalCommand {
    public static Command Create() {
        var file = new Argument<string>(name: "file") { Description = "The .puck source that supplies the scope." };
        var expression = new Argument<string>(name: "expression") { Description = "A compile-time Puck expression." };
        var command = new Command(name: "eval", description: "Evaluate an expression in a .puck source's scope and print its value as Puck syntax.") {
            file,
            expression,
        };
        command.SetAction(action: parse => Execute(path: parse.GetRequiredValue(argument: file), expression: parse.GetRequiredValue(argument: expression)));
        return command;
    }

    public static int Execute(string path, string expression) {
        var fullPath = Path.GetFullPath(path: path);
        var display = CliPaths.ToDisplay(fullPath: fullPath);
        var diagnostics = new DiagnosticBag();
        var budget = new DocumentEvaluationBudget();

        try {
            var source = File.ReadAllText(path: fullPath);
            var vocabulary = CliVocabularyResolver.Instance.Resolve(source: source);
            var parsed = PuckParser.ParseDocumentWithDiagnostics(source: source, vocabulary: vocabulary);

            if (parsed.Diagnostics.HasErrors || (parsed.Value is not { } document)) {
                return Report(diagnostics: parsed.Diagnostics, path: display);
            }
            var imported = ModuleResolver.ImportModules(budget: budget, diagnostics: diagnostics, parsed: out _, rootDoc: document, rootPath: fullPath, sources: PuckSourceTable.Shared, vocabulary: vocabulary);
            if (imported is null) { return Report(diagnostics: diagnostics, path: display); }

            var scope = new DocumentScope(vocabulary: vocabulary, basePath: Path.GetDirectoryName(path: fullPath), diagnostics: diagnostics, schema: document.Schema) { Budget = budget };
            scope.IndexDeclarations(statements: imported.Statements);
            if (diagnostics.HasErrors) { return Report(diagnostics: diagnostics, path: display); }

            using var origin = diagnostics.PushSource(sourcePath: "<expression>");
            var syntax = PuckParser.ParseExpression(source: expression);
            var value = DocumentLowering.EvaluateQuery(expression: syntax, scope: scope);
            if (diagnostics.HasErrors) { return Report(diagnostics: diagnostics, path: display); }

            Console.WriteLine(value: PuckPrinter.PrintValue(value: value));
            return CliExit.Success;
        } catch (PuckParseException error) {
            diagnostics.Report(diagnostic: Diagnostic.Error(code: error.Code, message: error.Reason, span: new SourceSpan(Offset: error.Offset, Length: 1, Line: error.Line, Column: error.Column)) with { SourcePath = "<expression>" });
        } catch (DocumentEvaluationException error) {
            diagnostics.Report(diagnostic: (error.SourceAttributed ? error : error.WithSource(sourcePath: "<expression>")).ToDiagnostic());
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            return CliExit.Refuse(verb: "eval", what: display, why: error.Message);
        }
        return Report(diagnostics: diagnostics, path: display);
    }

    private static int Report(DiagnosticBag diagnostics, string path) {
        foreach (var error in diagnostics.Where(predicate: static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) {
            var placed = ((error.SourcePath is { } source) && Path.IsPathFullyQualified(path: source))
                ? (error with { SourcePath = CliPaths.ToDisplay(fullPath: source) })
                : error;
            Console.Error.WriteLine(value: placed.Format(filePath: path));
        }
        return CliExit.Failed;
    }
}
