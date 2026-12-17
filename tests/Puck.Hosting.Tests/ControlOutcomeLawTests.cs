using Puck.Commands;
using Puck.Testing;

namespace Puck.Hosting.Tests;

/// <summary>A connection that closes before its request's answer leaves nothing unknown: the host keeps what each line
/// came to under the request's key, and a later connection reads it. Each law pumps the real console itself.</summary>
public sealed class ControlOutcomeLawTests {
    private const string Key = "operation-1";

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(seconds: 30);

    // "now" answers at once, "hold" holds its session while Held, "edit" answers when Verdict settles.
    private sealed class Lines : ICommandModule {
        public volatile bool Held = true;
        public readonly CommandSettlement Verdict = new();
        public int Ran;

        public IEnumerable<CommandDefinition> GetCommands() {
            yield return Line(name: "now", handler: (_, args) => { Interlocked.Increment(location: ref Ran); return new(Output: $"[now {args[0]}]"); });
            yield return Line(name: "hold", handler: (context, _) => { context.TextSession!.HoldWhile(hold: () => Held); return new(Output: "[held]"); });
            yield return Line(name: "edit", handler: (_, _) => CommandResult.Settling(settlement: Verdict));
        }
        private static CommandDefinition Line(string name, Func<CommandContext, WireArgs, CommandResult> handler) => CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone, bindability: CommandBindability.Unbindable, description: name, handler: handler, name: name);
    }

    // One World's console behind its control endpoint, drained by the law.
    private sealed class World : IDisposable {
        public readonly Lines Lines = new();
        public readonly VirtualClock Clock = new();
        public readonly LocalControlServer Server;
        private readonly TextCommandSource m_source;

        public World() {
            m_source = new TextCommandSource(registry: new CommandRegistry(modules: [Lines]));
            Server = new LocalControlServer(clock: Clock, createSession: () => new ConsoleControlSession(capture: static _ => throw new InvalidOperationException(message: "no renderer"), clock: Clock, source: m_source));
        }

        public Task<LocalControlClient> AttachAsync() => LocalControlClient.ConnectAsync(attachmentPath: Server.AttachmentPath, cancellationToken: Token);
        // Drains the console as the host's frames do until the task under law completes.
        public async Task<T> Pump<T>(Task<T> task) {
            using var guard = new CancellationTokenSource(delay: Guard);

            while (!task.IsCompleted && !guard.IsCancellationRequested) {
                m_source.Collect();
                await Task.Yield();
            }
            return await task.WaitAsync(cancellationToken: Token, timeout: Guard);
        }
        public async Task PumpUntil(Func<bool> done) {
            using var guard = new CancellationTokenSource(delay: Guard);

            while (!done()) {
                guard.Token.ThrowIfCancellationRequested();
                m_source.Collect();
                await Task.Yield();
            }
        }
        public async Task<ControlResponse> Outcome(string key = Key, int timeout = 10_000) {
            using var client = await AttachAsync();

            return await Pump(task: client.ExecuteAsync(cancellationToken: Token, command: null, key: key, operation: "outcome", timeoutMilliseconds: timeout));
        }
        public void Dispose() => Server.Dispose();
    }

    private static (string, string)[] Answers(ControlResponse response) => [.. response.Commands!.Select(selector: static line => (line.Status, line.Output))];

    [Fact]
    public async Task OnlyAKeyedRequestCanWaitWithoutADeadline() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var world = new World();
        using var caller = await world.AttachAsync();

        var refused = await caller.ExecuteAsync(cancellationToken: Token, command: "now 0", operation: "exec", timeoutMilliseconds: Timeout.Infinite);
        Assert.Equal("refused", refused.Status);
        var script = caller.ExecuteAsync(cancellationToken: Token, command: "now 1\nhold\nnow 2", key: Key, operation: "exec", timeoutMilliseconds: Timeout.Infinite);
        await world.PumpUntil(done: () => (world.Lines.Ran == 1));
        using var observer = await world.AttachAsync();
        var follow = observer.ExecuteAsync(cancellationToken: Token, command: null, key: Key, operation: "outcome", timeoutMilliseconds: Timeout.Infinite);
        world.Clock.Advance(by: TimeSpan.FromDays(days: 1));
        world.Lines.Held = false;
        var answer = await world.Pump(task: script);

        Assert.Equal("completed", answer.Status);
        Assert.Equal(Answers(response: answer), Answers(response: await follow.WaitAsync(Guard, Token)));
        Assert.Equal(2, world.Lines.Ran);
    }

    // Law: a caller that leaves mid-script closes its session, and the host then accounts for every line: the ones that
    // ran keep their answers, the hold ends, and the lines behind it never run.
    [Fact]
    public async Task ALostConnectionsScriptIsAccountedForLineByLine() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var world = new World();
        using var caller = await world.AttachAsync();
        var lost = caller.ExecuteAsync(cancellationToken: Token, command: "now 1\nhold\n# a comment is no line\nnow 2", key: Key, operation: "exec");

        await world.PumpUntil(done: () => (world.Lines.Ran == 1));
        caller.Dispose();
        _ = await Assert.ThrowsAnyAsync<Exception>(testCode: () => lost);
        var outcome = await world.Outcome();

        Assert.Equal(("refused", true), (outcome.Status, outcome.IsError));
        Assert.Equal([1, 2, 4], outcome.Commands!.Select(selector: static line => line.Line));
        Assert.Equal(("completed", "[now 1]"), Answers(response: outcome)[0]);
        Assert.Equal(("refused", "[wire.hold: 'hold' still held its session when the session closed; it no longer waits]"), Answers(response: outcome)[1]);
        Assert.Equal(("refused", "[control: not run: its session closed first, so it changed nothing]"), Answers(response: outcome)[2]);
        Assert.Equal(1, world.Lines.Ran);
        // Reading an outcome spends nothing: the next caller reads the same one.
        Assert.Equal(Answers(response: outcome), Answers(response: await world.Outcome()));
    }
    // Law: at the request's own deadline a line already taken may still be undecided. The host says which, waits for it
    // as long as it is asked to, and answers what it came to once it settles.
    [Fact]
    public async Task ADeadlinesUnsettledLineIsNamedAndAnswersWhenItSettles() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var world = new World();
        using var caller = await world.AttachAsync();
        var lost = caller.ExecuteAsync(cancellationToken: Token, command: "now 1\nedit\nnow 2", key: Key, operation: "exec", timeoutMilliseconds: 60_000);

        await world.PumpUntil(done: () => (world.Lines.Ran == 1));
        world.Clock.Advance(by: TimeSpan.FromSeconds(seconds: 60));
        _ = await Assert.ThrowsAnyAsync<IOException>(testCode: () => world.Pump(task: lost));
        using (var asking = await world.AttachAsync()) {
            var undecided = asking.ExecuteAsync(cancellationToken: Token, command: null, key: Key, operation: "outcome", timeoutMilliseconds: 10_000);

            await world.Clock.WhenArmedAsync(count: 1, ct: Token, dueTime: TimeSpan.FromSeconds(seconds: 9)).WaitAsync(timeout: Guard, cancellationToken: Token);
            world.Clock.Advance(by: TimeSpan.FromSeconds(seconds: 9));
            var known = await world.Pump(task: undecided);

            Assert.Equal("unknown", known.Status);
            Assert.Equal([
                ("completed", "[now 1]"),
                ("unknown", "[control: in flight: this line has not settled yet]"),
                ("refused", "[control: not run: its session closed first, so it changed nothing]"),
            ], Answers(response: known));
        }
        world.Lines.Verdict.Settle(result: new CommandResult(Output: "[edit applied]"));
        var settled = await world.Outcome();

        Assert.Equal("refused", settled.Status);
        Assert.Equal(("completed", "[edit applied]"), Answers(response: settled)[1]);
        Assert.Equal(1, world.Lines.Ran);
    }
    // Law: the host owes an outcome only until its caller has read the answer, which the caller's next request proves;
    // a key it does not hold is said to be unknown, never invented.
    [Fact]
    public async Task AnAnswerItsCallerReadIsNoLongerOwedAndAnUnheldKeyIsUnknown() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows capability ACLs are required."); return; }
        using var world = new World();
        using var caller = await world.AttachAsync();

        _ = await world.Pump(task: caller.ExecuteAsync(cancellationToken: Token, command: "now 1", key: Key, operation: "exec"));
        // A write the socket took is no proof it was read.
        Assert.Equal(("completed", "[now 1]"), ((await world.Outcome()).Status, (await world.Outcome()).Output));
        _ = await world.Pump(task: caller.ExecuteAsync(cancellationToken: Token, command: "now 2", operation: "exec"));
        var read = await world.Outcome();

        Assert.Equal("unknown", read.Status);
        Assert.Contains(actualString: read.Output, expectedSubstring: $"owes no outcome for '{Key}'");
        Assert.Contains("ASCII letters", LocalControlServer.Validate(request: new(Command: "now", Id: 1, Key: "a/b", Operation: "exec", TimeoutMilliseconds: 1))!.Output);
        Assert.Contains("takes the key", LocalControlServer.Validate(request: new(Command: null, Id: 1, Operation: "outcome", TimeoutMilliseconds: 1))!.Output);
    }
}
