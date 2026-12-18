using System.CommandLine;

namespace Puck.Cli.Agents;

/// <summary><c>puck agents</c>: the coding-agent CLIs this machine has, and runs of them. Any agent (Claude Code, Codex,
/// Antigravity) hands work to another through it, or through the Operator's <c>puck_agent_*</c> tools that share
/// <see cref="AgentRuns"/>.</summary>
public static class AgentsCommand {
    /// <summary>The exit code of a wait that ended while the turn still runs.</summary>
    public const int StillRunning = 3;
    private const string Verb = "agents";
    private const string ReceiptJson = "Write the receipt, or with --wait the status, as one JSON object.";
    private const string StatusJson = "Write the status as one JSON object.";

    /// <summary>Creates <c>puck agents</c>.</summary>
    /// <param name="clock">The CLI host's clock, which every run, wait and age runs on.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock) => Create(clock: clock, checkout: null);
    /// <summary>Creates <c>puck agents</c> bound to <paramref name="checkout"/>, or the working directory when
    /// <see langword="null"/>.</summary>
    /// <param name="clock">The CLI host's clock, which every run, wait and age runs on.</param>
    /// <param name="checkout">The checkout directory, or <see langword="null"/> for <see cref="Environment.CurrentDirectory"/>.</param>
    /// <returns>The command.</returns>
    public static Command Create(TimeProvider clock, string? checkout) {
        var command = new Command(
            description: "Find the coding-agent CLIs this machine has (Claude Code, Codex, Antigravity) and run them: start, wait on, continue, relay and stop runs any agent can read.",
            name: Verb
        ) {
            Probe(checkout: checkout, clock: clock),
            Start(checkout: checkout, clock: clock),
            Send(checkout: checkout, clock: clock),
            Status(checkout: checkout, clock: clock),
            List(checkout: checkout, clock: clock),
            Wait(checkout: checkout, clock: clock),
            Stop(checkout: checkout, clock: clock),
            Relay(checkout: checkout, clock: clock),
            Stats(checkout: checkout, clock: clock),
            Prune(checkout: checkout, clock: clock),
            Supervise(clock: clock),
        };

        command.Detail(detail: """
            Use: puck agents <probe|start|relay|send|status|list|wait|stop|stats|prune> ...
            Relay hands the goal and worktree to a new run when the current turn ends. Send continues a session.
            A run is one coding agent working in one directory (usually its own worktree), turn by turn in one
            CLI session. puck agents starts each turn in a supervisor process of its own that outlives whoever
            started it, records the run under the main checkout's .claude/agents/<id>/ (shared by every
            worktree), and reads the CLI's own event stream back into one status: running, succeeded, failed,
            exhausted (provider refusal), stopped, timed-out or lost (supervisor gone with no end recorded).
            Succeeded means the CLI's own end-of-turn event reported success, not merely that it exited 0.
            An unset model or effort takes the repository's default (.agents/puck-agents.json, its family
            resolved to the newest listed model), else the CLI's configured default; nothing else picks a CLI,
            model, effort or permission mode, and each CLI runs under its own configuration for the worktree.
            The prompt always travels on the CLI's standard input, so a long brief meets no command-line limit.
            Inside a sandbox that ends a command's processes when it returns, use the Operator's puck_agent_*
            tools, whose server runs outside it, or pass --wait to keep the command alive for the turn.
            """);
        return command;
    }

