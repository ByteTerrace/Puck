using System.Diagnostics;

namespace Puck.Laws;

/// <summary>
/// The machine's desktop and its graphics card, for a law whose program opens a window and for one that opens a device (<see cref="Gpu.Open"/>):
/// laws of several checkouts run at once on one machine, and each would cover another's window, take the foreground from it, or draw while
/// it is timed. So a failure is never another run's doing. On Windows a named mutex of the session gives the turns, and on Linux one of the machine.
/// WSLg shows the windows of both on the Windows desktop, so a law in WSL takes Windows' turn too, through a Windows program it starts.
/// </summary>
public static class Desktop {
    const string Name = "puck-vnext-laws-desktop";
    static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    /// <summary>Whether the process that started this one has the desktop for it (<see cref="ChildRun"/>).</summary>
    static readonly bool given = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ChildRun.HasDesktop));

    /// <summary>Turns this thread holds, since a law may take the desktop again inside its own, and the first of them.</summary>
    [ThreadStatic] static int held;
    [ThreadStatic] static Held? first;
    static volatile Watch? holder;
    internal sealed class Blocked : Exception;

    /// <summary>Whether this thread has the desktop now.</summary>
    public static bool Mine => held > 0;

    /// <summary>Waits for the desktop and holds it until disposed, on one thread.</summary>
    public static IDisposable Turn(TimeSpan? wait = null) {
        if (Watch.Current is { Alone: false } law) {
            throw new LawFailure($"{law.Name} takes the desktop and must declare Alone");
        }
        if (holder is { TimedOut: true }) throw new Blocked();
        if (held > 0 || given) {
            if (held == 0) holder = Watch.Active;
            held++;
            return new Held(null);
        }
        var until = Stopwatch.StartNew();
        var patience = wait ?? Patience;
        var own = new Mutex(false, OperatingSystem.IsWindows() ? Name : @"Global\" + Name);
        var ours = false;
        try {
            using var waiting = Watch.Waiting(Who);
            using var says = Runs.Says("waits for the machine's turn in");
            try {
                ours = own.WaitOne(patience);
            } catch (AbandonedMutexException) {
                ours = true;  // its holder was killed; the desktop is free
            }
            if (!ours || (Windows.Beside && !Windows.Take(patience - until.Elapsed))) {
                throw new LawFailure($"not run: in {patience.TotalSeconds:0} seconds another run did not give up {Who()}");
            }
        } catch {
            if (ours) {
                own.ReleaseMutex();
            }
            own.Dispose();
            throw;
        }
        held = 1;
        holder = Watch.Active;
        return first = new Held(own, Runs.Says("has the machine's turn in"));
    }

    /// <summary>What is waited for, and the runs that may have it.</summary>
    static string Who() => $"the desktop and the graphics card; {(Runs.Others() is { Count: > 0 } others ? string.Join("; ", others) : Windows.Beside ? "a run on Windows, or in another WSL, has them" : "a program that is no run of these laws has them")}";

    /// <summary>Gives the desktop back for a law that kept it.</summary>
    internal static void LetGo() {
        held = 1;
        (first ?? new Held(null)).Dispose();
    }

    sealed class Held(Mutex? own, IDisposable? says = null) : IDisposable {
        bool given;

        public void Dispose() {
            if (given) {
                return;
            }
            given = true;
            if (--held == 0) holder = null;
            if (own is not null) {
                first = null;
                says?.Dispose();
                try {
                    if (Windows.Beside) {
                        Windows.Give();
                    }
                } finally {
                    own.ReleaseMutex();
                    own.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// Windows' mutex from inside WSL: a PowerShell this process starts once takes it and gives it back when told, a line each. It ends when its
    /// input does, so however this process dies the desktop is free again.
    /// </summary>
    static class Windows {
        const string Shell = "/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe";
        const string Script = """
            $m = [Threading.Mutex]::new($false, 'puck-vnext-laws-desktop')
            while ($null -ne ($line = [Console]::In.ReadLine())) {
              $said = 'free'
              if ($line -eq 'give') { $m.ReleaseMutex() } else {
                $said = try { if ($m.WaitOne([int]$line)) { 'held' } else { 'busy' } } catch { 'held' }
              }
              [Console]::Out.WriteLine($said)
              [Console]::Out.Flush()
            }
            """;
        static Process? helper;

        /// <summary>Whether this Linux shares its desktop with a Windows.</summary>
        public static bool Beside { get; } = OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is { Length: > 0 };

        public static bool Take(TimeSpan wait) => Ask(((int)Math.Max(0, wait.TotalMilliseconds)).ToString(System.Globalization.CultureInfo.InvariantCulture), wait) == "held";
        public static void Give() => Ask("give", TimeSpan.Zero);

        static string Ask(string line, TimeSpan wait) {
            try {
                if (helper is not { HasExited: false }) {
                    helper = Process.Start(new ProcessStartInfo(Shell, ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(Script))]) {
                        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                    })!;
                    helper.ErrorDataReceived += (_, _) => { };
                    helper.BeginErrorReadLine();
                }
                helper.StandardInput.WriteLine(line);
                helper.StandardInput.Flush();
                var said = helper.StandardOutput.ReadLineAsync();
                return said.Wait(wait + TimeSpan.FromSeconds(30)) && said.Result is { } answer ? answer.Trim() : throw new IOException("it did not answer");
            } catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) {
                helper?.Dispose();
                helper = null;
                throw new LawFailure($"not run: this is WSL, whose windows stand on the Windows desktop, and its turn could not be asked for ({e.Message}); WSL's interop with Windows must be on");
            }
        }
    }
}
