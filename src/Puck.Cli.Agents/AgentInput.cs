using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Puck.Cli.Agents;

/// <summary>One writer owns stdin. Only the peer's acknowledgment consumes a live correction.</summary>
internal sealed class AgentInput(AgentRunRecord run, AgentTurnRecord launch, AgentMail mail, StreamWriter input, Action<string> note) {
    private readonly Channel<JsonElement> m_replies = Channel.CreateUnbounded<JsonElement>();
    private int m_serial;
    private string? m_thread;
    private string? m_turn;
    private string? m_pending;
    private int m_number;

    public void Observe(string line) {
        if (!line.StartsWith(value: '{')) { return; }
        try {
            using var document = JsonDocument.Parse(json: line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { return; }
            if (root.TryGetProperty(propertyName: "id", value: out _) ||
                (root.TryGetProperty(propertyName: "isReplay", value: out var replay) && (replay.ValueKind == JsonValueKind.True))) {
                m_replies.Writer.TryWrite(item: root.Clone());
            }
        } catch (JsonException) { }
    }

    public async Task DeliverAsync(string prompt, CancellationToken cancellationToken) {
        try {
            if (run.Cli == AgentCli.Codex) {
                await RequestAsync(method: "initialize", args: new JsonObject {
                    ["clientInfo"] = new JsonObject { ["name"] = "puck", ["title"] = "Puck", ["version"] = "1" },
                }, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            } else {
                await WriteAsync(text: run.Cli.TurnInput(prompt: prompt), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                // agy consumes one complete conversation turn per line, with no in-turn steer.
                if (run.Cli == AgentCli.Antigravity) { return; }
            }
            using var poll = new PeriodicTimer(period: TimeSpan.FromMilliseconds(milliseconds: 250));
            do {
                while (m_replies.Reader.TryRead(item: out var reply)) {
                    if (!await ReceiveAsync(reply: reply, prompt: prompt, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false)) { return; }
                }
                if ((m_pending is not null) || ((m_turn is null) && (run.Cli == AgentCli.Codex))) { continue; }
                var (number, text) = mail.Waiting().FirstOrDefault();
                if (text is null) { continue; }
                m_number = number;
                if (run.Cli == AgentCli.Codex) {
                    var args = Parameters(text: text);
                    args["expectedTurnId"] = m_turn;
                    await RequestAsync(method: "turn/steer", args: args, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                    m_pending = m_turn;
                } else {
                    var message = JsonNode.Parse(json: run.Cli.TurnInput(prompt: text))!;
                    m_pending = Guid.NewGuid().ToString();
                    message["uuid"] = m_pending;
                    await WriteAsync(text: (message.ToJsonString() + "\n"), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                }
            } while (await poll.WaitForNextTickAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false));
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        } catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or KeyNotFoundException) {
            note(obj: $"input ended: {error.Message}");
        } finally {
            Puck.Abstractions.ChildProcess.CloseInput(input: input);
        }
    }

    private JsonObject Parameters(string text) => new() {
        ["threadId"] = m_thread, ["input"] = JsonNode.Parse(json: run.Cli.TurnInput(prompt: text)),
    };

    private async Task<bool> ReceiveAsync(JsonElement reply, string prompt, CancellationToken cancellationToken) {
        if (run.Cli == AgentCli.Claude) {
            if ((m_pending is not null) && reply.TryGetProperty(propertyName: "uuid", value: out var uuid) && (uuid.GetString() == m_pending)) { Acknowledge(); }
            return true;
        }
        var id = reply.GetProperty(propertyName: "id");
        if (reply.TryGetProperty(propertyName: "method", value: out var method)) {
            // A headless adapter cannot grant permission or answer on behalf of the owner.
            var refusal = new JsonObject {
                ["id"] = JsonNode.Parse(json: id.GetRawText()),
                ["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"No interactive handler for {method.GetString()}" },
            };
            await WriteAsync(text: (refusal.ToJsonString() + "\n"), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            return true;
        }
        if ((id.ValueKind != JsonValueKind.Number) || (id.GetInt32() != m_serial)) { return true; }
        if (!reply.TryGetProperty(propertyName: "result", value: out var result)) {
            note(obj: $"Codex refused request {m_serial}: {AgentCli.Clip(text: reply.GetRawText())}");
            // A rejected steer is still queued. Let the original turn finish.
            return (m_serial > 3);
        }
        switch (m_serial) {
            case 1:
                await WriteAsync(text: "{\"method\":\"initialized\"}\n", cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                var args = new JsonObject { ["cwd"] = run.Worktree };
                if (launch.Session is { } session) { args["threadId"] = session; }
                if (run.Model is { Length: > 0 }) { args["model"] = run.Model; }
                await RequestAsync(method: ((launch.Session is null) ? "thread/start" : "thread/resume"), args: args, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                break;
            case 2:
                m_thread = result.GetProperty(propertyName: "thread").GetProperty(propertyName: "id").GetString();
                var start = Parameters(text: prompt);
                if (run.Effort is { Length: > 0 }) { start["effort"] = run.Effort; }
                await RequestAsync(method: "turn/start", args: start, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                break;
            case 3:
                m_turn = result.GetProperty(propertyName: "turn").GetProperty(propertyName: "id").GetString();
                break;
            default:
                if (result.GetProperty(propertyName: "turnId").GetString() == m_turn) { Acknowledge(); }
                break;
        }
        return true;
    }
    private void Acknowledge() {
        mail.Delivered(number: m_number);
        note(obj: $"message {m_number} accepted by {run.Cli.Name}");
        m_pending = null;
    }
    private Task RequestAsync(string method, JsonObject args, CancellationToken cancellationToken) =>
        WriteAsync(text: (new JsonObject { ["id"] = ++m_serial, ["method"] = method, ["params"] = args }.ToJsonString() + "\n"), cancellationToken: cancellationToken);
    private async Task WriteAsync(string text, CancellationToken cancellationToken) {
        await input.WriteAsync(buffer: text.AsMemory(), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        await input.FlushAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }
}
