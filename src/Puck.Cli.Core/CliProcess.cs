using Puck.Abstractions;
using System.Diagnostics;
using System.Text;

namespace Puck.Cli;

// The CLI's child-process boundary, over Puck.Abstractions' ChildProcess. The tool runner (RunAsync, and RunCheckedAsync
// over it) adds the one CLI concern ChildProcess lacks, resolving the az and npm cmd.exe launchers to their
// interpreters, and otherwise is ChildProcess.RunAsync. The transcript runner (RunCaptured) differs because its caller judges
// the transcript itself: it records every line with its sequence and arrival time, can hold stdin open for a
// continuation handshake, and reports a timeout as data for the caller to judge. A synchronous caller waits on
// RunAsync. Both runners own the pipe lifecycle, because waiting for a child before draining both streams can
// deadlock, and returning before the pumps finish loses the tail that often names a crash. Both end their reads
// through ChildProcess.DrainAfterExitAsync, so a process that inherited the pipes cannot hold a run open. Both take
// CliCheckoutBuildLock around an MSBuild child, before its timeout starts, so builds of one checkout never overlap.
public static class CliProcess {
    // At most three UTF-8 bytes a character, so the head stays inside the smallest default pipe buffer (4 KiB).
    private const int InputHeadCharacters = 1024;

