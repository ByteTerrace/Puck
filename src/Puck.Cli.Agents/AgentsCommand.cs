using System.CommandLine;
using System.Text.Json.Nodes;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary><c>puck agents</c>: the coding-agent CLIs this machine has, and runs of them. Any agent (Claude Code, Codex,
/// Antigravity) hands work to another through it, or through the Operator's <c>puck_agent_*</c> tools that share
/// <see cref="AgentRuns"/>.</summary>
public static class AgentsCommand {
    private const string Verb = "agents";
    /// <summary>The exit code of a wait that ended while the turn still runs.</summary>
    public const int StillRunning = 3;

    /// <summary>Creates <c>puck agents</c>.</summary>
    /// <param name="clock">The CLI host's clock.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock) {
        var command = new Command(description: "Find the coding-agent CLIs this machine has (Claude Code, Codex, Antigravity) and run them: start, wait on, continue and stop runs any agent can read.", name: Verb) {
            Probe(),
            Start(clock: clock),
            Send(clock: clock),
            Status(clock: clock),
            List(clock: clock),
            Wait(clock: clock),
            Stop(clock: clock),
            Supervise(clock: clock),
        };

        command.Detail(detail: """
            Use: puck agents <probe|start|send|status|list|wait|stop> ...
            A run is one coding agent working in one directory (usually its own worktree), turn by turn in one
            CLI session. puck agents starts each turn in a supervisor process of its own that outlives whoever
            started it, records the run under the main checkout's .claude/agents/<id>/ (shared by every
            worktree), and reads the CLI's own event stream back into one status: running, succeeded, failed,
            stopped, timed-out or lost (its supervisor gone with no end recorded). Succeeded means the CLI's own
            end-of-turn event reported success, not merely that it exited 0.
            Nothing here picks a CLI, a model, an effort or a permission mode: an unset model or effort is the
            CLI's configured default, and each CLI runs under its own configuration for the worktree.
            The prompt always travels on the CLI's standard input, so a long brief meets no command-line limit.
            Inside a sandbox that ends a command's processes when it returns, use the Operator's puck_agent_*
            tools, whose server runs outside it, or pass --wait to keep the command alive for the turn.
            """);
        return command;
    }

    private static Command Probe() {
        var cliOption = new Option<string[]>(name: "--cli") { Description = "Read only these CLIs (claude, codex, agy); repeatable. Every CLI by default.", AllowMultipleArgumentsPerToken = true };
        var jsonOption = CliOptions.Json(description: "Write the report as one JSON object.");
        var command = new Command(description: "Report this machine for handing out work: each agent CLI (installed, version, signed in, models, quota), the hardware and its load, and the runs going.", name: "probe") { cliOption, jsonOption };

        command.Detail(detail: """
            Use: puck agents probe [--cli <name>]... [--json]
            Reads everything live: each CLI by running its own version, sign-in, model and quota reports
            (codex debug models, agy models, agy usage --json; Claude Code lists no models: its --model takes
            an alias such as opus or sonnet, or a full name), the machine's cores, memory, GPU memory, CPU load
            and held leases, and the runs whose turn is running. It decides nothing.
            Exit codes: 0 printed; 2 refused (an unknown --cli).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            var named = (result.GetValue(option: cliOption) ?? []);
            var clis = named.Select(selector: static name => AgentCli.Named(name: name)).ToArray();

            if (clis.Any(predicate: static cli => (cli is null))) { return CliExit.Refuse(verb: $"{Verb} probe", what: "--cli", why: $"names no CLI; one of {string.Join(separator: ", ", values: AgentCli.All.Select(selector: static cli => cli.Name))}."); }
            var checkout = Environment.CurrentDirectory;
            var runs = Runs(checkout: checkout, clock: TimeProvider.System);
            var report = await AgentProbe.ReadAsync(cancellationToken: cancellationToken, checkout: checkout, clis: ((clis.Length == 0) ? null : [.. clis.OfType<AgentCli>()]), runs: runs).ConfigureAwait(continueOnCapturedContext: false);

            Console.Out.WriteLine(value: (result.GetValue(option: jsonOption) ? report.ToJsonString(options: AgentRuns.JsonOptions) : AgentProbe.Describe(report: report)));
            return CliExit.Success;
        });
        return command;
    }
    private static Command Start(TimeProvider clock) {
        var cliOption = new Option<string>(name: "--cli") { Description = "The CLI: claude, codex or agy.", Required = true };
        var worktreeOption = new Option<string?>(name: "--worktree") { Description = "The directory the agent works in; the current directory by default." };
        var newWorktreeOption = new Option<string?>(name: "--new-worktree") { Description = "Create a worktree of this name under the main checkout's .claude/worktrees, on a new branch of the same name, set it up (puck setup) and run the agent there." };
        var baseOption = new Option<string?>(name: "--base") { Description = "With --new-worktree: the commit or branch it starts from; the current checkout's HEAD by default." };
        var (briefOption, promptOption) = PromptOptions();
        var modelOption = new Option<string?>(name: "--model") { Description = "The model to ask the CLI for; its configured default when unset (puck agents probe lists them)." };
        var effortOption = new Option<string?>(name: "--effort") { Description = "The reasoning effort to ask the CLI for; its configured default when unset." };
        var nameOption = new Option<string?>(name: "--name") { Description = "The run's name; the CLI's name and the time when unset." };
        var timeoutOption = TimeoutOption();
        var argOption = new Option<string[]>(name: "--arg") { Description = "A further argument passed to the CLI on every turn, as given; repeatable.", AllowMultipleArgumentsPerToken = false };
        var waitOption = WaitOption();
        var jsonOption = CliOptions.Json(description: "Write the run's status as one JSON object.");
        var command = new Command(description: "Start a run: one agent CLI working in one directory, its first turn launched in a supervisor that outlives this command.", name: "start") { cliOption, worktreeOption, newWorktreeOption, baseOption, briefOption, promptOption, modelOption, effortOption, nameOption, timeoutOption, argOption, waitOption, jsonOption };

        CliOptions.Exclusive(command, worktreeOption, newWorktreeOption);
        CliOptions.Exclusive(command, briefOption, promptOption);
        command.Detail(detail: """
            Use: puck agents start --cli <claude|codex|agy> [--worktree <dir> | --new-worktree <name> [--base <ref>]]
                   (--brief <file> | --prompt <text>) [--model <m>] [--effort <e>] [--name <id>] [--timeout <minutes>]
                   [--arg <value>]... [--wait] [--json]
            Prints the run's id and status at once, or with --wait after its first turn ends.
            Exit codes: 0 started (with --wait: the turn succeeded); 1 with --wait, the turn ended without
            succeeding; 2 refused (an unknown CLI, a CLI not installed, a missing worktree or prompt, a run
            name already taken).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            var checkout = Environment.CurrentDirectory;

            if (Runs(checkout: checkout, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} start", what: checkout, why: "is in no git repository, so there is no run store."); }
            if (ReadPrompt(brief: result.GetValue(option: briefOption), prompt: result.GetValue(option: promptOption), why: out var why) is not { } prompt) { return CliExit.Refuse(verb: $"{Verb} start", what: "the prompt", why: why); }
            var worktree = (result.GetValue(option: worktreeOption) ?? checkout);

            if (result.GetValue(option: newWorktreeOption) is { } name) {
                var (created, refusal) = await CreateWorktreeAsync(baseRef: result.GetValue(option: baseOption), cancellationToken: cancellationToken, checkout: checkout, name: name).ConfigureAwait(continueOnCapturedContext: false);

                if (created is null) { return CliExit.Refuse(verb: $"{Verb} start", what: $"--new-worktree {name}", why: refusal!); }
                worktree = created;
            }
            var answer = await runs.StartAsync(cancellationToken: cancellationToken, request: new AgentStartRequest(
                Cli: result.GetValue(option: cliOption)!,
                Effort: result.GetValue(option: effortOption),
                Extra: (result.GetValue(option: argOption) ?? []),
                Id: result.GetValue(option: nameOption),
                Model: result.GetValue(option: modelOption),
                Prompt: prompt,
                TimeoutMinutes: result.GetValue(option: timeoutOption),
                Worktree: worktree
            )).ConfigureAwait(continueOnCapturedContext: false);

            return await FinishAsync(answer: answer, cancellationToken: cancellationToken, json: result.GetValue(option: jsonOption), runs: runs, verb: "start", wait: result.GetValue(option: waitOption)).ConfigureAwait(continueOnCapturedContext: false);
        });
        return command;
    }
    private static Command Send(TimeProvider clock) {
        var idArgument = RunArgument();
        var (briefOption, promptOption) = PromptOptions();
        var timeoutOption = TimeoutOption();
        var waitOption = WaitOption();
        var jsonOption = CliOptions.Json(description: "Write the run's status as one JSON object.");
        var command = new Command(description: "Continue a run with another turn in the same CLI session, once its last turn has ended.", name: "send") { idArgument, briefOption, promptOption, timeoutOption, waitOption, jsonOption };

        CliOptions.Exclusive(command, briefOption, promptOption);
        command.Detail(detail: """
            Use: puck agents send <id> (--brief <file> | --prompt <text>) [--timeout <minutes>] [--wait] [--json]
            The CLI continues the session the run's turns have used (codex exec resume, agy --conversation,
            claude --resume), so the agent keeps what it already holds.
            Exit codes: 0 sent (with --wait: the turn succeeded); 1 with --wait, the turn ended without
            succeeding; 2 refused (no such run, its last turn still running, or no session to continue).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} send", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            if (ReadPrompt(brief: result.GetValue(option: briefOption), prompt: result.GetValue(option: promptOption), why: out var why) is not { } prompt) { return CliExit.Refuse(verb: $"{Verb} send", what: "the prompt", why: why); }
            var answer = await runs.SendAsync(cancellationToken: cancellationToken, id: result.GetValue(argument: idArgument)!, prompt: prompt, timeoutMinutes: result.GetValue(option: timeoutOption)).ConfigureAwait(continueOnCapturedContext: false);

            return await FinishAsync(answer: answer, cancellationToken: cancellationToken, json: result.GetValue(option: jsonOption), runs: runs, verb: "send", wait: result.GetValue(option: waitOption)).ConfigureAwait(continueOnCapturedContext: false);
        });
        return command;
    }
    private static Command Status(TimeProvider clock) {
        var idArgument = RunArgument();
        var jsonOption = CliOptions.Json(description: "Write the status as one JSON object.");
        var command = new Command(description: "Print a run's status: its state, what the agent last did and said, its usage, the commits its worktree gained, and its log files.", name: "status") { idArgument, jsonOption };

        command.Detail(detail: """
            Use: puck agents status <id> [--json]
            Exit codes: 0 printed; 2 refused (no such run).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            var id = result.GetValue(argument: idArgument)!;

            if ((Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) || (await runs.StatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) is not { } status)) {
                return CliExit.Refuse(verb: $"{Verb} status", what: id, why: "names no run.");
            }
            Print(json: result.GetValue(option: jsonOption), status: status);
            return CliExit.Success;
        });
        return command;
    }
    private static Command List(TimeProvider clock) {
        var runningOption = new Option<bool>(name: "--running") { Description = "List only runs whose latest turn is running." };
        var jsonOption = CliOptions.Json(description: "Write one JSON object per run.");
        var command = new Command(description: "List the runs every worktree of this repository has started, oldest first.", name: "list") { runningOption, jsonOption };

        command.Detail(detail: """
            Use: puck agents list [--running] [--json]
            Exit codes: 0 printed (an empty store prints nothing); 2 refused (not in a git repository).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} list", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            var json = result.GetValue(option: jsonOption);

            foreach (var status in await runs.ListAsync(cancellationToken: cancellationToken, running: result.GetValue(option: runningOption)).ConfigureAwait(continueOnCapturedContext: false)) {
                Console.Out.WriteLine(value: (json ? status.ToJsonString() : $"{status["id"]}  {status["cli"]}  {status["state"]}  turn {status["turn"]}  {status["worktree"]}{((status["activity"] is { } activity) ? $"  · {activity}" : string.Empty)}"));
            }
            return CliExit.Success;
        });
        return command;
    }
    private static Command Wait(TimeProvider clock) {
        var idArgument = RunArgument();
        var secondsOption = CliOptions.OptionalCount<int>(description: "Wait at most this many seconds; until the turn ends when unset.", minimum: 1, name: "--seconds");
        var jsonOption = CliOptions.Json(description: "Write the status as one JSON object.");
        var command = new Command(description: "Wait for a run's latest turn to end, then print its status.", name: "wait") { idArgument, secondsOption, jsonOption };

        command.Detail(detail: $"""
            Use: puck agents wait <id> [--seconds <n>] [--json]
            Exit codes: 0 the turn succeeded; 1 it ended without succeeding (failed, stopped, timed-out or
            lost); {StillRunning} it still runs when --seconds ran out; 2 refused (no such run).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} wait", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            var seconds = result.GetValue(option: secondsOption);
            var answer = await runs.WaitAsync(cancellationToken: cancellationToken, id: result.GetValue(argument: idArgument)!, timeout: ((seconds is { } bound) ? TimeSpan.FromSeconds(seconds: bound) : null)).ConfigureAwait(continueOnCapturedContext: false);

            if (answer.Status is not { } status) { return CliExit.Refuse(verb: $"{Verb} wait", what: result.GetValue(argument: idArgument)!, why: answer.Refusal!); }
            Print(json: result.GetValue(option: jsonOption), status: status);
            return ExitOf(status: status);
        });
        return command;
    }
    private static Command Stop(TimeProvider clock) {
        var idArgument = RunArgument();
        var jsonOption = CliOptions.Json(description: "Write the status as one JSON object.");
        var command = new Command(description: "Stop a run's running turn: record it stopped and end the agent's whole process tree.", name: "stop") { idArgument, jsonOption };

        command.Detail(detail: """
            Use: puck agents stop <id> [--json]
            Ends the CLI's process tree (builds and tools it started included) and the turn's supervisor. A run
            whose turn has already ended is left as it is. Its worktree, commits and logs are kept.
            Exit codes: 0 stopped (or already ended); 2 refused (no such run).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} stop", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            var answer = await runs.StopAsync(id: result.GetValue(argument: idArgument)!).ConfigureAwait(continueOnCapturedContext: false);

            if (answer.Status is not { } status) { return CliExit.Refuse(verb: $"{Verb} stop", what: result.GetValue(argument: idArgument)!, why: answer.Refusal!); }
            Print(json: result.GetValue(option: jsonOption), status: status);
            return CliExit.Success;
        });
        return command;
    }
    // The detached process that runs one turn; puck agents starts it, nobody else.
    private static Command Supervise(TimeProvider clock) {
        var idArgument = RunArgument();
        var turnOption = new Option<int>(name: "--turn") { Required = true };
        var storeOption = new Option<string>(name: "--store") { Required = true };
        var sessionOption = new Option<string?>(name: "--session");
        var timeoutOption = new Option<int?>(name: "--timeout");
        var command = new Command(description: "Run one turn of a run to its end (started by puck agents; not for direct use).", name: "supervise") { idArgument, turnOption, storeOption, sessionOption, timeoutOption };

        command.Hidden = true;
        command.SetAction(action: (result, _) => AgentSupervisor.RunAsync(
            clock: clock,
            id: result.GetValue(argument: idArgument)!,
            session: result.GetValue(option: sessionOption),
            store: new AgentRunStore(root: result.GetValue(option: storeOption)!),
            timeoutMinutes: result.GetValue(option: timeoutOption),
            turn: result.GetValue(option: turnOption)
        ));
        return command;
    }

    private static Argument<string> RunArgument() => new(name: "id") { Description = "The run's id (puck agents list names them)." };
    private static (Option<string?> Brief, Option<string?> Prompt) PromptOptions() => (
        new Option<string?>(name: "--brief") { Description = "A file holding the prompt; - reads it from standard input." },
        new Option<string?>(name: "--prompt") { Description = "The prompt itself." }
    );
    private static Option<int?> TimeoutOption() => CliOptions.OptionalCount<int>(description: "Stop the turn, with its whole process tree, after this many minutes; never when unset.", minimum: 1, name: "--timeout");
    private static Option<bool> WaitOption() => new(name: "--wait") { Description = "Keep this command running until the turn ends, then print its status; for a caller whose sandbox ends what a command leaves running." };
    private static AgentRuns? Runs(string checkout, TimeProvider clock) => ((AgentRunStore.Of(checkout: checkout) is { } store) ? new AgentRuns(clock: clock, store: store) : null);
    private static string? ReadPrompt(string? brief, string? prompt, out string why) {
        why = string.Empty;
        if (prompt is not null) { return prompt; }
        if (brief is null) { why = "give --brief <file> or --prompt <text>."; return null; }
        try {
            return ((brief == "-") ? Console.In.ReadToEnd() : File.ReadAllText(path: brief));
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            why = $"--brief {brief} cannot be read: {exception.Message}";
            return null;
        }
    }
    private static async Task<int> FinishAsync(AgentAnswer answer, AgentRuns runs, string verb, bool wait, bool json, CancellationToken cancellationToken) {
        if (answer.Status is not { } status) { return CliExit.Refuse(verb: $"{Verb} {verb}", what: "the run", why: answer.Refusal!); }
        if (!wait) {
            Print(json: json, status: status);
            return CliExit.Success;
        }
        var waited = await runs.WaitAsync(cancellationToken: cancellationToken, id: status["id"]!.GetValue<string>(), timeout: null).ConfigureAwait(continueOnCapturedContext: false);

        Print(json: json, status: (waited.Status ?? status));
        return ExitOf(status: (waited.Status ?? status));
    }
    private static int ExitOf(JsonObject status) => (status["state"]?.GetValue<string>() switch {
        "succeeded" => CliExit.Success,
        "running" => StillRunning,
        _ => CliExit.Failed,
    });
    private static void Print(JsonObject status, bool json) => Console.Out.WriteLine(value: (json ? status.ToJsonString(options: AgentRuns.JsonOptions) : AgentRuns.Describe(status: status)));

    // Creates a worktree of the repository under the main checkout's .claude/worktrees on a new branch, and sets it up.
    private static async Task<(string? Path, string? Refusal)> CreateWorktreeAsync(string checkout, string name, string? baseRef, CancellationToken cancellationToken) {
        if (!AgentRunStore.IsValidId(id: name)) { return (null, "is no worktree name: letters, digits, '-', '_' and '.', starting with a letter or digit."); }
        if (!CliGit.TryResolveMainCheckout(mainCheckout: out var main, repository: checkout)) { return (null, "the current directory is in no git repository."); }
        var path = Path.Combine(path1: main, path2: ".claude", path3: "worktrees", path4: name);

        if (Directory.Exists(path: path)) { return (null, $"{path} already exists; pass it as --worktree to work there."); }
        var add = await ChildProcess.RunAsync(arguments: ["-C", checkout, "worktree", "add", "-b", name, path, (baseRef ?? "HEAD")], cancellationToken: cancellationToken, fileName: "git", timeout: TimeSpan.FromMinutes(minutes: 5)).ConfigureAwait(continueOnCapturedContext: false);

        if (add.ExitCode != 0) { return (null, $"git worktree add exited {add.ExitCode}: {add.Stderr.Trim()}"); }
        var setup = await SetupCommand.RunAsync(cancellationToken: cancellationToken, check: false, root: path).ConfigureAwait(continueOnCapturedContext: false);

        return ((setup == CliExit.Success) ? (path, null) : (null, $"puck setup in {path} exited {setup}."));
    }
}
