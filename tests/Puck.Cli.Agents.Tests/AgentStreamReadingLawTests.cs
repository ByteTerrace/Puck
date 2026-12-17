using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentCli.Read(IEnumerable{string})"/> reads each CLI's own event stream, as the CLI wrote it on real
/// turns, into one reading: the session it names (never an empty one), success only from that CLI's own end-of-turn
/// event, the agent's final message and the usage it reports, an unfinished stream as unfinished, a failed turn with the
/// CLI's own error, and a line that is not a JSON object, or a last line cut short, as no event at all.</summary>
public sealed class AgentStreamReadingLawTests {
    public static TheoryData<string, string> Streams => new() {
        { "claude", "first" }, { "claude", "resumed" }, { "claude", "stopped" }, { "claude", "failed" },
        { "codex", "first" }, { "codex", "resumed" }, { "codex", "failed" },
        { "agy", "first" }, { "agy", "resumed" }, { "agy", "failed" },
    };
    public static TheoryData<string, string, string, string, int> Succeeded => new() {
        { "claude", "first", AgentStreams.ClaudeSession, "06993b575423c543fb783d2128837acc2a73166c", 486 },
        { "claude", "resumed", AgentStreams.ClaudeSession, "RESUMED 06993b575423c543fb783d2128837acc2a73166c", 29 },
        { "codex", "first", AgentStreams.CodexSession, "d6d247f39859534218d8731af5a66f7a77cd6a48", 329 },
        { "codex", "resumed", AgentStreams.CodexSession, "RESUMED d6d247f39859534218d8731af5a66f7a77cd6a48", 360 },
        { "agy", "first", AgentStreams.AntigravitySession, "61a2f3c0c15a124f32c28fdc40842e30ee4e915f\n", 487 },
        { "agy", "resumed", AgentStreams.AntigravitySession, "RESUMED 61a2f3c0c15a124f32c28fdc40842e30ee4e915f\n", 647 },
    };

    // A reading with its usage as text, so two readings compare by value.
    private static (string? Session, bool Finished, bool Succeeded, string? Message, string? Error, string? Usage, int Events, string? Activity) Shape(AgentTurnReading reading) => (reading.Session, reading.Finished, reading.Succeeded, reading.Message, reading.Error, reading.Usage?.GetRawText(), reading.Events, reading.Activity);

