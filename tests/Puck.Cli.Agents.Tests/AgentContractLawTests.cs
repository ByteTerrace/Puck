using System.Text.Json;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentJson"/> is the one contract of <c>puck agents --json</c> and the Operator's
/// <c>puck_agent_*</c> tools. Whatever a status, a probe report or a stats report holds, what it writes validates against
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

        Assert.NotNull(full.Relay);
        Assert.NotNull(full.Commits);
        Assert.NotNull(full.Files);
        Valid(schema: AgentJson.StatusSchema, value: AgentJson.Element(status: full));
        foreach (var brief in runs.List(cancellationToken: Token, running: false)) { Valid(schema: AgentJson.StatusSchema, value: AgentJson.Element(status: brief)); }
        Valid(schema: AgentJson.StatsSchema, value: AgentJson.Element(report: await runs.StatsAsync(cancellationToken: Token)));
    }
    [Fact]
    public void A_probe_report_validates_against_the_probe_schema() {
        var status = new AgentStatus(Activity: null, Cli: AgentCli.Codex, CreatedUtc: DateTimeOffset.UnixEpoch, Detached: null, Effort: null, EndedUtc: null, Error: null, Events: 0,
            ExitCode: null, Id: "r", Machine: "m", Message: null, Model: null, PeakCommitGb: null, QuietMinutes: 1.5, RelayOf: null, Session: null, StartedUtc: null,
            State: AgentRunState.Running, Tokens: new AgentTokens(CacheReads: 3, CacheWrites: null, FreshInput: 1, Output: 4), Turn: 1, Usage: null, Worktree: "w");
        var report = new AgentProbeReport(
            Clis: [
                new AgentCliReport(Default: null, Installed: false, Models: null, Name: "agy", Path: null, Product: "Antigravity", SignedIn: null, Version: null),
                new AgentCliReport(Default: new AgentDefaultReport(Effort: "high", Family: "astra", Model: "gpt-6.3-astra"), Installed: true,
                    Models: [new AgentModel(DefaultEffort: "medium", Efforts: ["low", "high"], Name: "GPT", Slug: "gpt-6.3-astra")], Name: "codex", Path: "codex.exe", Product: "Codex", SignedIn: true, Version: "1.0"),
            ],
            Machine: new AgentMachineReport(Cores: 8, CpuPercent: 1, FreeDiskGb: 1, FreeMemoryGb: 1, GpuHolder: null, GpuMemoryGb: null, GpuMemoryUsedGb: null,
                Leases: [new AgentLease(Holder: "h", Lease: "build", ProcessId: 1)], MemoryGb: 16, Name: "m", Os: "os"),
            Runs: new AgentProbeRuns(All: [status], Running: [new AgentRunPlace(Cli: AgentCli.Codex, Id: "r", Machine: "m", Worktree: "w")], Store: "s")
        );

        Valid(schema: AgentJson.ProbeSchema, value: AgentJson.Element(report: report));
    }
    // The Operator's probe holds every run's brief status; its text names each run on a line of its own and leaves what the
    // run said to the report, so the text grows by a line a run however long the runs' messages are.
    [Fact]
    public void A_probe_text_names_each_run_on_one_line_and_leaves_what_it_said_to_the_report() {
        AgentStatus Run(string id, AgentRunState state) => new(Activity: "step", Cli: AgentCli.Codex, CreatedUtc: DateTimeOffset.UnixEpoch, Detached: null,
            Effort: null, EndedUtc: null, Error: null, Events: 3, ExitCode: null, Id: id, Machine: "m", Message: $"{id} said\nmuch more", Model: null,
            PeakCommitGb: null, QuietMinutes: null, RelayOf: null, Session: null, StartedUtc: null, State: state, Tokens: default, Turn: 1, Usage: null, Worktree: "w");
        AgentStatus[] all = [Run(id: "one", state: AgentRunState.Succeeded), Run(id: "two", state: AgentRunState.Running)];
        var report = new AgentProbeReport(
            Clis: [new AgentCliReport(Default: null, Installed: false, Models: null, Name: "agy", Product: "Antigravity", Path: null, SignedIn: null, Version: null)],
            Machine: new AgentMachineReport(Cores: 8, CpuPercent: 1, FreeDiskGb: 1, FreeMemoryGb: 1, GpuHolder: null, GpuMemoryGb: null, GpuMemoryUsedGb: null,
                Leases: [], MemoryGb: 16, Name: "m", Os: "os"),
            Runs: new AgentProbeRuns(All: all, Running: [], Store: "s")
        );
        var lines = AgentText.Describe(report: report).Split(separator: '\n');

        Assert.Equal(expected: [.. all.Select(selector: AgentText.Line)], actual: lines[^2..]);
        Assert.Equal(expected: 4, actual: lines.Length);
        Assert.DoesNotContain(collection: lines, filter: static line => line.Contains(value: "said", comparisonType: StringComparison.Ordinal));
        Assert.Equal(expected: "one said\nmuch more", actual: AgentJson.Element(report: report).GetProperty(propertyName: "runs").GetProperty(propertyName: "all")[0].GetProperty(propertyName: "message").GetString());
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
        Assert.Contains(expectedSubstring: "never acted on", actualString: properties.GetProperty(propertyName: "quietMinutes").GetProperty(propertyName: "description").GetString(), comparisonType: StringComparison.Ordinal);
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
        var states = AgentJson.Element(report: report).GetProperty(propertyName: "groups")[0].GetProperty(propertyName: "states");

        Assert.Equal(expected: ["running", "succeeded", "failed", "exhausted", "stopped", "timed-out", "lost"], actual: states.EnumerateObject().Select(selector: static state => state.Name));
        Assert.Equal(expected: ["converged", "failed", "timed-out", "exhausted", "stopped", "lost", "unknown-commits", "max-legs", "not-started"], actual: Enum.GetValues<AgentHoldReason>().Select(selector: AgentText.Name));
        Assert.Equal(expected: ["exited", "stopped", "timed-out", "not-started"], actual: Enum.GetValues<AgentEndReason>().Select(selector: AgentText.Name));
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
