using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

using Puck.Abstractions;
using Puck.Cli.Host;

namespace Puck.Cli.Agents;

/// <summary>What this machine offers an agent that would hand work to another.</summary>
/// <param name="Machine">The hardware and how busy it is.</param>
/// <param name="Clis">Each coding-agent CLI read.</param>
/// <param name="Runs">The runs of this repository, or <see langword="null"/> outside one.</param>
public sealed record AgentProbeReport(AgentMachineReport Machine, IReadOnlyList<AgentCliReport> Clis,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentProbeRuns? Runs = null);

/// <summary>This machine's hardware and load.</summary>
/// <param name="Name">The machine's name.</param>
/// <param name="Os">Its operating system.</param>
/// <param name="Cores">Its logical processors.</param>
/// <param name="MemoryGb">The memory this process may use, in gigabytes.</param>
/// <param name="FreeMemoryGb">The memory free now.</param>
/// <param name="FreeDiskGb">The disk free under the checkout.</param>
/// <param name="CpuPercent">How busy the processors are.</param>
/// <param name="GpuMemoryGb">The GPU's memory, where it is measured.</param>
/// <param name="GpuMemoryUsedGb">The GPU memory in use, where the reading is credible.</param>
/// <param name="GpuHolder">Who holds the machine's GPU lease.</param>
/// <param name="Leases">The leases held now.</param>
public sealed record AgentMachineReport(string Name, string Os, int Cores, double MemoryGb, double FreeMemoryGb, double FreeDiskGb, double CpuPercent,
    double? GpuMemoryGb, double? GpuMemoryUsedGb, string? GpuHolder, IReadOnlyList<AgentLease> Leases);

/// <summary>A lease held on this machine.</summary>
/// <param name="Lease">The lease.</param>
/// <param name="Holder">Who holds it.</param>
/// <param name="ProcessId">The holding process.</param>
public sealed record AgentLease(string Lease, string Holder, int ProcessId);

/// <summary>One coding-agent CLI as this machine has it.</summary>
/// <param name="Name">The CLI's name.</param>
/// <param name="Product">The product it is.</param>
/// <param name="Installed">Whether it is on PATH.</param>
/// <param name="Path">Where it is.</param>
/// <param name="Version">What its version report says.</param>
/// <param name="SignedIn">Whether its sign-in report says it is signed in; <see langword="null"/> when the report failed.</param>
/// <param name="Models">The models it lists, where it lists any.</param>
/// <param name="Default">The repository's default for it, and what that resolves to now.</param>
public sealed record AgentCliReport(string Name, string Product, bool Installed, string? Path, string? Version, bool? SignedIn,
    IReadOnlyList<AgentModel>? Models, AgentDefaultReport? Default);

/// <summary>The repository's default for a CLI, and what it resolves to now.</summary>
/// <param name="Family">The model family it names.</param>
/// <param name="Model">The model that family resolves to, or <see langword="null"/> when the CLI lists none of it.</param>
/// <param name="Effort">The effort it asks for.</param>
/// <param name="Error">Why the repository's defaults cannot be read, which refuses every run that would use them; or
/// <see langword="null"/>.</param>
public sealed record AgentDefaultReport(string? Family, string? Model, string? Effort, string? Error = null);

/// <summary>The runs of this repository a probe reports.</summary>
/// <param name="Store">The run store.</param>
/// <param name="Running">The runs whose latest turn is running.</param>
/// <param name="All">Every run's brief status, oldest first, when asked for.</param>
public sealed record AgentProbeRuns(string Store, IReadOnlyList<AgentRunPlace> Running,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), Description(description: "Every run's brief status, oldest first; the Operator always includes it.")]
    IReadOnlyList<AgentStatus>? All = null);

/// <summary>Where a running run is.</summary>
/// <param name="Id">The run.</param>
/// <param name="Cli">Its CLI.</param>
/// <param name="Worktree">Its worktree.</param>
/// <param name="Machine">The machine it runs on.</param>
public sealed record AgentRunPlace(string Id, AgentCli Cli, string Worktree, string Machine);

/// <summary>
/// What this machine offers an agent that would hand work to another: each coding-agent CLI it has (where, which version,
/// whether it is signed in and the models it lists), the hardware and how busy it is now (cores, memory, GPU memory, CPU
/// load, the leases held), and the agent runs already going. It reads everything live and decides nothing: which CLI,
/// which model and how many runs at once are the caller's choice, made from this and the work.
/// </summary>
public static class AgentProbe {
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(seconds: 30);

