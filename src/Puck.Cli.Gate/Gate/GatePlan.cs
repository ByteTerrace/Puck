using Puck.Cli.Host;
using Puck.Cli.Affected;
using Puck.Cli.Baselines;

namespace Puck.Cli.Gate;

/// <summary>What a gate step runs, and so when the plan takes it: the plan-driven kinds run only when the change's
/// <see cref="AffectedPlan"/> chose something for them.</summary>
public enum GateStepKind { Locks, Build, Analysis, FileApp, VNextBuild, VNextLaws, Suites, Tests, CanaryChecks, DocsCheck, Puck, DeviceSuite, Baseline, Canaries }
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
    public static readonly IReadOnlyList<(string Suite, string[] Selection)> DeviceSuites = [.. HostProcesses.DeviceTestAssemblies.Select(selector: suite => (suite, GpuSelection))];
    // A file-based app's build refuses MSBuild's -nodeReuse switch (it reads it as the project), so the one file app
    // builds with the SDK's own switch that leaves no build server behind.
    public static readonly string[] FileAppArguments = ["build", "src/Puck.Azure.Resources/bootstrap.cs", "-c", CliOptions.DefaultConfiguration, "--disable-build-servers", "-v", "q", "-nologo"];
    // The locked restore runs first, from the running gate, so a lock file that drifted from its project stops the
    // gate by name before anything builds; the build then restores nothing, so no unlocked restore can rewrite a lock
    // file the check passed. CI runs the same pair (artifacts.yml: restore --locked-mode, then build --no-restore). The
    // change is planned once, before the first step: the plan-driven steps take the plan's own suites, test paths,
    // canaries and baselines, and nothing plans it again.
    public static readonly IReadOnlyList<GateStep> Steps = [
        new("locks", GateStepKind.Locks, ["locks", "--check"]),
        new("build", GateStepKind.Build, ["build", "Puck.slnx", "-c", CliOptions.DefaultConfiguration, CliOptions.NoNodeReuse, "--no-restore", "-v", "q", "-nologo"], Heavy: true),
        // CI compiles with the AOT and trim analyzers and a local build leaves them off, so the gate runs them over the
        // binaries the build just wrote.
        new("trim analysis", GateStepKind.Analysis, ["build", "build/AotAnalysis.proj", CliOptions.NoNodeReuse, "-v", "q", "-nologo"], Heavy: true),
        new("bootstrap", GateStepKind.FileApp, FileAppArguments),
        new("vNext build", GateStepKind.VNextBuild, AffectedCommand.VNextBuildArguments, Heavy: true),
        new("vNext laws", GateStepKind.VNextLaws, AffectedCommand.VNextLawArguments, Heavy: true),
        new("suites", GateStepKind.Suites, [.. SuiteArguments(suite: "<suite>"), .. CliTestRun.CpuSelection], Heavy: true),
        new("tests", GateStepKind.Tests, ["test", "<test-paths>"], Heavy: true),
        new("canary manifests", GateStepKind.CanaryChecks, [.. AffectedCommand.CanaryCheckArguments(directories: ["<canaries>"])]),
        new("docs check", GateStepKind.DocsCheck, AffectedCommand.DocsCheckArguments),
        new("format", GateStepKind.Puck, ["format", "--check", "--file-list", "<file list>"], Sources: true),
        // The generated files that build nothing, the one list CI's ledgers job runs too (`puck generate --check`).
        new("generate", GateStepKind.Puck, ["generate", "--check"]),
        new("architecture", GateStepKind.Puck, ["architecture", "--check"]),
        new("verbs", GateStepKind.Puck, ["generate", "verbs", "--check", "--headless-only"], Heavy: true),
        .. BaselineProducts.Artifacts.OrderBy(keySelector: static artifact => artifact.Name, comparer: StringComparer.Ordinal)
            .Select(selector: static artifact => new GateStep(("generate " + artifact.Name), GateStepKind.Baseline, artifact.CheckArguments(), Heavy: true)),
        new("canaries", GateStepKind.Canaries, ["test", "--gpu-jobs", "<gpu-jobs>", "<canaries>"], Heavy: true, Gpu: true),
        .. DeviceSuites.Select(selector: static device => DeviceSuite(selection: device.Selection, suite: device.Suite)),
        new("docs citations", GateStepKind.Puck, ["docs", "citations"], Heavy: true, Gpu: true),
        new("verbs windowed", GateStepKind.Puck, ["generate", "verbs", "--check"], Heavy: true, Gpu: true),
    ];
    /// <summary>Every check omitted from the batch needs an explicit decision here.</summary>
    public static readonly IReadOnlyDictionary<string, string> CheckExclusions = new Dictionary<string, string>(comparer: StringComparer.Ordinal) {
        ["assemble worlds"] = "Compares an assembled folder a build wrote with a fresh layout; there is none in a checkout, and every assembly lays its worlds out afresh.",
        ["deps update"] = "Asks the package feeds what would move, state outside the change; the weekly dependency workflow runs it.",
        ["embed lock"] = "Needs an authored embedding root; checked by its owning change.",
        ["migrate"] = "Needs a named migration and source path; no migration is implied by qualification.",
        ["setup"] = "Checks one checkout's skills link and hooks path, state outside the change.",
    };

    /// <summary>The Release run of one suite over the binaries the solution build wrote. Microsoft.Testing.Platform hands
    /// every option it does not own to the test application, which refuses MSBuild switches, so the run builds nothing
    /// and takes none.</summary>
    /// <param name="suite">The suite's project name, which is also its directory under <c>tests/</c>.</param>
    /// <returns>The <c>dotnet</c> arguments.</returns>
    public static string[] SuiteArguments(string suite) => ["test", "--project", $"tests/{suite}/{suite}.csproj", "-c", CliOptions.DefaultConfiguration, "--no-build"];

    private static GateStep DeviceSuite(string suite, string[] selection) => new(suite, GateStepKind.DeviceSuite,
        [.. SuiteArguments(suite: suite), .. selection], Heavy: true, Gpu: true);
    // An argument a shell would split or pipe is quoted, so a printed step runs as written.
    private static string Quoted(string argument) => ((argument.IndexOfAny(anyOf: [' ', '|', ';']) >= 0)
        ? $"\"{argument}\""
        : argument);
    // When a step runs, as its help line says it.
    private static string When(GateStep step) => step.Kind switch {
        GateStepKind.Locks => " (by the running gate, before anything builds)",
        GateStepKind.VNextBuild => " (only for changes under experimental/vNext/, including --fast)",
        GateStepKind.VNextLaws => " (after vNext build, adding -- --fast with --fast or -- --require gpu/ with --gpu)",
        GateStepKind.Suites => " (by the running gate, for each suite the change reaches, up to --suite-jobs at once)",
        GateStepKind.Tests => " (only when the change reaches a test path)",
        GateStepKind.CanaryChecks => " (only when a canary manifest's prose alone changed)",
        GateStepKind.DocsCheck => " (only when the change reaches the documentation corpus)",
        GateStepKind.Baseline => " (only when the change reaches its inputs)",
        GateStepKind.Canaries => " (only --gpu, for the canaries the change reaches)",
        _ => (step.Gpu ? " (only --gpu)" : (step.Sources ? " (only when sources changed)" : string.Empty)),
    };

    public static string Detail() => ("Steps, in order:\n" + string.Join(separator: "\n", values: Steps.Select(selector: (step, index) =>
        $"  {(index + 1)}. {step.Name}: {((step.Kind is GateStepKind.Build or GateStepKind.Analysis or GateStepKind.FileApp or GateStepKind.VNextBuild or GateStepKind.VNextLaws or GateStepKind.DeviceSuite or GateStepKind.Suites) ? "dotnet " : "puck ")}{string.Join(separator: ' ', values: step.Arguments.Select(selector: Quoted))}{When(step: step)}.")));
    /// <summary>Build only selected light suites and vNext, deferring heavy suites and slow laws to the full gate.</summary>
    /// <param name="plan">The expanded change-scoped steps.</param>
    /// <returns>The fast steps, in order.</returns>
    public static IEnumerable<GateStep> Fast(IEnumerable<GateStep> plan) {
        foreach (var step in plan) {
            if (step.Kind == GateStepKind.Suites) {
                var selected = step.Arguments.Where(predicate: static suite => !HostProcesses.IsHeavyTestAssembly(assembly: suite)).ToArray();

                foreach (var suite in selected) {
                    yield return new GateStep(Name: $"build {suite}", Kind: GateStepKind.Build,
                        Arguments: ["build", SuiteArguments(suite: suite)[2], "-c", CliOptions.DefaultConfiguration, CliOptions.NoNodeReuse, "-v", "q", "-nologo"], Heavy: true);
                }
                if (selected.Length > 0) { yield return step with { Arguments = selected }; }
            } else if (step.Kind == GateStepKind.VNextLaws) {
                yield return step with { Arguments = [.. step.Arguments, "--", "--fast"] };
            } else if ((step.Kind is GateStepKind.VNextBuild or GateStepKind.DocsCheck) || step.Sources) {
                yield return step;
            }
        }
    }
    /// <summary>Expands the plan into the steps one run takes, in order, each plan-driven step carrying the plan's own
    /// items.</summary>
    /// <param name="fileList">The JSON list of changed sources the format step checks.</param>
    /// <param name="sources">Whether any C# or <c>.puck</c> source changed.</param>
    /// <param name="gpu">Whether the run takes the GPU steps.</param>
    /// <param name="affected">The change's plan, which chooses the suites, test paths, canaries, checks and
    /// baselines.</param>
    /// <param name="gpuJobs">The most canary legs on the GPU at once, with <paramref name="gpu"/>.</param>
    /// <returns>The steps.</returns>
    public static IEnumerable<GateStep> Expand(string fileList, bool sources, bool gpu, AffectedPlan affected, int gpuJobs) {
        foreach (var step in Steps) {
            if ((step.Gpu && !gpu) || (step.Sources && !sources)) { continue; }

            switch (step.Kind) {
                case GateStepKind.VNextBuild:
                    if (affected.VNext) { yield return step; }
                    continue;
                case GateStepKind.VNextLaws:
                    if (affected.VNext) {
                        yield return (gpu ? step with { Arguments = [.. step.Arguments, "--", "--require", "gpu/"] } : step);
                    }
                    continue;
                case GateStepKind.Suites:
                    if (affected.Suites.Count > 0) { yield return step with { Arguments = [.. affected.Suites] }; }
                    continue;
                case GateStepKind.Tests:
                    if (affected.Tests.Count > 0) { yield return step with { Arguments = ["test", .. affected.Tests] }; }
                    continue;
                case GateStepKind.CanaryChecks:
                    if (affected.CanaryChecks.Count > 0) { yield return step with { Arguments = AffectedCommand.CanaryCheckArguments(directories: affected.CanaryChecks) }; }
                    continue;
                case GateStepKind.DocsCheck:
                    if (affected.DocsCheck) { yield return step; }
                    continue;
                case GateStepKind.Baseline:
                    if (affected.Baselines.Any(predicate: artifact => (artifact.Name == step.Arguments[1]))) { yield return step; }
                    continue;
                case GateStepKind.Canaries:
                    if (affected.Canaries.Count > 0) { yield return step with { Arguments = ["test", "--gpu-jobs", gpuJobs.ToString(provider: System.Globalization.CultureInfo.InvariantCulture), .. affected.Canaries] }; }
                    continue;
            }

            yield return step with {
                Arguments = [.. step.Arguments.Select(selector: argument => ((argument == "<file list>") ? fileList : argument))],
            };
        }
    }
}
