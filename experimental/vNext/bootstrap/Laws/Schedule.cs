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
/// them is not wrong for that. Beside others a law gets three times its limit, and is "not run" if it is still running
/// then; a law that runs out of memory beside others is run again alone. Alone, each limit holds. A law's own output is
/// kept: a law that passes shows only its lines that begin with its name, and one that fails shows all of it.
/// </summary>
public static class Schedule {
    /// <summary>The mistake that `laws/schedule` plants in this class: 1 counts memory beside others as a failure, 2 counts
    /// a late law beside others as a failure, 3 shows all that a passing law wrote; 0 for none.</summary>
    internal static int Planted;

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
                foreach (var line in o.Verdict == Verdict.Failed || Planted == 3 ? lines.Select(l => "  | " + l) : lines.Where(l => Own(o.Law, l))) say(line);
            }
        }
        var gate = new SemaphoreSlim(Math.Max(1, processors));
        var running = 0;
        var again = new List<Law>();
        var beside = laws.Count(l => !l.Alone) > 1;
        await Task.WhenAll(laws.Where(l => !l.Alone).Select(async law => {
            await gate.WaitAsync();
            try {
                // A law starts beside others only while the heap leaves room: one that ran out of memory there is run again.
                while (Volatile.Read(ref running) > 0 && Pressed()) await Task.Delay(100);
                Interlocked.Increment(ref running);
                try {
                    var o = await Attempt(law, beside, required(law));
                    if (o is null) {
                        lock (again) again.Add(law);
                    } else {
                        Tell(o);
                    }
                } finally {
                    Interlocked.Decrement(ref running);
                }
            } finally {
                gate.Release();
            }
        }));
        foreach (var law in again.OrderBy(l => l.Name, StringComparer.Ordinal).Concat(laws.Where(l => l.Alone))) {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Tell((await Attempt(law, false, required(law)))!);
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

    /// <summary>Runs one law and says how it ended, or null if it ran out of memory beside others and is to run again alone.</summary>
    static async Task<Outcome?> Attempt(Law law, bool beside, bool required) {
        var said = new StringBuilder();
        var timer = Stopwatch.StartNew();
        var task = Task.Factory.StartNew(() => {
            Said.Into.Value = said;
            try {
                law.Check();
            } finally {
                timer.Stop();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        string Line(string how) => $"{how}{law.Name} ({timer.Elapsed.TotalMilliseconds:0.0} ms)";
        string Text() {
            lock (said) return said.ToString();
        }
        var late = false;
        try {
            try {
                await task.WaitAsync(TimeSpan.FromSeconds(law.Within));
            } catch (TimeoutException) when (beside && Planted != 2) {
                late = true;
                try {
                    await task.WaitAsync(TimeSpan.FromSeconds(2 * law.Within));
                } catch (TimeoutException) {
                    return new(law, Verdict.NotRun, $"{law.Name}: not run: still running after {3 * law.Within} s beside other laws, three times its limit", Text());
                }
            }
            return new(law, Verdict.Passed, Line("pass ") + (late ? $", late beside other laws: its limit is {law.Within} s" : ""), Text());
        } catch (Exception e) when (OutOfMemory(e) && beside && Planted != 1) {
            return null;
        } catch (LawFailure e) when (e.NotRun && !required) {
            return new(law, Verdict.NotRun, $"{Line("")}: {e.Message}", Text());
        } catch (Exception e) {
            var why = e is TimeoutException ? $"time limit of {law.Within} s exceeded{(beside ? " beside other laws" : "")}" : Runner.Cause(e);
            return new(law, Verdict.Failed, $"{Line("FAIL ")}: {why.ReplaceLineEndings(" | ")}", Text());
        }
    }

    static bool OutOfMemory(Exception e) => e switch {
        OutOfMemoryException => true,
        AggregateException a => a.InnerExceptions.Any(OutOfMemory),
        _ => e.InnerException is { } inner && OutOfMemory(inner),
    };

    /// <summary>
    /// laws/schedule: a run of four made-up laws, one that passes and writes a line that reads like an error, one that runs
    /// out of memory beside others and passes alone, one that is late beside others and passes, and one that fails. Each
    /// mistake that <see cref="Planted"/> names must make the run say something else.
    /// </summary>
    public static void Hold() {
        if (Wrong() is { } now) throw new LawFailure($"laws/schedule: {now}");
        foreach (var plant in new[] { 1, 2, 3 }) {
            Planted = plant;
            try {
                Assert.True(Wrong() is not null, $"laws/schedule: planted mistake {plant} goes unnoticed");
            } finally {
                Planted = 0;
            }
        }
        Console.WriteLine("laws/schedule: memory and time beside others, a passing law's own lines and a failure told as they are; 3 planted mistakes noticed");
    }

    /// <summary>What is wrong with a run of the made-up laws, or null.</summary>
    static string? Wrong() {
        var tries = 0;
        Law[] laws = [
            new("t/fine", () => Console.WriteLine("t/fine: 3 things\nfine.puck:1:1: error D002: written by a law that passes")),
            new("t/memory", () => {
                if (Interlocked.Increment(ref tries) == 1) throw new OutOfMemoryException("made up");
                Console.WriteLine("t/memory: alone");
            }),
            new("t/late", () => Thread.Sleep(1200), Within: 1),
            new("t/wrong", () => {
                Console.WriteLine("what t/wrong saw");
                throw new LawFailure("made up");
            }),
        ];
        var lines = new List<string>();
        var outcomes = Run(laws, _ => false, l => {
            lock (lines) lines.Add(l);
        }, 4).GetAwaiter().GetResult();
        var verdicts = string.Join(", ", outcomes.OrderBy(o => o.Law.Name, StringComparer.Ordinal).Select(o => $"{o.Law.Name} {o.Verdict}"));
        if (verdicts != "t/fine Passed, t/late Passed, t/memory Passed, t/wrong Failed") return $"verdicts: {verdicts}";
        var text = string.Join('\n', lines);
        if (text.Contains("error D002", StringComparison.Ordinal)) return $"a passing law's detail is shown:\n{text}";
        if (!text.Contains("t/fine: 3 things", StringComparison.Ordinal) || !text.Contains("t/memory: alone", StringComparison.Ordinal)) return $"a passing law's own line is missing:\n{text}";
        if (!text.Contains("  | what t/wrong saw", StringComparison.Ordinal)) return $"a failing law's output is missing:\n{text}";
        return null;
    }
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
