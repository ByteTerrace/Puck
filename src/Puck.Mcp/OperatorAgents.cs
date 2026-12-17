using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Puck.Mcp;

/// <summary>One coding-agent turn to start in an existing directory or a new worktree.</summary>
public sealed record OperatorAgentStart(string Cli, string Prompt, string? Worktree, string? NewWorktree, string? Base, string? Model, string? Effort, string? Name, int? TimeoutMinutes, IReadOnlyList<string> Args);

/// <summary>The next run to take over a worktree and its goal, and the plan of legs after it: <c>Then</c> holds
/// <c>cli[:model[:effort]]</c> legs. A successful leg must commit to advance. <c>Cycle</c> repeats them, bounded
/// by <c>MaxLegs</c>.</summary>
public sealed record OperatorAgentRelay(string Cli, string? Model, string? Effort, string? Name, string? Note, int? TimeoutMinutes, IReadOnlyList<string> Args, IReadOnlyList<string> Then, bool Cycle, int? MaxLegs);

/// <summary>The shared service's JSON and description, or a refusal in Text when Data is null.</summary>
public sealed record OperatorAgentAnswer(JsonObject? Data, string Text);

/// <summary>Checkout operations supplied by the CLI. The adapter holds no runs or process handles.</summary>
public sealed record OperatorAgents(
    Func<IReadOnlyList<string>, CancellationToken, Task<OperatorAgentAnswer>> Probe,
    Func<OperatorAgentStart, CancellationToken, Task<OperatorAgentAnswer>> Start,
    Func<string, OperatorAgentRelay, CancellationToken, Task<OperatorAgentAnswer>> Relay,
    Func<string, CancellationToken, Task<OperatorAgentAnswer>> Status,
    Func<CancellationToken, Task<OperatorAgentAnswer>> Stats,
    Func<string, TimeSpan, CancellationToken, Task<OperatorAgentAnswer>> Wait,
    Func<string, string, int?, CancellationToken, Task<OperatorAgentAnswer>> Send,
    Func<string, Task<OperatorAgentAnswer>> Stop
) {
    internal const string Lifetime = "Agent runs outlive the client, adapter and updates. Any process in this repository can read or drive them by id across sessions and worktrees.";
    private const int DefaultWaitMilliseconds = 20_000;
    private static readonly McpParameter Cli = McpParameter.Text(name: "cli", description: "Coding CLI (claude, codex or agy).", required: true);
    private static readonly McpParameter Model = McpParameter.Text(name: "model", description: "Model name. When omitted, takes the repository's default (.agents/puck-agents.json, its family's newest model), else the CLI's configured model.");
    private static readonly McpParameter Effort = McpParameter.Text(name: "effort", description: "Reasoning effort. When omitted, takes the repository's default (.agents/puck-agents.json), else the CLI's configured effort.");
    private static readonly McpParameter Args = Strings(name: "args", description: "Arguments after -- in puck agents, one string per argument. Passed verbatim on every turn of the new run, including options. Omit the separator.");
    private static readonly McpParameter Id = McpParameter.Text(name: "id", description: "Run id from puck_agents or puck_agent_start.", required: true);
    private static readonly McpParameter Prompt = McpParameter.Text(name: "prompt", description: "The turn's prompt, delivered on standard input.", required: true);
    private static readonly McpParameter TimeoutMinutes = McpParameter.Integer(name: "timeoutMinutes", description: "Stop the turn and its process tree after this many minutes. Applies to each leg of a relay plan. Omit for no limit. Status reports quietMinutes for the caller to judge.", minimum: 1, maximum: ((uint.MaxValue - 1L) / 60_000));

    private static McpParameter Strings(string name, string description) => McpParameter.Shaped(
        name: name,
        schema: $$"""{"type":"array","items":{"type":"string"},"description":"{{description}}"}""",
        admits: static value => ((value.ValueKind == JsonValueKind.Array) && value.EnumerateArray().All(predicate: static item => (item.ValueKind == JsonValueKind.String)))
    );
    private static string[] Strings(McpArguments read, string name) => (read.Value(name: name) is { } items) ? [.. items.EnumerateArray().Select(selector: static item => item.GetString()!)] : [];

    // A brief status omits files, and message while running. Usage is native CLI JSON.
    private const string StatusProperties = """
        "id":{"type":"string"},"cli":{"type":"string"},"worktree":{"type":"string"},"machine":{"type":"string"},
        "state":{"type":"string","enum":["running","succeeded","failed","exhausted","stopped","timed-out","lost"]},
        "model":{"type":["string","null"]},"effort":{"type":["string","null"]},"session":{"type":["string","null"]},
        "turn":{"type":"integer"},"events":{"type":"integer"},"createdUtc":{"type":"string"},
        "quietMinutes":{"type":["number","null"],"description":"Minutes since the running turn last wrote an event, or since launch before the event stream exists. Null when unavailable or ended."},
        "startedUtc":{"type":["string","null"]},"endedUtc":{"type":["string","null"]},"exitCode":{"type":["integer","null"]},
        "peakCommitGb":{"type":["number","null"]},"detached":{"type":["boolean","null"]},
        "activity":{"type":["string","null"]},"message":{"type":["string","null"]},"error":{"type":["string","null"]},"usage":{},
        "relayOf":{"type":["string","null"]},
        "commits":{"type":"array","items":{"type":"object","properties":{"commit":{"type":"string"},"subject":{"type":"string"}},"required":["commit","subject"]}},
        "uncommittedFiles":{"type":"integer"}
        """;
    private const string RequiredStatus = """
        "id","cli","worktree","machine","state","turn","events","createdUtc"
        """;
    private static readonly JsonElement StatusOutput = McpOutput.Schema(schema: $$$"""
        {"type":"object","properties":{ {{{StatusProperties}}},
          "relay":{"type":"object","properties":{
            "legs":{"type":"array","items":{"type":"object","properties":{
              "id":{"type":"string"},"cli":{"type":"string"},"state":{"type":"string"},"commits":{"type":["integer","null"]}
            },"required":["id","cli","state","commits"]}},
            "next":{"type":["object","null"],"properties":{
              "id":{"type":"string"},"cli":{"type":"string"},"waiting":{"type":"boolean"},"onlyIfChanged":{"type":"boolean"},
              "then":{"type":"array","items":{"type":"string"}},"cycle":{"type":"boolean"},"maxLegs":{"type":["integer","null"]}
            },"required":["id","cli","waiting"]},
            "held":{"type":["string","null"],"enum":["converged","failed","timed-out","exhausted","stopped","lost","unknown-commits","max-legs","not-started",null]},
            "converged":{"type":"boolean"}
          },"required":["legs","next","converged"]},
          "files":{"type":"object","properties":{"prompt":{"type":"string"},"events":{"type":"string"},"stderr":{"type":"string"},"supervisor":{"type":"string"}},"required":["prompt","events","stderr","supervisor"]}
        },"required":[{{{RequiredStatus}}},"files","message"]}
        """);
    private static readonly JsonElement ProbeOutput = McpOutput.Schema(schema: $$$$"""
        {"type":"object","properties":{
          "machine":{"type":"object","properties":{
            "name":{"type":"string"},"os":{"type":"string"},"cores":{"type":"integer"},"cpuPercent":{"type":"number"},
            "memoryGb":{"type":"number"},"freeMemoryGb":{"type":"number"},"freeDiskGb":{"type":"number"},
            "gpuMemoryGb":{"type":["number","null"]},"gpuMemoryUsedGb":{"type":["number","null"]},"gpuHolder":{"type":["string","null"]},
            "leases":{"type":"array","items":{"type":"object","properties":{"lease":{"type":"string"},"holder":{"type":"string"},"processId":{"type":"integer"}}} }
          }},
          "clis":{"type":"array","items":{"type":"object","properties":{
            "name":{"type":"string"},"product":{"type":"string"},"installed":{"type":"boolean"},"path":{"type":"string"},
            "version":{"type":"string"},"signedIn":{"type":["boolean","null"]},
            "models":{"type":"array","items":{"type":"object","properties":{
              "slug":{"type":"string"},"name":{"type":["string","null"]},"efforts":{"type":["array","null"],"items":{"type":"string"}},"defaultEffort":{"type":["string","null"]}
            }}},
            "default":{"type":"object","properties":{
              "family":{"type":["string","null"]},"model":{"type":["string","null"]},"effort":{"type":["string","null"]}
            }}
          },"required":["name","product","installed"]}},
          "runs":{"type":"object","properties":{
            "store":{"type":"string"},"running":{"type":"array","items":{"type":"object","required":["id","cli","worktree","machine"]}},
            "all":{"type":"array","items":{"type":"object","properties":{ {{{{StatusProperties}}}} },"required":[{{{{RequiredStatus}}}}]}}
          },"required":["store","running","all"]}
        },"required":["machine","clis","runs"]}
        """);

    // Stats counts each run under the model its CLI's stream reported, else the one it was asked for, else default; tokens are each CLI's own counts.
    private static readonly JsonElement StatsOutput = McpOutput.Schema(schema: """
        {"type":"object","properties":{
          "store":{"type":"string"},
          "runs":{"type":"array","items":{"type":"object","properties":{
            "id":{"type":"string"},"cli":{"type":"string"},"model":{"type":"string"},"modelAsked":{"type":["string","null"]},
            "effort":{"type":"string"},"relayOf":{"type":["string","null"]},"state":{"type":"string"},"turns":{"type":"integer"},
            "minutes":{"type":"number"},"inputTokens":{"type":"integer"},"outputTokens":{"type":"integer"},
            "commits":{"type":["integer","null"]},"linesChanged":{"type":["integer","null"]},"converged":{"type":"boolean"},
            "sharedWorktree":{"type":"boolean"},"createdUtc":{"type":"string"},
            "followedBy":{"type":"object","properties":{"id":{"type":"string"},"cli":{"type":"string"},"commits":{"type":["integer","null"]},"linesChanged":{"type":["integer","null"]}},"required":["id","cli"]}
          },"required":["id","cli","model","effort","state","turns","minutes","converged","sharedWorktree"]}},
          "groups":{"type":"array","items":{"type":"object","properties":{
            "cli":{"type":"string"},"model":{"type":"string"},"effort":{"type":"string"},"runs":{"type":"integer"},
            "states":{"type":"object","additionalProperties":{"type":"integer"}},"medianMinutes":{"type":"number"},
            "inputTokens":{"type":"integer"},"outputTokens":{"type":"integer"},"commits":{"type":"integer"},
            "linesChanged":{"type":"integer"},"sharedWorktreeRuns":{"type":"integer"},"followedRuns":{"type":"integer"},
            "linesChangedAfter":{"type":"integer"},"convergedLegs":{"type":"integer"}
          },"required":["cli","model","effort","runs","states"]}}
        },"required":["store","runs","groups"]}
        """);

    private sealed record Operation(string Name, string Title, string Description, McpInput Input, bool ReadOnly, Func<OperatorAgents, McpArguments, CancellationToken, Task<OperatorAgentAnswer>> Invoke);
    private static readonly Operation[] Operations = [
        new("puck_agents", "List coding agents and runs", "Probe this machine's coding CLIs, repository defaults, models, hardware and load. runs.all lists every run's brief status.", new(
            Strings(name: "clis", description: "Only probe these CLIs (claude, codex, agy). Omitted or empty probes all. Does not filter runs.")
        ), true, static (agents, read, token) => agents.Probe(Strings(read: read, name: "clis"), token)),
        new("puck_agent_start", "Start a coding agent", "Start a coding agent and return its id and status immediately. Use puck_agent_wait for progress. If the outcome is unknown, check puck_agents before retrying.", new(
            Cli, Prompt,
            McpParameter.Text(name: "worktree", description: "Existing directory, absolute or relative to the adapter checkout (the default). Excludes newWorktree."),
            McpParameter.Text(name: "newWorktree", description: "Create and set up this branch and worktree under the main checkout's .claude/worktrees."),
            McpParameter.Text(name: "base", description: "Starting ref for newWorktree. Defaults to the adapter checkout's HEAD."),
            Model, Effort,
            McpParameter.Text(name: "name", description: "Unique run id. Defaults to the CLI name and time."),
            TimeoutMinutes, Args
        ), false, static (agents, read, token) => agents.Start(new OperatorAgentStart(
            Cli: read.Text(name: "cli")!, Prompt: read.Text(name: "prompt")!, Worktree: read.Text(name: "worktree"),
            NewWorktree: read.Text(name: "newWorktree"), Base: read.Text(name: "base"), Model: read.Text(name: "model"),
            Effort: read.Text(name: "effort"), Name: read.Text(name: "name"), TimeoutMinutes: (int?)read.Integer(name: "timeoutMinutes"),
            Args: Strings(read: read, name: "args")
        ), token)),
        new("puck_agent_relay", "Relay an agent run", "Hand the work to one successor in the same worktree. A queued relay holds when the turn fails, times out, is stopped or is lost. An exhausted turn hands off only to a different CLI. A new request after the turn ends fires immediately regardless of outcome and can replace a held request. Returns the source run's status and relay chain. If the outcome is unknown, check puck_agent_status before retrying.", new(
            Id, Cli, Model, Effort,
            McpParameter.Text(name: "name", description: "Unique next run id. Defaults to a name derived from this run and the next CLI."),
            McpParameter.Text(name: "note", description: "Add a note to the goal, previous hand-off and commits in each plan leg's prompt."),
            TimeoutMinutes, Args,
            Strings(name: "then", description: "Further legs after the next one, in order, each cli[:model[:effort]]. A successful leg needs a commit to advance the plan."),
            McpParameter.Flag(name: "cycle", description: "Repeat the next leg and every then leg until the plan is held. Requires maxLegs."),
            McpParameter.Integer(name: "maxLegs", description: "The most legs the relay runs, its first included.", minimum: 2, maximum: int.MaxValue)
        ), false, static (agents, read, token) => agents.Relay(read.Text(name: "id")!, new OperatorAgentRelay(
            Cli: read.Text(name: "cli")!, Model: read.Text(name: "model"), Effort: read.Text(name: "effort"),
            Name: read.Text(name: "name"), Note: read.Text(name: "note"), TimeoutMinutes: (int?)read.Integer(name: "timeoutMinutes"),
            Args: Strings(read: read, name: "args"), Then: Strings(read: read, name: "then"), Cycle: read.Flag(name: "cycle"),
            MaxLegs: (int?)read.Integer(name: "maxLegs")
        ), token)),
        new("puck_agent_status", "Read agent status", "Read the latest turn's state, quietMinutes, message, usage, commits, relay chain and log paths.", new(Id), true,
            static (agents, read, token) => agents.Status(read.Text(name: "id")!, token)),
        new("puck_agent_stats", "Report agent run outcomes", "Report what every run in the store did, by CLI, model and effort: how runs ended, time, tokens, commits and lines changed, what the run that took over after them changed, and converged relay legs. Runs that shared a worktree at once are left out of change totals. It recommends nothing.", new(), true,
            static (agents, _, token) => agents.Stats(token)),
        new("puck_agent_wait", "Wait for an agent turn", "Wait for the latest turn to end. If state is running, call again with the same id.", new(
            Id, McpParameter.Integer(name: "timeoutMs", description: "How long this call waits in milliseconds. Expiry leaves the agent running.", minimum: 1, maximum: OperatorWorlds.MaxWaitMilliseconds, @default: DefaultWaitMilliseconds)
        ), true, static (agents, read, token) => agents.Wait(read.Text(name: "id")!, TimeSpan.FromMilliseconds(milliseconds: (read.Integer(name: "timeoutMs") ?? DefaultWaitMilliseconds)), token)),
        new("puck_agent_send", "Continue an agent run", "Continue an ended turn's CLI session with another prompt and return at once. If the outcome is unknown, check puck_agent_status before retrying.", new(Id, Prompt, TimeoutMinutes), false,
            static (agents, read, token) => agents.Send(read.Text(name: "id")!, read.Text(name: "prompt")!, (int?)read.Integer(name: "timeoutMinutes"), token)),
        new("puck_agent_stop", "Stop an agent turn", "Stop the current turn and its process tree. A relay queued on it holds as stopped and can be asked again. Keeps the worktree, commits and logs.", new(Id), false,
            static (agents, read, _) => agents.Stop(read.Text(name: "id")!)),
    ];

    internal static IEnumerable<Tool> Tools() => Operations.Select(selector: static operation => new Tool {
        Name = operation.Name,
        Title = operation.Title,
        Description = $"{operation.Description} {Lifetime}",
        InputSchema = operation.Input.Schema,
        OutputSchema = (operation.Name switch { "puck_agents" => ProbeOutput, "puck_agent_stats" => StatsOutput, _ => StatusOutput }),
        Annotations = new() {
            ReadOnlyHint = operation.ReadOnly,
            IdempotentHint = operation.ReadOnly,
            DestructiveHint = !operation.ReadOnly,
            // Probe runs the CLIs' own reports. Start, relay and send hand control to another CLI.
            OpenWorldHint = (operation.Name is "puck_agents" or "puck_agent_start" or "puck_agent_relay" or "puck_agent_send"),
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
        return new() { Content = [new TextContentBlock { Text = answer.Text }], IsError = false, StructuredContent = JsonElement.Parse(json: answer.Data.ToJsonString()) };
    }
}