    private static Command Probe(TimeProvider clock, string? checkout) {
        var cliOption = new Option<string[]>(name: "--cli") {
            AllowMultipleArgumentsPerToken = true,
            Description = "Read only these CLIs (claude, codex, agy); repeatable. Every CLI by default.",
        };
        var modelsOption = new Option<bool>(name: "--models") { Description = "Also list each CLI's models." };
        var beforeOption = BeforeOption();
        var jsonOption = CliOptions.Json(description: "Write the report as one JSON object.");
        var command = new Command(
            description: "Report this machine for handing out work: each agent CLI (installed, version, signed in, repository default), the hardware and its load, and the runs going and lately ended.",
            name: "probe"
        ) { cliOption, modelsOption, beforeOption, jsonOption };

        command.Detail(detail: $"""
            Use: puck agents probe [--cli <name>]... [--models] [--json]
                 puck agents probe --before <id> [--json]
            Reads everything live: each CLI by running its own version and sign-in reports and its
            resolved repository default (.agents/puck-agents.json), the machine's cores, memory, GPU
            memory, CPU load and held leases, every running run, the {AgentRuns.RecentRuns} newest of the rest and how many
            are older. --before lists the next {AgentRuns.RecentRuns}, older than the run it names, and probes nothing else;
            puck agents list prints every run. --models adds the models codex debug models and agy models
            list; Claude Code lists none: its --model takes an alias such as opus or sonnet, or a full name.
            It decides nothing.
            Exit codes: 0 printed; 2 refused (an unknown --cli or --before run).
            """);
        command.SetAction(action: async (result, cancellationToken) => {
            List<AgentCli> clis = [];

            foreach (var name in (result.GetValue(option: cliOption) ?? [])) {
                if (AgentCli.Named(name: name) is not { } cli) { return CliExit.Refuse(verb: $"{Verb} probe", what: "--cli", why: AgentRefusals.UnknownCli(name: name)); }
                if (!clis.Contains(item: cli)) { clis.Add(item: cli); }
            }
            var workingDirectory = (checkout ?? Environment.CurrentDirectory);
            var runs = Runs(checkout: workingDirectory, clock: clock);
            var before = result.GetValue(option: beforeOption);

            try {
                if ((before is not null) && (runs?.Store.Run(id: before) is null)) { return CliExit.Refuse(verb: $"{Verb} probe", what: "--before", why: AgentRefusals.NoRun(id: before)); }
                var report = await AgentProbe.ReadAsync(
                    before: before,
                    cancellationToken: cancellationToken,
                    checkout: workingDirectory,
                    clis: ((clis.Count == 0) ? null : clis),
                    models: result.GetValue(option: modelsOption),
                    runs: runs
                ).ConfigureAwait(continueOnCapturedContext: false);

                Console.Out.WriteLine(value: (result.GetValue(option: jsonOption) ? AgentJson.Write(report: report) : AgentText.Describe(report: report)));
                return CliExit.Success;
            } catch (AgentStoreFormatException error) {
                return CliExit.Refuse(verb: $"{Verb} probe", what: CliPaths.ToDisplay(fullPath: error.Store), why: error.Message);
            }
        });
        return command;
    }
    private static Command Start(TimeProvider clock, string? checkout) {
        var cliOption = new Option<string>(name: "--cli") { Description = "The CLI: claude, codex or agy.", Required = true };
        var worktreeOption = new Option<string?>(name: "--worktree") { Description = "The directory the agent works in; the current directory by default." };
        var constraintsOption = new Option<string?>(name: "--constraints") { Description = "Current working constraints for every leg." };
        var obligationOption = new Option<string[]>(name: "--obligation") { Description = "Stable evidence id. Repeat for each obligation. Default: goal." };
        var newWorktreeOption = new Option<string?>(name: "--new-worktree") {
            Description = "Create a worktree of this name under the main checkout's .claude/worktrees, on a new branch of the same name, set it up (puck setup) and run the agent there.",
        };
        var baseOption = new Option<string?>(name: "--base") { Description = "With --new-worktree: the commit or branch it starts from; the current checkout's HEAD by default." };
        var (briefOption, promptOption) = PromptOptions();
        var (modelOption, effortOption) = ModelOptions(whose: "the CLI");
        var nameOption = new Option<string?>(name: "--name") { Description = "The run's name; the CLI's name and the time when unset." };
        var timeoutOption = TimeoutOption();
        var cliArguments = CliArguments();
        var waitOption = WaitOption();
        var jsonOption = CliOptions.Json(description: ReceiptJson);
        var command = new Command(
            description: "Start a run: one agent CLI working in one directory, its first turn launched in a supervisor that outlives this command.",
            name: "start"
        ) { constraintsOption, obligationOption, cliOption, worktreeOption, newWorktreeOption, baseOption, briefOption, promptOption, modelOption, effortOption, nameOption, timeoutOption, waitOption, jsonOption, cliArguments };

        CliOptions.Exclusive(command, worktreeOption, newWorktreeOption);
        CliOptions.Exclusive(command, briefOption, promptOption);
        command.Validators.Add(item: result => {
            if ((result.GetValue(option: baseOption) is not null) && (result.GetValue(option: newWorktreeOption) is null)) {
                result.AddError(errorMessage: "--base requires --new-worktree.");
            }
        });
        command.Detail(detail: """
            Use: puck agents start --cli <claude|codex|agy> [--worktree <dir> | --new-worktree <name> [--base <ref>]]
                   (--brief <file> | --prompt <text>) [--model <m>] [--effort <e>] [--name <id>] [--timeout-minutes <minutes>]
                   [--wait] [--json] [-- <cli arguments>...]
            Prints a receipt at once (the run's id, state, worktree and what to run next), or with --wait its full
            status after its first turn ends (and, while it waits, a progress line on standard error every 30 seconds). Arguments after -- reach the CLI on every turn as
            given, option-shaped ones included.
            Exit codes: 0 started (with --wait: the turn succeeded); 1 with --wait, the turn ended without
            succeeding; 2 refused (an unknown CLI, a CLI not installed, a missing worktree or prompt, a run
            name already taken).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "start", act: async (result, runs, cancellationToken) => {
            if (ReadPrompt(brief: result.GetValue(option: briefOption), prompt: result.GetValue(option: promptOption), why: out var why) is not { } prompt) {
                return CliExit.Refuse(verb: $"{Verb} start", what: "the prompt", why: why);
            }
            var cli = result.GetRequiredValue(option: cliOption);
            var name = result.GetValue(option: nameOption);
            var worktree = (result.GetValue(option: worktreeOption) ?? checkout ?? Environment.CurrentDirectory);

            if (result.GetValue(option: newWorktreeOption) is { } newWorktree) {
                if (runs.ValidateStart(cli: cli, id: name, prompt: prompt) is { } refused) {
                    return CliExit.Refuse(verb: $"{Verb} start", what: "the run", why: refused);
                }
                var (created, refusal) = await AgentWorktree.CreateAsync(
                    baseRef: result.GetValue(option: baseOption),
                    cancellationToken: cancellationToken,
                    checkout: (checkout ?? Environment.CurrentDirectory),
                    name: newWorktree
                ).ConfigureAwait(continueOnCapturedContext: false);

                if (created is null) { return CliExit.Refuse(verb: $"{Verb} start", what: $"--new-worktree {newWorktree}", why: (refusal ?? "it was not created.")); }
                worktree = created;
            }
            var answer = await runs.StartAsync(cancellationToken: cancellationToken, request: new AgentStartRequest(
                Constraints: result.GetValue(option: constraintsOption), Obligations: result.GetValue(option: obligationOption),
                Cli: cli,
                Effort: result.GetValue(option: effortOption),
                Extra: (result.GetValue(argument: cliArguments) ?? []),
                Id: name,
                Model: result.GetValue(option: modelOption),
                Prompt: prompt,
                TimeoutMinutes: result.GetValue(option: timeoutOption),
                Worktree: worktree
            )).ConfigureAwait(continueOnCapturedContext: false);

            return await FinishAsync(
                answer: answer,
                cancellationToken: cancellationToken,
                json: result.GetValue(option: jsonOption),
                runs: runs,
                verb: "start",
                wait: result.GetValue(option: waitOption)
            ).ConfigureAwait(continueOnCapturedContext: false);
        }));
        return command;
    }
    private static Command Send(TimeProvider clock, string? checkout) {
        var idArgument = RunArgument();
        var (briefOption, promptOption) = PromptOptions();
        var timeoutOption = TimeoutOption();
        var waitOption = WaitOption();
        var jsonOption = CliOptions.Json(description: ReceiptJson);
        var goalOption = new Option<string?>(name: "--goal") { Description = "Replace the shared goal for this and subsequent legs." };
        var constraintsOption = new Option<string?>(name: "--constraints") { Description = "Replace the shared constraints." };
        var command = new Command(
            description: "Steer the active turn or continue the same session.",
            name: "send"
        ) { goalOption, constraintsOption, idArgument, briefOption, promptOption, timeoutOption, waitOption, jsonOption };

        CliOptions.Exclusive(command, briefOption, promptOption);
        command.Detail(detail: """
            Use: puck agents send <id> (--brief <file> | --prompt <text>) [--timeout-minutes <minutes>] [--wait] [--json]
            The CLI continues the session the run's turns have used (codex exec resume, agy --conversation,
            claude --resume). Send settles a queued relay before resuming. A leg can resume only when
            the whole relay is idle. Prints a receipt, or with --wait the full status.
            Exit codes: 0 sent (with --wait: the turn succeeded); 1 with --wait, the turn ended without
            succeeding; 2 refused (no such run, missing worktree, busy relay, running turn, or no session to continue).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "send", act: async (result, runs, cancellationToken) => {
            if (ReadPrompt(brief: result.GetValue(option: briefOption), prompt: result.GetValue(option: promptOption), why: out var why) is not { } prompt) {
                return CliExit.Refuse(verb: $"{Verb} send", what: "the prompt", why: why);
            }
            var answer = await runs.SendAsync(
                goal: result.GetValue(option: goalOption), constraints: result.GetValue(option: constraintsOption),
                cancellationToken: cancellationToken,
                id: result.GetRequiredValue(argument: idArgument),
                prompt: prompt,
                timeoutMinutes: result.GetValue(option: timeoutOption)
            ).ConfigureAwait(continueOnCapturedContext: false);

            return await FinishAsync(
                answer: answer,
                cancellationToken: cancellationToken,
                json: result.GetValue(option: jsonOption),
                runs: runs,
                verb: "send",
                wait: result.GetValue(option: waitOption)
            ).ConfigureAwait(continueOnCapturedContext: false);
        }));
        return command;
    }
    private static Command Status(TimeProvider clock, string? checkout) {
        var idArgument = RunArgument();
        var jsonOption = CliOptions.Json(description: StatusJson);
        var command = new Command(
            description: "Print a run's status: its state, what the agent last did and said, its usage, the commits its worktree gained, and its log files.",
            name: "status"
        ) { idArgument, jsonOption };

        command.Detail(detail: """
            Use: puck agents status <id> [--json]
            Exit codes: 0 printed; 2 refused (no such run).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "status", act: async (result, runs, cancellationToken) => {
            var id = result.GetRequiredValue(argument: idArgument);

            if (await runs.StatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) is not { } status) {
                return CliExit.Refuse(verb: $"{Verb} status", what: id, why: AgentRefusals.NoRun(id: id));
            }
            Print(json: result.GetValue(option: jsonOption), status: status);
            return CliExit.Success;
        }));
        return command;
    }
    private static Command List(TimeProvider clock, string? checkout) {
        var runningOption = new Option<bool>(name: "--running") { Description = "List only runs whose latest turn is running." };
        var jsonOption = CliOptions.Json(description: "Write one JSON object per run.");
        var command = new Command(
            description: "List the runs every worktree of this repository has started, oldest first.",
            name: "list"
        ) { runningOption, jsonOption };

        command.Detail(detail: """
            Use: puck agents list [--running] [--json]
            Each run is listed by its brief status: no Git, relay or log paths, and its message clipped.
            Exit codes: 0 printed (an empty store prints nothing); 2 refused (not in a git repository).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "list", act: (result, runs, cancellationToken) => {
            var json = result.GetValue(option: jsonOption);

            foreach (var status in runs.List(cancellationToken: cancellationToken, running: result.GetValue(option: runningOption))) {
                Console.Out.WriteLine(value: (json ? AgentJson.Write(indented: false, status: status) : AgentText.Line(status: status)));
            }
            return Task.FromResult(result: CliExit.Success);
        }));
        return command;
    }
    private static Command Wait(TimeProvider clock, string? checkout) {
        var idArgument = RunArgument();
        var relayOption = new Option<bool>(name: "--relay") { Description = "Follow the entire relay from any leg until a hold, final turn, lost leg or missing successor." };
        var secondsOption = CliOptions.OptionalCount<int>(
            description: "Wait at most this many seconds. With no bound, wait until the turn ends.",
            maximum: (int)((uint.MaxValue - 1L) / 1000),
            minimum: 1,
            name: "--seconds"
        );
        var jsonOption = CliOptions.Json(description: StatusJson);
        var command = new Command(
            description: "Wait for a run's latest turn or its whole relay.",
            name: "wait"
        ) { idArgument, relayOption, secondsOption, jsonOption };

        command.Detail(detail: $"""
            Use: puck agents wait <id> [--relay] [--seconds <n>] [--json]
            --relay waits silently across hand-offs and returns the chain and reason. Repeat with any leg id.
            Exit codes for --relay: 0 succeeded, converged or max-legs, 1 needs attention, 2 no such relay, {StillRunning} pending.
            A single turn wait prints a progress line on standard error every 30 seconds.
            Exit codes: 0 the turn succeeded; 1 it ended without succeeding (failed, exhausted, stopped, timed-out or
            lost); {StillRunning} it still runs when --seconds ran out; 2 refused (no such run).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "wait", act: async (result, runs, cancellationToken) => {
            var id = result.GetRequiredValue(argument: idArgument);
            TimeSpan? timeout = ((result.GetValue(option: secondsOption) is { } seconds) ? TimeSpan.FromSeconds(seconds: seconds) : null);
            if (result.GetValue(option: relayOption)) {
                var relay = await runs.WaitRelayAsync(cancellationToken: cancellationToken, id: id, timeout: timeout).ConfigureAwait(continueOnCapturedContext: false);
                Console.Out.WriteLine(value: (result.GetValue(option: jsonOption) ? AgentJson.Write(relay: relay) : AgentText.Describe(relay: relay)));
                return relay.ExitCode;
            }
            var answer = await runs.WaitAsync(
                cancellationToken: cancellationToken,
                id: id,
                progress: Progress,
                timeout: timeout
            ).ConfigureAwait(continueOnCapturedContext: false);

            if (answer.Refused) { return CliExit.Refuse(verb: $"{Verb} wait", what: id, why: answer.Refusal); }
            Print(json: result.GetValue(option: jsonOption), status: answer.Status);
            return ExitOf(state: answer.Status.State);
        }));
        return command;
    }
    private static Command Stop(TimeProvider clock, string? checkout) {
        var idArgument = RunArgument();
        var jsonOption = CliOptions.Json(description: "Write the receipt as one JSON object.");
        var command = new Command(
            description: "Stop a run's running turn: record it stopped and end the agent's whole process tree.",
            name: "stop"
        ) { idArgument, jsonOption };

        command.Detail(detail: """
            Use: puck agents stop <id> [--json]
            Ends the CLI's process tree (builds and tools it started included) and the turn's supervisor. A run
            whose turn has already ended is left as it is. Its worktree, commits and logs are kept.
            If the caller cannot reach the processes, the supervisor checks for the stop every five seconds.
            Send and relay can refuse until cleanup finishes. Prints a receipt.
            Exit codes: 0 stopped (or already ended); 2 refused (no such run).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "stop", act: async (result, runs, cancellationToken) => {
            var id = result.GetRequiredValue(argument: idArgument);
            var answer = await runs.StopAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

            if (answer.Refused) { return CliExit.Refuse(verb: $"{Verb} stop", what: id, why: answer.Refusal); }
            PrintReceipt(json: result.GetValue(option: jsonOption), status: answer.Status);
            return CliExit.Success;
        }));
        return command;
    }
    private static Command Relay(TimeProvider clock, string? checkout) {
        var idArgument = RunArgument();
        var cliOption = new Option<string>(name: "--cli") { Description = "The CLI that takes the work over: claude, codex or agy.", Required = true };
        var (modelOption, effortOption) = ModelOptions(whose: "the next leg's CLI");
        var nameOption = new Option<string?>(name: "--name") { Description = "The next leg's run name; this run's name and the CLI's when unset." };
        var (briefOption, promptOption) = PromptOptions(what: "A note added to the baton");
        var timeoutOption = TimeoutOption();
        var thenOption = new Option<string[]>(name: "--then") {
            AllowMultipleArgumentsPerToken = false,
            Description = "A further leg, cli[:model[:effort]], after the next one. Repeat in order. A successful leg needs a commit to advance the plan.",
        };
        var cycleOption = new Option<bool>(name: "--cycle") { Description = "Repeat the next leg and every --then until the plan is held. Requires --max-legs." };
        var maxLegsOption = CliOptions.OptionalCount<int>(description: "The most legs the relay runs, its first included.", minimum: 2, name: "--max-legs");
        var cliArguments = CliArguments();
        var waitOption = new Option<bool>(name: "--wait") {
            Description = "Keep this command running until the next leg has started and its first turn ended, then print its status.",
        };
        var jsonOption = CliOptions.Json(description: ReceiptJson);
        var command = new Command(
            description: "Hand a run's work to another CLI as the next leg of a relay: when its turn ends, the next leg takes over the same worktree and carries the work on.",
            name: "relay"
        ) { idArgument, cliOption, modelOption, effortOption, nameOption, briefOption, promptOption, timeoutOption, thenOption, cycleOption, maxLegsOption, waitOption, jsonOption, cliArguments };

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
            can be replaced. A failed, timed-out, stopped or lost turn holds a queued relay even if it
            committed, as does a next leg refused before it starts (not-started). An exhausted turn (the
            provider refused the account) passes unfinished work to a different CLI and holds for the same CLI.
            Each --then follows a successful leg only if it committed. A zero count holds the plan as converged,
            an unavailable count as unknown-commits. --cycle repeats the legs up to --max-legs. Every plan leg
            gets the note and timeout. Arguments after -- reach the next leg only. The baton tells each leg
            its run's name and what its CLI's environment needs. Prints the source run's receipt, naming the
            next leg and whether it waits, or with --wait that leg's full status.
            Exit codes: 0 relayed (with --wait: the next leg's first turn succeeded); 1 with --wait, it ended
            without succeeding or never started; 2 refused (no such run, an unknown or missing CLI, a relay
            already asked, or a run already named --name).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "relay", act: async (result, runs, cancellationToken) => {
            var id = result.GetRequiredValue(argument: idArgument);
            string? note = null;

            if ((result.GetValue(option: briefOption) is not null) || (result.GetValue(option: promptOption) is not null)) {
                if (ReadPrompt(brief: result.GetValue(option: briefOption), prompt: result.GetValue(option: promptOption), why: out var why) is not { } read) {
                    return CliExit.Refuse(verb: $"{Verb} relay", what: "the note", why: why);
                }
                note = read;
            }
            if (!AgentLegSpec.TryParseAll(legs: out var then, texts: (result.GetValue(option: thenOption) ?? []), unknown: out var unknown)) {
                return CliExit.Refuse(verb: $"{Verb} relay", what: $"--then {unknown}", why: AgentRefusals.UnknownCli(name: (unknown ?? string.Empty)));
            }
            var answer = await runs.RelayAsync(cancellationToken: cancellationToken, id: id, request: new AgentRelayRequest(
                Cli: result.GetRequiredValue(option: cliOption),
                Cycle: result.GetValue(option: cycleOption),
                Effort: result.GetValue(option: effortOption),
                Extra: (result.GetValue(argument: cliArguments) ?? []),
                Id: result.GetValue(option: nameOption),
                MaxLegs: result.GetValue(option: maxLegsOption),
                Model: result.GetValue(option: modelOption),
                Note: note,
                Then: then,
                TimeoutMinutes: result.GetValue(option: timeoutOption)
            )).ConfigureAwait(continueOnCapturedContext: false);
            var json = result.GetValue(option: jsonOption);

            if (answer.Refused) { return CliExit.Refuse(verb: $"{Verb} relay", what: id, why: answer.Refusal); }
            if (!result.GetValue(option: waitOption)) {
                PrintReceipt(json: json, status: answer.Status);
                return CliExit.Success;
            }
            // The next leg starts when this run's turn ends: wait for that, then for the next leg's launch and its first
            // turn. A held relay starts no leg.
            await runs.WaitAsync(cancellationToken: cancellationToken, id: id, progress: Progress, timeout: null).ConfigureAwait(continueOnCapturedContext: false);
            if (await runs.NextLegAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) is not { } started) {
                Print(json: json, status: (await runs.StatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) ?? answer.Status));
                return CliExit.Failed;
            }
            return await FinishAsync(
                answer: AgentAnswer.Of(status: started),
                cancellationToken: cancellationToken,
                json: json,
                runs: runs,
                verb: "relay",
                wait: true
            ).ConfigureAwait(continueOnCapturedContext: false);
        }));
        return command;
    }
    private static Command Stats(TimeProvider clock, string? checkout) {
        var runsOption = new Option<bool>(name: "--runs") { Description = $"List runs instead of the totals, newest first, {AgentStatsReport.PageRuns} at a time." };
        var beforeOption = BeforeOption();
        var jsonOption = CliOptions.Json(description: "Write the report as one JSON object.");
        var command = new Command(
            description: "Report what the runs did, by CLI, model and effort: how they ended, their time and tokens, what they changed, and how much the run that took over after them changed.",
            name: "stats"
        ) { runsOption, beforeOption, jsonOption };

        command.Validators.Add(item: result => {
            if ((result.GetValue(option: beforeOption) is not null) && !result.GetValue(option: runsOption)) { result.AddError(errorMessage: "--before requires --runs."); }
        });
        command.Detail(detail: """
            Use: puck agents stats [--runs [--before <id>]] [--json]
            Reads every run in the store and prints the totals; --runs prints a page of the runs behind them
            instead, and --before the page older than the run it names. Each run is counted under the model its CLI's stream reported running
            (Claude Code's and Antigravity's do; Codex's does not), else the one it was asked for, else default;
            and under the effort it was asked for, or default. Tokens are the CLI's own counts in four classes:
            fresh input, cache writes, cache reads and output, which already includes reasoning. A class the
            CLI's stream does not report (Antigravity's cache writes) is unknown, never 0; a group sums the
            runs that report each class and counts those that reported no usage. Changes run from the starting
            commit to the recorded end commit, falling back to the next run's start in that worktree or HEAD.
            Count first-parent commits excluding merges and recorded fast-forwards, and net lines between imports.
            A range between two commits is counted once and kept.
            A turn's end keeps its range while the worktree and branch exist, so removing them erases nothing.
            Stats estimate a lost turn's end from its last heartbeat or, without one, its launch.
            Group totals exclude overlapping runs. The count of lines changed after a run excludes pairs where
            either run shared its worktree. A converged leg is a relay leg that succeeded without a commit.
            Exit codes: 0 printed; 2 refused (not in a git repository, or no run has the --before id).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "stats", act: async (result, runs, cancellationToken) => {
            var before = result.GetValue(option: beforeOption);

            if ((before is not null) && (runs.Store.Run(id: before) is null)) { return CliExit.Refuse(verb: $"{Verb} stats", what: "--before", why: AgentRefusals.NoRun(id: before)); }
            var report = await runs.StatsAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            var stats = (result.GetValue(option: runsOption) ? report.Page(before: before) : report.Summary());

            Console.Out.WriteLine(value: (result.GetValue(option: jsonOption) ? AgentJson.Write(stats: stats) : AgentText.Describe(stats: stats)));
            return CliExit.Success;
        }));
        return command;
    }
    private static Command Prune(TimeProvider clock, string? checkout) {
        var daysOption = CliOptions.Count<int>(
            description: "Remove the runs whose latest turn ended at least this many days ago.",
            maximum: TimeSpan.MaxValue.Days,
            minimum: 0,
            name: "--days"
        );
        var dryRunOption = new Option<bool>(name: "--dry-run") { Description = "Name the runs that would be removed and remove nothing." };
        var jsonOption = CliOptions.Json(description: "Write the report as one JSON object.");
        var command = new Command(
            description: "Remove ended runs from the run store: every record and log of the runs whose latest turn ended at least --days ago.",
            name: "prune"
        ) { daysOption, dryRunOption, jsonOption };

        daysOption.Required = true;
        command.Detail(detail: """
            Use: puck agents prune --days <n> [--dry-run] [--json]
            A chain with a leg still running or one that ended more recently is kept whole. A lost
            run's age counts from its last heartbeat or, without one, its latest turn's launch. Worktrees, branches and commits are left alone.
            Pruning needs exclusive access. If the store is busy, retry after the operation finishes.
            Exit codes: 0 pruned (or nothing to prune); 1 busy or a run could not be removed; 2 refused (not in a git
            repository).
            """);
        command.SetAction(action: WithRuns(checkout: checkout, clock: clock, verb: "prune", act: (result, runs, cancellationToken) => {
            var report = runs.Prune(age: TimeSpan.FromDays(days: result.GetValue(option: daysOption)), cancellationToken: cancellationToken, dryRun: result.GetValue(option: dryRunOption));

            Console.Out.WriteLine(value: (result.GetValue(option: jsonOption) ? AgentJson.Write(report: report) : AgentText.Describe(report: report)));
            return Task.FromResult(result: ((report.Failed.Count == 0) ? CliExit.Success : CliExit.Failed));
        }));
        return command;
    }
    // The detached process that runs one turn; puck agents starts it, nobody else.
    private static Command Supervise(TimeProvider clock) {
        var idArgument = RunArgument();
        var turnOption = CliOptions.Count(description: "The one-based turn number.", minimum: 1, name: "--turn");
        var storeOption = new Option<string>(name: "--store") { Description = "The run store's root directory.", Required = true };
        var launchOption = new Option<bool>(name: "--launch") { Description = "Start and record the supervisor for this turn." };
        var command = new Command(
            description: "Run one turn of a run to its end (started by puck agents; not for direct use).",
            name: "supervise"
        ) { idArgument, turnOption, storeOption, launchOption };

        turnOption.Required = true;
        command.Hidden = true;
        command.SetAction(action: (result, _) => {
            var id = result.GetRequiredValue(argument: idArgument);
            var store = new AgentRunStore(root: result.GetRequiredValue(option: storeOption));
            var turn = result.GetValue(option: turnOption);

            if (!result.GetValue(option: launchOption)) { AgentSupervisor.ContainSupervisor(); }
            return (result.GetValue(option: launchOption)
                ? Task.FromResult(result: AgentSupervisor.Launch(id: id, store: store, turn: turn))
                : AgentSupervisor.RunAsync(clock: clock, id: id, store: store, turn: turn));
        });
        return command;
    }

    // A verb's action on the checkout's runs; outside a repository there is no run store, and the verb refuses.
    private static Func<ParseResult, CancellationToken, Task<int>> WithRuns(string verb, TimeProvider clock, string? checkout, Func<ParseResult, AgentRuns, CancellationToken, Task<int>> act) =>
        async (result, cancellationToken) => {
            var workingDirectory = (checkout ?? Environment.CurrentDirectory);

            if (Runs(checkout: workingDirectory, clock: clock) is not { } runs) {
                return CliExit.Refuse(verb: $"{Verb} {verb}", what: workingDirectory, why: AgentRefusals.NoStore);
            }
            try {
                return await act(arg1: result, arg2: runs, arg3: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            } catch (AgentStoreFormatException error) {
                return CliExit.Refuse(verb: $"{Verb} {verb}", what: CliPaths.ToDisplay(fullPath: error.Store), why: error.Message);
            }
        };
    private static AgentRuns? Runs(string checkout, TimeProvider clock) => ((AgentRunStore.Of(checkout: checkout) is { } store) ? new AgentRuns(clock: clock, store: store) : null);
    // A waiting command's progress, on standard error so a JSON reader of standard output never sees it.
    private static void Progress(string line) => Console.Error.WriteLine(value: line);
    // The arguments after --, passed to the CLI on every turn as given.
    private static CliForwardedArgument CliArguments() => new(name: "cli-arguments") {
        AfterSeparator = true,
        Arity = ArgumentArity.ZeroOrMore,
        DefaultValueFactory = static _ => [],
        Description = "Arguments after -- that reach the CLI on every turn, as given.",
    };
    private static Option<string?> BeforeOption() => new(name: "--before") { Description = "List the runs older than this run id: the one a page names when more are older." };
    private static Argument<string> RunArgument() => new(name: "id") { Description = "The run's id (puck agents list names them)." };
    private static (Option<string?> Brief, Option<string?> Prompt) PromptOptions(string what = "The prompt") => (
        new Option<string?>(name: "--brief") { Description = $"A file holding {char.ToLowerInvariant(c: what[0])}{what[1..]}; - reads it from standard input." },
        new Option<string?>(name: "--prompt") { Description = $"{what} itself." }
    );
    private static (Option<string?> Model, Option<string?> Effort) ModelOptions(string whose) => (
        new Option<string?>(name: "--model") {
            Description = $"The model to ask {whose} for; when unset, the repository's default (.agents/puck-agents.json, its family's newest model), " +
                "else the CLI's configured default (puck agents probe shows both).",
        },
        new Option<string?>(name: "--effort") { Description = $"The reasoning effort to ask {whose} for; when unset, the repository's default, else the CLI's configured default." }
    );
    private static Option<int?> TimeoutOption() => CliOptions.OptionalCount<int>(
        description: "Stop the turn and its process tree after this many minutes, including prompt delivery. No limit by default. Status reports quietMinutes for the caller to judge.",
        maximum: (int)((uint.MaxValue - 1L) / 60_000),
        minimum: 1,
        name: "--timeout-minutes"
    );
    private static Option<bool> WaitOption() => new(name: "--wait") {
        Description = "Keep this command running until the turn ends, then print its status; for a caller whose sandbox ends what a command leaves running.",
    };
    private static string? ReadPrompt(string? brief, string? prompt, out string why) {
        why = string.Empty;
        if (prompt is not null) { return prompt; }
        if (brief is null) {
            why = "give --brief <file> or --prompt <text>.";
            return null;
        }
        try {
            return ((brief == "-") ? Console.In.ReadToEnd() : File.ReadAllText(path: brief));
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            why = $"--brief {brief} cannot be read: {exception.Message}";
            return null;
        }
    }
    private static async Task<int> FinishAsync(AgentAnswer answer, AgentRuns runs, string verb, bool wait, bool json, CancellationToken cancellationToken) {
        if (answer.Refused) { return CliExit.Refuse(verb: $"{Verb} {verb}", what: "the run", why: answer.Refusal); }
        if (!wait) {
            PrintReceipt(json: json, status: answer.Status);
            return CliExit.Success;
        }
        var waited = await runs.WaitAsync(cancellationToken: cancellationToken, id: answer.Status.Id, progress: Progress, timeout: null).ConfigureAwait(continueOnCapturedContext: false);
        var status = (waited.Status ?? answer.Status);

        Print(json: json, status: status);
        return ExitOf(state: status.State);
    }
    private static int ExitOf(AgentRunState state) => state switch {
        AgentRunState.Succeeded => CliExit.Success,
        AgentRunState.Stopped => 6,
        AgentRunState.ChecksFailed => 7,
        AgentRunState.Running => StillRunning,
        _ => CliExit.Failed,
    };
    // What an operation that does not wait answers: enough to find the run again and what to run next.
    private static void PrintReceipt(AgentStatus status, bool json) {
        var receipt = AgentRunBrief.Receipt(status: status, tools: false);

        Console.Out.WriteLine(value: (json ? AgentJson.Write(receipt: receipt) : AgentText.Describe(receipt: receipt)));
    }
    private static void Print(AgentStatus status, bool json) => Console.Out.WriteLine(value: (json ? AgentJson.Write(status: status) : AgentText.Describe(status: status)));
}
