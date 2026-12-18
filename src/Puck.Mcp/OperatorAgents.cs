using System.Text.Json;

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
    IReadOnlyList<string> Args,
    string? Constraints,
    IReadOnlyList<string> Obligations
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

/// <summary>The schemas of what the agent tools answer, exported by the CLI from the records it answers with, so a tool's
/// advertised schema and its answers come from one definition.</summary>
/// <param name="Receipt">What start, relay, send, stop and wait answer.</param>
/// <param name="Status">What <c>puck_agent_status</c> answers.</param>
/// <param name="Probe">What <c>puck_agents</c> answers.</param>
/// <param name="Stats">What <c>puck_agent_stats</c> answers.</param>
public sealed record OperatorAgentSchemas(JsonElement Receipt, JsonElement Status, JsonElement Probe, JsonElement Stats);

/// <summary>Checkout operations supplied by the CLI, with the schemas of what they answer. The adapter holds no runs or
/// process handles.</summary>
/// <param name="Schemas">The schemas of what the operations answer.</param>
/// <param name="Probe">Reads the CLIs named (every one for none), with their models when asked, and the runs; given a run
/// id, the runs older than it alone.</param>
/// <param name="Start">Starts a run.</param>
/// <param name="Relay">Hands a run's work to a successor.</param>
/// <param name="Status">Reads a run's full status.</param>
/// <param name="Stats">Reads the runs' totals, or a page of the runs, older than a run id when one is given.</param>
/// <param name="Wait">Waits for a run's turn.</param>
/// <param name="WaitRelay">Waits for a whole relay.</param>
/// <param name="Send">Continues a run.</param>
/// <param name="Stop">Stops a run's turn.</param>
public sealed record OperatorAgents(
    OperatorAgentSchemas Schemas,
    Func<IReadOnlyList<string>, bool, string?, CancellationToken, Task<OperatorAgentAnswer>> Probe,
    Func<OperatorAgentStart, CancellationToken, Task<OperatorAgentAnswer>> Start,
    Func<string, OperatorAgentRelay, CancellationToken, Task<OperatorAgentAnswer>> Relay,
    Func<string, CancellationToken, Task<OperatorAgentAnswer>> Status,
    Func<bool, string?, CancellationToken, Task<OperatorAgentAnswer>> Stats,
    Func<string, TimeSpan, CancellationToken, Task<OperatorAgentAnswer>> Wait,
    Func<string, CancellationToken, Task<OperatorAgentAnswer>> WaitRelay,
    Func<string, string, int?, string?, string?, CancellationToken, Task<OperatorAgentAnswer>> Send,
    Func<string, CancellationToken, Task<OperatorAgentAnswer>> Stop
) {
    private const int DefaultWaitMilliseconds = 20_000;
    // How an error is read. A call that was refused says so first; any other error (a worker lost mid-call, a failure
    // after the run was recorded) leaves the caller to look before it acts again.
    private const string Uncertain = " An error that does not begin with Refused or Invalid argument leaves the outcome unknown: check ";
    private static readonly McpParameter Cli = McpParameter.Text(name: "cli", description: "claude, codex or agy.", required: true);
    private static readonly McpParameter Model = McpParameter.Text(name: "model", description: "Default: the repository's (.agents/puck-agents.json), else the CLI's.");
    private static readonly McpParameter Effort = McpParameter.Text(name: "effort", description: "Reasoning effort. Default: as model.");
    private static readonly McpParameter Args = Strings(name: "args", description: "Further arguments for the CLI on every turn, one string each.");
    private static readonly McpParameter Id = McpParameter.Text(name: "id", description: "Run id.", required: true);
    private static readonly McpParameter TimeoutMinutes = McpParameter.Integer(name: "timeoutMinutes", description: "Stop the turn after this long. Omit for no limit.", minimum: 1, maximum: ((uint.MaxValue - 1L) / 60_000));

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
    private static JsonElement ReceiptSchema(OperatorAgentSchemas schemas) => schemas.Receipt;
    private static readonly Operation[] Operations = [
        new("puck_agents", "List coding agents and runs",
            "Coding CLIs, sign-in, repository defaults, load and leases. Across all worktrees, runs.running lists active runs, " +
            "runs.recent lists ended runs by creation time (newest first) and runs.older counts the rest.",
            new(
            Strings(name: "clis", description: "Probe only these: claude, codex, agy."),
            McpParameter.Flag(name: "models", description: "Also list each CLI's models."),
            McpParameter.Text(name: "before", description: "Pass runs.before for older ended runs alone in runs.recent.")
        ), true, true, static schemas => schemas.Probe, static (agents, read, token) => agents.Probe(Strings(read: read, name: "clis"), read.Flag(name: "models"), read.Text(name: "before"), token)),
        new("puck_agent_start", "Start a coding agent",
            "Start a coding agent on a prompt and answer a receipt at once; next says what to call. The run outlives this session." +
            Uncertain + "puck_agents before retrying.",
            new(
            Cli,
            McpParameter.Text(name: "prompt", description: "The whole brief: the agent sees nothing of this conversation.", required: true),
            McpParameter.Text(name: "worktree", description: "Existing directory, absolute or relative to the checkout (default). Excludes newWorktree.", admits: static path => !path.Contains(value: '\0')),
            McpParameter.Text(name: "newWorktree", description: "Create a branch of this name and a worktree for it."),
            McpParameter.Text(name: "base", description: "The ref newWorktree starts from. Default: HEAD."),
            Model, Effort,
            McpParameter.Text(name: "name", description: "Run id. Default: the CLI and the time."),
            McpParameter.Text(name: "constraints", description: "Current constraints for every leg."),
            Strings(name: "obligations", description: "The stable evidence ids. Default: goal."),
            TimeoutMinutes, Args
        ), false, true, ReceiptSchema, static (agents, read, token) => agents.Start(new OperatorAgentStart(
            Cli: read.Text(name: "cli")!, Prompt: read.Text(name: "prompt")!, Worktree: read.Text(name: "worktree"),
            NewWorktree: read.Text(name: "newWorktree"), Base: read.Text(name: "base"), Model: read.Text(name: "model"),
            Effort: read.Text(name: "effort"), Name: read.Text(name: "name"), TimeoutMinutes: (int?)read.Integer(name: "timeoutMinutes"),
            Constraints: read.Text(name: "constraints"), Obligations: Strings(read: read, name: "obligations"), Args: Strings(read: read, name: "args")
        ), token)),
        new("puck_agent_relay", "Relay an agent run",
            "Hand a run's work to a new run in the same worktree: once its turn succeeds, or at once when it has already ended. A turn " +
            "that fails, times out, is stopped or is lost holds the hand-off, and asking again replaces a held one; an exhausted turn " +
            "passes only to another CLI." + Uncertain + "puck_agent_status before retrying.",
            new(
            Id, Cli, Model, Effort,
            McpParameter.Text(name: "name", description: "Next run's id. Default: from this run and the CLI."),
            McpParameter.Text(name: "note", description: "Added to the goal and hand-off the next legs read."),
            TimeoutMinutes, Args,
            Strings(name: "then", description: "Legs after the next, each cli[:model[:effort]]. A leg must commit for the plan to go on."),
            McpParameter.Flag(name: "cycle", description: "Repeat the plan until it holds. Needs maxLegs."),
            McpParameter.Integer(name: "maxLegs", description: "Most legs in all, the first included.", minimum: 2, maximum: int.MaxValue)
        ), false, true, ReceiptSchema, static (agents, read, token) => agents.Relay(read.Text(name: "id")!, new OperatorAgentRelay(
            Cli: read.Text(name: "cli")!, Model: read.Text(name: "model"), Effort: read.Text(name: "effort"),
            Name: read.Text(name: "name"), Note: read.Text(name: "note"), TimeoutMinutes: (int?)read.Integer(name: "timeoutMinutes"),
            Args: Strings(read: read, name: "args"), Then: Strings(read: read, name: "then"), Cycle: read.Flag(name: "cycle"),
            MaxLegs: (int?)read.Integer(name: "maxLegs")
        ), token)),
        new("puck_agent_status", "Read agent status",
            "Latest turn with state, quietMinutes, message, CLI usage and logs. Also commits, local changes, relay and tokens across turns.",
            new(Id), true, false, static schemas => schemas.Status,
            static (agents, read, token) => agents.Status(read.Text(name: "id")!, token)),
        new("puck_agent_stats", "Report agent run outcomes",
            "How this repository's runs went, by CLI, model and effort: how they ended, time, tokens, commits, lines, and what the " +
            "run after them changed. It recommends nothing.",
            new(
            McpParameter.Flag(name: "runs", description: "List the runs instead, newest first, a page at a time."),
            McpParameter.Text(name: "before", description: "With runs: the page older than this id; the answer's before names it.")
        ), true, false, static schemas => schemas.Stats,
            static (agents, read, token) => agents.Stats(read.Flag(name: "runs"), read.Text(name: "before"), token)),
        new("puck_agent_wait", "Wait for an agent turn",
            "Wait for a run's turn to end and answer its state and last message. Still running: call again. For a whole relay use puck_wait with relay.",
            new(
            Id, McpParameter.Integer(name: "waitMs", description: "Milliseconds before returning the current state, possibly running. Defaults to the call window.", minimum: 0, maximum: OperatorCallWindow.MaxMilliseconds)
        ), true, false, ReceiptSchema, static (agents, read, token) => agents.Wait(
            read.Text(name: "id")!,
            TimeSpan.FromMilliseconds(milliseconds: (read.Integer(name: "waitMs") ?? DefaultWaitMilliseconds)),
            token
        )),
        new("puck_agent_send", "Continue an agent run",
            "Steer a live run or continue its session. The receipt says when a message is queued." +
            Uncertain + "puck_agent_status before retrying.",
            new(Id, McpParameter.Text(name: "prompt", description: "The turn's prompt.", required: true), TimeoutMinutes,
                McpParameter.Text(name: "goal", description: "Replace the goal for subsequent legs."),
                McpParameter.Text(name: "constraints", description: "Replace the constraints for subsequent legs.")), false, true, ReceiptSchema,
            static (agents, read, token) => agents.Send(read.Text(name: "id")!, read.Text(name: "prompt")!, (int?)read.Integer(name: "timeoutMinutes"), read.Text(name: "goal"), read.Text(name: "constraints"), token)),
        new("puck_agent_stop", "Stop an agent turn",
            "Stop a turn and its process tree, holding any hand-off. Keeps worktree, commits and logs." +
            Uncertain + "puck_agent_status before retrying.",
            new(Id), false, false, ReceiptSchema,
            static (agents, read, token) => agents.Stop(read.Text(name: "id")!, token)),
    ];

    /// <summary>Whether a name is one of the agent tools.</summary>
    /// <param name="tool">The name a call gives.</param>
    /// <returns><see langword="true"/> for a tool <see cref="CallAsync"/> answers.</returns>
    internal static bool Offers(string? tool) => Operations.Any(predicate: operation => (operation.Name == tool));
    internal IEnumerable<Tool> Tools() => Operations.Select(selector: operation => new Tool {
        Name = operation.Name,
        Title = operation.Title,
        Description = operation.Description,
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
        var operation = Operations.Single(predicate: candidate => (candidate.Name == parameters.Name));

        if (!operation.Input.TryRead(arguments: parameters.Arguments, read: out var read, invalid: out var invalid)) {
            return OperatorMcpServer.Refused(message: $"Invalid argument: {operation.Input.Explain(arguments: parameters.Arguments, invalid: invalid, tool: parameters.Name)}");
        }
        if ((read.Text(name: "worktree") is not null) && (read.Text(name: "newWorktree") is not null)) {
            return OperatorMcpServer.Refused(message: "Invalid argument: worktree and newWorktree are mutually exclusive.");
        }
        if ((read.Text(name: "base") is not null) && (read.Text(name: "newWorktree") is null)) {
            return OperatorMcpServer.Refused(message: "Invalid argument: base requires newWorktree.");
        }
        if ((parameters.Name == "puck_agent_stats") && (read.Text(name: "before") is not null) && !read.Flag(name: "runs")) {
            return OperatorMcpServer.Refused(message: "Invalid argument: before requires runs.");
        }
        OperatorAgentAnswer answer;

        try {
            answer = await operation.Invoke(this, read, token).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception error) when (error is not OperationCanceledException) {
            // The operation may have recorded or started something before it failed, so this is no refusal.
            return OperatorMcpServer.Refused(message: $"{parameters.Name} failed: {error.Message.TrimEnd(trimChar: '.')}.{(operation.ReadOnly ? string.Empty : " It may have taken effect: check puck_agents or puck_agent_status before retrying.")}");
        }

        if (answer.Data is null) { return OperatorMcpServer.Refused(message: $"Refused: {answer.Text}"); }
        return new() { Content = [new TextContentBlock { Text = answer.Text }], IsError = false, StructuredContent = answer.Data };
    }
}
