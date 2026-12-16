using Puck.Abstractions.Counting;
using Puck.Assets;
using Puck.Transpiler.Lowering;
using Puck.World;
using Puck.World.Transpiler;
using System.Diagnostics;
using System.Globalization;

namespace Puck.Cli.Transpiler;

/// <summary>The compile work, allocation and kept record publication of one verb invocation, reported when it is
/// disposed (<c>compile --measure</c>, <c>test --compile-work</c>). It is process-wide state: the compilers deep below a
/// verb report each source's evaluation work to it (<c>Note</c>) without every layer between carrying it.</summary>
public sealed class CompilationMeasurement : IDisposable {
    // The sources named when a run compiled several: the ones nearest the work limit.
    private const int LargestShown = 5;
    private static readonly Lock Gate = new();
    // The compile session's counted work: sources compiled and held compiles served, the .puck files parsed (a root
    // and every library the session's parses did not hold), documents a composition read, merges and the ones a
    // held image answered, the root members merged, validation units run, the rule sets and curves compiled (a curve
    // read back from the derived store is not), and the kept evaluations served with the evaluation work they stood
    // for (part of each source's evaluation-work, counted but not done).
    private static readonly WorkKind[] SessionWork = [
        WorldBootWork.Compiles,
        WorldBootWork.PuckCacheHits,
        WorldBootWork.KeptServed,
        WorldBootWork.KeptRecorded,
        WorldBootWork.KeptMissed,
        WorldBootWork.KeptWork,
        WorldBootWork.PuckParses,
        WorldBootWork.DocumentsRead,
        WorldBootWork.Compositions,
        WorldBootWork.CompositionsShared,
        WorldBootWork.CompositionMembers,
        WorldBootWork.Validations,
        WorldBootWork.RuleCompilations,
        WorldBootWork.CurveCompiles,
    ];
    private static CompilationMeasurement? Active;

    private readonly long m_start = Stopwatch.GetTimestamp();
    private readonly long m_allocated = GC.GetTotalAllocatedBytes(precise: true);
    private readonly long m_contentReads = CompileInputs.Process.ContentReads;
    private readonly long m_stampReads = CompileInputs.Process.StampReads;
    private readonly long m_recordedFacts = CompileInputs.RecordedFacts;
    private readonly TimeSpan m_keptPublishing = WorldCompileSession.KeptPublicationWork.Elapsed;
    private readonly WorldBootWork m_ledger = WorldBootWork.Current;
    private readonly long[] m_sessionWork;
    private readonly List<(string Path, long Work, long Done)> m_work = [];
    // Every distinct fact the invocation's compiles read, so the measure says what they rest on by kind.
    private readonly CompileInputLog m_facts = new();
    private readonly Puck.Abstractions.AmbientScope<Puck.Abstractions.AmbientStack<CompileInputLog>.Frame?> m_recording;

    static CompilationMeasurement() => WorldCompileSession.ExitWritesMeasured += static (drain, publish, bytes) =>
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"compile measure: exit-drain-ms={drain.TotalMilliseconds:0.000} kept-publish-ms={publish.TotalMilliseconds:0.000} kept-published-bytes={bytes}"));

    public CompilationMeasurement() {
        m_sessionWork = [.. SessionWork.Select(selector: kind => m_ledger.Read(kind: kind))];
        lock (Gate) { Active = this; }
        m_recording = CompileInputs.Record(log: m_facts);
    }

    /// <summary>Records the work units one source's compilation charged its evaluation budget, and how many of them it
    /// did rather than was served (a kept evaluation's, a held compile's); a no-op without --measure.</summary>
    public static void Note(string path, long work, long? done = null) {
        lock (Gate) { Active?.m_work.Add(item: (path, work, (done ?? work))); }
    }

    public void Dispose() {
        m_recording.Dispose();
        lock (Gate) {
            if (ReferenceEquals(objA: Active, objB: this)) { Active = null; }
        }
        using var process = Process.GetCurrentProcess();
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"compile measure: elapsed-ms={Stopwatch.GetElapsedTime(m_start).TotalMilliseconds:0.0} peak-working-set-bytes={process.PeakWorkingSet64} managed-allocated-bytes={GC.GetTotalAllocatedBytes(precise: true) - m_allocated} managed-live-bytes={GC.GetTotalMemory(forceFullCollection: false)} kept-publish-during-window-ms={(WorldCompileSession.KeptPublicationWork.Elapsed - m_keptPublishing).TotalMilliseconds:0.000}"));
        // The file reads the compile's door made: contents read and directories listed, the stats that vouched for
        // an answer without one, and the distinct files and directories those answers cover.
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"compile measure: file-content-reads={CompileInputs.Process.ContentReads - m_contentReads} file-stamp-reads={CompileInputs.Process.StampReads - m_stampReads} files-known={CompileInputs.RememberedPaths}"));
        // The facts the compiles rest on: recorded counts each once per log that holds it (every held compile and
        // composition its own), and the distinct facts by kind.
        Console.Error.WriteLine(value: ("compile measure: facts-recorded=" + (CompileInputs.RecordedFacts - m_recordedFacts).ToString(provider: CultureInfo.InvariantCulture) + " " +
            string.Join(separator: ' ', values: Enum.GetValues<CompileInputKind>().Select(selector: kind => string.Create(CultureInfo.InvariantCulture,
                $"{kind.ToString().ToLowerInvariant()}={m_facts.Inputs.Count(predicate: input => (input.Kind == kind))}")))));
        Console.Error.WriteLine(value: ("compile measure: " + string.Join(separator: ' ', values: SessionWork.Select(selector: (kind, index) => string.Create(CultureInfo.InvariantCulture,
            $"{kind.Name["world.boot.".Length..]}={m_ledger.Read(kind: kind) - m_sessionWork[index]}")))));
        foreach (var (path, work, done) in m_work.OrderByDescending(keySelector: static entry => entry.Work).Take(count: LargestShown)) {
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"compile measure: evaluation-work={work} done={done} limit={DocumentEvaluationBudget.WorkLimit} share={(100d * work / DocumentEvaluationBudget.WorkLimit):0.0}% source={CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: path))}"));
        }
    }
}
