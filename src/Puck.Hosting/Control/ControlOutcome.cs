namespace Puck.Hosting;

/// <summary>What one admitted request came to, readable after the call that made it has ended. A call that stops
/// waiting (its deadline, a cancel, a lost connection) closes its ingress, which decides the fate of every line: one
/// still queued never runs, and one the pump had taken settles as it would have.</summary>
public interface IControlOutcome {
    /// <summary>Gets a task that completes, never faulting, once nothing about the request is still to be decided. It
    /// stays incomplete while the host's pump is stopped or a tick the request waits for has not applied.</summary>
    Task Settled { get; }

    /// <summary>Returns what is known now: the request's answer once <see cref="Settled"/>, and before that a status of
    /// <c>unknown</c> that says which lines settled, which is in flight and which never ran.</summary>
    /// <returns>The answer, carrying the original request's id.</returns>
    ControlResponse Read();
}

// A console script's lines as they settle. The pump settles them, a worker may close the ingress at any moment, and an
// outcome request reads them from another connection, so every member holds the gate.
internal sealed class ControlScript : IControlOutcome {
    private readonly Lock m_gate = new();
    private readonly (int Line, string Command)[] m_lines;
    private readonly bool m_multiline;
    private readonly long m_requestId;
    private readonly List<ControlCommandResult> m_results = [];
    private readonly TaskCompletionSource m_settled = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

    private bool m_closed;
    private int m_dropped;
    private int m_queued;
    private bool m_queueing = true;
    private int m_remaining = ControlLimits.OutputCharacters;

    public ControlScript(ControlRequest request) {
        m_lines = request.ReadCommands();
        m_multiline = (request.Command!.IndexOfAny(anyOf: ['\r', '\n']) >= 0);
        m_requestId = request.Id;
    }

    public IReadOnlyList<(int Line, string Command)> Lines => m_lines;
    // Every line answered for itself, none of them dropped.
    public bool Ran {
        get { lock (m_gate) { return (m_results.Count == m_lines.Length); } }
    }
    public Task Settled => m_settled.Task;

    // The lines the session took: the queued ones less those its close dropped.
    private int Taken => (m_queued - m_dropped);

    // One line reached the session's queue.
    public void Queued() {
        lock (m_gate) { m_queued++; }
    }
    // No further line will be queued, whether or not all of them were.
    public void QueueingEnded() {
        lock (m_gate) {
            m_queueing = false;
            Decide();
        }
    }
    // The session closed, dropping the last lines of its queue.
    public void Closed(int dropped) {
        lock (m_gate) {
            m_closed = true;
            m_dropped += dropped;
            Decide();
        }
    }
    // The line in flight settled; a settling session has at most one.
    public void Settle(in Commands.CommandResult result) {
        lock (m_gate) {
            if (m_results.Count == m_lines.Length) { return; }
            Add(bounded: new ControlResponse(
                ClearTranscript: result.ClearTranscript,
                Id: m_requestId,
                IsError: result.IsError,
                Output: result.Output,
                Status: (result.IsError ? "refused" : (string.IsNullOrEmpty(value: result.Output) ? "submitted" : "completed"))
            ), into: m_results, remaining: ref m_remaining);
            Decide();
        }
    }
    public ControlResponse Read() {
        lock (m_gate) {
            var results = new List<ControlCommandResult>(collection: m_results);
            var remaining = m_remaining;

            while (results.Count < m_lines.Length) {
                // Nothing decides a line until its turn comes or its session closes; a closed session runs none it
                // had not taken.
                var taken = (!m_closed || m_queueing || (results.Count < Taken));

                Add(bounded: new ControlResponse(
                    Id: m_requestId,
                    IsError: true,
                    Output: (taken
                        ? ((results.Count == m_results.Count) ? "[control: in flight: this line has not settled yet]" : "[control: waiting behind the line in flight]")
                        : "[control: not run: its session closed first, so it changed nothing]"),
                    Status: (taken ? "unknown" : "refused")
                ), into: results, remaining: ref remaining);
            }

            var failed = results.Any(predicate: static result => result.IsError);
            var undecided = results.Any(predicate: static result => (result.Status == "unknown"));

            return new ControlResponse(
                m_requestId,
                (undecided ? "unknown" : (failed ? "refused" : (results.Any(predicate: static result => !string.IsNullOrEmpty(value: result.Output)) ? "completed" : "submitted"))),
                (m_multiline ? string.Empty : results[0].Output),
                failed,
                results.Any(predicate: static result => result.ClearTranscript),
                Truncated: results.Any(predicate: static result => result.Truncated),
                Commands: (m_multiline ? [.. results] : null)
            ).Bounded();
        }
    }

    // Adds the next line's answer, sharing the output budget across the script and reserving room for the truncation
    // markers of the lines behind it.
    private void Add(ControlResponse bounded, List<ControlCommandResult> into, ref int remaining) {
        var (number, command) = m_lines[into.Count];

        bounded = bounded.BoundedTo(maximumCharacters: (remaining - (256 * ((m_lines.Length - into.Count) - 1))));
        remaining -= bounded.Output.Length;
        into.Add(item: new(number, command, bounded.Status, bounded.Output, bounded.IsError, bounded.ClearTranscript, bounded.Truncated));
    }
    private void Decide() {
        if ((m_results.Count == m_lines.Length) || (m_closed && !m_queueing && (m_results.Count >= Taken))) { m_settled.TrySetResult(); }
    }
}
// A capture's answer, or that it was withdrawn. A capture changes nothing in the World, so a withdrawn one leaves
// nothing to find out.
internal sealed class ControlCaptureOutcome(long requestId) : IControlOutcome {
    private readonly TaskCompletionSource<ControlResponse> m_answer = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Settled => m_answer.Task;

    public void Answer(ControlResponse response) => m_answer.TrySetResult(result: response);
    public void Withdraw() => Answer(response: new(requestId, "refused", "[control: capture withdrawn: its session closed before the frame landed. A capture changes nothing in the World, so it is safe to repeat]", true));
    public ControlResponse Read() => (m_answer.Task.IsCompletedSuccessfully
        ? m_answer.Task.Result
        : new(requestId, "unknown", "[control: in flight: the capture has not landed yet]", true));
}
// The outcomes a host still owes: every keyed request's from its admission until its caller has read the answer, the
// newest Retained of them. A request whose connection closed first is the one a later connection asks for.
internal sealed class ControlOutcomes {
    internal const int Retained = 16;

    private readonly Lock m_gate = new();
    private readonly List<(string Key, IControlOutcome Outcome)> m_owed = [];

    public void Keep(string key, IControlOutcome outcome) {
        lock (m_gate) {
            _ = m_owed.RemoveAll(match: entry => (entry.Key == key));
            if (m_owed.Count >= Retained) { m_owed.RemoveAt(index: 0); }
            m_owed.Add(item: (key, outcome));
        }
    }
    public void Received(string key) {
        lock (m_gate) { _ = m_owed.RemoveAll(match: entry => (entry.Key == key)); }
    }
    public IControlOutcome? Find(string key) {
        lock (m_gate) { return m_owed.Find(match: entry => (entry.Key == key)).Outcome; }
    }
}
