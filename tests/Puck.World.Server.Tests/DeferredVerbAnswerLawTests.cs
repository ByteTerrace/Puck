using Puck.Commands;
using Puck.World.Protocol;

using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Laws for how a console line answers over a console link against a real server: an applied
/// <c>world.undo</c> settles its registered line with its own verdict at the tick boundary, like a refused one, and only
/// the refusal counts; a grant refused inside its submit counts once through the console link and not at all through
/// the bare transport; and a submission the loopback codec refuses is reported once, by its answer, never again on
/// stderr beside it.</summary>
[Collection(name: ConsoleRedirectionCollection.Name)]
public sealed class DeferredVerbAnswerLawTests {
    private const string Row = "boot";

    // The console's link to the fixture's row and the row's echo tap into the console's table, as a host wires them.
    private static IServerLink ConsoleLink(WorldFixture fixture, WorldDeferredVerbEchoes echoes) {
        fixture.Server.EchoTap = echo => echoes.Answer(
            echo: in echo,
            row: Row
        );

        return new LoopbackTransport(server: fixture.Server).ForConsole(row: echoes.ForRow(row: Row));
    }
    private static void JournalOneEdit(WorldFixture fixture) {
        fixture.Server.EnqueueMutation(mutation: new WorldMutation.UpsertStateRow(
            Principal: Principal.Console,
            Row: new WorldStateRow(
                Name: CellName.Parse(candidate: "undoProbe"),
                Kind: CellKind.Int
            )
        ));
        fixture.Step();
        Assert.Equal(actual: fixture.Server.JournalLength, expected: 1);
    }

    [Fact]
    public void AnAppliedUndoSettlesItsLineWithItsVerdict() {
        using var fixture = Fixtures.FreshServer();
        var echoes = new WorldDeferredVerbEchoes();
        var link = ConsoleLink(echoes: echoes, fixture: fixture);
        string? verdict = null;

        JournalOneEdit(fixture: fixture);
        echoes.Answered += answer => verdict ??= answer.Line;

        var submitted = link.SubmitUndo(
            count: 1,
            echoes: echoes,
            principal: Principal.Console,
            verb: "world.undo"
        );

        Assert.False(condition: submitted.IsError, userMessage: submitted.Output);
        fixture.Step();
        Assert.Equal(actual: verdict, expected: "[world.undo: undid 1 (UpsertStateRow 'undoProbe'), 0 left to undo, 1 to redo, full install, changed state.world]");
        // The undone edit keeps its place, for world.redo.
        Assert.Equal(actual: fixture.Server.JournalLength, expected: 1);
    }

    // A narration sink that keeps each line, standing in for the console sink every composition root binds.
    private sealed class RecordingNarrationSink : IWorldNarrationSink {
        public List<string> Lines { get; } = [];

        public void Narrate(in WorldNarration narration) => Lines.Add(item: narration.Text);
    }

