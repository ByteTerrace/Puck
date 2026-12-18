using System.Diagnostics;
using System.Xml.Linq;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>One completed test host: the cases it executed and the cases that failed, each named by its display name,
/// and the test method (<c>Namespace.Class.Method</c>) of every case.</summary>
// A successful launch alone says nothing. Require the same completed cases as the control, and accept a kill only when
// the platform's test-failure exit agrees with the named failures in this host's own report.
public sealed record MutationRun(string[] Executed, string[] Failed, long Milliseconds) {
    /// <summary>The test method of each executed case.</summary>
    public IReadOnlyDictionary<string, string> Methods { get; init; } = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
    /// <summary>The peak commit memory of the test host's job in MiB, when measured.</summary>
    public double? PeakCommitMb { get; init; }

    /// <summary>The test methods that detect the edit: those that failed a case the <paramref name="control"/> passed.
    /// Such a failure stands whatever else the host ran. A run without one shows the edit survived only when it ran the
    /// control's cases for the same <paramref name="methods"/> and no others, so any other run is refused.</summary>
    /// <exception cref="InvalidDataException">No case the control passed failed, and the cases differ.</exception>
    public string[] Detections(MutationRun control, IReadOnlySet<string>? methods = null) {
        string[] detected = [.. Failed.Intersect(second: control.Executed, comparer: StringComparer.Ordinal).Select(selector: name => Methods.GetValueOrDefault(defaultValue: name, key: name))
            .Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)];

