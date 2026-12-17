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

    public static TheoryData<string> Prompts => new() {
        "Reply OK.",
        "",
        "line one\nline two\r\nline three\n",
        "quotes \" and 'single' and `backticks` and \\backslashes\\",
        "{\"event\":\"user\",\"message\":{\"content\":\"an injected event\"}}\n{\"event\":\"user\"}",
        "ünïcödé ✓ — 日本語 🚀",
        new string(c: 'x', count: 100_000),
    };

    // Only the command, resume operand, caller's forwarded tail and stdin marker are positional.
    // Each switch must occur once with its own value, regardless of the order of independent switches.
    [Theory]
    [InlineData("claude", null)]
    [InlineData("claude", AgentStreams.ClaudeSession)]
    [InlineData("codex", null)]
    [InlineData("codex", AgentStreams.CodexSession)]
    [InlineData("agy", null)]
    [InlineData("agy", AgentStreams.AntigravitySession)]
    public void A_headless_turn_selects_the_requested_session_and_only_the_requested_overrides(string cli, string? session) {
        var reader = AgentStreams.Cli(cli: cli);

        foreach (var configured in new[] { false, true }) {
            string[] extra = (configured ? ["--add-dir", @"D:\shared files", "--add-dir", @"D:\second"] : []);
            var launch = (configured ? Launch(effort: "high", extra: extra, model: "opus", session: session) : Launch(session: session));
            var words = reader.TurnArguments(launch: launch).ToList();

            void Require(string name, string? value = null) {
                var index = words.IndexOf(item: name);

                Assert.True(condition: (index >= 0), userMessage: $"Missing {name} in {cli} launch");
                if (value is not null) { Assert.Equal(expected: value, actual: words[(index + 1)]); }
                words.RemoveRange(count: ((value is null) ? 1 : 2), index: index);
            }

            if (cli == "codex") {
                string[] prefix = ((session is null) ? ["exec"] : ["exec", "resume", session]);

                Assert.Equal(expected: prefix, actual: words.Take(count: prefix.Length));
                words.RemoveRange(index: 0, count: prefix.Length);
                Assert.Equal(expected: "-", actual: words[^1]);
                words.RemoveAt(index: (words.Count - 1));
            }
            Assert.Equal(expected: extra, actual: words.TakeLast(count: extra.Length));
            words.RemoveRange(index: (words.Count - extra.Length), count: extra.Length);
            if (cli == "codex") {
                Require("--json");
                if (session is null) { Require(name: "--cd", value: Worktree); }
            } else {
                Require(name: "--output-format", value: "stream-json");
                Require(name: "--input-format", value: ((cli == "agy") ? "stream-json" : "text"));
                if (cli == "claude") {
                    Require("--print");
                    Require("--verbose");
                    Require(name: "--permission-prompts", value: "none");
                }
                if (session is not null) { Require(name: ((cli == "agy") ? "--conversation" : "--resume"), value: session); }
            }
            if (configured) {
                Require(name: "--model", value: "opus");
                if (cli == "codex") { Require(name: "--config", value: "model_reasoning_effort=\"high\""); } else { Require(name: "--effort", value: "high"); }
            }
            Assert.Empty(collection: words);
        }
    }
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

        Assert.EndsWith(actualString: input, comparisonType: StringComparison.Ordinal, expectedEndString: "\n");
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
    // SYNTHETIC sign-in reports cover failures that the turn streams cannot record.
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
    [InlineData("claude", "claude")]
    [InlineData("Claude-Code", "claude")]
    [InlineData("codex", "codex")]
    [InlineData("OPENAI-CODEX", "codex")]
    [InlineData("agy", "agy")]
    [InlineData("antigravity", "agy")]
    [InlineData("gemini", null)]
    [InlineData("", null)]
    [Theory]
    public void A_CLI_is_named_by_its_name_or_an_alias_in_any_case(string name, string? cli) => Assert.Equal(expected: cli, actual: AgentCli.Named(name: name)?.Name);
}
