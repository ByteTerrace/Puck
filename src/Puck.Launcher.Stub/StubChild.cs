using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Confinement;

namespace Puck.Launcher.Stub;

/// <summary>The application the stub runs, one process at a time: its streams reach the stub's own, its standard error also
/// reaches the run's log (a runtime's last words before a crash are written nowhere else), and a request to end the stub is
/// passed on, so the application closes as it would on its own.</summary>
/// <param name="log">The run's log.</param>
internal sealed partial class StubChild(RunLog log) : IDisposable {
    private const int Terminate = 15;

    private readonly CancellationTokenSource m_input = new();
    private readonly Lock m_gate = new();

    private Process? m_process;
    private bool m_inputEnded;
    private bool m_inputRunning;
    private PosixSignalRegistration? m_terminate;

    [LibraryImport(libraryName: "libc", EntryPoint = "kill")]
    private static partial int Kill(int process, int signal);
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint GetConsoleWindow();

    /// <summary>Runs the application to its end.</summary>
    /// <param name="executablePath">The executable.</param>
    /// <param name="arguments">The stub's own arguments, passed on.</param>
    /// <param name="say">Reports a line on the stub's standard error and in the log.</param>
    /// <param name="installRoot">The install the application runs from: when it is gone, so is the application.</param>
    /// <returns>The application's exit code, or 2 when it could not be started.</returns>
    public async Task<int> RunAsync(string executablePath, string[] arguments, Action<string> say, string installRoot) {
        var startInfo = new ProcessStartInfo(arguments: arguments, fileName: executablePath) {
            // Started from an icon the stub has no console, and the engine, a console program, must not open one.
            CreateNoWindow = (OperatingSystem.IsWindows() && (GetConsoleWindow() == 0)),
            RedirectStandardError = true,
            // Redirected handles are not reliably inherited through Process.Start on Windows. Forward bytes explicitly so
            // piped consoles and stdio protocols reach the selected application just as an interactive terminal does.
            RedirectStandardInput = Console.IsInputRedirected,
            RedirectStandardOutput = Console.IsOutputRedirected,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path: executablePath),
        };
        var started = Stopwatch.GetTimestamp();
        Process process;

