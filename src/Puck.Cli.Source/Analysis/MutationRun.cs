using System.Diagnostics;
using System.Xml.Linq;

namespace Puck.Cli.Analysis;

// A successful launch alone says nothing. Require the same completed cases as the control, and accept a kill
// only when the platform's test-failure exit agrees with the named failures in this host's own report.
public sealed record MutationRun(string[] Executed, string[] Failed, long Milliseconds) {
    internal static async Task<MutationRun> ReadAsync(string directory, string suite, TimeSpan timeout, bool control, CancellationToken cancellationToken) {
        var report = $"{Guid.NewGuid():N}.trx";
        var watch = Stopwatch.StartNew();
        var run = await CliProcess.RunAsync(
            arguments: ["exec", Path.Combine(path1: directory, path2: $"{suite}.dll"), .. CliTestRun.SomeTestExecutes(), .. CliTestRun.Report(directory: directory, fileName: report)],
            cancellationToken: cancellationToken,
            fileName: "dotnet",
            timeout: timeout
        );
        watch.Stop();
        var path = Path.Combine(path1: directory, path2: report);

        if (run.TimedOut) { throw new TimeoutException(message: $"{suite} exceeded {timeout}."); }
        if ((run.ExitCode is not (0 or CliTestRun.TestsFailed)) || !File.Exists(path: path)) {
            throw new InvalidOperationException(message: $"{suite} did not finish with a report (exit {run.ExitCode}). {run.Stderr} {run.Stdout}");
        }

        var reportXml = XDocument.Load(uri: path);
        var result = Read(exit: run.ExitCode, milliseconds: watch.ElapsedMilliseconds, report: reportXml);

        if (control && (result.Failed.Length > 0)) {
            // The private directory is removed on exit. Keep the first assertion diagnostic for a failed control.
            Console.Error.WriteLine(value: reportXml.Descendants().FirstOrDefault(predicate: static element => (element.Name.LocalName == "Message"))?.Value);
        }
        return result;
    }

    /// <summary>Reads the completed cases of a Puck xUnit TRX report and reconciles them with the host exit.</summary>
    public static MutationRun Read(int exit, long milliseconds, XDocument report) {
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var rows = report.Root?.Element(name: ns + "Results")?.Elements(name: ns + "UnitTestResult").ToArray() ?? [];
        var executed = new List<string>();
        var failed = new List<string>();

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
        }
        var counts = report.Root?.Element(name: ns + "ResultSummary")?.Element(name: ns + "Counters");
        if (((int?)counts?.Attribute(name: "total") != rows.Length) ||
            ((int?)counts?.Attribute(name: "executed") != executed.Count) ||
            ((int?)counts?.Attribute(name: "failed") != failed.Count) ||
            (executed.Count == 0) || (exit != ((failed.Count > 0) ? CliTestRun.TestsFailed : 0))) {
            throw new InvalidDataException(message: $"TRX records {executed.Count} executed and {failed.Count} failed with exit {exit}.");
        }
        return new MutationRun(Executed: [.. executed.Order(comparer: StringComparer.Ordinal)], Failed: [.. failed.Order(comparer: StringComparer.Ordinal)], Milliseconds: milliseconds);
    }

    /// <summary>Refuses results that cannot be compared, including a run that silently skipped a control case.</summary>
    public void RequireSameTests(MutationRun control) {
        if (!control.Executed.SequenceEqual(second: Executed)) {
            var missing = control.Executed.Except(second: Executed).FirstOrDefault();
            var extra = Executed.Except(second: control.Executed).FirstOrDefault();

            throw new InvalidDataException(message: $"Different tests from the control ({control.Executed.Length} vs {Executed.Length}). Missing: {missing}. Extra: {extra}.");
        }
    }
}