    /// <summary>Finds the host a new process of this CLI runs under: the one running this process, else the one on PATH.</summary>
    /// <returns>The host's full path.</returns>
    /// <exception cref="FileNotFoundException">There is none.</exception>
    public static string DotnetHost() => (((Environment.ProcessPath is { } host) && Path.GetFileNameWithoutExtension(path: host).Equals(comparisonType: StringComparison.OrdinalIgnoreCase, value: "dotnet"))
        ? host
        : ChildProcess.FindExecutable(name: "dotnet"));
    // Runs one tool to exit and requires exit code zero: a nonzero exit throws InvalidOperationException naming the
    // diagnostics stream (captured standard output can be a token, so it is never repeated), and a timeout throws
    // TimeoutException. A credential may travel on stdin (docker login --password-stdin), never in an argument.
    public static async Task<string> RunCheckedAsync(string fileName, IEnumerable<string> arguments, string? workingDirectory = null, bool capture = false, string? input = null, TimeSpan? timeout = null, TimeProvider? clock = null, CancellationToken cancellationToken = default) {
        var run = await RunAsync(
            arguments: arguments,
            cancellationToken: cancellationToken,
            capture: capture,
            clock: clock,
            fileName: fileName,
            input: input,
            timeout: timeout,
            workingDirectory: workingDirectory
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (run.TimedOut) {
            throw new TimeoutException(message: $"{Path.GetFileName(path: fileName)} did not exit within {timeout}. {run.Stderr}".TrimEnd());
        }
        if (run.ExitCode != 0) {
            throw new InvalidOperationException(message: $"{Path.GetFileName(path: fileName)} exited with code {run.ExitCode}. {run.Stderr}".TrimEnd());
        }
        if (
            capture &&
            !string.IsNullOrWhiteSpace(value: run.Stderr)
        ) { Console.Error.WriteLine(value: run.Stderr); }
        return run.Stdout;
    }
    /// <summary>Returns whether <see cref="RunAsync"/> starts the interpreter behind a Windows batch launcher instead of
    /// the launcher: <c>az</c> and <c>npm</c>, by name or by the path of their <c>.cmd</c>.</summary>
    /// <param name="fileName">The executable, a bare name or a path.</param>
    /// <returns><see langword="true"/> when the launcher's arguments reach its program as given.</returns>
    public static bool BypassesBatch(string fileName) =>
        (OperatingSystem.IsWindows() && (Path.GetFileNameWithoutExtension(path: fileName) is "az" or "npm") && ((fileName is "az" or "npm") || CommandPath.IsBatch(program: fileName)));

    // Runs one tool to exit through ChildProcess.RunAsync, which owns the timeout, tree kill and stream draining, after
    // resolving the az and npm launchers on Windows.
    public static async Task<ChildProcessResult> RunAsync(string fileName, IEnumerable<string> arguments, string? workingDirectory = null, bool capture = true, string? input = null, TimeSpan? timeout = null, TimeProvider? clock = null, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var command = arguments.ToList();
        using var build = await CliCheckoutBuildLock.AcquireAsync(arguments: command, cancellationToken: cancellationToken, fileName: fileName, workingDirectory: workingDirectory).ConfigureAwait(continueOnCapturedContext: false);

        // The cmd.exe launchers behind az and npm re-parse their arguments; their interpreters take a clean vector.
        if (BypassesBatch(fileName: fileName)) {
            var launcher = Path.GetFileNameWithoutExtension(path: fileName);
            var home = Path.GetDirectoryName(path: (Path.IsPathRooted(path: fileName) ? fileName : ChildProcess.FindExecutable(name: (launcher + ".cmd"))))!;

            if (launcher == "az") {
                fileName = Path.GetFullPath(path: Path.Combine(
                    path1: home,
                    path2: "../python.exe"
                ));
                command.InsertRange(
                    collection: ["-I", "-B", "-X", "utf8", "-m", "azure.cli"],
                    index: 0
                );
            } else {
                fileName = Path.Combine(
                    path1: home,
                    path2: "node.exe"
                );
                command.Insert(
                    index: 0,
                    item: Path.Combine(
                        path1: home,
                        path2: "node_modules/npm/bin/npm-cli.js"
                    )
                );
            }
        }
        return await ChildProcess.RunAsync(
            arguments: command,
            cancellationToken: cancellationToken,
            capture: capture,
            clock: clock,
            fileName: fileName,
            input: input,
            timeout: timeout,
            workingDirectory: workingDirectory
        ).ConfigureAwait(continueOnCapturedContext: false);
    }

    private static async Task<string> PumpAsync(
        StreamReader reader,
        CliProcessOutputStream stream,
        List<CliProcessOutputLine> events,
        object eventGate,
        Func<long> nextSequence,
        long startedAt,
        Action<CliProcessOutputLine>? onOutput,
        bool retainOutput
    ) {
        var text = new StringBuilder();

        while (await reader.ReadLineAsync().ConfigureAwait(continueOnCapturedContext: false) is { } line) {
            if (retainOutput) { text.AppendLine(value: line); }

            lock (eventGate) {
                var observed = new CliProcessOutputLine(
                    ElapsedMilliseconds: Stopwatch.GetElapsedTime(startingTimestamp: startedAt).TotalMilliseconds,
                    Line: line,
                    Sequence: nextSequence(),
                    Stream: stream
                );

                if (retainOutput) { events.Add(item: observed); }
                onOutput?.Invoke(observed);
            }
        }

        return text.ToString();
    }

    public static async Task<CliProcessResult> RunCapturedAsync(string fileName, IReadOnlyList<string> arguments, string input, TimeSpan timeout,
        Func<CliProcessOutputLine, bool>? continueWhen = null, string continuationInput = "", Task? continuationGate = null, TimeProvider? clock = null, CancellationToken cancellationToken = default, string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null, Action<CliProcessOutputLine>? onOutput = null, bool retainOutput = true, Action<Process>? started = null,
        TimeSpan? quiet = null) {
        clock ??= TimeProvider.System;
        cancellationToken.ThrowIfCancellationRequested();

        using var build = await CliCheckoutBuildLock.AcquireAsync(arguments: arguments, cancellationToken: cancellationToken, fileName: fileName, workingDirectory: workingDirectory).ConfigureAwait(continueOnCapturedContext: false);
        var startedAt = Stopwatch.GetTimestamp();
        using var process = ChildProcess.StartRedirected(
            arguments: arguments,
            encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            environment: environment,
            fileName: fileName,
            workingDirectory: workingDirectory
        );

        try {
            started?.Invoke(obj: process);
        } catch {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }

        using var inputStream = process.StandardInput.BaseStream;
        // A World treats a pipe still empty at its first read as idle and starts stepping, so the input's first bytes are
        // written here, before any await can yield to a busy thread pool.
        input = WriteInputHead(
            input: input,
            writer: process.StandardInput
        );

        // A caller's cancellation takes the timeout's path: the whole tree is killed and both streams drained. So does a
        // silence of `quiet`, armed as the child starts and again at each line it writes.
        using var silence = ((quiet is { } wait) ? new CancellationTokenSource(delay: wait, timeProvider: clock) : null);
        using var watched = ((silence is null) ? null : CancellationTokenSource.CreateLinkedTokenSource(token1: cancellationToken, token2: silence.Token));
        using var cancellation = new OperationDeadline(
            caller: (watched?.Token ?? cancellationToken),
            timeProvider: clock,
            timeout: timeout
        );
        using var release = new CancellationTokenSource();
        using var output = ChildProcess.OpenOutputReader(reader: process.StandardOutput, release: release.Token);
        using var errors = ChildProcess.OpenOutputReader(reader: process.StandardError, release: release.Token);
        var events = new List<CliProcessOutputLine>();
        var eventGate = new object();
        var sequence = 0L;
        var continuation = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = process.WaitForExitAsync(cancellationToken: cancellation.Token);
        // Both pumps invoke this under eventGate, preserving observation order for stateful predicates.
        void Observe(CliProcessOutputLine line) {
            if ((silence is not null) && !silence.IsCancellationRequested) {
                try { silence.CancelAfter(delay: quiet!.Value); } catch (ObjectDisposedException) { }
            }
            onOutput?.Invoke(line);
            if (continueWhen?.Invoke(line) == true) { continuation.TrySetResult(); }
        }
        var observer = (((continueWhen is null) && (onOutput is null) && (silence is null)) ? null : (Action<CliProcessOutputLine>)Observe);
        var stdout = PumpAsync(
            reader: output,
            stream: CliProcessOutputStream.Stdout,
            events: events,
            eventGate: eventGate,
            nextSequence: () => Interlocked.Increment(location: ref sequence),
            startedAt: startedAt,
            onOutput: observer,
            retainOutput: retainOutput
        );
        var stderr = PumpAsync(
            reader: errors,
            stream: CliProcessOutputStream.Stderr,
            events: events,
            eventGate: eventGate,
            nextSequence: () => Interlocked.Increment(location: ref sequence),
            startedAt: startedAt,
            onOutput: observer,
            retainOutput: retainOutput
        );
        var inputPump = WriteInputAsync(
            writer: process.StandardInput,
            input: input,
            continueAfter: ((continueWhen is null)
                ? null
                : Task.WhenAny(
                    task1: ((continuationGate is null)
                        ? continuation.Task
                        : Task.WhenAll(
                            continuation.Task,
                            continuationGate
                        )
                    ),
                    task2: exited
                )
            ),
            continuationInput: continuationInput,
            cancellationToken: cancellation.Token
        );
        var timedOut = false;

        try {
            await Task.WhenAll(
                exited,
                inputPump
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested) {
            timedOut = true;

            try {
                process.Kill(entireProcessTree: true);
            } catch (InvalidOperationException) {
                // The child won the race with the timeout. Waiting below still drains both streams completely.
            }

            await process.WaitForExitAsync(cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
            ChildProcess.CloseInput(input: process.StandardInput);
        }

        var streams = await ChildProcess.DrainAfterExitAsync(
            cancellationToken: cancellationToken,
            clock: clock,
            pumps: [stdout, stderr],
            release: release
        ).ConfigureAwait(continueOnCapturedContext: false);

        cancellationToken.ThrowIfCancellationRequested();

        return new CliProcessResult(
            ExitCode: process.ExitCode,
            OutputLines: events.OrderBy(keySelector: static line => line.Sequence).ToArray(),
            Stderr: streams[1],
            Stdout: streams[0],
            TimedOut: timedOut
        );
    }
    // Writes the input's first characters synchronously and returns the rest. The head stays under a pipe buffer, so the
    // write never blocks on a child that has not started reading; a child that has already exited or closed its input
    // fails it, and the rest of the input meets the same pipe.
    public static string WriteInputHead(StreamWriter writer, string input) {
        var head = Math.Min(
            val1: input.Length,
            val2: InputHeadCharacters
        );

        if (head == 0) {
            return input;
        }

        try {
            writer.Write(buffer: input.AsSpan(
                length: head,
                start: 0
            ));
            writer.Flush();
        } catch (IOException) {
            // An early-exiting child closes its pipe; the child's exit, not the write, is the run's answer.
        }

        return input[head..];
    }
    public static async Task WriteInputAsync(StreamWriter writer, string input, CancellationToken cancellationToken,
        Task? continueAfter, string continuationInput) {
        try {
            if (input.Length != 0) {
                await writer.WriteAsync(
                    buffer: input.AsMemory(),
                    cancellationToken: cancellationToken
                ).ConfigureAwait(continueOnCapturedContext: false);
            }
            if (continueAfter is not null) {
                await writer.FlushAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                await continueAfter.WaitAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                await writer.WriteAsync(buffer: continuationInput.AsMemory(), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            }
        } catch (IOException) {
            // An early-exiting child closes its pipe. The missing runner-owned terminal response makes the proof fail;
            // the writer does not replace that decision with an infrastructure exception.
        }
        // EOF is the one-shot contract's final input, sent only when the input completed. A timeout leaves stdin open
        // so the kill, not an EOF the child might treat as its cue to proceed, is what ends the child.
        ChildProcess.CloseInput(input: writer);
    }
    /// <summary>Gets what remains of a suite-wide time budget after a running clock's elapsed time. The result is
    /// zero or negative once the budget is spent.</summary>
    /// <param name="clock">The running suite clock.</param>
    /// <param name="budget">The suite-wide time budget.</param>
    /// <remarks>A caller must refuse its work outright once this is too small to hold it, and never clamp a child's
    /// timeout down to the remainder: <see cref="RunCaptured"/> kills a child whose timeout elapses, and on Windows a
    /// killed child reports exit code -1 with both streams empty — indistinguishable from a failure to launch.</remarks>
    public static TimeSpan RemainingBudget(Stopwatch clock, TimeSpan budget) => (budget - clock.Elapsed);
    // An optional output predicate releases a final stdin chunk. Keep stdin open while waiting, flush the initial
    // chunk first, and stop waiting if the child exits or times out. A continuation gate also holds that chunk until
    // the gate completes, so several children can be released together. Ordinary one-shot callers are unchanged. The
    // timeout runs on clock, the system clock unless a caller supplies one; Timeout.InfiniteTimeSpan sets no deadline,
    // leaving cancellationToken as the run's only bound. Cancelling cancellationToken kills the
    // child's whole tree like a timeout, waits for it to exit, and then throws OperationCanceledException; a token
    // already cancelled starts nothing. The child starts in workingDirectory, or the caller's own when it is null, and
    // inherits this process's environment with each environment entry applied: a value sets the variable, null removes it.
    // With retainOutput false, observations still drive callbacks and continuation, but no transcript or event history
    // is retained; the caller can stream each line to disk without a second copy growing with the child's output. started
    // sees the process the moment it starts, before any input; if it throws, the child's tree is killed and the run throws.
    // With quiet set, a child that writes no line on either stream for that long from its start or its last line is
    // stopped as a timeout stops it (TimedOut), so a long run that keeps reporting progress needs no wall budget.
    public static CliProcessResult RunCaptured(string fileName, IReadOnlyList<string> arguments, string input, TimeSpan timeout,
        Func<CliProcessOutputLine, bool>? continueWhen = null, string continuationInput = "", TimeProvider? clock = null, Task? continuationGate = null,
        CancellationToken cancellationToken = default, string? workingDirectory = null, IReadOnlyDictionary<string, string?>? environment = null,
        Action<CliProcessOutputLine>? onOutput = null, bool retainOutput = true, Action<Process>? started = null, TimeSpan? quiet = null) =>
        RunCapturedAsync(
            quiet: quiet,
            arguments: arguments,
            cancellationToken: cancellationToken,
            clock: (clock ?? TimeProvider.System),
            continuationGate: continuationGate,
            continuationInput: continuationInput,
            continueWhen: continueWhen,
            environment: environment,
            fileName: fileName,
            input: input,
            onOutput: onOutput,
            retainOutput: retainOutput,
            started: started,
            timeout: timeout,
            workingDirectory: workingDirectory
        ).GetAwaiter().GetResult();
}
public enum CliProcessOutputStream {
    Stdout,
    Stderr,
}
// Observation time includes process launch and pipe delivery; it is an upper bound on when the child wrote the line.
public sealed record CliProcessOutputLine(string Line, long Sequence, CliProcessOutputStream Stream, double ElapsedMilliseconds);
public sealed record CliProcessResult(
    int ExitCode,
    IReadOnlyList<CliProcessOutputLine> OutputLines,
    string Stderr,
    string Stdout,
    bool TimedOut
);
