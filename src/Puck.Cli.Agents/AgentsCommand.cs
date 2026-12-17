using System.CommandLine;
using System.Text.Json.Nodes;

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
        var command = new Command(description: "Find the coding-agent CLIs this machine has (Claude Code, Codex, Antigravity) and run them: start, wait on, continue, relay and stop runs any agent can read.", name: Verb) {
            Probe(),
            Start(clock: clock),
            Send(clock: clock),
            Status(clock: clock),
            List(clock: clock),
            Wait(clock: clock),
            Stop(clock: clock),
            Relay(clock: clock),
            Stats(clock: clock),
            Supervise(clock: clock),
        };

        command.Detail(detail: """
            Use: puck agents <probe|start|relay|send|status|list|wait|stop|stats> ...
            Relay hands the goal and worktree to a new run when the current turn ends. Send continues a session.
            A run is one coding agent working in one directory (usually its own worktree), turn by turn in one
            CLI session. puck agents starts each turn in a supervisor process of its own that outlives whoever
            started it, records the run under the main checkout's .claude/agents/<id>/ (shared by every
            worktree), and reads the CLI's own event stream back into one status: running, succeeded, failed,
            exhausted (provider refusal), stopped, timed-out or lost (supervisor gone with no end recorded).
            Succeeded means the CLI's own
            end-of-turn event reported success, not merely that it exited 0.
            An unset model or effort takes the repository's default (.agents/puck-agents.json, its family
            resolved to the newest listed model), else the CLI's configured default; nothing else picks a CLI,
            model, effort or permission mode, and each CLI runs under its own configuration for the worktree.
            The prompt always travels on the CLI's standard input, so a long brief meets no command-line limit.
            Inside a sandbox that ends a command's processes when it returns, use the Operator's puck_agent_*
            tools, whose server runs outside it, or pass --wait to keep the command alive for the turn.
            """);
        return command;
    }

    private static Command Probe() {
        var cliOption = new Option<string[]>(name: "--cli") { Description = "Read only these CLIs (claude, codex, agy); repeatable. Every CLI by default.", AllowMultipleArgumentsPerToken = true };
        var jsonOption = CliOptions.Json(description: "Write the report as one JSON object.");
        var command = new Command(description: "Report this machine for handing out work: each agent CLI (installed, version, signed in, models, repository default), the hardware and its load, and the runs going.", name: "probe") { cliOption, jsonOption };

        command.Detail(detail: """
            Use: puck agents probe [--cli <name>]... [--json]
            Reads everything live: each CLI by running its own version, sign-in and model reports
            (codex debug models, agy models; Claude Code lists no models: its --model takes
            an alias such as opus or sonnet, or a full name) and its resolved repository default
            (.agents/puck-agents.json), the machine's cores, memory, GPU memory, CPU load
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
        var modelOption = new Option<string?>(name: "--model") { Description = "The model to ask the CLI for; when unset, the repository's default (.agents/puck-agents.json, its family's newest model), else the CLI's configured default (puck agents probe shows both)." };
        var effortOption = new Option<string?>(name: "--effort") { Description = "The reasoning effort to ask the CLI for; when unset, the repository's default, else the CLI's configured default." };
        var nameOption = new Option<string?>(name: "--name") { Description = "The run's name; the CLI's name and the time when unset." };
        var timeoutOption = TimeoutOption();
        var cliArguments = CliArguments();
        var waitOption = WaitOption();
        var jsonOption = CliOptions.Json(description: "Write the run's status as one JSON object.");
        var command = new Command(description: "Start a run: one agent CLI working in one directory, its first turn launched in a supervisor that outlives this command.", name: "start") { cliOption, worktreeOption, newWorktreeOption, baseOption, briefOption, promptOption, modelOption, effortOption, nameOption, timeoutOption, waitOption, jsonOption, cliArguments };

        CliOptions.Exclusive(command, worktreeOption, newWorktreeOption);
        CliOptions.Exclusive(command, briefOption, promptOption);
        command.Detail(detail: """
            Use: puck agents start --cli <claude|codex|agy> [--worktree <dir> | --new-worktree <name> [--base <ref>]]
                   (--brief <file> | --prompt <text>) [--model <m>] [--effort <e>] [--name <id>] [--timeout-minutes <minutes>]
                   [--wait] [--json] [-- <cli arguments>...]
            Prints the run's id and status at once, or with --wait after its first turn ends (and, while it waits, a
            progress line on standard error every 30 seconds). Arguments after -- reach the CLI on every turn as
            given, option-shaped ones included.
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
                var (created, refusal) = await AgentWorktree.CreateAsync(baseRef: result.GetValue(option: baseOption), cancellationToken: cancellationToken, checkout: checkout, name: name).ConfigureAwait(continueOnCapturedContext: false);

                if (created is null) { return CliExit.Refuse(verb: $"{Verb} start", what: $"--new-worktree {name}", why: refusal!); }
                worktree = created;
            }
            var answer = await runs.StartAsync(cancellationToken: cancellationToken, request: new AgentStartRequest(
                Cli: result.GetValue(option: cliOption)!,
                Effort: result.GetValue(option: effortOption),
                Extra: (result.GetValue(argument: cliArguments) ?? []),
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
            Use: puck agents send <id> (--brief <file> | --prompt <text>) [--timeout-minutes <minutes>] [--wait] [--json]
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
                Console.Out.WriteLine(value: (json ? status.ToJsonString() : $"{status["id"]}  {status["cli"]}  {status["state"]}  turn {status["turn"]}{((status["quietMinutes"] is JsonValue quiet && (quiet.GetValue<double>() >= 1)) ? $"  quiet {quiet} min" : string.Empty)}  {status["worktree"]}{((status["activity"] is { } activity) ? $"  · {activity}" : string.Empty)}"));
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
            Exit codes: 0 the turn succeeded; 1 it ended without succeeding (failed, exhausted, stopped, timed-out or
            lost); {StillRunning} it still runs when --seconds ran out; 2 refused (no such run).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} wait", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            var seconds = result.GetValue(option: secondsOption);
            var answer = await runs.WaitAsync(cancellationToken: cancellationToken, id: result.GetValue(argument: idArgument)!, progress: Progress, timeout: ((seconds is { } bound) ? TimeSpan.FromSeconds(seconds: bound) : null)).ConfigureAwait(continueOnCapturedContext: false);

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
        var turnOption = CliOptions.Count(name: "--turn", description: "The one-based turn number.", minimum: 1);
        var storeOption = new Option<string>(name: "--store") { Description = "The run store's root directory.", Required = true };
        var sessionOption = new Option<string?>(name: "--session") { Description = "The CLI session to continue, if any." };
        var timeoutOption = TimeoutOption();
        var launchOption = new Option<bool>(name: "--launch") { Description = "Start and record the supervisor for this turn." };

        turnOption.Required = true;
        var command = new Command(description: "Run one turn of a run to its end (started by puck agents; not for direct use).", name: "supervise") { idArgument, turnOption, storeOption, sessionOption, timeoutOption, launchOption };

        command.Hidden = true;
        command.SetAction(action: (result, _) => {
            var id = result.GetValue(argument: idArgument)!;
            var store = new AgentRunStore(root: result.GetValue(option: storeOption)!);
            var turn = result.GetValue(option: turnOption);
            var session = result.GetValue(option: sessionOption);
            var minutes = result.GetValue(option: timeoutOption);

            return (result.GetValue(option: launchOption)
                ? Task.FromResult(result: AgentSupervisor.Launch(clock: clock, id: id, session: session, store: store, timeoutMinutes: minutes, turn: turn))
                : AgentSupervisor.RunAsync(clock: clock, id: id, session: session, store: store, timeoutMinutes: minutes, turn: turn));
        });
        return command;
    }

    private static Command Stats(TimeProvider clock) {
        var runsOption = new Option<bool>(name: "--runs") { Description = "List each run after the totals." };
        var jsonOption = CliOptions.Json(description: "Write the report as one JSON object.");
        var command = new Command(description: "Report what the runs did, by CLI, model and effort: how they ended, their time and tokens, what they changed, and how much the run that took over after them changed.", name: "stats") { runsOption, jsonOption };

        command.Detail(detail: """
            Use: puck agents stats [--runs] [--json]
            Reads every run in the store. Each run is counted under the model its CLI's stream reported running
            (Claude Code's and Antigravity's do; Codex's does not), else the one it was asked for, else default;
            and under the effort it was asked for, or default. Tokens are the CLI's own counts, cache reads included. A run's changes are the commits and lines
            from its start to the start of the next run in its worktree (or its head); "taken over after" counts
            the runs some later run in the same worktree followed, and how many lines that later run changed; a
            converged leg is a relay leg that ended succeeded without a commit. It recommends nothing and reads no
            quota.
            Exit codes: 0 printed; 2 refused (not in a git repository).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} stats", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            var report = await runs.StatsAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

            Console.Out.WriteLine(value: (result.GetValue(option: jsonOption) ? report.ToJsonString(options: AgentRuns.JsonOptions) : AgentRuns.DescribeStats(report: report, runs: result.GetValue(option: runsOption))));
            return CliExit.Success;
        });
        return command;
    }
    private static Command Relay(TimeProvider clock) {
        var idArgument = RunArgument();
        var cliOption = new Option<string>(name: "--cli") { Description = "The CLI that takes the work over: claude, codex or agy.", Required = true };
        var modelOption = new Option<string?>(name: "--model") { Description = "The model to ask the next leg's CLI for; when unset, the repository's default, else the CLI's configured default." };
        var effortOption = new Option<string?>(name: "--effort") { Description = "The reasoning effort to ask the next leg's CLI for; when unset, the repository's default, else the CLI's configured default." };
        var nameOption = new Option<string?>(name: "--name") { Description = "The next leg's run name; this run's name and the CLI's when unset." };
        var (briefOption, promptOption) = PromptOptions(what: "A note added to the baton");
        var timeoutOption = TimeoutOption();
        var thenOption = new Option<string[]>(name: "--then") { Description = "A further leg, cli[:model[:effort]], after the next one. Repeat in order. A successful leg needs a commit to advance the plan.", AllowMultipleArgumentsPerToken = false };
        var cycleOption = new Option<bool>(name: "--cycle") { Description = "Repeat the next leg and every --then until the plan is held. Requires --max-legs." };
        var maxLegsOption = CliOptions.OptionalCount<int>(description: "The most legs the relay runs, its first included.", minimum: 2, name: "--max-legs");
        var cliArguments = CliArguments();
        var waitOption = new Option<bool>(name: "--wait") { Description = "Keep this command running until the next leg has started and its first turn ended, then print its status." };
        var jsonOption = CliOptions.Json(description: "Write the status as one JSON object.");
        var command = new Command(description: "Hand a run's work to another CLI as the next leg of a relay: when its turn ends, the next leg takes over the same worktree and carries the work on.", name: "relay") { idArgument, cliOption, modelOption, effortOption, nameOption, briefOption, promptOption, timeoutOption, thenOption, cycleOption, maxLegsOption, waitOption, jsonOption, cliArguments };

        CliOptions.Exclusive(command, briefOption, promptOption);
        command.Detail(detail: """
            Use: puck agents relay <id> --cli <claude|codex|agy> [--model <m>] [--effort <e>] [--name <next>]
                   [--brief <file> | --prompt <note>] [--timeout-minutes <minutes>] [--then <cli[:model[:effort]]>]...
                   [--cycle --max-legs <n>] [--wait] [--json] [-- <cli arguments>...]
            A relay passes the work itself, not a review of it: the next leg starts in the same worktree, on the
            same branch, from a baton built from the run store (the relay's goal, which is its first leg's first
            prompt; the previous leg's hand-off; the commits so far; and the note given here). It fixes what it
            judges wrong and carries the work on. A leg that changes nothing ends the relay: its status reports
            relay.converged. Asked while the run's turn is running, the relay waits for that turn to end (its
            supervisor starts the next leg), so two agents never work in the worktree at once; asked after,
            the next leg starts at once regardless of the outcome. A run takes one successor. A held request
            can be replaced. A stopped turn leaves a queued request unfired.
            A failed or timed-out turn holds a queued relay even if it committed. An exhausted turn (the
            provider refused the account) passes unfinished work to a different CLI and holds for the same CLI.
            Each --then follows a successful leg only if it committed. A zero count holds the plan as converged,
            an unavailable count as unknown-commits. --cycle repeats the legs up to --max-legs. Every plan leg
            gets the note and timeout. Arguments after -- reach the next leg only. The baton tells each leg
            its run's name and what its CLI's environment needs.
            Exit codes: 0 relayed (with --wait: the next leg's first turn succeeded); 1 with --wait, it ended
            without succeeding; 2 refused (no such run, an unknown or missing CLI, a relay already asked, or a
            run already named --name).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            if (Runs(checkout: Environment.CurrentDirectory, clock: clock) is not { } runs) { return CliExit.Refuse(verb: $"{Verb} relay", what: Environment.CurrentDirectory, why: "is in no git repository, so there is no run store."); }
            var id = result.GetValue(argument: idArgument)!;
            string? note = null;

            if ((result.GetValue(option: briefOption) is not null) || (result.GetValue(option: promptOption) is not null)) {
                if (ReadPrompt(brief: result.GetValue(option: briefOption), prompt: result.GetValue(option: promptOption), why: out var why) is not { } read) { return CliExit.Refuse(verb: $"{Verb} relay", what: "the note", why: why); }
                note = read;
            }
            List<AgentLegSpec> then = [];

            foreach (var leg in (result.GetValue(option: thenOption) ?? [])) {
                if (AgentLegSpec.Parse(text: leg) is not { } spec) { return CliExit.Refuse(verb: $"{Verb} relay", what: $"--then {leg}", why: $"names no CLI; one of {string.Join(separator: ", ", values: AgentCli.All.Select(selector: static cli => cli.Name))}."); }
                then.Add(item: spec);
            }
            var answer = await runs.RelayAsync(cancellationToken: cancellationToken, id: id, request: new AgentRelayRequest(
                Cli: result.GetValue(option: cliOption)!,
                Effort: result.GetValue(option: effortOption),
                Extra: (result.GetValue(argument: cliArguments) ?? []),
                Id: result.GetValue(option: nameOption),
                Model: result.GetValue(option: modelOption),
                Cycle: result.GetValue(option: cycleOption),
                MaxLegs: result.GetValue(option: maxLegsOption),
                Note: note,
                Then: then,
                TimeoutMinutes: result.GetValue(option: timeoutOption)
            )).ConfigureAwait(continueOnCapturedContext: false);

            if (answer.Status is not { } status) { return CliExit.Refuse(verb: $"{Verb} relay", what: id, why: answer.Refusal!); }
            if (!result.GetValue(option: waitOption)) {
                Print(json: result.GetValue(option: jsonOption), status: status);
                return CliExit.Success;
            }
            // The next leg starts when this run's turn ends: wait for that, then for the next leg's turn.
            await runs.WaitAsync(cancellationToken: cancellationToken, id: id, progress: Progress, timeout: null).ConfigureAwait(continueOnCapturedContext: false);
            var next = runs.Store.Relay(id: id)?.Next;

            for (var tries = 0; (next is not null) && (runs.Store.LastTurn(id: next) == 0) && (tries < 60) && !cancellationToken.IsCancellationRequested; tries++) {
                if (runs.Store.RelayHold(id: id) is not null) { break; }
                await Task.Delay(cancellationToken: cancellationToken, delay: TimeSpan.FromSeconds(seconds: 2), timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false);
            }
            if ((next is null) || (runs.Store.LastTurn(id: next) == 0) || (runs.Store.Run(id: next)?.RelayOf != status["id"]!.GetValue<string>())) {
                Print(json: result.GetValue(option: jsonOption), status: (await runs.StatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) ?? status));
                return CliExit.Failed;
            }
            return await FinishAsync(answer: new AgentAnswer(Refusal: null, Status: (await runs.StatusAsync(cancellationToken: cancellationToken, id: next).ConfigureAwait(continueOnCapturedContext: false))), cancellationToken: cancellationToken, json: result.GetValue(option: jsonOption), runs: runs, verb: "relay", wait: true).ConfigureAwait(continueOnCapturedContext: false);
        });
        return command;
    }
    // A waiting command's progress, on standard error so a JSON reader of standard output never sees it.
    private static void Progress(string line) => Console.Error.WriteLine(value: line);
    // The arguments after --, passed to the CLI on every turn as given.
    private static CliForwardedArgument CliArguments() => new(name: "cli-arguments") { AfterSeparator = true, Arity = ArgumentArity.ZeroOrMore, DefaultValueFactory = static _ => [], Description = "Arguments after -- that reach the CLI on every turn, as given." };
    private static Argument<string> RunArgument() => new(name: "id") { Description = "The run's id (puck agents list names them)." };
    private static (Option<string?> Brief, Option<string?> Prompt) PromptOptions(string what = "The prompt") => (
        new Option<string?>(name: "--brief") { Description = $"A file holding {char.ToLowerInvariant(c: what[0])}{what[1..]}; - reads it from standard input." },
        new Option<string?>(name: "--prompt") { Description = $"{what} itself." }
    );
    private static Option<int?> TimeoutOption() => CliOptions.OptionalCount<int>(description: "Stop the turn and its process tree after this many minutes. By default the turn has no limit. Its status reports quietMinutes for the caller to judge.", maximum: (int)((uint.MaxValue - 1L) / 60_000), minimum: 1, name: "--timeout-minutes");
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
        var waited = await runs.WaitAsync(cancellationToken: cancellationToken, id: status["id"]!.GetValue<string>(), progress: Progress, timeout: null).ConfigureAwait(continueOnCapturedContext: false);

        Print(json: json, status: (waited.Status ?? status));
        return ExitOf(status: (waited.Status ?? status));
    }
    private static int ExitOf(JsonObject status) => (status["state"]?.GetValue<string>() switch {
        "succeeded" => CliExit.Success,
        "running" => StillRunning,
        _ => CliExit.Failed,
    });
    private static void Print(JsonObject status, bool json) => Console.Out.WriteLine(value: (json ? status.ToJsonString(options: AgentRuns.JsonOptions) : AgentRuns.Describe(status: status)));
}
