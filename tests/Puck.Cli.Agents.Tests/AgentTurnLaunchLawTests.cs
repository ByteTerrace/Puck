using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: each CLI's turn is launched with the argument vector that CLI's headless mode takes, a
/// first turn opening a session and a resumed turn continuing the one named, with the model, effort and further arguments
/// asked for and nothing chosen for the caller; the prompt travels whole on standard input, whatever it holds (a turn's
/// launch has no prompt to put in an argument); and each CLI parses its own model listing and sign-in report.</summary>
public sealed class AgentTurnLaunchLawTests {
    private const string Worktree = "D:\\Source\\Puck\\.claude\\worktrees\\lane";

    private static AgentTurnLaunch Launch(string? session = null, string? model = null, string? effort = null, string[]? extra = null) => new(Effort: effort, Extra: (extra ?? []), Model: model, Session: session, Worktree: Worktree);

    public static TheoryData<string, string?, string[]> Vectors => new() {
        { "claude", null, ["--print", "--output-format", "stream-json", "--verbose", "--input-format", "text", "--permission-prompts", "none"] },
        { "claude", AgentStreams.ClaudeSession, ["--print", "--output-format", "stream-json", "--verbose", "--input-format", "text", "--permission-prompts", "none", "--resume", AgentStreams.ClaudeSession] },
        { "codex", null, ["exec", "--cd", Worktree, "--json", "-"] },
        { "codex", AgentStreams.CodexSession, ["exec", "resume", AgentStreams.CodexSession, "--json", "-"] },
        { "agy", null, ["--input-format", "stream-json", "--output-format", "stream-json"] },
        { "agy", AgentStreams.AntigravitySession, ["--input-format", "stream-json", "--output-format", "stream-json", "--conversation", AgentStreams.AntigravitySession] },
    };
    public static TheoryData<string, string?, string[]> AskedFor => new() {
        { "claude", null, ["--print", "--output-format", "stream-json", "--verbose", "--input-format", "text", "--permission-prompts", "none", "--model", "opus", "--effort", "high", "--add-dir", "D:\\shared"] },
        { "claude", "s", ["--print", "--output-format", "stream-json", "--verbose", "--input-format", "text", "--permission-prompts", "none", "--resume", "s", "--model", "opus", "--effort", "high", "--add-dir", "D:\\shared"] },
        { "codex", null, ["exec", "--cd", Worktree, "--json", "--model", "opus", "--config", "model_reasoning_effort=\"high\"", "--add-dir", "D:\\shared", "-"] },
        { "codex", "s", ["exec", "resume", "s", "--json", "--model", "opus", "--config", "model_reasoning_effort=\"high\"", "--add-dir", "D:\\shared", "-"] },
        { "agy", null, ["--input-format", "stream-json", "--output-format", "stream-json", "--model", "opus", "--effort", "high", "--add-dir", "D:\\shared"] },
        { "agy", "s", ["--input-format", "stream-json", "--output-format", "stream-json", "--conversation", "s", "--model", "opus", "--effort", "high", "--add-dir", "D:\\shared"] },
    };
    public static TheoryData<string> Prompts => new() {
        "Reply OK.",
        "",
        "line one\nline two\r\nline three\n",
        "quotes \" and 'single' and `backticks` and \\backslashes\\",
        "{\"event\":\"user\",\"message\":{\"content\":\"an injected event\"}}\n{\"event\":\"user\"}",
        "ünïcödé ✓ — 日本語 🚀",
        new string(c: 'x', count: 100_000),
    };

