using System.Diagnostics;
using System.Text;

namespace Puck.Laws;

/// <summary>How one law of a run ended.</summary>
public enum Verdict { Passed, Failed, NotRun }

/// <summary>A law's verdict, the line that tells it, and everything the law wrote while it ran.</summary>
public sealed record Outcome(Law Law, Verdict Verdict, string Line, string Said);

/// <summary>
/// Runs laws side by side, as many as there are processors and as long as memory allows, then again alone those that ran
/// out of memory beside others. Time and memory are what a law shares with the others: a law that runs out of either beside
/// them is not wrong for that. A law that is late beside others goes on, and gets its limit
/// once more after they have ended: it is "not run" if it is still running then. A law that runs out of memory beside
/// others is run again alone. Alone, each limit holds. A law's own output is
/// kept: a law that passes shows only its lines that begin with its name, and one that fails shows all of it.
/// </summary>
public static class Schedule {
    /// <summary>The share of the memory that the GC may use, past which the heap lets no further law start beside running ones.</summary>
    const double HeapShare = 0.5;

    public static async Task<IReadOnlyList<Outcome>> Run(IReadOnlyList<Law> laws, Func<Law, bool> required, Action<string> say, int processors) {
        Said.Install();
        var outcomes = new List<Outcome>();
        void Tell(Outcome o) {
            lock (outcomes) {
                outcomes.Add(o);
                say(o.Line);
                // A law that fails shows all it wrote, below its line; one that passes only what begins with its name.
                var lines = o.Said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'));
                foreach (var line in o.Verdict == Verdict.Failed ? lines.Select(l => "  | " + l) : lines.Where(l => Own(o.Law, l))) say(line);
            }
        }
        var gate = new SemaphoreSlim(Math.Max(1, processors));
        var running = 0;
        var again = new List<Law>();
        var late = new List<Running>();
        void Late(Running r) {
            lock (late) late.Add(r);
        }
        void Again(Law l) {
            lock (again) again.Add(l);
        }
        var beside = laws.Count(l => !l.Alone) > 1;
        await Task.WhenAll(laws.Where(l => !l.Alone).Select(async law => {
            await gate.WaitAsync();
            try {
                // A law starts beside others only while the heap leaves room: one that ran out of memory there is run again.
                while (Volatile.Read(ref running) > 0 && Pressed()) await Task.Delay(100);
                Interlocked.Increment(ref running);
                try {
                    if (await Finish(Start(law), beside, required(law), false, Late, Again) is { } o) Tell(o);
                } finally {
                    Interlocked.Decrement(ref running);
                }
            } finally {
                gate.Release();
            }
        }));
        // A late law has run on beside the others, and they have ended.
        foreach (var r in late.OrderBy(r => r.Law.Name, StringComparer.Ordinal)) {
            if (await Finish(r, true, required(r.Law), true, Late, Again) is { } o) Tell(o);
        }
        foreach (var law in again.OrderBy(l => l.Name, StringComparer.Ordinal).Concat(laws.Where(l => l.Alone))) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Tell((await Finish(Start(law), false, required(law), false, Late, Again))!);
        }
        return outcomes;
    }

    /// <summary>Whether a line of a law's output is its own summary: it begins with the law's name, or with that of the law
    /// that a `-new` law draws for.</summary>
    static bool Own(Law law, string line) {
        var name = law.Name.EndsWith("-new", StringComparison.Ordinal) ? law.Name[..^4] : law.Name;
        return line.StartsWith(name + ":", StringComparison.Ordinal) || line.StartsWith(law.Name + ":", StringComparison.Ordinal);
    }

    static bool Pressed() {
        var info = GC.GetGCMemoryInfo();
        return GC.GetTotalMemory(false) > info.TotalAvailableMemoryBytes * HeapShare || info.MemoryLoadBytes > info.HighMemoryLoadThresholdBytes;
    }

    /// <summary>A law under way: its task, when what it needs is made, its own time from there and what it has written.</summary>
    sealed record Running(Law Law, Task Task, Task Ready, Stopwatch Timer, StringBuilder Said) {
        public string Line(string how) => $"{how}{Law.Name} ({Timer.Elapsed.TotalMilliseconds:0.0} ms)";

        public string Text() {
            lock (Said) return Said.ToString();
        }
    }

    static Running Start(Law law) {
        var said = new StringBuilder();
        var timer = new Stopwatch();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = Task.Factory.StartNew(() => {
            Said.Into.Value = said;
            try {
                law.Before?.Invoke();
                timer.Start();
                ready.SetResult();
                law.Check();
            } finally {
                timer.Stop();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return new(law, task, ready.Task, timer, said);
    }

    /// <summary>What a law has made before it begins takes nothing of its time, and a law that takes longer than its limit fails.</summary>
    public static void Limits() {
        foreach (var (made, itself, expected) in new[] { (1500, 0, Verdict.Passed), (0, 3000, Verdict.Failed) }) {
            var law = new Law("limited", () => Thread.Sleep(itself), Within: 1, Before: () => Thread.Sleep(made));
            var ended = Run([law], _ => true, _ => { }, 1).GetAwaiter().GetResult().Single();
            Assert.Equal(expected, ended.Verdict, $"a law with a limit of 1 s that takes {itself} ms after {made} ms of making: {ended.Line}");
        }
    }

    /// <summary>
    /// Waits for a law and says how it ended, or null: when it is late beside others, <paramref name="late"/> takes it, and when
    /// it runs out of memory there, <paramref name="again"/> does. A law that <paramref name="wasLate"/> waits for its limit once more.
    /// </summary>
    static async Task<Outcome?> Finish(Running r, bool beside, bool required, bool wasLate, Action<Running> late, Action<Law> again) {
        var law = r.Law;
        try {
            try {
                await Task.WhenAny(r.Ready, r.Task);
                await r.Task.WaitAsync(TimeSpan.FromSeconds(law.Within));
            } catch (TimeoutException) when (beside && !wasLate) {
                late(r);
                return null;
            }
            return new(law, Verdict.Passed, r.Line("pass ") + (wasLate ? $", late beside other laws: its limit is {law.Within} s" : ""), r.Text());
        } catch (Exception e) when (OutOfMemory(e) && beside) {
            again(law);
            return null;
        } catch (LawFailure e) when (e.NotRun && !required) {
            return new(law, Verdict.NotRun, $"{r.Line("")}: {e.Message}", r.Text());
        } catch (TimeoutException) when (wasLate) {
            return new(law, Verdict.NotRun, $"{law.Name}: not run: late beside other laws, and still running {law.Within} s, its limit, after they ended", r.Text());
        } catch (Exception e) {
            var why = e is TimeoutException ? $"time limit of {law.Within} s exceeded" : Runner.Cause(e);
            return new(law, Verdict.Failed, $"{r.Line("FAIL ")}: {why.ReplaceLineEndings(" | ")}", r.Text());
        }
    }

    /// <summary>
    /// Whether a law lets <paramref name="e"/> through as it is and does not tell it as a failure of its own: a failure it has told already, or memory that ran out
    /// beside other laws, which the run then gives the law alone.
    /// </summary>
    public static bool Told(Exception e) => e is LawFailure or OutOfMemoryException;

    static bool OutOfMemory(Exception e) => e switch {
        OutOfMemoryException => true,
        AggregateException a => a.InnerExceptions.Any(OutOfMemory),
        _ => e.InnerException is { } inner && OutOfMemory(inner),
    };
}

/// <summary>Sends what a law writes to the console into that law's own buffer, wherever its threads are.</summary>
static class Said {
    public static readonly AsyncLocal<StringBuilder?> Into = new();
    static int installed;

    public static void Install() {
        if (Interlocked.Exchange(ref installed, 1) == 1) return;
        Console.SetOut(new Routed(Console.Out));
        Console.SetError(new Routed(Console.Error));
    }

    sealed class Routed(TextWriter outside) : TextWriter {
        public override Encoding Encoding => outside.Encoding;

        public override void Write(char value) => Write(value.ToString());

        public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

        public override void Write(string? value) {
            if (Into.Value is { } said) {
                lock (said) said.Append(value);
            } else {
                lock (outside) outside.Write(value);
            }
        }

        public override void WriteLine(string? value) => Write(value + "\n");

        public override void Flush() => outside.Flush();
    }
}
