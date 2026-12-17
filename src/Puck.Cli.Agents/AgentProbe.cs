using System.Text.Json.Nodes;

using Puck.Abstractions;
using Puck.Cli.Host;

namespace Puck.Cli.Agents;

/// <summary>
/// What this machine offers an agent that would hand work to another: each coding-agent CLI it has (where, which version,
/// whether it is signed in and the models it lists), the hardware and how busy it is now (cores,
/// memory, GPU memory, CPU load, the leases held), and the agent runs already going. It reads everything live and decides
/// nothing: which CLI, which model and how many runs at once are the caller's choice, made from this and the work.
/// </summary>
public static class AgentProbe {
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(seconds: 30);

    /// <summary>Reads the machine.</summary>
    /// <param name="checkout">A checkout of the repository, whose leases and runs are read.</param>
    /// <param name="runs">The run store's operations, or <see langword="null"/> outside a repository.</param>
    /// <param name="clis">The CLIs to read; every CLI when <see langword="null"/>.</param>
    /// <param name="includeAllRuns">Include every brief status in runs.all, deriving runs.running from the same listing.</param>
    /// <param name="cancellationToken">Cancels the CLIs' reports.</param>
    /// <returns>The report.</returns>
    public static async Task<JsonObject> ReadAsync(string checkout, AgentRuns? runs, IReadOnlyList<AgentCli>? clis = null, bool includeAllRuns = false, CancellationToken cancellationToken = default) {
        var reports = await Task.WhenAll(tasks: (clis ?? AgentCli.All).Select(selector: cli => ReadAsync(cancellationToken: cancellationToken, checkout: checkout, cli: cli))).ConfigureAwait(continueOnCapturedContext: false);
        var host = await Task.Run(cancellationToken: cancellationToken, function: () => new HostProbe(checkoutRoot: checkout).Sample(firstInterval: TimeSpan.FromMilliseconds(milliseconds: 250))).ConfigureAwait(continueOnCapturedContext: false);
        var memory = GC.GetGCMemoryInfo();
        // The load sample reads device memory only while something holds the GPU; the meter reads it at any time.
        var device = (double.IsFinite(d: host.DeviceTotalGb) ? new HostDeviceMemory(TotalGb: host.DeviceTotalGb, UsedGb: host.DeviceUsedGb) : new HostGpuMeter().Read());
        var machine = new JsonObject {
            ["name"] = Environment.MachineName,
            ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["cores"] = Environment.ProcessorCount,
            ["memoryGb"] = Round(value: (memory.TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024))),
            ["freeMemoryGb"] = Round(value: host.FreeRamGb),
            ["freeDiskGb"] = Round(value: host.FreeDiskGb),
            ["cpuPercent"] = Round(value: host.CpuPercent),
            ["gpuMemoryGb"] = ((device is { TotalGb: var total } && double.IsFinite(d: total)) ? Round(value: total) : null),
            // The meter sums every adapter's process counters, which can pass one adapter's total; such a reading says nothing.
            ["gpuMemoryUsedGb"] = ((device is { UsedGb: var used, TotalGb: var all } && double.IsFinite(d: used) && (used <= all)) ? Round(value: used) : null),
            ["gpuHolder"] = host.GpuHolder,
            ["leases"] = new JsonArray([.. (host.Holds ?? []).Select(selector: static hold => (JsonNode)new JsonObject { ["lease"] = hold.Lease, ["holder"] = hold.Holder, ["processId"] = hold.Id })]),
        };
        var report = new JsonObject { ["machine"] = machine, ["clis"] = new JsonArray([.. reports]) };

