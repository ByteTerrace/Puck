using Puck.Cli.Host;
using Puck.Cli.Affected;
using Puck.Cli.Baselines;

namespace Puck.Cli.Gate;

public enum GateStepKind { Locks, Build, FileApp, CopyCli, Puck, DeviceSuite, Baseline, Canaries, Parity }
public sealed record GateStep(string Name, GateStepKind Kind, string[] Arguments, bool Heavy = false, bool Gpu = false, bool Sources = false);
/// <summary>The ordered batch qualification, shared by execution, help and the documentation laws.</summary>
public static class GatePlan {
    // The test selection of every device suite: the test classes that carry the Gpu trait, which GPU001 holds every
    // class that opens a device to. The CPU runs take the complement (CliTestRun.CpuSelection); nothing else spells
    // either selection. Each suite holds only one device law on the GPU at a time by itself: every Gpu class joins one
    // serial collection (tests/Shared/GpuDeviceCollection.cs). The solution build runs first, so each suite runs its
    // built binaries.
    public static readonly string[] GpuSelection = ["--filter-trait", "Category=Gpu"];
    // The device-law suites, each run with GpuSelection.
    public static readonly IReadOnlyList<(string Suite, string[] Selection)> DeviceSuites = [.. HostProcesses.DeviceTestAssemblies.Select(suite => (suite, GpuSelection))];
    // A file-based app's build refuses MSBuild's -nodeReuse switch (it reads it as the project), so the one file app
    // builds with the SDK's own switch that leaves no build server behind.
    public static readonly string[] FileAppArguments = ["build", "src/Puck.Azure.Resources/bootstrap.cs", "-c", CliOptions.DefaultConfiguration, "--disable-build-servers", "-v", "q", "-nologo"];
    // The locked restore runs first, from the running gate, so a lock file that drifted from its project stops the
    // gate by name before anything builds; the build then restores nothing, so no unlocked restore can rewrite a lock
    // file the check passed. CI runs the same pair (artifacts.yml: restore --locked-mode, then build --no-restore).
    public static readonly IReadOnlyList<GateStep> Steps = [
        new("locks", GateStepKind.Locks, ["locks", "--check"]),
        new("build", GateStepKind.Build, ["build", "Puck.slnx", "-c", CliOptions.DefaultConfiguration, CliOptions.NoNodeReuse, "--no-restore", "-v", "q", "-nologo"], Heavy: true),
        new("bootstrap", GateStepKind.FileApp, FileAppArguments),
        new("copy CLI", GateStepKind.CopyCli, []),
        new("affected", GateStepKind.Puck, ["affected", "--merge-base", "<merge base>", "--run", "--suite-jobs", "<suite-jobs>"], Heavy: true),
        new("format", GateStepKind.Puck, ["format", "--check", "--file-list", "<file list>"], Sources: true),
        new("schema", GateStepKind.Puck, ["schema", "--check"]),
        new("architecture", GateStepKind.Puck, ["architecture", "--check"]),
        new("registry", GateStepKind.Puck, ["registry", "--check"]),
        new("vocabulary", GateStepKind.Puck, ["vocabulary", "--check"]),
        new("verbs", GateStepKind.Puck, ["verbs", "--check", "--headless-only"], Heavy: true),
        new("shaders generate", GateStepKind.Puck, ["shaders", "generate", "--check"]),
        new("shaders function-memory", GateStepKind.Puck, ["shaders", "function-memory", "--tree", "src/Puck.SdfVm/Assets/Shaders/Sdf"], Heavy: true),
        new("wasm-stdlib", GateStepKind.Puck, ["wasm-stdlib", "--check"]),
        new("branding", GateStepKind.Puck, ["branding", "--check"]),
        new("packages", GateStepKind.Puck, ["packages", "--check"]),
        .. BaselinesCommand.Artifacts.OrderBy(keySelector: static artifact => artifact.Name, comparer: StringComparer.Ordinal)
            .Select(selector: static artifact => new GateStep(("baselines " + artifact.Name), GateStepKind.Baseline, artifact.CheckArguments(), Heavy: true)),
        new("affected canaries", GateStepKind.Canaries, ["canary", "--gpu-jobs", "<gpu-jobs>", "<canaries>"], Heavy: true, Gpu: true),
        new("parity", GateStepKind.Parity, ["parity"], Heavy: true, Gpu: true),
        .. DeviceSuites.Select(selector: static device => DeviceSuite(selection: device.Selection, suite: device.Suite)),
        new("docs citations", GateStepKind.Puck, ["docs", "citations"], Heavy: true, Gpu: true),
        new("verbs windowed", GateStepKind.Puck, ["verbs", "--check"], Heavy: true, Gpu: true),
    ];
    /// <summary>Every check omitted from the batch needs an explicit decision here.</summary>
    public static readonly IReadOnlyDictionary<string, string> CheckExclusions = new Dictionary<string, string>(comparer: StringComparer.Ordinal) {
        ["agents link"] = "Checks one machine's harness links in one checkout, state outside the change.",
        ["compile"] = "Needs a tree and output; affected runs the shipped catalog check when reached.",
        ["deps update"] = "Asks the package feeds what would move, state outside the change; the weekly dependency workflow runs it.",
        ["embed lock"] = "Needs an authored embedding root; checked by its owning change.",
        ["migrate"] = "Needs a named migration and source path; no migration is implied by qualification.",
    };

