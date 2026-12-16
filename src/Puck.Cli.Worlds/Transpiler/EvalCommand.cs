using System.CommandLine;
using Puck.Cli.Format;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Modules;
using Puck.Transpiler.Parsing;

namespace Puck.Cli.Transpiler;

/// <summary><c>puck eval</c>: evaluates a compile-time expression as though written inside a <c>.puck</c> source, in that
/// source's scope (its top-level lets, functions and templates, and the library modules it imports), and prints the value
/// as Puck syntax.</summary>
public static class EvalCommand {
    private const string Verb = "eval";

    public static Command Create() {
        var file = new Argument<string>(name: "file") { Description = "The .puck source that supplies the scope." };
        var expression = new Argument<string>(name: "expression") { Description = "A compile-time Puck expression." };
        var command = new Command(name: Verb, description: "Evaluate an expression in a .puck source's scope and print its value as Puck syntax.") {
            file,
            expression,
        };

        command.Detail(detail: """
            The value prints on standard output as a standalone Puck value, records and lists included. Diagnostics go to
            standard error, placed in the authored source, or in <expression> for an error in the command-line
            expression.

            Exit codes: 0 printed the value; 1 the expression does not parse or evaluate; 2 the source cannot be read,
            does not parse, or its imports or declarations do not resolve, so it has no scope to evaluate in.
            """);
        command.SetAction(action: parse => Execute(path: parse.GetRequiredValue(argument: file), expression: parse.GetRequiredValue(argument: expression)));
        return command;
    }

    /// <summary>Evaluates <paramref name="expression"/> in the scope of the source at <paramref name="path"/>.</summary>
    /// <param name="path">The source that supplies the scope.</param>
    /// <param name="expression">The expression.</param>
    /// <returns>0 printed the value; 1 the expression does not parse or evaluate; 2 the source has no scope to evaluate
    /// in (unreadable, unparsable, or its imports or declarations do not resolve).</returns>
    public static int Execute(string path, string expression) {
        var fullPath = Path.GetFullPath(path: path);
        var display = CliPaths.ToDisplay(fullPath: fullPath);
        var diagnostics = new DiagnosticBag();
        var budget = new DocumentEvaluationBudget();
        DocumentScope scope;

        try {
            var source = File.ReadAllText(path: fullPath);
            var vocabulary = CliVocabularyResolver.Instance.Resolve(source: source);
            var parsed = PuckParser.ParseDocumentWithDiagnostics(source: source, vocabulary: vocabulary);

            if (parsed.Diagnostics.HasErrors || (parsed.Value is not { } document)) {
                return Report(diagnostics: parsed.Diagnostics, exit: CliExit.Refused, path: display);
            }
            var imported = ModuleResolver.ImportModules(budget: budget, diagnostics: diagnostics, parsed: out _, rootDoc: document, rootPath: fullPath, sources: PuckSourceTable.Shared, vocabulary: vocabulary);
            if (imported is null) { return Report(diagnostics: diagnostics, exit: CliExit.Refused, path: display); }

            scope = new DocumentScope(vocabulary: vocabulary, basePath: Path.GetDirectoryName(path: fullPath), diagnostics: diagnostics, schema: document.Schema) { Budget = budget };
            scope.IndexDeclarations(statements: imported.Statements);
            if (diagnostics.HasErrors) { return Report(diagnostics: diagnostics, exit: CliExit.Refused, path: display); }
        } catch (PuckParseException error) {
            diagnostics.Report(diagnostic: Diagnostic.Error(code: error.Code, message: error.Reason, span: new SourceSpan(Offset: error.Offset, Length: 1, Line: error.Line, Column: error.Column)));
            return Report(diagnostics: diagnostics, exit: CliExit.Refused, path: display);
        } catch (DocumentEvaluationException error) {
            diagnostics.Report(diagnostic: error.ToDiagnostic());
            return Report(diagnostics: diagnostics, exit: CliExit.Refused, path: display);
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            return CliExit.Refuse(verb: Verb, what: display, why: error.Message);
        }

        try {
            using var origin = diagnostics.PushSource(sourcePath: "<expression>");
            var syntax = PuckParser.ParseExpression(source: expression);
            var value = DocumentLowering.EvaluateQuery(expression: syntax, scope: scope);
            if (diagnostics.HasErrors) { return Report(diagnostics: diagnostics, exit: CliExit.Failed, path: display); }

            Console.WriteLine(value: PuckPrinter.PrintValue(value: value));
            return CliExit.Success;
        } catch (PuckParseException error) {
            diagnostics.Report(diagnostic: Diagnostic.Error(code: error.Code, message: error.Reason, span: new SourceSpan(Offset: error.Offset, Length: 1, Line: error.Line, Column: error.Column)) with { SourcePath = "<expression>" });
        } catch (DocumentEvaluationException error) {
            diagnostics.Report(diagnostic: (error.SourceAttributed ? error : error.WithSource(sourcePath: "<expression>")).ToDiagnostic());
        }
        return Report(diagnostics: diagnostics, exit: CliExit.Failed, path: display);
    }

    private static int Report(DiagnosticBag diagnostics, string path, int exit) {
        foreach (var error in diagnostics.Where(predicate: static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) {
            var placed = ((error.SourcePath is { } source) && Path.IsPathFullyQualified(path: source))
                ? (error with { SourcePath = CliPaths.ToDisplay(fullPath: source) })
                : error;
            Console.Error.WriteLine(value: placed.Format(filePath: path));
        }
        return exit;
    }
}