    [InlineData("claude", "first", "claude-haiku-5-5")]
    [InlineData("codex", "first", null)]
    [InlineData("agy", "first", null)]
    [Theory]
    public void A_turn_reads_the_model_its_start_event_names(string cli, string name, string? model) => Assert.Equal(expected: model, actual: AgentStreams.Cli(cli: cli).Read(lines: AgentStreams.Lines(cli: cli, name: name)).Model);
    [Fact]
    public void Antigravity_reads_the_session_and_model_before_the_first_step() {
        var reading = AgentCli.Antigravity.Read(lines: AgentStreams.Lines(cli: "agy", name: "init"));

        Assert.Equal(expected: ("12777cc3-d856-4b94-8e9a-6a453e52a08a", "gemini-4-neon-high"), actual: (reading.Session, reading.Model));
    }
    [MemberData(memberName: nameof(Succeeded))]
    [Theory]
    public void A_finished_turn_reads_its_session_success_final_message_and_usage(string cli, string name, string session, string message, int outputTokens) {
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var reading = AgentStreams.Cli(cli: cli).Read(lines: lines);

        Assert.Equal(expected: session, actual: reading.Session);
        Assert.True(condition: reading.Finished);
        Assert.True(condition: reading.Succeeded);
        Assert.Null(@object: reading.Error);
        Assert.Equal(expected: message, actual: reading.Message);
        Assert.Equal(expected: outputTokens, actual: reading.Usage?.GetProperty(propertyName: "output_tokens").GetInt32());
        Assert.Equal(expected: lines.Length, actual: reading.Events);
    }
    // Every prefix that stops short of the end-of-turn event is unfinished: nothing before that event, not an agent's
    // message that reads like an answer nor a command that exited 0, is success.
    [Theory]
    [MemberData(memberName: nameof(Succeeded))]
    public void A_stream_without_its_end_of_turn_event_is_unfinished(string cli, string name, string session, string message, int outputTokens) {
        _ = (message, outputTokens);
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var reader = AgentStreams.Cli(cli: cli);

        for (var count = 0; (count < lines.Length); count++) {
            var reading = reader.Read(lines: lines[..count]);

            Assert.False(condition: reading.Finished, userMessage: $"{count} of {lines.Length} lines");
            Assert.False(condition: reading.Succeeded, userMessage: $"{count} of {lines.Length} lines");
            Assert.Null(@object: reading.Usage);
            Assert.Equal(expected: count, actual: reading.Events);
        }
        // The session is known from the stream's first event on.
        Assert.Equal(expected: session, actual: reader.Read(lines: lines[..1]).Session);
    }
    // While a turn runs, its reading names the latest step the agent took, clipped to one line.
    [Theory]
    [InlineData("claude", "stopped", "\"name\":\"PowerShell\"", "PowerShell {\"command\":\"powershell -NoProfile -Command Start-Sleep -Seconds 600\",\"description\":\"Sleep for 600 seconds as requested\"…")]
    [InlineData("codex", "first", "\"id\":\"item_7\",\"type\":\"command_execution\"", "\"C:\\\\Program Files\\\\PowerShell\\\\7\\\\pwsh.exe\" -Command 'git add smoke.txt; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE… (completed)")]
    [InlineData("agy", "first", "\"step_index\":8,\"state\":\"DONE\"", "run_command {\"CommandLine\":\"git rev-parse HEAD\"}")]
    public void A_running_turn_names_its_latest_step(string cli, string name, string through, string activity) {
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var last = Array.FindLastIndex(array: lines, match: line => line.Contains(comparisonType: StringComparison.Ordinal, value: through));

        Assert.True(condition: (last >= 0), userMessage: $"no line of {cli}/{name} holds {through}");
        var reading = AgentStreams.Cli(cli: cli).Read(lines: lines[..(last + 1)]);

        Assert.False(condition: reading.Finished);
        Assert.Equal(expected: activity, actual: reading.Activity);
    }
    // SYNTHETIC (one Codex event): an agent's message is the activity clipped to one line of 160 characters, and the
    // message whole.
    [Fact]
    public void A_long_message_is_clipped_in_the_activity_and_whole_in_the_message() {
        var said = string.Join(separator: "\n", values: Enumerable.Range(count: 40, start: 0).Select(selector: static line => $"line {line} of the answer"));
        var reading = AgentCli.Codex.Read(lines: [$"{{\"type\":\"item.completed\",\"item\":{{\"id\":\"item_1\",\"type\":\"agent_message\",\"text\":{System.Text.Json.JsonSerializer.Serialize(value: said)}}}}}"]);

        Assert.Equal(expected: said, actual: reading.Message);
        Assert.Equal(expected: 160, actual: reading.Activity?.Length);
        Assert.EndsWith(expectedEndString: "…", actualString: reading.Activity, comparisonType: StringComparison.Ordinal);
        Assert.DoesNotContain(expectedSubstring: "\n", actualString: reading.Activity, comparisonType: StringComparison.Ordinal);
    }
    // Each CLI's failure as it reported one: Claude Code an API error (is_error with subtype "success"), Codex a
    // turn.failed after an error event, Antigravity an ERROR result with an empty conversation id.
    [Theory]
    [InlineData("claude", "93484dcd-2ef1-4ff6-91ef-2a1b430f15b2", "api_error: There's an issue with the selected model (no-such-model-puck).")]
    [InlineData("codex", "01a28148-31f0-7291-9421-8bec4c05eb7a", "The 'no-such-model-puck' model is not supported when using Codex with a ChatGPT account.")]
    [InlineData("agy", null, "ERROR: invalid model selection (--model \"no-such-model-puck\" --effort \"\"): model no-such-model-puck is not recognized")]
    public void A_failed_turn_is_finished_unsucceeded_and_says_why(string cli, string? session, string error) {
        var reading = AgentStreams.Cli(cli: cli).Read(lines: AgentStreams.Lines(cli: cli, name: "failed"));

        Assert.True(condition: reading.Finished);
        Assert.False(condition: reading.Succeeded);
        Assert.Equal(expected: session, actual: reading.Session);
        Assert.NotNull(@object: reading.Error);
        Assert.StartsWith(expectedStartString: error, actualString: reading.Error, comparisonType: StringComparison.Ordinal);
        Assert.DoesNotContain(expectedSubstring: "\n", actualString: reading.Error, comparisonType: StringComparison.Ordinal);
    }
    // The real Codex failure repeats its message in an error event before turn.failed; turn.failed alone says why too.
    [Fact]
    public void Codex_turn_failed_alone_says_why() {
        var lines = AgentStreams.Lines(cli: "codex", name: "failed").Where(predicate: static line => !line.StartsWith(comparisonType: StringComparison.Ordinal, value: "{\"type\":\"error\"")).ToArray();
        var reading = AgentCli.Codex.Read(lines: lines);

        Assert.Equal(expected: 5, actual: reading.Events);
        Assert.True(condition: reading.Finished);
        Assert.Equal(expected: "The 'no-such-model-puck' model is not supported when using Codex with a ChatGPT account.", actual: reading.Error);
    }
    // SYNTHETIC shapes, one event each, for branches no recorded stream reaches: Claude Code's error subtypes and a result
    // with no terminal reason, and an empty session id from Claude Code and Codex.
    [Theory]
    [InlineData("{\"type\":\"result\",\"subtype\":\"error_max_turns\",\"is_error\":true,\"terminal_reason\":\"max_turns\",\"result\":\"Reached the turn limit.\"}", "error_max_turns: Reached the turn limit.")]
    [InlineData("{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true}", "error_during_execution: ")]
    [InlineData("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"Credit balance is too low\"}", "error: Credit balance is too low")]
    [InlineData("{\"type\":\"result\",\"is_error\":false,\"result\":\"no subtype\"}", "error: no subtype")]
    public void A_Claude_Code_failure_is_named_by_its_error_kind(string line, string error) {
        var reading = AgentCli.Claude.Read(lines: [line]);

        Assert.True(condition: reading.Finished);
        Assert.False(condition: reading.Succeeded);
        Assert.Equal(expected: error, actual: reading.Error);
    }
    [InlineData("claude", "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"\"}", "{\"type\":\"assistant\",\"session_id\":\"s-2\"}")]
    [InlineData("codex", "{\"type\":\"thread.started\",\"thread_id\":\" \"}", "{\"type\":\"thread.started\",\"thread_id\":\"s-2\"}")]
    [InlineData("agy", "{\"event\":\"init\",\"conversation_id\":\"\"}", "{\"event\":\"step_update\",\"step_update\":{\"conversation_id\":\"s-2\",\"state\":\"ACTIVE\"}}")]
    [Theory]
    public void An_empty_session_id_is_no_session_and_a_later_one_is_read(string cli, string empty, string named) {
        var reader = AgentStreams.Cli(cli: cli);

        Assert.Null(@object: reader.Read(lines: [empty]).Session);
        Assert.Equal(expected: "s-2", actual: reader.Read(lines: [empty, named]).Session);
    }
    // Antigravity names its conversation in every step and in its result, so a stream read from after its init event
    // still has it.
    [Fact]
    public void Antigravity_names_its_conversation_without_its_init_event() {
        var lines = AgentStreams.Lines(cli: "agy", name: "first");

        Assert.StartsWith(expectedStartString: "{\"event\":\"init\"", actualString: lines[0], comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: AgentStreams.AntigravitySession, actual: AgentCli.Antigravity.Read(lines: lines[1..2]).Session);
        Assert.Equal(expected: AgentStreams.AntigravitySession, actual: AgentCli.Antigravity.Read(lines: lines[^1..]).Session);
    }
    // Codex reports its configuration warnings as error items of severity warning; a turn that succeeds after them has no
    // error, and one that has not ended yet does not read them as its failure.
    [Fact]
    public void A_codex_warning_is_no_error() {
        var lines = AgentStreams.Lines(cli: "codex", name: "first");

        Assert.Contains(collection: lines, filter: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "\"severity\":\"warning\""));
        Assert.Null(@object: AgentStreams.Cli(cli: "codex").Read(lines: lines[..3]).Error);
    }
    // Success is read only from the reading CLI's own end-of-turn event: another CLI's successful stream ends no turn.
    [Theory]
    [MemberData(memberName: nameof(Succeeded))]
    public void Only_the_CLIs_own_end_of_turn_event_ends_its_turn(string cli, string name, string session, string message, int outputTokens) {
        _ = (session, message, outputTokens);
        var lines = AgentStreams.Lines(cli: cli, name: name);

        foreach (var other in AgentCli.All.Where(predicate: other => (other.Name != cli))) {
            var reading = other.Read(lines: lines);

            Assert.False(condition: reading.Finished, userMessage: $"{other.Name} read {cli}/{name} as finished");
            Assert.False(condition: reading.Succeeded, userMessage: $"{other.Name} read {cli}/{name} as succeeded");
        }
    }
    // A line that is not a JSON object (a CLI's stray print, a blank line, an array) is no event and changes nothing.
    [Theory]
    [MemberData(memberName: nameof(Streams))]
    public void A_line_that_is_not_a_JSON_object_is_skipped(string cli, string name) {
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var reader = AgentStreams.Cli(cli: cli);
        var noise = new[] { "", "not json", "{not json", "[1,2,3]", "\"text\"", "null", "{\"type\":" };
        var mixed = lines.SelectMany(selector: (line, index) => ((IEnumerable<string>)[noise[(index % noise.Length)], line])).Append(element: "warning: the CLI printed this").ToArray();

        Assert.Equal(expected: Shape(reading: reader.Read(lines: lines)), actual: Shape(reading: reader.Read(lines: mixed)));
    }
    // A last line still being written is no event: the turn it would have ended is not ended by half of it.
    [Theory]
    [MemberData(memberName: nameof(Streams))]
    public void A_partial_last_line_is_no_event(string cli, string name) {
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var last = lines[^1];
        var reader = AgentStreams.Cli(cli: cli);

        foreach (var cut in new[] { 1, (last.Length / 2), (last.Length - 1) }) {
            var reading = reader.Read(lines: [.. lines[..^1], last[..cut]]);

            Assert.Equal(expected: (lines.Length - 1), actual: reading.Events);
            Assert.False(condition: reading.Finished, userMessage: $"{cli}/{name} cut at {cut}");
        }
    }
}
