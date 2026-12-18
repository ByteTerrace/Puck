using System.Text.Json;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentJson"/> is the one contract of <c>puck agents --json</c> and the Operator's
/// <c>puck_agent_*</c> tools. Whatever a status, a receipt, a probe report or a stats answer holds, what it writes validates against
/// the schema the Operator advertises for it: every member it writes is one the schema names, with the schema's type, every
/// member the schema requires is written, and every state, reason and CLI is one of the schema's names. States and reasons
/// cross the wire by their names, never as numbers.</summary>
public sealed class AgentContractLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_full_status_with_its_relay_and_a_brief_status_validate_against_the_status_schema() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        checkout.Write(name: "file", text: "base");
        checkout.Commit(message: "baseline");
        StandInLauncher.Status(answer: await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "claude", Id: "one", Prompt: "Do it.", Worktree: checkout.Root)));
        StandInLauncher.End(id: "one", store: store);
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "one", request: new AgentRelayRequest(Cli: "codex", Then: [new AgentLegSpec(Cli: AgentCli.Antigravity)])));
        var full = StandInLauncher.Status(answer: await runs.StopAsync(cancellationToken: Token, id: "one-codex"));

        Assert.NotNull(@object: full.Relay);
        Assert.NotNull(@object: full.Commits);
        Assert.NotNull(@object: full.Files);
        Valid(schema: AgentJson.StatusSchema, value: AgentJson.Element(status: full));
        foreach (var brief in runs.List(cancellationToken: Token, running: false)) { Valid(schema: AgentJson.StatusSchema, value: AgentJson.Element(status: brief)); }
        var stats = await runs.StatsAsync(cancellationToken: Token);

        Valid(schema: AgentJson.StatsSchema, value: AgentJson.Element(stats: stats.Summary()));
        Valid(schema: AgentJson.StatsSchema, value: AgentJson.Element(stats: stats.Page()));
        foreach (var message in new[] { true, false }) { Valid(schema: AgentJson.ReceiptSchema, value: AgentJson.Element(receipt: AgentRunBrief.Receipt(message: message, status: full, tools: true))); }
        Valid(schema: AgentJson.ProbeSchema, value: AgentJson.Element(report: new AgentProbeReport(Runs: runs.Overview(cancellationToken: Token))));
    }
    [Fact]
    public void A_probe_report_validates_against_the_probe_schema_and_lists_models_only_when_it_holds_them() {
        AgentRunBrief Run(string id, AgentRunState state) => new(Activity: ((state == AgentRunState.Running) ? "step" : null), Cli: AgentCli.Codex,
            EndedUtc: ((state == AgentRunState.Running) ? null : DateTimeOffset.UnixEpoch), Id: id, QuietMinutes: ((state == AgentRunState.Running) ? 1.5 : null), State: state, Turn: 1, Worktree: "w");
        AgentProbeReport Report(IReadOnlyList<AgentModel>? models) => new(
            Clis: [
                new AgentCliReport(Default: null, Installed: false, Name: "agy", Path: null, Product: "Antigravity", SignedIn: null, Version: null),
                new AgentCliReport(Default: new AgentDefaultReport(Effort: "high", Family: "astra", Model: "gpt-6.3-astra"), Installed: true,
                    Models: models, Name: "codex", Path: "codex.exe", Product: "Codex", SignedIn: true, Version: "1.0"),
            ],
            Machine: new AgentMachineReport(Cores: 8, CpuPercent: 1, FreeDiskGb: 1, FreeMemoryGb: 1, GpuHolder: null, GpuMemoryGb: null, GpuMemoryUsedGb: null,
                Leases: [new AgentLease(Holder: "h", Lease: "build", ProcessId: 1)], MemoryGb: 16, Name: "m", Os: "os"),
            Runs: new AgentProbeRuns(Before: "one", Older: 3, Recent: [Run(id: "one", state: AgentRunState.Succeeded)], Running: [Run(id: "two", state: AgentRunState.Running)], Store: "s")
        );
        var asked = Report(models: [new AgentModel(DefaultEffort: "medium", Efforts: ["low", "high"], Name: "GPT", Slug: "gpt-6.3-astra")]);
        var plain = Report(models: null);

        Valid(schema: AgentJson.ProbeSchema, value: AgentJson.Element(report: asked));
        Valid(schema: AgentJson.ProbeSchema, value: AgentJson.Element(report: plain));
        Assert.DoesNotContain(expectedSubstring: "models", actualString: AgentJson.Element(report: plain).GetRawText());
        Assert.DoesNotContain(expectedSubstring: "models", actualString: AgentText.Describe(report: plain));
        Assert.Contains(expectedSubstring: "; models gpt-6.3-astra", actualString: AgentText.Describe(report: asked));
        Assert.Contains(expectedSubstring: "; models not listed", actualString: AgentText.Describe(report: Report(models: [])));
        // One line for the machine, one a CLI, one for the runs and one a run.
        Assert.Equal(expected: ["machine", "agy:", "codex", "runs:", "", ""], actual: AgentText.Describe(report: plain).Split(separator: '\n').Select(selector: static line => line.Split(separator: ' ')[0]));
        Assert.Contains(expectedSubstring: "\nruns: 1 running, 1 recent, 3 older (before one)\n  two  codex  running  turn 1  quiet 1.5 min  w  · step\n  one  codex  succeeded  turn 1  ended 1970-01-01 00:00Z  w", actualString: AgentText.Describe(report: plain));
    }
    // A receipt says which run it is, where it stands and what to call next, in the words of the door it answers; a wait's
    // also carries what the agent said, once the turn has ended.
    [Fact]
    public async Task A_receipt_names_the_run_its_hand_off_and_the_next_call() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        AgentRunBrief Receipt(AgentAnswer answer, bool tools = true, bool message = false) => AgentRunBrief.Receipt(message: message, status: StandInLauncher.Status(answer: answer), tools: tools);
        Task<AgentAnswer> WaitAsync(string id) => runs.WaitAsync(cancellationToken: Token, id: id, timeout: TimeSpan.FromMilliseconds(value: 1));

        var started = await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "claude", Id: "one", Prompt: "Do it.", Worktree: scratch.Worktree));
        var receipt = Receipt(answer: started);

        Assert.Equal(expected: ("one", AgentRunState.Running, 1, "puck_agent_wait"), actual: (receipt.Id, receipt.State, receipt.Turn, receipt.Next));
        Assert.Equal(expected: scratch.Worktree.Replace(newChar: '/', oldChar: '\\'), actual: receipt.Worktree);
        Assert.Equal(expected: "puck agents wait one", actual: Receipt(answer: started, tools: false).Next);
        Assert.Equal(expected: ["id", "cli", "state", "turn", "worktree", "quietMinutes", "next"], actual: AgentJson.Element(receipt: receipt).EnumerateObject().Select(selector: static member => member.Name));

        var queued = await runs.RelayAsync(cancellationToken: Token, id: "one", request: new AgentRelayRequest(Cli: "codex"));

        Assert.Equal(expected: new AgentBriefRelay(Next: "one-codex", Waiting: true), actual: Receipt(answer: queued).Relay);
        Assert.Equal(expected: "puck_wait with relay one", actual: Receipt(answer: queued).Next);
        Assert.Equal(expected: "puck agents wait one --relay", actual: Receipt(answer: queued, tools: false).Next);
        Assert.Contains(expectedSubstring: "; one-codex waits for this turn to end; next: puck_wait with relay one", actualString: AgentText.Describe(receipt: Receipt(answer: queued)));
        Assert.Null(@object: Receipt(answer: await WaitAsync(id: "one"), message: true).Message);

        var stopped = Receipt(answer: await runs.StopAsync(cancellationToken: Token, id: "one"));

        Assert.Equal(expected: (AgentRunState.Stopped, "puck_agent_status"), actual: (stopped.State, stopped.Next));
        Assert.Equal(expected: new AgentBriefRelay(Held: AgentHoldReason.Stopped, Waiting: false), actual: stopped.Relay);
        var fired = Receipt(answer: await runs.RelayAsync(cancellationToken: Token, id: "one", request: new AgentRelayRequest(Cli: "codex")));

        Assert.Equal(expected: (new AgentBriefRelay(Next: "one-codex", Waiting: false), "puck_wait with relay one"), actual: (fired.Relay, fired.Next));
        StandInLauncher.End(id: "one-codex", store: store);
        var waited = await WaitAsync(id: "one-codex");

        Assert.Equal(expected: StandInLauncher.Status(answer: waited).Message, actual: Receipt(answer: waited, message: true).Message);
        Assert.NotNull(@object: Receipt(answer: waited, message: true).Message);
        Assert.Null(@object: Receipt(answer: waited).Message);
        Assert.NotNull(value: Receipt(answer: waited).EndedUtc);
        Valid(schema: AgentJson.ReceiptSchema, value: AgentJson.Element(receipt: Receipt(answer: waited, message: true)));
    }
    [Fact]
    public async Task A_resumed_leg_waits_for_its_turn_instead_of_the_already_finished_relay() {
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(clock: TimeProvider.System, launcher: new StandInLauncher(store: store), store: store);

        StandInLauncher.Status(answer: await runs.StartAsync(cancellationToken: Token, request: new AgentStartRequest(Cli: "codex", Id: "one", Prompt: "Do it.", Worktree: scratch.Worktree)));
        StandInLauncher.End(id: "one", store: store);
        StandInLauncher.Status(answer: await runs.RelayAsync(cancellationToken: Token, id: "one", request: new AgentRelayRequest(Cli: "agy")));
        StandInLauncher.End(id: "one-agy", store: store);
        var resumed = StandInLauncher.Status(answer: await runs.SendAsync(cancellationToken: Token, id: "one", prompt: "Continue."));
        var receipt = AgentRunBrief.Receipt(status: resumed, tools: true);

        Assert.Equal(expected: 2, actual: resumed.Relay!.Legs.Count);
        Assert.Null(@object: receipt.Relay);
        Assert.Equal(expected: (AgentRunState.Running, 2, "puck_agent_wait"), actual: (receipt.State, receipt.Turn, receipt.Next));
        Assert.Equal(expected: "puck agents wait one", actual: AgentRunBrief.Receipt(status: resumed, tools: false).Next);
        StandInLauncher.End(id: "one", store: store, stream: "resumed");
        var done = StandInLauncher.Status(answer: await runs.WaitAsync(cancellationToken: Token, id: "one", timeout: TimeSpan.Zero));

        Assert.Equal(expected: "puck_agent_status", actual: AgentRunBrief.Receipt(status: done, tools: true).Next);
    }
    // The schemas name what a caller branches on: every state, every hold reason and every CLI by name, and the members a
    // full status adds.
    [Fact]
    public void The_status_schema_names_every_state_reason_and_CLI() {
        var properties = AgentJson.StatusSchema.GetProperty(propertyName: "properties");
        var relay = properties.GetProperty(propertyName: "relay").GetProperty(propertyName: "properties");

        Assert.Equal(expected: Enum.GetValues<AgentRunState>().Select(selector: AgentText.Name), actual: Names(schema: properties.GetProperty(propertyName: "state")));
        Assert.Equal(expected: [.. Enum.GetValues<AgentHoldReason>().Select(selector: AgentText.Name), null], actual: Names(schema: relay.GetProperty(propertyName: "held")));
        Assert.Equal(expected: ["agy", "claude", "codex"], actual: Names(schema: properties.GetProperty(propertyName: "cli")));
        Assert.Equal(expected: ["number", "null"], actual: properties.GetProperty(propertyName: "quietMinutes").GetProperty(propertyName: "type").EnumerateArray().Select(selector: static type => type.GetString()));
        // A token class a CLI does not report crosses the wire as null, never as a guessed 0.
        var tokens = properties.GetProperty(propertyName: "tokens").GetProperty(propertyName: "properties");

        Assert.Equal(expected: ["freshInput", "cacheWrites", "cacheReads", "output"], actual: tokens.EnumerateObject().Select(selector: static member => member.Name));
        Assert.All(collection: tokens.EnumerateObject(), action: static member => Assert.Equal(expected: ["integer", "null"], actual: member.Value.GetProperty(propertyName: "type").EnumerateArray().Select(selector: static type => type.GetString())));
        Assert.Equal(expected: ["files", "commits", "uncommittedFiles", "relay"], actual: ((string[])["files", "commits", "uncommittedFiles", "relay"]).Where(predicate: name => properties.TryGetProperty(propertyName: name, value: out _)));
        Assert.DoesNotContain(expected: "relay", collection: AgentJson.StatusSchema.GetProperty(propertyName: "required").EnumerateArray().Select(selector: static name => name.GetString()));
        Assert.Contains(expected: "state", collection: AgentJson.StatusSchema.GetProperty(propertyName: "required").EnumerateArray().Select(selector: static name => name.GetString()));
    }
    [Fact]
    public void States_cross_the_wire_by_their_names() {
        var report = new AgentStatsReport(Groups: [new AgentStatsGroup(Cli: AgentCli.Claude, Commits: 0, ConvergedLegs: 0, Effort: "default", FollowedRuns: 0, LinesChanged: 0,
            LinesChangedAfter: 0, MedianMinutes: 0, Model: "default", Runs: 7, SharedWorktreeRuns: 0, Tokens: default, UnreportedUsageRuns: 7,
            States: Enum.GetValues<AgentRunState>().ToDictionary(elementSelector: static _ => 1, keySelector: static state => state))], Runs: [], Store: "s");
        var states = AgentJson.Element(stats: report.Summary()).GetProperty(propertyName: "groups")[0].GetProperty(propertyName: "states");

        Assert.Equal(expected: ["running", "succeeded", "failed", "exhausted", "stopped", "timed-out", "checks-failed", "lost"], actual: states.EnumerateObject().Select(selector: static state => state.Name));
        Assert.Equal(expected: ["converged", "failed", "timed-out", "exhausted", "stopped", "lost", "checks-failed", "max-legs", "not-started"], actual: Enum.GetValues<AgentHoldReason>().Select(selector: AgentText.Name));
        Assert.Equal(expected: ["checks-failed", "exited", "stopped", "timed-out", "not-started"], actual: Enum.GetValues<AgentEndReason>().Select(selector: AgentText.Name));
    }

    private static IEnumerable<string?> Names(JsonElement schema) => schema.GetProperty(propertyName: "enum").EnumerateArray().Select(selector: static name => ((name.ValueKind == JsonValueKind.Null) ? null : name.GetString()));
    // Validates a value against the subset of JSON Schema the exporter writes, naming every fault.
    private static void Valid(JsonElement schema, JsonElement value) {
        List<string> faults = [];

        Check(faults: faults, path: "$", schema: schema, value: value);
        Assert.True(condition: (faults.Count == 0), userMessage: string.Join(separator: '\n', values: faults));
    }
    private static void Check(JsonElement schema, JsonElement value, string path, List<string> faults) {
        if (schema.ValueKind == JsonValueKind.True) { return; }
        if (schema.TryGetProperty(propertyName: "type", value: out var type)) {
            string[] types = ((type.ValueKind == JsonValueKind.Array) ? [.. type.EnumerateArray().Select(selector: static entry => entry.GetString()!)] : [type.GetString()!]);

            if (!types.Any(predicate: kind => Is(kind: kind, value: value))) { faults.Add(item: $"{path}: {value.ValueKind} is none of {string.Join(separator: ", ", values: types)}"); return; }
        }
        if (schema.TryGetProperty(propertyName: "enum", value: out var names) && !names.EnumerateArray().Any(predicate: name => JsonElement.DeepEquals(element1: name, element2: value))) {
            faults.Add(item: $"{path}: {value.GetRawText()} is not one of {names.GetRawText()}");
        }
        // An object schema that names no members (a CLI's own usage report) admits any; one that names them admits only them.
        if ((value.ValueKind == JsonValueKind.Object) && (schema.TryGetProperty(propertyName: "properties", value: out _) || schema.TryGetProperty(propertyName: "additionalProperties", value: out _))) {
            var properties = (schema.TryGetProperty(propertyName: "properties", value: out var named) ? named : default);
            var additional = (schema.TryGetProperty(propertyName: "additionalProperties", value: out var other) ? other : default);

            foreach (var member in value.EnumerateObject()) {
                if ((properties.ValueKind == JsonValueKind.Object) && properties.TryGetProperty(propertyName: member.Name, value: out var memberSchema)) {
                    Check(faults: faults, path: $"{path}.{member.Name}", schema: memberSchema, value: member.Value);
                } else if (additional.ValueKind == JsonValueKind.Object) {
                    Check(faults: faults, path: $"{path}.{member.Name}", schema: additional, value: member.Value);
                } else {
                    faults.Add(item: $"{path}.{member.Name}: the schema does not name it");
                }
            }
            foreach (var required in (schema.TryGetProperty(propertyName: "required", value: out var list) ? list.EnumerateArray() : default)) {
                if (!value.TryGetProperty(propertyName: required.GetString()!, value: out _)) { faults.Add(item: $"{path}: {required.GetString()} is required and missing"); }
            }
        }
        if ((value.ValueKind == JsonValueKind.Array) && schema.TryGetProperty(propertyName: "items", value: out var items)) {
            var index = 0;

            foreach (var item in value.EnumerateArray()) { Check(faults: faults, path: $"{path}[{index++}]", schema: items, value: item); }
        }
    }
    private static bool Is(string kind, JsonElement value) => kind switch {
        "string" => (value.ValueKind == JsonValueKind.String),
        "integer" => ((value.ValueKind == JsonValueKind.Number) && value.TryGetInt64(value: out _)),
        "number" => (value.ValueKind == JsonValueKind.Number),
        "boolean" => (value.ValueKind is JsonValueKind.True or JsonValueKind.False),
        "object" => (value.ValueKind == JsonValueKind.Object),
        "array" => (value.ValueKind == JsonValueKind.Array),
        "null" => (value.ValueKind == JsonValueKind.Null),
        _ => false,
    };
}
