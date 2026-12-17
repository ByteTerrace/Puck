using Xunit;

namespace Puck.Cli.Agents.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="AgentCli.Read(IEnumerable{string})"/> reads each CLI's own event stream, as the CLI wrote it on real
/// turns, into one reading: the session it names (never an empty one), success only from that CLI's own end-of-turn
/// event, the agent's final message and the usage it reports, an unfinished stream as unfinished, a failed turn with the
/// CLI's own error, and a line that is not a JSON object, or a last line cut short, as no event at all.</summary>
public sealed class AgentStreamReadingLawTests {
    public static TheoryData<string, string, string, string, int> Succeeded => new() {
        { "claude", "first", AgentStreams.ClaudeSession, "06993b575423c543fb783d2128837acc2a73166c", 486 },
        { "claude", "resumed", AgentStreams.ClaudeSession, "RESUMED 06993b575423c543fb783d2128837acc2a73166c", 29 },
        { "codex", "first", AgentStreams.CodexSession, "d6d247f39859534218d8731af5a66f7a77cd6a48", 329 },
        { "codex", "resumed", AgentStreams.CodexSession, "RESUMED d6d247f39859534218d8731af5a66f7a77cd6a48", 360 },
        { "agy", "first", AgentStreams.AntigravitySession, "61a2f3c0c15a124f32c28fdc40842e30ee4e915f\n", 487 },
        { "agy", "resumed", AgentStreams.AntigravitySession, "RESUMED 61a2f3c0c15a124f32c28fdc40842e30ee4e915f\n", 647 },
    };
    public static TheoryData<string, string> Streams => new() {
        { "claude", "first" }, { "claude", "resumed" }, { "claude", "stopped" }, { "claude", "failed" },
        { "codex", "first" }, { "codex", "resumed" }, { "codex", "failed" },
        { "agy", "first" }, { "agy", "resumed" }, { "agy", "failed" },
    };

    // A reading with its usage as text, so two readings compare by value.
    private static (string? Session, bool Finished, bool Succeeded, string? Message, string? Error, string? Usage, int Events, string? Activity) Shape(AgentTurnReading reading) => (reading.Session, reading.Finished, reading.Succeeded, reading.Message, reading.Error, reading.Usage?.ToJsonString(), reading.Events, reading.Activity);

    [Theory]
    [MemberData(memberName: nameof(Succeeded))]
    public void A_finished_turn_reads_its_session_success_final_message_and_usage(string cli, string name, string session, string message, int outputTokens) {
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var reading = AgentStreams.Cli(cli: cli).Read(lines: lines);

        Assert.Equal(expected: session, actual: reading.Session);
        Assert.True(condition: reading.Finished);
        Assert.True(condition: reading.Succeeded);
        Assert.Null(@object: reading.Error);
        Assert.Equal(expected: message, actual: reading.Message);
        Assert.Equal(expected: outputTokens, actual: reading.Usage?["output_tokens"]?.GetValue<int>());
        Assert.Equal(expected: lines.Length, actual: reading.Events);
    }
    // A resumed turn continues the session its first turn opened, so `send` finds it in either.
    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("agy")]
    public void A_resumed_turn_names_the_session_its_first_turn_opened(string cli) {
        var reader = AgentStreams.Cli(cli: cli);

        Assert.Equal(expected: reader.Read(lines: AgentStreams.Lines(cli: cli, name: "first")).Session, actual: reader.Read(lines: AgentStreams.Lines(cli: cli, name: "resumed")).Session);
    }
    // Every prefix that stops short of the end-of-turn event is unfinished: nothing before that event, not an agent's
    // message that reads like an answer nor a command that exited 0, is success.
    [Theory]
    [MemberData(memberName: nameof(Succeeded))]
    public void A_stream_without_its_end_of_turn_event_is_unfinished(string cli, string name, string session, string message, int outputTokens) {
        _ = (message, outputTokens);
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var reader = AgentStreams.Cli(cli: cli);

        for (var count = 0; count < lines.Length; count++) {
            var reading = reader.Read(lines: lines[..count]);

            Assert.False(condition: reading.Finished, userMessage: $"{count} of {lines.Length} lines");
            Assert.False(condition: reading.Succeeded, userMessage: $"{count} of {lines.Length} lines");
            Assert.Null(@object: reading.Usage);
            Assert.Equal(expected: count, actual: reading.Events);
        }
        // The session is known from the stream's first event on.
        Assert.Equal(expected: session, actual: reader.Read(lines: lines[..1]).Session);
    }
    // While a turn runs, its reading names the latest step the agent took.
    [Theory]
    [InlineData("claude", "stopped", "\"name\":\"PowerShell\"", "PowerShell {\"command\":\"powershell -NoProfile -Command Start-Sleep -Seconds 600\"")]
    [InlineData("codex", "first", "\"id\":\"item_7\",\"type\":\"command_execution\"", "(completed)")]
    [InlineData("agy", "first", "\"step_index\":8,\"state\":\"DONE\"", "run_command {\"CommandLine\":\"git rev-parse HEAD\"}")]
    public void A_running_turn_names_its_latest_step(string cli, string name, string through, string activity) {
        var lines = AgentStreams.Lines(cli: cli, name: name);
        var last = Array.FindLastIndex(array: lines, match: line => line.Contains(value: through, comparisonType: StringComparison.Ordinal));

        Assert.True(condition: (last >= 0), userMessage: $"no line of {cli}/{name} holds {through}");
        var reading = AgentStreams.Cli(cli: cli).Read(lines: lines[..(last + 1)]);

        Assert.False(condition: reading.Finished);
        Assert.NotNull(@object: reading.Activity);
        Assert.True(condition: (reading.Activity.StartsWith(value: activity, comparisonType: StringComparison.Ordinal) || reading.Activity.EndsWith(value: activity, comparisonType: StringComparison.Ordinal)), userMessage: reading.Activity);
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
    // Codex reports its configuration warnings as error items of severity warning; a turn that succeeds after them has no
    // error, and one that has not ended yet does not read them as its failure.
    [Fact]
    public void A_codex_warning_is_no_error() {
        var lines = AgentStreams.Lines(cli: "codex", name: "first");

        Assert.Contains(collection: lines, filter: static line => line.Contains(value: "\"severity\":\"warning\"", comparisonType: StringComparison.Ordinal));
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
        var mixed = lines.SelectMany(selector: (line, index) => (IEnumerable<string>)[noise[index % noise.Length], line]).Append(element: "warning: the CLI printed this").ToArray();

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