        // An interrupt reaches every process of the terminal; the stub waits for the application's own answer to it.
        Console.CancelKeyPress += Wait;
        try {
            process = (Process.Start(startInfo: startInfo) ?? throw new InvalidOperationException(message: "no process was started"));
        } catch (Exception exception) when ((exception is Win32Exception or IOException or InvalidOperationException)) {
            Console.CancelKeyPress -= Wait;
            say(obj: $"[stub: could not start '{executablePath}' — {exception.Message}]");
            return 2;
        }
        using (process) {
            if (OperatingSystem.IsLinux()) {
                m_terminate ??= PosixSignalRegistration.Create(signal: PosixSignal.SIGTERM, handler: context => {
                    context.Cancel = true;
                    lock (m_gate) {
                        if (m_process is { HasExited: false } running) { _ = Kill(process: running.Id, signal: Terminate); }
                    }
                });
            }
            lock (m_gate) {
                m_process = process;
                if (m_inputEnded && startInfo.RedirectStandardInput) { process.StandardInput.Close(); }
            }
            // One reader for the stub's whole life: a second beside it would take input meant for the application running now.
            if (startInfo.RedirectStandardInput && !m_inputRunning) {
                m_inputRunning = true;
                _ = ForwardInputAsync();
            }
            say(obj: $"[stub: started pid={process.Id}]");
            using var watching = new CancellationTokenSource();
            var watch = WatchAsync(installRoot: installRoot, say: say, stopping: watching.Token);
            var output = (startInfo.RedirectStandardOutput ? process.StandardOutput.BaseStream.CopyToAsync(destination: Console.OpenStandardOutput()) : Task.CompletedTask);
            var errors = ForwardErrorsAsync(source: process.StandardError.BaseStream);

            await process.WaitForExitAsync().ConfigureAwait(continueOnCapturedContext: false);
            await Task.WhenAll(output, errors).ConfigureAwait(continueOnCapturedContext: false);
            await watching.CancelAsync().ConfigureAwait(continueOnCapturedContext: false);
            await watch.ConfigureAwait(continueOnCapturedContext: false);
            lock (m_gate) { m_process = null; }
            Console.CancelKeyPress -= Wait;
            say(obj: $"[stub: ended with exit code {process.ExitCode}{((!OperatingSystem.IsWindows() && (process.ExitCode > 128)) ? $" (signal {(process.ExitCode - 128)})" : string.Empty)} after {Stopwatch.GetElapsedTime(startingTimestamp: started).TotalSeconds:F1} s]");
            return process.ExitCode;
        }
    }
    /// <inheritdoc/>
    public void Dispose() {
        // Parent stdin may stay open for the life of an MCP client. It must not hold a finished child open.
        m_input.Cancel();
        m_terminate?.Dispose();
    }

    private static void Wait(object? sender, ConsoleCancelEventArgs arguments) => arguments.Cancel = true;
    // Asks the application to end as a closed window or a stopped session would, and ends it if it is still running ten seconds on.
    private void End() {
        Process? running;

        lock (m_gate) { running = m_process; }
        if (running is not { HasExited: false }) { return; }
        try {
            if (OperatingSystem.IsWindows()) { running.Kill(entireProcessTree: true); return; }
            _ = Kill(process: running.Id, signal: Terminate);
            if (!running.WaitForExit(timeout: TimeSpan.FromSeconds(seconds: 10))) { running.Kill(entireProcessTree: true); }
        } catch (Exception exception) when ((exception is InvalidOperationException or Win32Exception)) {
            // It ended meanwhile.
        }
    }
    // A sleeping machine stops every process, and the wall clock goes on: a tick that comes ten seconds or more late says the
    // machine slept, or the launcher was stopped, at any moment of a run, a world that is still loading included. An
    // install that is gone, removed or never kept by whatever made it, ends its game: nobody can see or start it again.
    private async Task WatchAsync(string installRoot, Action<string> say, CancellationToken stopping) {
        using var timer = new PeriodicTimer(period: TimeSpan.FromSeconds(seconds: 1));
        var clock = DateTime.UtcNow;

        try {
            while (await timer.WaitForNextTickAsync(cancellationToken: stopping).ConfigureAwait(continueOnCapturedContext: false)) {
                var now = DateTime.UtcNow;

                if ((now - clock) > TimeSpan.FromSeconds(seconds: 10)) {
                    say(obj: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"[stub: stood still from {clock:HH:mm:ss} to {now:HH:mm:ss} UTC ({(now - clock).TotalSeconds:F0} s): the machine slept, or the launcher was stopped]"));
                }
                clock = now;
                if (!Directory.Exists(path: installRoot)) {
                    say(obj: $"[stub: the install at {installRoot} is gone; ending the game]");
                    End();
                    return;
                }
            }
        } catch (OperationCanceledException) { }
    }
    private async Task ForwardInputAsync() {
        var buffer = new byte[8192];
        using var source = Console.OpenStandardInput();

        try {
            while (true) {
                var count = await source.ReadAsync(buffer: buffer, cancellationToken: m_input.Token).ConfigureAwait(continueOnCapturedContext: false);
                Process? target;

                lock (m_gate) {
                    target = m_process;
                    m_inputEnded = (count == 0);
                    if (m_inputEnded) { target?.StandardInput.Close(); return; }
                }
                if (target is null) { continue; }
                try {
                    await target.StandardInput.BaseStream.WriteAsync(buffer: buffer.AsMemory(length: count, start: 0), cancellationToken: m_input.Token).ConfigureAwait(continueOnCapturedContext: false);
                    await target.StandardInput.BaseStream.FlushAsync(cancellationToken: m_input.Token).ConfigureAwait(continueOnCapturedContext: false);
                } catch (Exception exception) when ((exception is IOException or InvalidOperationException)) { }
            }
        } catch (Exception exception) when ((exception is IOException or OperationCanceledException or InvalidOperationException)) { }
    }
    // The bytes go on at once; whole lines go to the log.
    private async Task ForwardErrorsAsync(Stream source) {
        var bytes = new byte[8192];
        var characters = new char[Encoding.UTF8.GetMaxCharCount(byteCount: bytes.Length)];
        var decoder = Encoding.UTF8.GetDecoder();
        var line = new StringBuilder();
        using var target = Console.OpenStandardError();

        try {
            while (await source.ReadAsync(buffer: bytes).ConfigureAwait(continueOnCapturedContext: false) is (> 0) and var count) {
                try {
                    await target.WriteAsync(buffer: bytes.AsMemory(length: count, start: 0)).ConfigureAwait(continueOnCapturedContext: false);
                } catch (IOException) {
                    // Nobody reads the stub's standard error any more; the application still must not block on it.
                }
                foreach (var character in characters.AsSpan(length: decoder.GetChars(bytes: bytes.AsSpan(length: count, start: 0), chars: characters, flush: false), start: 0)) {
                    if (character is not ('\n' or '\r')) { _ = line.Append(value: character); }
                    if ((character == '\n') || (line.Length >= characters.Length)) { log.Write(line: line.ToString()); _ = line.Clear(); }
                }
            }
        } catch (IOException) { }
        if (line.Length > 0) { log.Write(line: line.ToString()); }
    }
}
