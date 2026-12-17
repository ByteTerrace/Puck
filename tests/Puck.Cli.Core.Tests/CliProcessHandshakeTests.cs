using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

public sealed class CliProcessHandshakeTests {
    [Fact]
    public async Task CheckedCallsReturnOnlySuccessfulOutputAndNameAFailedExitWithoutEchoingStdout() {
        var token = TestContext.Current.CancellationToken;
        var (reader, arguments) = Reader();
        var text = await CliProcess.RunCheckedAsync(fileName: reader, arguments: arguments, capture: true,
            input: "\nanswer\n", cancellationToken: token, timeout: TimeSpan.FromSeconds(seconds: 15));

        Assert.Equal(expected: "answer", actual: text.TrimEnd());

        string[] failing = (OperatingSystem.IsWindows()
            ? ["-NoProfile", "-NonInteractive", "-Command", "[Console]::WriteLine('private'); [Console]::Error.WriteLine('diagnostic'); exit 7"]
            : ["-c", "echo private; echo diagnostic >&2; exit 7"]);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(testCode: () => CliProcess.RunCheckedAsync(
            fileName: reader, arguments: failing, capture: true, cancellationToken: token, timeout: TimeSpan.FromSeconds(seconds: 15)));

        Assert.Contains(expectedSubstring: "7", actualString: failure.Message);
        Assert.Contains(expectedSubstring: "diagnostic", actualString: failure.Message);
        Assert.DoesNotContain(expectedSubstring: "private", actualString: failure.Message);
    }
    [Fact]
    public void StreamedOutputStillReleasesContinuationWithoutRetainingTheTranscript() {
        var (executable, arguments) = Reader();
        var observed = new List<CliProcessOutputLine>();
        var result = CliProcess.RunCaptured(executable, arguments, "ready\n", Timeout.InfiniteTimeSpan,
            continueWhen: line => ((line.Stream == CliProcessOutputStream.Stderr) && (line.Line == "ready")),
            continuationInput: "finished\n", cancellationToken: TestContext.Current.CancellationToken,
            onOutput: observed.Add, retainOutput: false);

        Assert.Equal(expected: 0, actual: result.ExitCode);
        Assert.Contains(collection: observed, filter: line => ((line.Stream == CliProcessOutputStream.Stdout) && (line.Line == "finished")));
        Assert.Empty(collection: result.OutputLines);
        Assert.Empty(value: result.Stdout);
        Assert.Empty(value: result.Stderr);
    }