    /// <summary>Reads the machine.</summary>
    /// <param name="checkout">A checkout of the repository, whose leases and runs are read.</param>
    /// <param name="runs">The run store's operations, or <see langword="null"/> outside a repository.</param>
    /// <param name="clis">The CLIs to read; every CLI when <see langword="null"/>.</param>
    /// <param name="includeAllRuns">Whether to include every run's brief status in <see cref="AgentProbeRuns.All"/>.</param>
    /// <param name="cancellationToken">Cancels the CLIs' reports.</param>
    /// <returns>The report.</returns>
    public static async Task<AgentProbeReport> ReadAsync(
        string checkout,
        AgentRuns? runs,
        IReadOnlyList<AgentCli>? clis = null,
        bool includeAllRuns = false,
        CancellationToken cancellationToken = default
    ) {
        var reports = Task.WhenAll(tasks: (clis ?? AgentCli.All).Select(selector: cli => ReadAsync(cancellationToken: cancellationToken, checkout: checkout, cli: cli)));
        var host = await Task.Run(
            cancellationToken: cancellationToken,
            function: () => new HostProbe(checkoutRoot: checkout).Sample(firstInterval: TimeSpan.FromMilliseconds(milliseconds: 250))
        ).ConfigureAwait(continueOnCapturedContext: false);
        // The load sample reads device memory only while something holds the GPU; the meter reads it at any time.
        var device = (double.IsFinite(d: host.DeviceTotalGb) ? new HostDeviceMemory(TotalGb: host.DeviceTotalGb, UsedGb: host.DeviceUsedGb) : new HostGpuMeter().Read());
        var machine = new AgentMachineReport(
            Cores: Environment.ProcessorCount,
            CpuPercent: Round(value: host.CpuPercent),
            FreeDiskGb: Round(value: host.FreeDiskGb),
            FreeMemoryGb: Round(value: host.FreeRamGb),
            GpuHolder: host.GpuHolder,
            GpuMemoryGb: ((device is { TotalGb: var total } && double.IsFinite(d: total)) ? Round(value: total) : null),
            // The meter sums every adapter's process counters, which can pass one adapter's total; such a reading says nothing.
            GpuMemoryUsedGb: ((device is { UsedGb: var used, TotalGb: var all } && double.IsFinite(d: used) && (used <= all)) ? Round(value: used) : null),
            Leases: [.. (host.Holds ?? []).Select(selector: static hold => new AgentLease(Holder: hold.Holder, Lease: hold.Lease, ProcessId: hold.Id))],
            MemoryGb: Round(value: (GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024))),
            Name: Environment.MachineName,
            Os: RuntimeInformation.OSDescription
        );
        AgentProbeRuns? listed = null;

        if (runs is not null) {
            var statuses = runs.List(cancellationToken: cancellationToken, running: !includeAllRuns);

            listed = new AgentProbeRuns(
                All: (includeAllRuns ? statuses : null),
                Running: [.. statuses.Where(predicate: static status => (status.State == AgentRunState.Running)).Select(selector: static status => new AgentRunPlace(
                    Cli: status.Cli,
                    Id: status.Id,
                    Machine: status.Machine,
                    Worktree: status.Worktree
                ))],
                Store: runs.Store.Root
            );
        }
        return new AgentProbeReport(Clis: await reports.ConfigureAwait(continueOnCapturedContext: false), Machine: machine, Runs: listed);
    }

    // One CLI's report: absent, or its path, version, sign-in and models, each read by the CLI itself. It reads no quota:
    // an agent that sees a low one backs off, while running out is the owner's to handle (another account, or waiting).
    private static async Task<AgentCliReport> ReadAsync(AgentCli cli, string checkout, CancellationToken cancellationToken) {
        string path;

        try {
            path = ChildProcess.FindExecutable(name: cli.Name);
        } catch (FileNotFoundException) {
            return new AgentCliReport(Default: null, Installed: false, Models: null, Name: cli.Name, Path: null, Product: cli.Product, SignedIn: null, Version: null);
        }
        var version = RunAsync(arguments: ["--version"], cancellationToken: cancellationToken, checkout: checkout, path: path);
        var signIn = RunAsync(arguments: cli.SignInArguments, cancellationToken: cancellationToken, checkout: checkout, path: path);
        var listing = ((cli.ModelArguments is { } arguments) ? RunAsync(arguments: arguments, cancellationToken: cancellationToken, checkout: checkout, path: path) : null);
        var models = (((listing is not null) && (await listing.ConfigureAwait(continueOnCapturedContext: false) is { ExitCode: 0 } listed)) ? cli.Models(stdout: listed.Stdout) : null);
        return new AgentCliReport(
            Default: Default(cli: cli, checkout: checkout, models: (models ?? [])),
            Installed: true,
            Models: models,
            Name: cli.Name,
            Path: path,
            Product: cli.Product,
            SignedIn: ((await signIn.ConfigureAwait(continueOnCapturedContext: false) is { } signedIn) ? cli.SignedIn(result: signedIn) : null),
            Version: ((await version.ConfigureAwait(continueOnCapturedContext: false) is { ExitCode: 0 } reported) ? reported.Stdout.Trim().Split(separator: '\n')[0].Trim() : null)
        );
    }
    // The repository's default for the CLI, and what it resolves to now.
    private static AgentDefaultReport? Default(AgentCli cli, string checkout, IReadOnlyList<AgentModel> models) {
        AgentDefault? fallback;

        try {
            fallback = AgentDefaults.Read(cli: cli, worktree: checkout);
        } catch (InvalidDataException exception) {
            return new AgentDefaultReport(Effort: null, Error: exception.Message, Family: null, Model: null);
        }
        if (fallback is null) { return null; }
        var (model, effort) = ((fallback.Family is { } family) ? cli.ResolveFamily(catalog: models, effort: fallback.Effort, family: family) : (null, fallback.Effort));

        return new AgentDefaultReport(Effort: effort, Family: fallback.Family, Model: model);
    }
    // A report that timed out or could not start says nothing; the probe shows that as an absent value.
    private static async Task<ChildProcessResult?> RunAsync(string path, IReadOnlyList<string> arguments, string checkout, CancellationToken cancellationToken) {
        try {
            var result = await ChildProcess.RunAsync(
                arguments: arguments,
                cancellationToken: cancellationToken,
                fileName: path,
                timeout: CallTimeout,
                workingDirectory: checkout
            ).ConfigureAwait(continueOnCapturedContext: false);

            return (result.TimedOut ? null : result);
        } catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or IOException) {
            return null;
        }
    }
    private static double Round(double value) => (double.IsFinite(d: value) ? Math.Round(digits: 1, value: value) : 0);
}