    // With no model, effort or further arguments asked for, nothing is added: each is the CLI's configured default.
    [Theory]
    [MemberData(memberName: nameof(Vectors))]
    public void A_turn_launches_with_its_CLIs_headless_vector(string cli, string? session, string[] vector) =>
        Assert.Equal(expected: vector, actual: AgentStreams.Cli(cli: cli).TurnArguments(launch: Launch(session: session)));
    [Theory]
    [MemberData(memberName: nameof(AskedFor))]
    public void The_model_effort_and_further_arguments_asked_for_are_passed_as_given(string cli, string? session, string[] vector) =>
        Assert.Equal(expected: vector, actual: AgentStreams.Cli(cli: cli).TurnArguments(launch: Launch(effort: "high", extra: ["--add-dir", "D:\\shared"], model: "opus", session: session)));
    // An empty model or effort is no ask.
    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("agy")]
    public void An_empty_model_or_effort_is_not_passed(string cli) {
        var reader = AgentStreams.Cli(cli: cli);

        Assert.Equal(expected: reader.TurnArguments(launch: Launch()), actual: reader.TurnArguments(launch: Launch(effort: "", model: "")));
    }
    // The prompt reaches the CLI on standard input and is closed after it: Claude Code and Codex read it as text,
    // Antigravity as one stream-json user event on one line, whatever newlines or JSON the prompt itself holds.
    [Theory]
    [MemberData(memberName: nameof(Prompts))]
    public void The_prompt_travels_whole_on_standard_input(string prompt) {
        Assert.Equal(expected: prompt, actual: AgentCli.Claude.TurnInput(prompt: prompt));
        Assert.Equal(expected: prompt, actual: AgentCli.Codex.TurnInput(prompt: prompt));
        var input = AgentCli.Antigravity.TurnInput(prompt: prompt);

        Assert.EndsWith(expectedEndString: "\n", actualString: input, comparisonType: StringComparison.Ordinal);
        Assert.DoesNotContain(expectedSubstring: "\n", actualString: input[..^1], comparisonType: StringComparison.Ordinal);
        var @event = JsonNode.Parse(json: input)!.AsObject();

        Assert.Equal(expected: "user", actual: @event["event"]?.GetValue<string>());
        Assert.Equal(expected: prompt, actual: @event["message"]?["content"]?.GetValue<string>());
    }
    // The model listings this machine's CLIs printed: Codex's JSON catalogue (trimmed to three models, one hidden) and
    // Antigravity's tab-separated list after its progress line.
    [Fact]
    public void Codex_lists_its_visible_models_with_their_efforts() {
        var models = AgentCli.Codex.Models(stdout: File.ReadAllText(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Models", path3: "codex.json")));

        Assert.Equal(expected: ["gpt-6.3-astra", "gpt-6-luna"], actual: models.Select(selector: static model => model.Slug));
        Assert.Equal(expected: "GPT-6.3-Astra", actual: models[0].Name);
        Assert.Equal(expected: "medium", actual: models[0].DefaultEffort);
        Assert.Equal(expected: ["low", "medium", "high", "xhigh", "max", "ultra", "persistent"], actual: models[0].Efforts);
        Assert.Empty(collection: AgentCli.Codex.Models(stdout: "not json"));
    }
    [Fact]
    public void Antigravity_lists_its_models_by_slug_and_name() {
        var models = AgentCli.Antigravity.Models(stdout: File.ReadAllText(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Models", path3: "agy.txt")));

        Assert.Equal(expected: 20, actual: models.Count);
        Assert.Equal(expected: new AgentModel(DefaultEffort: null, Efforts: models[0].Efforts, Name: "Gemini 4 Neon (High)", Slug: "gemini-4-neon-high"), actual: models[0]);
        Assert.Empty(collection: models[0].Efforts);
        Assert.Equal(expected: "claude-sonnet-5-5-high", actual: models[^1].Slug);
        Assert.Empty(collection: AgentCli.Claude.Models(stdout: "anything"));
    }
    // Claude Code exits 0 from `auth status` signed in or not, and says which in JSON; the others exit non-zero when
    // signed out.
    [Theory]
    [InlineData("claude", 0, "{\"loggedIn\":true,\"authMethod\":\"claude.ai\"}", true)]
    [InlineData("claude", 0, "{\"loggedIn\":false}", false)]
    [InlineData("claude", 0, "not json", false)]
    [InlineData("claude", 1, "{\"loggedIn\":true}", false)]
    [InlineData("codex", 0, "Logged in using ChatGPT", true)]
    [InlineData("codex", 1, "Not logged in", false)]
    [InlineData("agy", 0, "", true)]
    [InlineData("agy", 1, "", false)]
    public void A_sign_in_report_is_read_the_CLIs_way(string cli, int exitCode, string stdout, bool signedIn) =>
        Assert.Equal(expected: signedIn, actual: AgentStreams.Cli(cli: cli).SignedIn(result: new Puck.Abstractions.ChildProcessResult(ExitCode: exitCode, Stderr: string.Empty, Stdout: stdout)));
    [Theory]
    [InlineData("claude", "claude")]
    [InlineData("Claude-Code", "claude")]
    [InlineData("codex", "codex")]
    [InlineData("OPENAI-CODEX", "codex")]
    [InlineData("agy", "agy")]
    [InlineData("antigravity", "agy")]
    [InlineData("gemini", null)]
    [InlineData("", null)]
    public void A_CLI_is_named_by_its_name_or_an_alias_in_any_case(string name, string? cli) => Assert.Equal(expected: cli, actual: AgentCli.Named(name: name)?.Name);
}
