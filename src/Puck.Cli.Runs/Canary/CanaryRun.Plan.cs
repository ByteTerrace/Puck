namespace Puck.Cli.Canary;

public static partial class CanaryRun {
    // The quit answer (TerminalCommandModule) a World writes to stdout once the runner-owned quit that closes every leg's
    // script has run: the observation that a leg ended at its script's end rather than at a ceiling.
    private const string QuitAnswer = "[quit: exiting]";
    // A stub proof launches the stub twice in its positive leg and three times in its discriminating one (the refused
    // launch of the unhealthy release included); four of those launches boot a World.
    private const int StubLaunchesPerProof = 5;
    private const int StubWorldBootsPerProof = 4;

    /// <summary>What one proof costs, counted from its manifest alone.</summary>
    /// <param name="Manifest">The proof.</param>
    /// <param name="WorldBoots">The World processes its two legs boot, including those a stub launcher starts.</param>
    /// <param name="WorldProcesses">The World processes the runner starts itself.</param>
    /// <param name="StubLaunches">The <c>Puck.Launcher.Stub</c> processes the runner starts.</param>
    /// <param name="BudgetSeconds">The longest its two legs may run: every boot at its manifest's ceiling.</param>
    public sealed record CanaryCost(CanaryManifest Manifest, int WorldBoots, int WorldProcesses, int StubLaunches, int BudgetSeconds) {
        /// <summary>Gets where its legs run: alone on the machine, on one of the run's GPU slots, or beside others.</summary>
        public string Placement => (Manifest.Exclusive ? "alone" : (Manifest.UsesGpu ? "gpu" : "parallel"));
    }

    /// <summary>Counts what running <paramref name="manifest"/> costs, without building or running anything.</summary>
    /// <param name="manifest">The proof.</param>
    /// <returns>The cost.</returns>
    public static CanaryCost Cost(CanaryManifest manifest) {
        if (manifest.BootShape == CanaryBootShape.Stub) {
            return new CanaryCost(BudgetSeconds: (StubLaunchesPerProof * manifest.TimeoutSeconds), Manifest: manifest, StubLaunches: StubLaunchesPerProof, WorldBoots: StubWorldBootsPerProof, WorldProcesses: 0);
        }

        // A World leg boots once, and once more when it declares a relaunch.
        var processes = ((CanaryLeg[])[manifest.Positive, manifest.Discriminating]).Sum(selector: static leg => ((leg.Relaunch is null) ? 1 : 2));

        return new CanaryCost(BudgetSeconds: (processes * manifest.TimeoutSeconds), Manifest: manifest, StubLaunches: 0, WorldBoots: processes, WorldProcesses: processes);
    }

    /// <summary>What a run actually started, counted as it goes from the legs' own threads.</summary>
    public sealed class CanaryTally {
        private int m_stubLaunches;
        private int m_stubWorldBoots;
        private int m_worldProcesses;

        /// <summary>Gets the <c>Puck.Launcher.Stub</c> processes started.</summary>
        public int StubLaunches => Volatile.Read(location: ref m_stubLaunches);
        /// <summary>Gets the stub launches whose World announced its <c>--world</c> origin, so booted.</summary>
        public int StubWorldBoots => Volatile.Read(location: ref m_stubWorldBoots);
        /// <summary>Gets the World processes the runner started itself.</summary>
        public int WorldProcesses => Volatile.Read(location: ref m_worldProcesses);

        /// <summary>Counts one stub launch, and a World boot when the World it started announced its origin.</summary>
        /// <param name="result">The launch's outcome.</param>
        public void StubLaunched(CliProcessResult result) {
            _ = Interlocked.Increment(location: ref m_stubLaunches);
            if (CliText.Lines(text: result.Stderr).Any(predicate: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world] definition: "))) {
                _ = Interlocked.Increment(location: ref m_stubWorldBoots);
            }
        }
        /// <summary>Counts one World process the runner started.</summary>
        public void WorldStarted() => Interlocked.Increment(location: ref m_worldProcesses);
    }

    /// <summary>Prints what the run's canaries started against what their manifests planned, and how their legs
    /// ended, in the terms the plan uses, so the two compare line for line.</summary>
    /// <param name="costs">The selected proofs' costs.</param>
    /// <param name="tally">What the run started.</param>
    /// <param name="legs">Every reported leg.</param>
    public static void PrintCounts(IReadOnlyList<CanaryCost> costs, CanaryTally tally, IReadOnlyList<CanaryLegRun> legs) {
        var atQuit = legs.Count(predicate: static leg => (!leg.TimedOut && leg.Transcript.Stdout.Any(predicate: static line => string.Equals(a: line, b: QuitAnswer, comparisonType: StringComparison.Ordinal))));
        var timedOut = legs.Count(predicate: static leg => leg.TimedOut);

        Console.WriteLine(value: $"canary counts: {(tally.WorldProcesses + tally.StubWorldBoots)} World boot(s) (planned {costs.Sum(selector: static cost => cost.WorldBoots)}); {tally.WorldProcesses} World and {tally.StubLaunches} Puck.Launcher.Stub process(es) (planned {costs.Sum(selector: static cost => cost.WorldProcesses)} and {costs.Sum(selector: static cost => cost.StubLaunches)}).");
        Console.WriteLine(value: $"canary counts: {legs.Count} leg(s) reported: {atQuit} ended at their script's quit, {timedOut} at their timeout, {((legs.Count - atQuit) - timedOut)} otherwise.");
    }
}
