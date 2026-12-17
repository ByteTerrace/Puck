using System.Diagnostics;
using System.Xml.Linq;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>One completed test host: the cases it executed and the cases that failed, each named by its display name,
/// and the test method (<c>Namespace.Class.Method</c>) of every case.</summary>
// A successful launch alone says nothing. Require the same completed cases as the control, and accept a kill only when
// the platform's test-failure exit agrees with the named failures in this host's own report.
public sealed record MutationRun(string[] Executed, string[] Failed, long Milliseconds) {
    /// <summary>The test method of each executed case.</summary>
    public IReadOnlyDictionary<string, string> Methods { get; init; } = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

    /// <summary>The test methods with at least one failed case.</summary>
    public string[] FailedMethods => [.. Failed.Select(selector: name => Methods.GetValueOrDefault(key: name, defaultValue: name)).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)];

    internal static async Task<MutationRun> ReadAsync(string directory, string suite, TimeSpan timeout, IReadOnlyCollection<string>? methods,
        IReadOnlyDictionary<string, string?> environment, bool control, CancellationToken cancellationToken) {
        var report = $"{Guid.NewGuid():N}.trx";
        var arguments = new List<string> { "exec", Path.Combine(path1: directory, path2: $"{suite}.dll") };

        arguments.AddRange(collection: CliTestRun.SomeTestExecutes());
        if (!control) {
            // A host that hangs names the tests still running, so a hang can be laid at the tests it stopped.
            arguments.AddRange(collection: ["--long-running", Math.Max(val1: 5, val2: (int)(timeout.TotalSeconds / 3)).ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "--xunit-diagnostics", "on"]);
        }
        arguments.AddRange(collection: CliTestRun.Report(directory: directory, fileName: report));
        if (methods is not null) {
            // A response file carries any number of methods past the command line's length limit.
            var selection = Path.Combine(path1: directory, path2: $"{Path.GetFileNameWithoutExtension(path: report)}.rsp");

            await File.WriteAllLinesAsync(cancellationToken: cancellationToken, contents: methods.SelectMany(selector: static method => CliTestRun.Method(fullName: method)), path: selection);
            arguments.Add(item: $"@{selection}");
        }

        var watch = Stopwatch.StartNew();
        var run = await ChildProcess.RunAsync(
            arguments: arguments,
            cancellationToken: cancellationToken,
            environment: environment,
            fileName: "dotnet",
            timeout: timeout
        );
        watch.Stop();
        var path = Path.Combine(path1: directory, path2: report);

        if (run.TimedOut) {
            throw new MutationTimeoutException(
                hung: [.. System.Text.RegularExpressions.Regex.Matches(input: run.Stdout, pattern: @"\[Long Running Test\] '([^'(]+)")
                    .Select(selector: static match => match.Groups[1].Value).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)],
                message: $"{suite} exceeded {timeout}."
            );
        }
        // A host the operating system ended (a stack overflow, an unhandled exception on another thread) or whose session
        // aborted wrote no report of its own: the run crashed.
        if ((run.ExitCode < 0) || (run.ExitCode == CliTestRun.SessionAborted)) {
            throw new MutationCrashException(message: $"{suite} crashed (exit {run.ExitCode}). {Clip(text: run.Stderr)} {Clip(text: run.Stdout)}");
        }
        if ((run.ExitCode is not (0 or CliTestRun.TestsFailed)) || !File.Exists(path: path)) {
            throw new InvalidOperationException(message: $"{suite} did not finish with a report (exit {run.ExitCode}). {run.Stderr} {run.Stdout}");
        }

        var reportXml = XDocument.Load(uri: path);
        var result = Read(exit: run.ExitCode, milliseconds: watch.ElapsedMilliseconds, report: reportXml);

        if (control && (result.Failed.Length > 0)) {
            // The private directory is removed on exit. Keep the first assertion diagnostic for a failed control.
            Console.Error.WriteLine(value: reportXml.Descendants().FirstOrDefault(predicate: static element => (element.Name.LocalName == "Message"))?.Value);
        }
        File.Delete(path: path);

        return result;
    }

    private static string Clip(string text) => ((text.Length <= 2000) ? text : text[..2000]);

    /// <summary>Reads the completed cases of a Puck xUnit TRX report and reconciles them with the host exit.</summary>
    public static MutationRun Read(int exit, long milliseconds, XDocument report) {
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var rows = report.Root?.Element(name: ns + "Results")?.Elements(name: ns + "UnitTestResult").ToArray() ?? [];
        var definitions = (report.Root?.Element(name: ns + "TestDefinitions")?.Elements(name: ns + "UnitTest") ?? [])
            .Select(selector: static test => (Id: test.Attribute(name: "id")?.Value, Method: test.Element(name: test.Name.Namespace + "TestMethod")))
            .Where(predicate: static test => ((test.Id is not null) && (test.Method is not null)))
            .ToDictionary(
                comparer: StringComparer.Ordinal,
                elementSelector: static test => $"{test.Method!.Attribute(name: "className")?.Value}.{test.Method.Attribute(name: "name")?.Value}",
                keySelector: static test => test.Id!
            );
        var executed = new List<string>();
        var failed = new List<string>();
        var methods = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            var name = row.Attribute(name: "testName")?.Value ?? throw new InvalidDataException(message: "Unnamed test in TRX.");

            switch (row.Attribute(name: "outcome")?.Value) {
                case "NotRunnable":
                case "NotExecuted": continue;
                case "Failed": failed.Add(item: name); break;
                case "Passed": break;
                default: throw new InvalidDataException(message: $"Incomplete result for {name}.");
            }
            executed.Add(item: name);
            methods[name] = ((row.Attribute(name: "testId")?.Value is { } id) && definitions.TryGetValue(key: id, value: out var method))
                ? method
                : name;
        }
        var counts = report.Root?.Element(name: ns + "ResultSummary")?.Element(name: ns + "Counters");
        if (((int?)counts?.Attribute(name: "total") != rows.Length) ||
            ((int?)counts?.Attribute(name: "executed") != executed.Count) ||
            ((int?)counts?.Attribute(name: "failed") != failed.Count) ||
            (executed.Count == 0) || (exit != ((failed.Count > 0) ? CliTestRun.TestsFailed : 0))) {
            throw new InvalidDataException(message: $"TRX records {executed.Count} executed and {failed.Count} failed with exit {exit}.");
        }
        return new MutationRun(Executed: [.. executed.Order(comparer: StringComparer.Ordinal)], Failed: [.. failed.Order(comparer: StringComparer.Ordinal)], Milliseconds: milliseconds) {
            Methods = methods,
        };
    }

    /// <summary>Refuses results that cannot be compared: a run that silently skipped or added a case the control ran for
    /// the same <paramref name="methods"/> (every method when <see langword="null"/>).</summary>
    public void RequireSameTests(MutationRun control, IReadOnlySet<string>? methods = null) {
        var expected = ((methods is null)
            ? control.Executed
            : [.. control.Executed.Where(predicate: name => methods.Contains(item: control.Methods.GetValueOrDefault(key: name, defaultValue: name)))]);

        if (!expected.SequenceEqual(second: Executed)) {
            var missing = expected.Except(second: Executed).FirstOrDefault();
            var extra = Executed.Except(second: expected).FirstOrDefault();

            throw new InvalidDataException(message: $"Different tests from the control ({expected.Length} vs {Executed.Length}). Missing: {missing}. Extra: {extra}.");
        }
    }
}

/// <summary>A test host that ended without finishing its run: the operating system ended it or its session aborted.</summary>
public sealed class MutationCrashException(string message) : Exception(message: message);

/// <summary>A test host that ran past its deadline, and the test methods it named as still running.</summary>
public sealed class MutationTimeoutException(string message, string[] hung) : TimeoutException(message: message) {
    /// <summary>The test methods still running when the host was ended.</summary>
    public string[] Hung { get; } = hung;
}
