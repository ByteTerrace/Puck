using Puck.Hosting;

namespace Puck.Cli;

/// <summary>Explicit repairs that can make a checkout buildable. A schema bootstrap builds the checkout's
/// schema-only CLI. The helper may run a restore only if locked restore itself prevented publication.</summary>
public static class CliBootstrap {
    public static bool SchemaRequested(string[] args) => args is
        ["generate", "schema", "--bootstrap"] or
        ["generate", "schema", "--check", "--bootstrap"] or
        ["generate", "schema", "--bootstrap", "--check"];

    public static bool LocksRequested(string[] args) => args is ["locks"] or ["locks", "--check" or "--update"];

    internal static async Task<int> RunAsync(string[] args, string checkout) {
        using var slot = await CliLease.AcquireAsync(
            ancestor: ProcessInspection.IsAncestor, checkout: checkout, clock: TimeProvider.System,
            holder: $"puck {args[0]} bootstrap", lane: CliLease.LaneOf(checkout: checkout), name: "build",
            root: await CliLease.RootAsync(checkout: checkout).ConfigureAwait(continueOnCapturedContext: false), wait: CliLease.DefaultWait
        ).ConfigureAwait(continueOnCapturedContext: false);

        return await PuckRootCommand.InvokeAsync(args: args).ConfigureAwait(continueOnCapturedContext: false);
    }
}
