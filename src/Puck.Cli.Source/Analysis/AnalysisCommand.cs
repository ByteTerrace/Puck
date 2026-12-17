using System.CommandLine;

using Puck.Abstractions;

namespace Puck.Cli.Analysis;

/// <summary>The <c>puck analysis</c> verbs: what the process that keeps this checkout's code compiled is doing, and how to
/// end it. Nothing needs it, so nothing asks a person to start it.</summary>
public static class AnalysisCommand {
    private static async Task<int> AskAsync(bool stop, CancellationToken cancellationToken) {
        if (CodeQueries.SolutionAbove(start: Directory.GetCurrentDirectory()) is not { } solution) {
            return CliExit.Refuse(verb: "analysis", what: PuckPaths.Slashed(path: Directory.GetCurrentDirectory()), why: "no solution at or above it.");
        }
        CodeServiceStatus? status;
        try {
            status = await new CodeServiceClient(target: new CodeTarget(Configuration: "Release", Path: solution)).StatusAsync(cancellationToken: cancellationToken, stop: stop);
        } catch (UnauthorizedAccessException) {
            return CliExit.Refuse(verb: "analysis", what: CliPaths.ToDisplay(fullPath: solution), why: "access to the analysis pipe was denied. Run this command outside the sandbox.");
        }

        if (status is null) {
            Console.Out.WriteLine(value: $"no analysis service runs for {CliPaths.ToDisplay(fullPath: solution)}");
            return CliExit.Failed;
        }
        Console.Out.WriteLine(value: $"{(stop ? "stopped" : "running")}: process {status.ProcessId} for {PuckPaths.Slashed(path: status.Target)}, {status.Answered} answers since {status.StartedUtc.ToLocalTime():HH:mm:ss}, idle {status.IdleSeconds}s, holding {Ready(holding: status.Holding)}{(status.CompilingAhead ? " (compiling ahead)" : "")}, {status.HeldMb} MiB managed at last idle, {status.CommittedMb} MiB GC commit at last collection, {status.MemoryMb} MiB private ({status.PeakMb} MiB peak, {status.LimitMb} MiB idle budget), build {status.Build}");
        return CliExit.Success;
    }
    private static string Ready(CodeServiceHolding holding) => holding switch {
        CodeServiceHolding.Compiled => "compiled projects",
        _ => "project facts",
    };

    /// <summary>Composes the verbs.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var solutionOption = new Option<string>(name: "--solution") { Description = "The solution to answer for.", Required = true };
        var serve = new Command(description: "Answer questions about one checkout's code until nobody asks. The query verbs start it.", name: "serve") { Hidden = true };
        var status = new Command(description: "Say whether this checkout's analysis service runs, and what it holds.", name: "status");
        var stop = new Command(description: "End this checkout's analysis service. The next question starts another.", name: "stop");

        serve.Options.Add(item: solutionOption);
        serve.SetAction(action: (result, cancellationToken) => new CodeService(clock: TimeProvider.System, target: new CodeTarget(Configuration: "Release", Path: Path.GetFullPath(path: result.GetRequiredValue(option: solutionOption)))).RunAsync(cancellationToken: cancellationToken));
        status.SetAction(action: static (_, cancellationToken) => AskAsync(cancellationToken: cancellationToken, stop: false));
        stop.SetAction(action: static (_, cancellationToken) => AskAsync(cancellationToken: cancellationToken, stop: true));

        var command = new Command(description: "The process that keeps this checkout's C# code compiled between questions.", name: "analysis") { serve, status, stop };

        command.Detail(detail: $"""
            `puck references`, `puck anatomy` and `puck declarations` share one process for each
            checkout, which keeps the projects compiled so that the next question answers in about a
            second. The first question starts it. After {CodeServiceLifetime.Cooling.TotalMinutes:0} minutes without one it keeps project
            facts alone, and after {CodeServiceLifetime.Patience.TotalMinutes:0} it ends; it lets go sooner when the machine has little memory
            to spare, and ends when the checkout is removed. Every verb answers
            without it, and their --in-process option does not look for it.

            Exit codes: 0 it runs (or was stopped), 1 none runs, 2 usage error.
            """);
        return command;
    }
}
