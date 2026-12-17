using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: a run that names no model or effort takes the repository's default for its CLI from
/// <c>.agents/puck-agents.json</c> in its own checkout, a model family resolved to the newest model of it the CLI lists (an
/// Antigravity slug carrying the effort asked for, so no effort option goes with it; a Claude Code family being an alias the
/// CLI resolves itself); what the run names is kept; and a checkout with no such file, or no entry for the CLI, leaves the
/// CLI's own default.</summary>
public sealed class AgentDefaultsLawTests {
    private static IReadOnlyList<AgentModel> Catalog(AgentCli cli, string file) => cli.Models(stdout: File.ReadAllText(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Models", path3: file)));
    private static IReadOnlyList<AgentModel> Slugs(params string[] slugs) => [.. slugs.Select(selector: static slug => new AgentModel(DefaultEffort: null, Efforts: [], Name: null, Slug: slug))];

    [Fact]
    public void A_family_resolves_to_its_newest_listed_model() {
        Assert.Equal(expected: ("gpt-6.3-astra", "xhigh"), actual: AgentCli.Codex.ResolveFamily(catalog: Slugs("gpt-6-astra", "gpt-6.3-astra", "gpt-6.2-astra", "gpt-6.2-sol"), effort: "xhigh", family: "astra"));
        Assert.Equal(expected: ("gpt-6.3-astra", "xhigh"), actual: AgentCli.Codex.ResolveFamily(catalog: Catalog(cli: AgentCli.Codex, file: "codex.json"), effort: "xhigh", family: "astra"));
    }
    [Fact]
    public void A_family_of_several_words_needs_all_of_them() {
        var catalog = Slugs("gemini-pro-orchestrator", "gemini-pro-orchestrator-argon", "gemini-pro-orchestrator-neon", "gemini-4-neon-xhigh");

        Assert.Equal(expected: ("gemini-pro-orchestrator-neon", null), actual: AgentCli.Antigravity.ResolveFamily(catalog: catalog, effort: null, family: "orchestrator-neon"));
    }
    [Fact]
    public void An_Antigravity_family_at_an_effort_takes_the_slug_that_carries_it() {
        var catalog = Catalog(cli: AgentCli.Antigravity, file: "agy.txt");

        Assert.Equal(expected: ("gemini-4-neon-xhigh", null), actual: AgentCli.Antigravity.ResolveFamily(catalog: catalog, effort: "xhigh", family: "neon"));
        // An effort no slug of the family carries goes beside the family's newest slug.
        Assert.Equal(expected: ("gemini-4-neon-high", "ultra"), actual: AgentCli.Antigravity.ResolveFamily(catalog: catalog, effort: "ultra", family: "neon"));
    }
    [Fact]
    public void A_Claude_Code_family_is_its_own_alias() => Assert.Equal(expected: ("opus", "xhigh"), actual: AgentCli.Claude.ResolveFamily(catalog: [], effort: "xhigh", family: "opus"));
    [Fact]
    public void A_family_the_CLI_does_not_list_resolves_to_nothing() => Assert.Null(@object: AgentCli.Codex.ResolveFamily(catalog: Slugs("gpt-6.2-sol"), effort: "xhigh", family: "astra").Model);

    [Fact]
    public async Task What_a_run_names_is_kept_and_what_it_leaves_unset_comes_from_its_checkout() {
        var checkout = Checkout(json: """{ "defaults": { "claude": { "family": "opus", "effort": "xhigh" } } }""");

        try {
            Assert.Equal(expected: new AgentAsk(Defaulted: true, Effort: "xhigh", Model: "opus"), actual: await AgentDefaults.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, cli: AgentCli.Claude, effort: null, model: null, worktree: checkout));
            Assert.Equal(expected: new AgentAsk(Defaulted: true, Effort: "xhigh", Model: "sonnet"), actual: await AgentDefaults.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, cli: AgentCli.Claude, effort: null, model: "sonnet", worktree: checkout));
            Assert.Equal(expected: new AgentAsk(Defaulted: false, Effort: "low", Model: "sonnet"), actual: await AgentDefaults.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, cli: AgentCli.Claude, effort: "low", model: "sonnet", worktree: checkout));
            // No entry for the CLI leaves its own default.
            Assert.Equal(expected: new AgentAsk(Defaulted: false, Effort: null, Model: null), actual: await AgentDefaults.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, cli: AgentCli.Codex, effort: null, model: null, worktree: checkout));
        } finally {
            Directory.Delete(path: checkout, recursive: true);
        }
    }
    // A defaults file that cannot be read is no file: a run that would take its defaults is refused with why, rather than
    // run on the CLI's own; a run that names both takes nothing from it.
    [Theory]
    [InlineData("{ \"defaults\": ")]
    [InlineData("{ \"defaults\": { \"claude\": { \"family\": 4 } } }")]
    [InlineData("[]")]
    [InlineData("{ \"defaults\": \"bad\" }")]
    [InlineData("{ \"defaults\": { \"claude\": \"opus\" } }")]
    public async Task An_unreadable_defaults_file_refuses_a_run_that_would_use_it(string json) {
        var checkout = Checkout(json: json);

        try {
            var refused = await AgentDefaults.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, cli: AgentCli.Claude, effort: null, model: null, worktree: checkout);

            Assert.Null(refused.Model);
            Assert.StartsWith(expectedStartString: "the repository's defaults (", actualString: refused.Refusal, comparisonType: StringComparison.Ordinal);
            Assert.Equal(expected: new AgentAsk(Defaulted: false, Effort: "low", Model: "sonnet"), actual: await AgentDefaults.ResolveAsync(cancellationToken: TestContext.Current.CancellationToken, cli: AgentCli.Claude, effort: "low", model: "sonnet", worktree: checkout));
            Assert.Throws<InvalidDataException>(testCode: () => AgentDefaults.Read(cli: AgentCli.Claude, worktree: checkout));
        } finally {
            Directory.Delete(path: checkout, recursive: true);
        }
    }
    // A file that sets nothing for this CLI leaves a run its CLI's own defaults, as no file would.
    [Theory]
    [InlineData("{}")]
    [InlineData("{ \"other\": 1 }")]
    [InlineData("{ \"defaults\": null }")]
    [InlineData("{ \"defaults\": { \"codex\": { \"family\": \"gpt\" } } }")]
    [InlineData("{ \"defaults\": { \"claude\": null } }")]
    public void A_defaults_file_that_sets_nothing_for_the_CLI_is_as_good_as_none(string json) {
        var checkout = Checkout(json: json);

        try {
            Assert.Null(AgentDefaults.Read(cli: AgentCli.Claude, worktree: checkout));
        } finally {
            Directory.Delete(path: checkout, recursive: true);
        }
    }
    [Fact]
    public void The_defaults_are_read_from_the_checkout_and_not_above_it() {
        var outer = Checkout(json: """{ "defaults": { "claude": { "family": "opus" } } }""");
        var inner = Path.Combine(path1: outer, path2: "inner");

        try {
            Directory.CreateDirectory(path: Path.Combine(path1: inner, path2: "src"));
            File.WriteAllText(contents: "gitdir: elsewhere", path: Path.Combine(path1: inner, path2: ".git"));
            Assert.Equal(expected: "opus", actual: AgentDefaults.Read(cli: AgentCli.Claude, worktree: Path.Combine(path1: outer, path2: "src"))?.Family);
            // A linked worktree's top level (a .git file) ends the search: its own file, or none.
            Assert.Null(@object: AgentDefaults.Read(cli: AgentCli.Claude, worktree: Path.Combine(path1: inner, path2: "src")));
        } finally {
            Directory.Delete(path: outer, recursive: true);
        }
    }

    [Fact]
    public async Task Starting_and_relaying_resolve_the_checkouts_defaults_unless_explicitly_named() {
        using var checkout = new GitScratchCheckout();
        using var scratch = new ScratchStore();
        var store = scratch.Store;
        var runs = new AgentRuns(store: store, clock: TimeProvider.System, launcher: new StandInLauncher(store: store));

        checkout.Write(name: ".agents/puck-agents.json", text: """{ "defaults": { "claude": { "family": "opus", "effort": "xhigh" } } }""");
        checkout.Commit(message: "configure defaults");
        var defaulted = StandInLauncher.Status(await runs.StartAsync(cancellationToken: TestContext.Current.CancellationToken, request: new AgentStartRequest(Cli: "claude", Id: "one", Prompt: "Defaulted run.", Worktree: checkout.Root)));
        var explicitRun = StandInLauncher.Status(await runs.StartAsync(cancellationToken: TestContext.Current.CancellationToken, request: new AgentStartRequest(Cli: "claude", Effort: "low", Id: "explicit", Model: "sonnet", Prompt: "Explicit run.", Worktree: checkout.Root)));
        var one = store.Run(id: "one")!;
        var named = store.Run(id: "explicit")!;

        Assert.Equal(expected: ("opus", "xhigh", true), actual: (one.Model, one.Effort, one.Defaulted));
        Assert.Equal(expected: ("opus", "xhigh"), actual: (defaulted.Model, defaulted.Effort));
        Assert.Equal(expected: ("sonnet", "low", false), actual: (named.Model, named.Effort, named.Defaulted));
        Assert.Equal(expected: ("sonnet", "low"), actual: (explicitRun.Model, explicitRun.Effort));
        StandInLauncher.End(store: store, id: "one");
        StandInLauncher.Status(await runs.RelayAsync(cancellationToken: TestContext.Current.CancellationToken, id: "one", request: new AgentRelayRequest(Cli: "claude", Id: "two")));
        var two = store.Run(id: "two")!;

        Assert.Equal(expected: ("opus", "xhigh", true, "one"), actual: (two.Model, two.Effort, two.Defaulted, two.RelayOf));
    }

    // A checkout (a directory holding .git) with the given .agents/puck-agents.json.
    private static string Checkout(string json) {
        var root = Path.Combine(path1: Path.GetTempPath(), path2: $"puck-agents-defaults-{Guid.NewGuid():N}");

        Directory.CreateDirectory(path: Path.Combine(path1: root, path2: ".git"));
        Directory.CreateDirectory(path: Path.Combine(path1: root, path2: ".agents"));
        Directory.CreateDirectory(path: Path.Combine(path1: root, path2: "src"));
        File.WriteAllText(contents: json, path: Path.Combine(path1: root, path2: ".agents", path3: "puck-agents.json"));
        return root;
    }
}
