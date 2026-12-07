using Puck.Abstractions.Counting;
using Puck.Assets;
using Puck.Transpiler.Lowering;
using Puck.World;
using Puck.World.Transpiler;
using System.Diagnostics;
using System.Globalization;

namespace Puck.Cli.Transpiler;

public static partial class CompileCommand {
    // The measurement is process-wide state of one verb invocation: the compilers deep below Run report each source's
    // evaluation work to it (Note) without every layer between carrying it.
    private sealed class CompilationMeasurement : IDisposable {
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
        private readonly TimeSpan m_keptEncoding = WorldCompileSession.KeptEncodingTime;
        private readonly long[] m_sessionWork = [.. SessionWork.Select(selector: static kind => WorldBootWork.Process.Read(kind: kind))];
        private readonly List<(string Path, long Work, long Done)> m_work = [];
        // Every distinct fact the invocation's compiles read, so the measure says what they rest on by kind.
        private readonly CompileInputLog m_facts = new();
        private readonly Puck.Abstractions.AmbientScope<Puck.Abstractions.AmbientStack<CompileInputLog>.Frame?> m_recording;

        static CompilationMeasurement() => WorldCompileSession.ExitWritesMeasured += static (drain, encoding, bytes) =>
            Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"compile measure: exit-drain-ms={drain.TotalMilliseconds:0.000} kept-encode-ms={encoding.TotalMilliseconds:0.000} kept-published-bytes={bytes}"));

        public CompilationMeasurement() {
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
                $"compile measure: elapsed-ms={Stopwatch.GetElapsedTime(m_start).TotalMilliseconds:0.0} peak-working-set-bytes={process.PeakWorkingSet64} managed-allocated-bytes={GC.GetTotalAllocatedBytes(precise: true) - m_allocated} managed-live-bytes={GC.GetTotalMemory(forceFullCollection: false)} kept-encode-during-compile-ms={(WorldCompileSession.KeptEncodingTime - m_keptEncoding).TotalMilliseconds:0.000}"));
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
                $"{kind.Name["world.boot.".Length..]}={WorldBootWork.Process.Read(kind: kind) - m_sessionWork[index]}")))));
            foreach (var (path, work, done) in m_work.OrderByDescending(keySelector: static entry => entry.Work).Take(count: LargestShown)) {
                Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"compile measure: evaluation-work={work} done={done} limit={DocumentEvaluationBudget.WorkLimit} share={(100d * work / DocumentEvaluationBudget.WorkLimit):0.0}% source={CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: path))}"));
            }
        }
    }
}
