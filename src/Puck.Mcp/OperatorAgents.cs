using System.Text.Json;

using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Puck.Mcp;

/// <summary>One coding-agent turn to start in an existing directory or a new worktree.</summary>
public sealed record OperatorAgentStart(
    string Cli,
    string Prompt,
    string? Worktree,
    string? NewWorktree,
    string? Base,
    string? Model,
    string? Effort,
    string? Name,
    int? TimeoutMinutes,
    IReadOnlyList<string> Args
);

/// <summary>The next run to take over a worktree and its goal, and the plan of legs after it: <c>Then</c> holds
/// <c>cli[:model[:effort]]</c> legs. A successful leg must commit to advance. <c>Cycle</c> repeats them, bounded
/// by <c>MaxLegs</c>.</summary>
public sealed record OperatorAgentRelay(
    string Cli,
    string? Model,
    string? Effort,
    string? Name,
    string? Note,
    int? TimeoutMinutes,
    IReadOnlyList<string> Args,
    IReadOnlyList<string> Then,
    bool Cycle,
    int? MaxLegs
);

/// <summary>The shared service's structured answer and its description, or a refusal in Text when Data is null.</summary>
public sealed record OperatorAgentAnswer(JsonElement? Data, string Text);

/// <summary>The output schemas of the agent tools, exported by the CLI from the records it answers with, so a tool's
/// advertised schema and its answers come from one definition.</summary>
/// <param name="Status">A run's status: what start, relay, status, wait, send and stop answer.</param>
/// <param name="Probe">What <c>puck_agents</c> answers.</param>
/// <param name="Stats">What <c>puck_agent_stats</c> answers.</param>
public sealed record OperatorAgentSchemas(JsonElement Status, JsonElement Probe, JsonElement Stats);