        if (runs is not null) {
            var statuses = await runs.ListAsync(cancellationToken: cancellationToken, running: !includeAllRuns).ConfigureAwait(continueOnCapturedContext: false);
            var running = statuses.Where(predicate: static status => (status["state"]?.GetValue<string>() == "running"));

            report["runs"] = new JsonObject { ["store"] = runs.Store.Root, ["running"] = new JsonArray([.. running.Select(selector: static status => (JsonNode)new JsonObject { ["id"] = status["id"]?.DeepClone(), ["cli"] = status["cli"]?.DeepClone(), ["worktree"] = status["worktree"]?.DeepClone(), ["machine"] = status["machine"]?.DeepClone() })]) };
            if (includeAllRuns) { report["runs"]!["all"] = new JsonArray([.. statuses]); }
        }
        return report;
    }

    // One CLI's report: absent, or its path, version, sign-in and models, each read by the CLI itself. It reads no quota:
    // an agent that sees a low one backs off, while running out is the owner's to handle (another account, or waiting).
    private static async Task<JsonNode> ReadAsync(AgentCli cli, string checkout, CancellationToken cancellationToken) {
        var report = new JsonObject { ["name"] = cli.Name, ["product"] = cli.Product };
        string path;

        try {
            path = ChildProcess.FindExecutable(name: cli.Name);
        } catch (FileNotFoundException) {
            report["installed"] = false;
            return report;
        }
        report["installed"] = true;
        report["path"] = path;
        var version = RunAsync(arguments: ["--version"], cancellationToken: cancellationToken, checkout: checkout, path: path);
        var signIn = RunAsync(arguments: cli.SignInArguments, cancellationToken: cancellationToken, checkout: checkout, path: path);
        var models = ((cli.ModelArguments is { } listing) ? RunAsync(arguments: listing, cancellationToken: cancellationToken, checkout: checkout, path: path) : null);

        if (await version.ConfigureAwait(continueOnCapturedContext: false) is { ExitCode: 0 } versionResult) { report["version"] = versionResult.Stdout.Trim().Split(separator: '\n')[0].Trim(); }
        report["signedIn"] = ((await signIn.ConfigureAwait(continueOnCapturedContext: false) is { } signInResult) ? cli.SignedIn(result: signInResult) : null);
        IReadOnlyList<AgentModel> listed = [];

        if ((models is not null) && (await models.ConfigureAwait(continueOnCapturedContext: false) is { ExitCode: 0 } modelsResult)) {
            listed = cli.Models(stdout: modelsResult.Stdout);
            report["models"] = new JsonArray([.. listed.Select(selector: static model => (JsonNode)new JsonObject {
                ["slug"] = model.Slug,
                ["name"] = model.Name,
                ["efforts"] = ((model.Efforts.Count == 0) ? null : new JsonArray([.. model.Efforts.Select(selector: static effort => (JsonNode)effort)])),
                ["defaultEffort"] = model.DefaultEffort,
            })]);
        }
        // The repository's default for the CLI, and what it resolves to now.
        if (AgentDefaults.Read(cli: cli, worktree: checkout) is { } fallback) {
            var (model, effort) = ((fallback.Family is { } family) ? cli.ResolveFamily(catalog: listed, effort: fallback.Effort, family: family) : (null, fallback.Effort));

            report["default"] = new JsonObject { ["family"] = fallback.Family, ["model"] = model, ["effort"] = effort };
        }
        return report;
    }
    private static async Task<ChildProcessResult?> RunAsync(string path, IReadOnlyList<string> arguments, string checkout, CancellationToken cancellationToken) {
        try {
            var result = await ChildProcess.RunAsync(arguments: arguments, cancellationToken: cancellationToken, fileName: path, timeout: CallTimeout, workingDirectory: checkout).ConfigureAwait(continueOnCapturedContext: false);

            return (result.TimedOut ? null : result);
        } catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) {
            return null;
        }
    }
    private static double Round(double value) => (double.IsFinite(d: value) ? Math.Round(digits: 1, value: value) : 0);

    /// <summary>Describes a report for a reader: one line for the machine, one per CLI.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The text.</returns>
    public static string Describe(JsonObject report) {
        var text = new System.Text.StringBuilder();
        var machine = report["machine"];

        text.Append(value: $"machine {machine?["name"]}: {machine?["cores"]} cores, {machine?["memoryGb"]} GB memory ({machine?["freeMemoryGb"]} free), CPU {machine?["cpuPercent"]}%");
        if (machine?["gpuMemoryGb"] is { } gpu) { text.Append(value: $", GPU memory {gpu} GB{((machine["gpuMemoryUsedGb"] is { } used) ? $" ({used} used)" : string.Empty)}"); }
        if (machine?["gpuHolder"] is { } holder) { text.Append(value: $", GPU held by {holder}"); }
        foreach (var cli in (report["clis"] as JsonArray) ?? []) {
            text.Append(value: '\n');
            if (cli?["installed"]?.GetValue<bool>() is not true) { text.Append(value: $"{cli?["name"]}: not installed"); continue; }
            text.Append(value: $"{cli["name"]} ({cli["product"]} {cli["version"]}): {((cli["signedIn"]?.GetValue<bool>() is true) ? "signed in" : "NOT signed in")}");
            if (cli["default"] is JsonObject chosen) { text.Append(value: $"; repository default {chosen["model"] ?? $"(no model of {chosen["family"]})"}{((chosen["effort"] is { } effort) ? $" at {effort}" : string.Empty)}"); }
            if (cli["models"] is JsonArray models) { text.Append(value: $"; models {string.Join(separator: ", ", values: models.Select(selector: static model => model?["slug"]?.ToString()))}"); }
        }
        if (report["runs"]?["all"] is JsonArray all) {
            foreach (var status in all.OfType<JsonObject>()) { text.Append(value: '\n').Append(value: AgentRuns.Describe(status: status)); }
        } else if (report["runs"]?["running"] is JsonArray running) {
            text.Append(value: '\n').Append(value: $"runs running: {running.Count}");
            foreach (var run in running) { text.Append(value: $"\n  {run?["id"]} ({run?["cli"]}) in {run?["worktree"]}"); }
        }
        return text.ToString();
    }
}