    private static GateStep DeviceSuite(string suite, string[] selection) => new(suite, GateStepKind.DeviceSuite,
        [.. AffectedCommand.TestArguments(suite: suite), .. selection], Heavy: true, Gpu: true);
    // An argument a shell would split or pipe is quoted, so a printed step runs as written.
    private static string Quoted(string argument) => ((argument.IndexOfAny(anyOf: [' ', '|', ';']) >= 0)
        ? $"\"{argument}\""
        : argument);

    public static string Detail() => ("Steps, in order:\n" + string.Join(separator: "\n", values: Steps.Select(selector: (step, index) =>
        $"  {(index + 1)}. {step.Name}: {((step.Kind == GateStepKind.CopyCli) ? "copy the freshly built CLI into the run directory" : (((step.Kind is GateStepKind.Build or GateStepKind.FileApp or GateStepKind.DeviceSuite) ? "dotnet " : "puck ") + string.Join(separator: ' ', values: step.Arguments.Select(selector: Quoted))))}{((step.Kind == GateStepKind.Baseline) ? " (only when affected reaches its inputs)" : (step.Gpu ? " (only --gpu)" : (step.Sources ? " (only when sources changed)" : ((step.Kind == GateStepKind.Locks) ? " (by the running gate, before anything builds)" : string.Empty))))}.")));
    /// <summary>Expands the plan into the steps one run takes, in order.</summary>
    /// <param name="repositoryRoot">The checkout the run gates.</param>
    /// <param name="mergeBase">The resolved merge base the affected step reads the change against.</param>
    /// <param name="fileList">The JSON list of changed sources the format step checks.</param>
    /// <param name="sources">Whether any C# or <c>.puck</c> source changed.</param>
    /// <param name="gpu">Whether the run takes the GPU steps.</param>
    /// <param name="affected">The affected plan, which chooses the baseline, canary and parity steps.</param>
    /// <param name="suiteJobs">The most suites the affected step runs at once.</param>
    /// <param name="gpuJobs">The most canary legs the affected step keeps on the GPU at once, with
    /// <paramref name="gpu"/>.</param>
    /// <returns>The steps.</returns>
    public static IEnumerable<GateStep> Expand(string repositoryRoot, string mergeBase, string fileList, bool sources, bool gpu, AffectedPlan affected, int suiteJobs, int gpuJobs) {
        foreach (var step in Steps) {
            if ((step.Gpu && !gpu) || (step.Sources && !sources)) { continue; }
            if ((step.Kind == GateStepKind.Baseline) && !affected.Baselines.Any(predicate: artifact => (artifact.Name == step.Arguments[1]))) { continue; }
            if ((step.Kind == GateStepKind.Parity) && !affected.Parity) { continue; }
            if (step.Kind == GateStepKind.Canaries) {
                if (affected.Canaries.Count > 0) { yield return step with { Arguments = ["canary", "--gpu-jobs", gpuJobs.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), .. affected.Canaries] }; }
                continue;
            }
            yield return step with {
                Arguments = [.. step.Arguments.Select(selector: argument => argument switch {
                "<merge base>" => mergeBase,
                "<file list>" => fileList,
                "<suite-jobs>" => suiteJobs.ToString(provider: System.Globalization.CultureInfo.InvariantCulture),
                _ => argument,
            })],
            };
        }
    }
}
