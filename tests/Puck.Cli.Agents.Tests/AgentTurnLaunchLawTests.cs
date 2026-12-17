using System.Text.Json.Nodes;

using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: each CLI's turn is launched with the argument vector that CLI's headless mode takes, a
/// first turn opening a session and a resumed turn continuing the one named, with the model, effort and further arguments
/// asked for and nothing chosen for the caller; the prompt is never an argument but always travels on standard input,
/// whole, whatever it holds.</summary>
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
    // A turn's arguments are built without its prompt, so no brief, however long, meets the command-line limit.
    [Theory]
    [MemberData(memberName: nameof(Vectors))]
    public void No_argument_carries_the_prompt(string cli, string? session, string[] vector) {
        _ = vector;
        var arguments = AgentStreams.Cli(cli: cli).TurnArguments(launch: Launch(session: session));

        Assert.True(condition: (string.Join(separator: ' ', values: arguments).Length < 512));
        Assert.DoesNotContain(collection: arguments, filter: static argument => (argument is "-p" or "--prompt"));
    }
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