        if (detected.Length == 0) { RequireSameTests(control: control, methods: methods); }
        return detected;
    }
    /// <summary>Runs one test host and reads its TRX report under optional timeout and job memory bounds.</summary>
    public static async Task<MutationRun> ReadAsync(string directory, string suite, TimeSpan timeout, IReadOnlyCollection<string>? methods,
        IReadOnlyDictionary<string, string?> environment, bool control, CancellationToken cancellationToken, long? memoryLimitBytes = null, bool explicitOnly = false) {
        // Never inherit a checkout. A dropped git -C must fail, even if the caller put TEMP inside a
        // repository. A fresh directory per host also keeps git init and escaped fixture writes local.
        var temporary = Directory.CreateTempSubdirectory(prefix: "pm-").FullName;

        try {
            return await RunHostAsync(cancellationToken: cancellationToken, control: control, directory: directory, environment: environment,
                explicitOnly: explicitOnly, memoryLimitBytes: memoryLimitBytes, methods: methods, suite: suite,
                temporary: temporary, timeout: timeout);
        } finally {
            try {
                ConfinedDirectory.RemoveTree(path: temporary, removeLinks: true);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                Console.Error.WriteLine(value: $"mutate: {temporary} was not removed: {exception.Message}");
            }
        }
    }

    private static async Task<MutationRun> RunHostAsync(string directory, string suite, TimeSpan timeout, IReadOnlyCollection<string>? methods,
        IReadOnlyDictionary<string, string?> environment, bool control, CancellationToken cancellationToken, long? memoryLimitBytes, bool explicitOnly, string temporary) {
        const string Report = "run.trx";
        var working = Directory.CreateDirectory(path: Path.Combine(path1: temporary, path2: "cwd")).FullName;
        var settings = MutationCheckout.GitEnvironment(temporary: temporary);

        // Repository selection, index, object store, config injections and trace destinations can all be inherited.
        foreach (var (name, value) in environment) {
            if (!name.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "GIT_")) { settings[name] = value; }
        }
        // xUnit changes to the assembly directory before running tests. Fence both working directories.
        var parent = Directory.GetParent(path: Path.TrimEndingDirectorySeparator(path: directory))!.FullName;

        settings["GIT_CEILING_DIRECTORIES"] = $"{temporary}{Path.PathSeparator}{parent}";
        settings["TEMP"] = settings["TMP"] = settings["TMPDIR"] = Directory.CreateDirectory(path: Path.Combine(path1: temporary, path2: "t")).FullName;
        var arguments = new List<string> { "exec", Path.Combine(path1: directory, path2: $"{suite}.dll") };

        if (explicitOnly) {
            arguments.AddRange(collection: ["--explicit", "only"]);
        }
        arguments.AddRange(collection: CliTestRun.SomeTestExecutes());
        if (!control) {
            // A host that hangs names the tests still running, so a hang can be laid at the tests it stopped.
            arguments.AddRange(collection: ["--long-running", Math.Max(val1: 5, val2: ((int)(timeout.TotalSeconds / 3))).ToString(provider: System.Globalization.CultureInfo.InvariantCulture), "--xunit-diagnostics", "on"]);
        }
        arguments.AddRange(collection: CliTestRun.Report(directory: temporary, fileName: Report));
        if (methods is not null) {
            // A response file carries any number of methods past the command line's length limit.
            var selection = Path.Combine(path1: temporary, path2: "tests.rsp");

            await File.WriteAllLinesAsync(cancellationToken: cancellationToken, contents: methods.SelectMany(selector: static method => CliTestRun.Method(fullName: method)), path: selection);
            arguments.Add(item: $"@{selection}");
        }

        var watched = 0L;
        using var job = ((memoryLimitBytes is { } limit) ? ChildProcessJob.Measured(memoryLimitBytes: limit) : ChildProcessJob.Measured());
        var watch = Stopwatch.StartNew();
        var run = await ChildProcess.RunAsync(
            arguments: arguments,
            cancellationToken: cancellationToken,
            environment: settings,
            fileName: "dotnet",
            removeEnvironmentPrefix: "GIT_",
            started: process => {
                job?.Assign(process: process);
                if (job is null) { _ = WatchAsync(process: process); }
            },
            timeout: timeout,
            workingDirectory: working
        );

        watch.Stop();
        var peakMb = ((job?.PeakCommitGb is { } gb) ? Math.Round(digits: 1, value: (gb * 1024.0)) : ((Volatile.Read(location: ref watched) is var bytes and > 0) ? Math.Round(digits: 1, value: (bytes / (1024.0 * 1024.0))) : (double?)null));
        var path = Path.Combine(path1: temporary, path2: Report);

        if (job?.MemoryLimitExceeded == true) {
            var limitMb = (memoryLimitBytes!.Value / (1024.0 * 1024.0));
            var peakNote = ((peakMb is { } measured) ? $" (peak {measured:0.#} MiB)" : string.Empty);

            throw new MutationMemoryLimitException(
                failed: ExtractLongRunning(stdout: run.Stdout),
                message: $"{suite} exceeded memory limit ({limitMb:0.#} MiB){peakNote}."
            );
        }
        if (run.TimedOut) {
            throw new MutationTimeoutException(
                hung: ExtractLongRunning(stdout: run.Stdout),
                message: $"{suite} exceeded {timeout}."
            );
        }
        // A host that ran out of memory while it wrote its report leaves part of one, which says no more than none.
        var reportXml = ((run.ExitCode is 0 or CliTestRun.TestsFailed or CliTestRun.ZeroTests) ? ReadReport(path: path) : null);
        var hasReport = (reportXml is not null);

        if (!hasReport &&
            ((run.ExitCode is unchecked((int)0x8007000E) or unchecked((int)0xC0000017)) ||
             (!OperatingSystem.IsWindows() && (run.ExitCode == 137)) ||
             run.Stderr.Contains(comparisonType: StringComparison.Ordinal, value: "OutOfMemoryException") ||
             run.Stdout.Contains(comparisonType: StringComparison.Ordinal, value: "OutOfMemoryException"))) {
            throw new MutationMemoryLimitException(
                failed: ExtractLongRunning(stdout: run.Stdout),
                message: $"{suite} ran out of memory (exit {run.ExitCode}). {Clip(text: run.Stderr)} {Clip(text: run.Stdout)}"
            );
        }
        // A host the operating system ended (a stack overflow, an unhandled exception on another thread) or whose session
        // aborted wrote no report of its own: the run crashed.
        if ((run.ExitCode < 0) || (run.ExitCode == CliTestRun.SessionAborted)) {
            throw new MutationCrashException(message: $"{suite} crashed (exit {run.ExitCode}). {Clip(text: run.Stderr)} {Clip(text: run.Stdout)}");
        }
        if (!hasReport) {
            throw new InvalidOperationException(message: $"{suite} did not finish with a report (exit {run.ExitCode}). {run.Stderr} {run.Stdout}");
        }

        var result = Read(exit: run.ExitCode, milliseconds: watch.ElapsedMilliseconds, report: reportXml!) with { PeakCommitMb = peakMb };

        if (control && (result.Failed.Length > 0)) {
            // The private directory is removed on exit. Keep the first assertion diagnostic for a failed control.
            Console.Error.WriteLine(value: reportXml!.Descendants().FirstOrDefault(predicate: static element => (element.Name.LocalName == "Message"))?.Value);
        }
        return result;

        // Where no job measures the process tree, the host's own high-water mark stands for it: the operating system keeps
        // the mark, so reading it now and then misses only what the last moments added.
        async Task WatchAsync(Process process) {
            var id = process.Id;

            try {
                using var host = Process.GetProcessById(processId: id);

                while (!host.HasExited) {
                    Volatile.Write(location: ref watched, value: Math.Max(val1: Volatile.Read(location: ref watched), val2: host.PeakWorkingSet64));
                    await Task.Delay(cancellationToken: CancellationToken.None, delay: TimeSpan.FromMilliseconds(milliseconds: 100));
                    host.Refresh();
                }
            } catch (Exception exception) when ((exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)) {
                // It ended between two readings.
            }
        }
    }

    /// <summary>Reads a test host's report.</summary>
    /// <param name="path">The report's path.</param>
    /// <returns>The report, or <see langword="null"/> when there is none or the host ended while writing it.</returns>
    public static XDocument? ReadReport(string path) {
        try {
            return (File.Exists(path: path) ? XDocument.Load(uri: path) : null);
        } catch (System.Xml.XmlException) {
            return null;
        }
    }

    private static string[] ExtractLongRunning(string stdout) => [.. System.Text.RegularExpressions.Regex.Matches(input: stdout, pattern: @"\[Long Running Test\] '([^'(]+)")
        .Select(selector: static match => match.Groups[1].Value).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal)];
    private static string Clip(string text) => ((text.Length <= 2000) ? text : text[..2000]);

    /// <summary>Reads the completed cases of a Puck xUnit TRX report and reconciles them with the host exit.</summary>
    public static MutationRun Read(int exit, long milliseconds, XDocument report) {
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var rows = (report.Root?.Element(name: (ns + "Results"))?.Elements(name: (ns + "UnitTestResult")).ToArray() ?? []);
        var definitions = (report.Root?.Element(name: (ns + "TestDefinitions"))?.Elements(name: (ns + "UnitTest")) ?? [])
            .Select(selector: static test => (Id: test.Attribute(name: "id")?.Value, Method: test.Element(name: (test.Name.Namespace + "TestMethod"))))
            .Where(predicate: static test => ((test.Id is not null) && (test.Method is not null)))
            .ToDictionary(
                comparer: StringComparer.Ordinal,
                elementSelector: static test => $"{test.Method!.Attribute(name: "className")?.Value}.{test.Method.Attribute(name: "name")?.Value}",
                keySelector: static test => test.Id!
            );
        var executed = new List<string>();
        var failed = new List<string>();
        var oom = new List<string>();
        var methods = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            var name = (row.Attribute(name: "testName")?.Value ?? throw new InvalidDataException(message: "Unnamed test in TRX."));

            switch (row.Attribute(name: "outcome")?.Value) {
                case "NotRunnable":
                case "NotExecuted": continue;
                case "Failed":
                    failed.Add(item: name);
                    var errorInfo = row.Element(name: (ns + "Output"))?.Element(name: (ns + "ErrorInfo"));
                    var errorMessage = errorInfo?.Element(name: (ns + "Message"))?.Value;
                    if (errorMessage?.StartsWith(comparisonType: StringComparison.Ordinal, value: "System.OutOfMemoryException") == true) {
                        oom.Add(item: name);
                    }
                    break;
                case "Passed": break;
                default: throw new InvalidDataException(message: $"Incomplete result for {name}.");
            }
            executed.Add(item: name);
            methods[name] = (((row.Attribute(name: "testId")?.Value is { } id) && definitions.TryGetValue(key: id, value: out var method))
                ? method
                : name);
        }
        var counts = report.Root?.Element(name: (ns + "ResultSummary"))?.Element(name: (ns + "Counters"));

        if ((((int?)counts?.Attribute(name: "total")) != rows.Length) ||
            (((int?)counts?.Attribute(name: "executed")) != executed.Count) ||
            (((int?)counts?.Attribute(name: "failed")) != failed.Count) ||
            (executed.Count == 0) || ((exit != ((failed.Count > 0) ? CliTestRun.TestsFailed : 0)) &&
                !((exit == CliTestRun.ZeroTests) && (oom.Count > 0)))) {
            throw new InvalidDataException(message: $"TRX records {executed.Count} executed and {failed.Count} failed with exit {exit}.");
        }
        // Under heap pressure MTP can exit 8 even after xUnit wrote a complete failed case. Only a reconciled
        // report naming the exception establishes a detection. A zero-test run alone proves nothing.
        if (oom.Count > 0) {
            var exhausted = oom.Select(selector: name => methods[name]).Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal).ToArray();

            throw new MutationMemoryLimitException(failed: exhausted, message: $"OutOfMemoryException in {string.Join(separator: ", ", value: exhausted)}.");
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
            : [.. control.Executed.Where(predicate: name => methods.Contains(item: control.Methods.GetValueOrDefault(defaultValue: name, key: name)))]);

        if (!expected.SequenceEqual(second: Executed)) {
            var missing = expected.Except(second: Executed).FirstOrDefault();
            var extra = Executed.Except(second: expected).FirstOrDefault();

            throw new InvalidDataException(message: $"Different tests from the control ({expected.Length} vs {Executed.Length}). Missing: {missing}. Extra: {extra}.");
        }
    }
}
/// <summary>A test host that ended without finishing its run: the operating system ended it or its session aborted.</summary>
public sealed class MutationCrashException(string message) : Exception(message: message);
/// <summary>A test host that exceeded its configured memory limit or failed with an <see cref="OutOfMemoryException"/>.</summary>
public sealed class MutationMemoryLimitException(string message, string[] failed) : Exception(message: message) {
    /// <summary>The test methods active or named when the limit was reached.</summary>
    public string[] Failed { get; } = failed;
}
/// <summary>A test host that ran past its deadline, and the test methods it named as still running.</summary>
public sealed class MutationTimeoutException(string message, string[] hung) : TimeoutException(message: message) {
    /// <summary>The test methods still running when the host was ended.</summary>
    public string[] Hung { get; } = hung;
}