    [Fact]
    public void AnAppliedAndARefusedUndoEachReportOneLine() {
        using var fixture = Fixtures.FreshServer();
        var echoes = new WorldDeferredVerbEchoes();
        var link = ConsoleLink(echoes: echoes, fixture: fixture);
        var narration = new RecordingNarrationSink();
        var verdicts = new List<WorldDeferredVerbAnswer>();

        using var attached = fixture.Server.AttachNarrationSink(sink: narration);

        JournalOneEdit(fixture: fixture);
        echoes.Answered += verdicts.Add;

        // The first undo drops the one edit; the second finds nothing to undo and is refused.
        for (var line = 0; (line < 2); line++) {
            Assert.False(condition: link.SubmitUndo(
                count: 1,
                echoes: echoes,
                principal: Principal.Console,
                verb: "world.undo"
            ).IsError);
            fixture.Step();
        }

        Assert.Equal(
            actual: verdicts,
            expected: [
                new WorldDeferredVerbAnswer(Counts: false, IsError: false, Line: "[world.undo: undid 1 (UpsertStateRow 'undoProbe'), 0 left to undo, 1 to redo, full install, changed state.world]"),
                new WorldDeferredVerbAnswer(Counts: true, IsError: true, Line: "[world.undo: undo refused: nothing to undo]"),
            ]
        );
        Assert.DoesNotContain(
            collection: narration.Lines,
            filter: static line => line.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "[world.undo:"
            )
        );
    }
    /// <summary>A fire-and-forget grant refused inside its submit counts once through the console link and leaves
    /// nothing pending; the control, a grant over its own body, counts nothing; the same refusal through the bare
    /// transport is no console line and counts nothing.</summary>
    [InlineData(true, 0, 1)]
    [InlineData(true, 1, 0)]
    [InlineData(false, 0, 0)]
    [Theory]
    public void AGrantRefusedInsideItsSubmitCountsOnceThroughTheConsoleLink(bool console, int body, int counted) {
        using var fixture = Fixtures.FreshServer();
        var echoes = new WorldDeferredVerbEchoes();
        var consoleLink = ConsoleLink(echoes: echoes, fixture: fixture);
        var link = (console
            ? consoleLink
            : new LoopbackTransport(server: fixture.Server));
        var answers = new List<WorldDeferredVerbAnswer>();

        echoes.Answered += answers.Add;
        link.SubmitGrant(
            actor: Principal.Seat(slot: 1),
            grant: new WorldGrant(
                Budget: 4,
                Capability: WorldCapability.Drive,
                Exclusive: false,
                Grantee: Principal.Seat(slot: 2),
                Subject: GrantSubject.Body(index: body)
            )
        );

        Assert.Equal(actual: answers.Count(predicate: static answer => answer.Counts), expected: counted);
        Assert.Equal(actual: echoes.PendingCount, expected: 0);
    }
    /// <summary>Through the console verb, a refused grant (missing budget on an untrusted observe grant) or a no-op
    /// revoke returns an error naming why and counts once in <c>wire.errors</c>, never twice; an accepted grant or
    /// revoke returns its confirmation and counts zero.</summary>
    [Fact]
    public void ConsoleGrantAndRevokeRefusalsReturnTheReasonAndCountOnce() {
        var document = (Fixtures.BuildDocument() with {
            Admission = [new(
                Domain: WorldAdmissionEntry.AnyAuthority,
                Mode: WorldAdmissionTrustMode.FederatedAuthority,
                Grants: [new(
                    Capability: WorldCapability.Observe,
                    Subject: GrantSubject.All,
                    Budget: 64
                )],
                Admits: WorldAdmissionArrival.Session
            )],
        });
        using var row = HostRow.Build(
            definition: document,
            name: Row
        );
        var echoes = new WorldDeferredVerbEchoes();
        var transport = new LoopbackTransport(server: row.Server);
        var instance = new WorldInstance(
            documentOrigin: row.Instance.Origin,
            federation: row.Instance.Federation,
            link: transport,
            name: row.Instance.Name,
            origin: () => row.Instance.Name,
            ownedMachines: null,
            server: row.Server
        ) {
            ConsoleLink = transport.ForConsole(row: echoes.ForRow(row: Row)),
        };
        var registry = new CommandRegistry(modules: [
            new WorldGrantCommandModule(
                authority: new FixedAuthority(instance: instance),
                echoes: echoes
            ),
        ]);
        var answers = WorldDeferredVerbAnswers.Attach(
            echoes: echoes,
            registry: registry
        );

        row.Server.EchoTap = echo => answers.Answer(echo: in echo, row: Row);
        Assert.True(condition: row.Server.TryAdmitSession(refusal: out var admitRefusal, session: out var session, sourceAuthority: "lab", tier: out _), userMessage: admitRefusal);
        row.Server.Advance(stepTicks: Fixtures.StepTicks);

        var revoked = registry.Submit(line: $"world.revoke {session.Describe()} observe all");

        Assert.False(condition: revoked.IsError, userMessage: revoked.Output);
        Assert.Equal(actual: revoked.Output, expected: $"[world.revoke: {session.Describe()} observe all]");

        var nothingHeld = registry.Submit(line: $"world.revoke {session.Describe()} observe all");

        Assert.True(condition: nothingHeld.IsError, userMessage: nothingHeld.Output);
        Assert.Contains(actualString: nothingHeld.Output, comparisonType: StringComparison.Ordinal, expectedSubstring: "held no observe over all");
        Assert.Equal(actual: registry.Submit(line: "wire.errors").Output, expected: "[wire.errors: 1 rejected]");

        var missingBudget = registry.Submit(line: $"world.grant {session.Describe()} observe all");

        Assert.True(condition: missingBudget.IsError, userMessage: missingBudget.Output);
        Assert.Contains(actualString: missingBudget.Output, comparisonType: StringComparison.Ordinal, expectedSubstring: "requires an explicit budget:<n>");
        Assert.Equal(actual: registry.Submit(line: "wire.errors").Output, expected: "[wire.errors: 2 rejected]");

        var granted = registry.Submit(line: $"world.grant {session.Describe()} observe all budget:64");

        Assert.False(condition: granted.IsError, userMessage: granted.Output);
        Assert.Equal(actual: granted.Output, expected: $"[world.grant: {session.Describe()} observe all budget:64]");
        Assert.Equal(actual: registry.Submit(line: "wire.errors").Output, expected: "[wire.errors: 2 rejected]");
    }
    [Fact]
    public void ACodecRefusalWithAnAnswerIsReportedOnlyByThatAnswer() {
        using var fixture = Fixtures.FreshServer();
        var link = new LoopbackTransport(server: fixture.Server);
        var oversized = new string(c: 'x', count: (WorldFrameCodec.MaxPayloadBytes(kind: WorldSubmissionKind.Mutation) + 1));
        var original = Console.Error;
        using var captured = new StringWriter();
        CommandResult answered;

        Console.SetError(newError: captured);
        try {
            answered = link.Submit(
                echoes: new WorldDeferredVerbEchoes(),
                mutation: new WorldMutation.RemoveKit(Principal.Console, oversized),
                verb: "edit"
            );
        } finally {
            Console.SetError(newError: original);
        }

        Assert.True(condition: answered.IsError);
        Assert.Contains(actualString: answered.Output, comparisonType: StringComparison.Ordinal, expectedSubstring: "world.transport.codec-refused");
        Assert.DoesNotContain(actualString: captured.ToString(), comparisonType: StringComparison.Ordinal, expectedSubstring: "codec refused");
    }
    /// <summary>The control: a submission whose caller takes no verdict has no answer, so stderr is its one report.</summary>
    [Fact]
    public void ACodecRefusalWithNoAnswerIsReportedOnStderr() {
        using var fixture = Fixtures.FreshServer();
        var link = new LoopbackTransport(server: fixture.Server);
        var oversized = new string(c: 'x', count: (WorldFrameCodec.MaxPayloadBytes(kind: WorldSubmissionKind.Mutation) + 1));
        var original = Console.Error;
        using var captured = new StringWriter();

        Console.SetError(newError: captured);
        try {
            _ = link.SubmitWorldMutation(mutation: new WorldMutation.RemoveKit(Principal.Console, oversized));
        } finally {
            Console.SetError(newError: original);
        }

        Assert.Contains(actualString: captured.ToString(), comparisonType: StringComparison.Ordinal, expectedSubstring: "[world.codec refused: PayloadTooLarge");
    }
}