    private static (string Executable, string[] Arguments) Reader() => (OperatingSystem.IsWindows()
        ? ("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
            "[Console]::Error.WriteLine([Console]::ReadLine()); [Console]::WriteLine([Console]::ReadLine())"])
        : ("/bin/sh", ["-c", "read first; printf '%s\\n' \"$first\" >&2; read last; printf '%s\\n' \"$last\""]));

    [Fact]
    public void OutputReleasesContinuationWithoutClosingInputEarly() {
        var (executable, arguments) = Reader();
        var result = CliProcess.RunCaptured(executable, arguments, "ready\n", Timeout.InfiniteTimeSpan,
            continueWhen: line => ((line.Stream == CliProcessOutputStream.Stderr) && (line.Line == "ready")),
            continuationInput: "finished\n", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(actual: result.ExitCode, expected: 0);
        Assert.Contains(collection: result.OutputLines, filter: line => ((line.Stream == CliProcessOutputStream.Stdout) && (line.Line == "finished")));
    }
    [Fact]
    public async Task EarlyExitDoesNotWaitForAnAbsentResponse() {
        var token = TestContext.Current.CancellationToken;
        var result = await Task.Run(
            function: () => CliProcess.RunCaptured("dotnet", ["--version"], "", Timeout.InfiniteTimeSpan,
                continueWhen: _ => false, continuationInput: "unused\n", cancellationToken: token),
            cancellationToken: token
        ).WaitAsync(timeout: TestLiveness.Bound, cancellationToken: token);

        Assert.Equal(actual: result.ExitCode, expected: 0);
    }
    // Cancelled once the child has echoed its first line and is blocked reading a line that never comes. The call can
    // only return after the child has exited, so returning at all proves the kill.
    [Fact]
    public async Task CancellationKillsAChildWaitingForContinuationAndThrows() {
        var (executable, arguments) = Reader();
        using var cancellation = new CancellationTokenSource();
        var waiting = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Task.Run(function: () => CliProcess.RunCaptured(executable, arguments, "ready\n", Timeout.InfiniteTimeSpan,
            continueWhen: line => {
                if ((line.Stream == CliProcessOutputStream.Stderr) && (line.Line == "ready")) { waiting.TrySetResult(); }
                return false;
            }, continuationInput: "unused\n", cancellationToken: cancellation.Token));

        await waiting.Task.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);
        cancellation.Cancel();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(testCode: () => run.WaitAsync(cancellationToken: TestContext.Current.CancellationToken));
    }
    // A child that exits before reading its input leaves the runner writing into a pipe whose reader is gone: the write
    // that flushes the input's head fails and leaves its bytes buffered, and the close that sends end of stream flushes
    // them again. The pipe here is the one a child's exit leaves, a real anonymous pipe whose only reader handle is
    // closed before anything is written, behind the same buffered stream and auto-flushing writer as a redirected
    // standard input. The runner's input ends without throwing, so the child's own exit and output decide the run.
    [Fact]
    public async Task InputToAChildThatExitedWithoutReadingItEndsTheInputNotTheRun() {
        using var pipe = new System.IO.Pipes.AnonymousPipeServerStream(direction: System.IO.Pipes.PipeDirection.Out);

        pipe.DisposeLocalCopyOfClientHandle();

        using var stream = new FileStream(
            access: FileAccess.Write,
            bufferSize: 4096,
            handle: new Microsoft.Win32.SafeHandles.SafeFileHandle(
                ownsHandle: false,
                preexistingHandle: pipe.SafePipeHandle.DangerousGetHandle()
            ),
            isAsync: false
        );
        var writer = new StreamWriter(
            bufferSize: 4096,
            encoding: new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            stream: stream
        ) { AutoFlush = true };
        var rest = CliProcess.WriteInputHead(
            input: new string(c: 'x', count: (64 * 1024)),
            writer: writer
        );

        await CliProcess.WriteInputAsync(
            cancellationToken: TestContext.Current.CancellationToken,
            continuationInput: string.Empty,
            continueAfter: null,
            input: rest,
            writer: writer
        );
    }
    [Fact]
    public void AnAlreadyCancelledTokenStartsNoChild() {
        using var cancellation = new CancellationTokenSource();

        cancellation.Cancel();

        _ = Assert.ThrowsAny<OperationCanceledException>(testCode: () => CliProcess.RunCaptured("dotnet", ["--version"], "", TimeSpan.FromSeconds(seconds: 20),
            cancellationToken: cancellation.Token, started: static _ => Assert.Fail(message: "An already cancelled call started its child.")));
    }
    // The timeout fires on a test clock once the child has echoed its first line and is blocked on the continuation,
    // so the kill always lands on a child that is provably waiting, however slowly the child started.
    [Fact]
    public async Task TimeoutStillTerminatesAChildWaitingForContinuation() {
        var (executable, arguments) = Reader();
        var clock = new VirtualClock();
        var waiting = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Task.Run(function: () => CliProcess.RunCaptured(executable, arguments, "ready\n", TimeSpan.FromSeconds(seconds: 3),
            continueWhen: line => {
                if ((line.Stream == CliProcessOutputStream.Stderr) && (line.Line == "ready")) { waiting.TrySetResult(); }
                return false;
            }, continuationInput: "unused\n", clock: clock));

        await waiting.Task.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);
        await clock.WhenArmedAsync(
            count: 1,
            ct: TestContext.Current.CancellationToken,
            dueTime: TimeSpan.FromSeconds(seconds: 3)
        );
        clock.Advance(by: TimeSpan.FromSeconds(seconds: 3));
        var result = await run;

        Assert.True(condition: result.TimedOut);
        Assert.NotEqual(expected: 0, actual: result.ExitCode);
        Assert.Contains(collection: result.OutputLines, filter: line => ((line.Stream == CliProcessOutputStream.Stderr) && (line.Line == "ready")));
    }
}