/// <summary>Checkout operations supplied by the CLI, with the schemas of what they answer. The adapter holds no runs or
/// process handles.</summary>
public sealed record OperatorAgents(
    OperatorAgentSchemas Schemas,
    Func<IReadOnlyList<string>, CancellationToken, Task<OperatorAgentAnswer>> Probe,
    Func<OperatorAgentStart, CancellationToken, Task<OperatorAgentAnswer>> Start,
    Func<string, OperatorAgentRelay, CancellationToken, Task<OperatorAgentAnswer>> Relay,
    Func<string, CancellationToken, Task<OperatorAgentAnswer>> Status,
    Func<CancellationToken, Task<OperatorAgentAnswer>> Stats,
    Func<string, TimeSpan, CancellationToken, Task<OperatorAgentAnswer>> Wait,
    Func<string, string, int?, CancellationToken, Task<OperatorAgentAnswer>> Send,
    Func<string, CancellationToken, Task<OperatorAgentAnswer>> Stop
) {
    internal const string Lifetime =
        "Agent runs outlive the client, adapter and updates. Any process in this repository can read or drive them by id across sessions and worktrees.";
    private const int DefaultWaitMilliseconds = 20_000;
    private static readonly McpParameter Cli = McpParameter.Text(name: "cli", description: "Coding CLI (claude, codex or agy).", required: true);
    private static readonly McpParameter Model = McpParameter.Text(
        name: "model",
        description: "Model name. When omitted, takes the repository's default (.agents/puck-agents.json, its family's newest model), else the CLI's configured model."
    );
    private static readonly McpParameter Effort = McpParameter.Text(
        name: "effort",
        description: "Reasoning effort. When omitted, takes the repository's default (.agents/puck-agents.json), else the CLI's configured effort."
    );
    private static readonly McpParameter Args = Strings(
        name: "args",
        description: "Arguments after -- in puck agents, one string per argument. Passed verbatim on every turn of the new run, including options. Omit the separator."
    );
    private static readonly McpParameter Id = McpParameter.Text(name: "id", description: "Run id from puck_agents or puck_agent_start.", required: true);
    private static readonly McpParameter Prompt = McpParameter.Text(name: "prompt", description: "The turn's prompt, delivered on standard input.", required: true);
    private static readonly McpParameter TimeoutMinutes = McpParameter.Integer(
        name: "timeoutMinutes",
        description: "Stop the turn and its process tree after this many minutes. Applies to each leg of a relay plan. Omit for no limit. Status reports quietMinutes for the caller to judge.",
        minimum: 1,
        maximum: ((uint.MaxValue - 1L) / 60_000)
    );

    private static McpParameter Strings(string name, string description) => McpParameter.Shaped(
        name: name,
        schema: $$"""{"type":"array","items":{"type":"string"},"description":"{{description}}"}""",
        admits: static value => ((value.ValueKind == JsonValueKind.Array) && value.EnumerateArray().All(predicate: static item => (item.ValueKind == JsonValueKind.String)))
    );
    private static string[] Strings(McpArguments read, string name) => (read.Value(name: name) is { } items) ? [.. items.EnumerateArray().Select(selector: static item => item.GetString()!)] : [];

    // A tool: what it reads, whether it changes anything or hands control to another CLI, which of the CLI's schemas its
    // answer follows, and the operation it calls.
    private sealed record Operation(
        string Name,
        string Title,
        string Description,
        McpInput Input,
        bool ReadOnly,
        bool OpenWorld,
        Func<OperatorAgentSchemas, JsonElement> Output,
        Func<OperatorAgents, McpArguments, CancellationToken, Task<OperatorAgentAnswer>> Invoke
    );
    private static JsonElement StatusSchema(OperatorAgentSchemas schemas) => schemas.Status;
    private static readonly Operation[] Operations = [
        new("puck_agents", "List coding agents and runs", "Probe this machine's coding CLIs, repository defaults, models, hardware and load. runs.all lists every run's brief status.", new(
            Strings(name: "clis", description: "Only probe these CLIs (claude, codex, agy). Omitted or empty probes all. Does not filter runs.")
        ), true, true, static schemas => schemas.Probe, static (agents, read, token) => agents.Probe(Strings(read: read, name: "clis"), token)),
        new("puck_agent_start", "Start a coding agent",
            "Start a coding agent and return its id and status immediately. Use puck_agent_wait for progress. If the outcome is " +
            "unknown, check puck_agents before retrying.",
            new(
            Cli, Prompt,
            McpParameter.Text(name: "worktree", description: "Existing directory, absolute or relative to the adapter checkout (the default). Excludes newWorktree."),
            McpParameter.Text(name: "newWorktree", description: "Create and set up this branch and worktree under the main checkout's .claude/worktrees."),
            McpParameter.Text(name: "base", description: "Starting ref for newWorktree. Defaults to the adapter checkout's HEAD."),
            Model, Effort,
            McpParameter.Text(name: "name", description: "Unique run id. Defaults to the CLI name and time."),
            TimeoutMinutes, Args
        ), false, true, StatusSchema, static (agents, read, token) => agents.Start(new OperatorAgentStart(
            Cli: read.Text(name: "cli")!, Prompt: read.Text(name: "prompt")!, Worktree: read.Text(name: "worktree"),
            NewWorktree: read.Text(name: "newWorktree"), Base: read.Text(name: "base"), Model: read.Text(name: "model"),
            Effort: read.Text(name: "effort"), Name: read.Text(name: "name"), TimeoutMinutes: (int?)read.Integer(name: "timeoutMinutes"),
            Args: Strings(read: read, name: "args")
        ), token)),
        new("puck_agent_relay", "Relay an agent run",
            "Hand the work to one successor in the same worktree. A queued relay holds when the turn fails, times out, is stopped or " +
            "is lost. An exhausted turn hands off only to a different CLI. A new request after the turn ends fires immediately " +
            "regardless of outcome and can replace a held request. Returns the source run's status and relay chain. If the outcome is " +
            "unknown, check puck_agent_status before retrying.",
            new(
            Id, Cli, Model, Effort,
            McpParameter.Text(name: "name", description: "Unique next run id. Defaults to a name derived from this run and the next CLI."),
            McpParameter.Text(name: "note", description: "Add a note to the goal, previous hand-off and commits in each plan leg's prompt."),
            TimeoutMinutes, Args,
            Strings(name: "then", description: "Further legs after the next one, in order, each cli[:model[:effort]]. A successful leg needs a commit to advance the plan."),
            McpParameter.Flag(name: "cycle", description: "Repeat the next leg and every then leg until the plan is held. Requires maxLegs."),
            McpParameter.Integer(name: "maxLegs", description: "The most legs the relay runs, its first included.", minimum: 2, maximum: int.MaxValue)
        ), false, true, StatusSchema, static (agents, read, token) => agents.Relay(read.Text(name: "id")!, new OperatorAgentRelay(
            Cli: read.Text(name: "cli")!, Model: read.Text(name: "model"), Effort: read.Text(name: "effort"),
            Name: read.Text(name: "name"), Note: read.Text(name: "note"), TimeoutMinutes: (int?)read.Integer(name: "timeoutMinutes"),
            Args: Strings(read: read, name: "args"), Then: Strings(read: read, name: "then"), Cycle: read.Flag(name: "cycle"),
            MaxLegs: (int?)read.Integer(name: "maxLegs")
        ), token)),
        new("puck_agent_status", "Read agent status",
            "Read the latest turn's state, quietMinutes, message, usage, commits, relay chain and log paths.",
            new(Id), true, false, StatusSchema,
            static (agents, read, token) => agents.Status(read.Text(name: "id")!, token)),
        new("puck_agent_stats", "Report agent run outcomes",
            "Report what every run in the store did, by CLI, model and effort: how runs ended, time, tokens, commits and lines " +
            "changed, what the run that took over after them changed, and converged relay legs. Runs that shared a worktree at once " +
            "are left out of change totals. It recommends nothing.",
            new(), true, false, static schemas => schemas.Stats,
            static (agents, _, token) => agents.Stats(token)),
        new("puck_agent_wait", "Wait for an agent turn", "Wait for the latest turn to end. If state is running, call again with the same id.", new(
            Id, McpParameter.Integer(
                name: "timeoutMs",
                description: "How long this call waits in milliseconds. Expiry leaves the agent running.",
                minimum: 1,
                maximum: OperatorWorlds.MaxWaitMilliseconds,
                @default: DefaultWaitMilliseconds
            )
        ), true, false, StatusSchema, static (agents, read, token) => agents.Wait(
            read.Text(name: "id")!,
            TimeSpan.FromMilliseconds(milliseconds: (read.Integer(name: "timeoutMs") ?? DefaultWaitMilliseconds)),
            token
        )),
        new("puck_agent_send", "Continue an agent run",
            "Continue an ended turn's CLI session with another prompt. Settles any queued hand-off first and requires " +
            "an idle relay. If the outcome is unknown, check puck_agent_status before retrying.",
            new(Id, Prompt, TimeoutMinutes), false, true, StatusSchema,
            static (agents, read, token) => agents.Send(read.Text(name: "id")!, read.Text(name: "prompt")!, (int?)read.Integer(name: "timeoutMinutes"), token)),
        new("puck_agent_stop", "Stop an agent turn",
            "Stop the current turn and its process tree. A relay queued on it holds as stopped and can be asked again. Keeps the " +
            "worktree, commits and logs.",
            new(Id), false, false, StatusSchema,
            static (agents, read, token) => agents.Stop(read.Text(name: "id")!, token)),
    ];

    internal IEnumerable<Tool> Tools() => Operations.Select(selector: operation => new Tool {
        Name = operation.Name,
        Title = operation.Title,
        Description = $"{operation.Description} {Lifetime}",
        InputSchema = operation.Input.Schema,
        OutputSchema = McpOutput.Schema(schema: operation.Output(arg: Schemas)),
        Annotations = new() {
            ReadOnlyHint = operation.ReadOnly,
            IdempotentHint = operation.ReadOnly,
            DestructiveHint = !operation.ReadOnly,
            // Probe runs the CLIs' own reports. Start, relay and send hand control to another CLI.
            OpenWorldHint = operation.OpenWorld,
        },
    });

    internal async Task<CallToolResult> CallAsync(CallToolRequestParams parameters, CancellationToken token) {
        var operation = Array.Find(array: Operations, match: candidate => (candidate.Name == parameters.Name));

        if (operation is null) { throw new McpProtocolException(errorCode: McpErrorCode.InvalidParams, message: "Unknown tool."); }
        if (!operation.Input.TryRead(arguments: parameters.Arguments, read: out var read, invalid: out var invalid)) {
            return OperatorMcpServer.Refused(message: $"Invalid argument: {invalid}.");
        }
        if ((read.Text(name: "worktree") is not null) && (read.Text(name: "newWorktree") is not null)) {
            return OperatorMcpServer.Refused(message: "Invalid argument: worktree and newWorktree are mutually exclusive.");
        }
        if ((read.Text(name: "base") is not null) && (read.Text(name: "newWorktree") is null)) {
            return OperatorMcpServer.Refused(message: "Invalid argument: base requires newWorktree.");
        }
        var answer = await operation.Invoke(this, read, token).ConfigureAwait(continueOnCapturedContext: false);

        if (answer.Data is null) { return OperatorMcpServer.Refused(message: answer.Text); }
        return new() { Content = [new TextContentBlock { Text = answer.Text }], IsError = false, StructuredContent = answer.Data };
    }
}
