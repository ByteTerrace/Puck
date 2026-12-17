using Puck.Cli.Canary;
using Puck.Commands;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// Proves <c>CanaryRun</c>'s per-verb response accounting against synthetic transcripts — no real
/// <c>Puck.World</c> boot. Each fact pins one shape the runner must read correctly. A transcript is written the way the
/// World writes it: every result and narration is one <see cref="ConsoleRecord"/>, whose lines after the first are
/// indented, so a record opens on an unindented line and the runner pairs the verb's i-th record with its i-th
/// authored occurrence.
/// </summary>
public sealed class CanaryAccountingLawTests {
    private static CliProcessOutputLine Line(string text, long sequence, CliProcessOutputStream stream = CliProcessOutputStream.Stdout) =>
        new(
            ElapsedMilliseconds: sequence,
            Line: text,
            Sequence: sequence,
            Stream: stream
        );
    // The lines a record reaches its stream as, through the World's own framing.
    private static string[] Framed(string record) {
        using var writer = new StringWriter();

        ConsoleRecord.Write(
            record: record,
            writer: writer
        );

        return writer.ToString().ReplaceLineEndings(replacementText: "\n").TrimEnd(trimChar: '\n').Split('\n');
    }
    private static CanaryCommandClaim Accepted(string verb, int occurrence, CanaryStream? streamOverride = null) => new(
        Occurrence: occurrence,
        Outcome: CanaryCommandOutcome.Accepted,
        StreamOverride: streamOverride,
        Verb: verb
    );
    private static CanaryCommandClaim Refused(string verb, int occurrence) => new(
        Occurrence: occurrence,
        Outcome: CanaryCommandOutcome.Refused,
        StreamOverride: null,
        Verb: verb
    );

    [InlineData("world.row.set")]
    [InlineData("world.state.cell.set")]
    [InlineData("world.generate")]
    [InlineData("world.state.cell.remove")]
    [Theory]
    public void ARegisteredVerbsAcceptedClaimDefaultsToStdout(string verb) {
        var accepted = CanaryRun.EvaluateCommandAccounting(
            commands: [Accepted(occurrence: 1, verb: verb)],
            outputLines: [Line(sequence: 1, stream: CliProcessOutputStream.Stdout, text: $"[{verb}: applied]")]
        );

        Assert.Contains(
            collection: accepted,
            filter: result => ((result.Detail == $"{verb} occurrence 1 was accepted") && result.Passed)
        );

        var wrongAcceptedStream = CanaryRun.EvaluateCommandAccounting(
            commands: [Accepted(occurrence: 1, verb: verb)],
            outputLines: [Line(sequence: 1, stream: CliProcessOutputStream.Stderr, text: $"[{verb}: applied]")]
        );

        Assert.Contains(
            collection: wrongAcceptedStream,
            filter: result => ((result.Detail == $"{verb} occurrence 1 was accepted") && !result.Passed)
        );

        var refused = CanaryRun.EvaluateCommandAccounting(
            commands: [Refused(occurrence: 1, verb: verb)],
            outputLines: [
                Line(sequence: 1, stream: CliProcessOutputStream.Stderr, text: $"[{verb}: refused]"),
                Line(sequence: 2, stream: CliProcessOutputStream.Stdout, text: "[wire.errors: 1 rejected]"),
            ]
        );

        Assert.Contains(
            collection: refused,
            filter: result => ((result.Detail == $"{verb} occurrence 1 was refused") && result.Passed)
        );

        var wrongRefusedStream = CanaryRun.EvaluateCommandAccounting(
            commands: [Refused(occurrence: 1, verb: verb)],
            outputLines: [
                Line(sequence: 1, stream: CliProcessOutputStream.Stdout, text: $"[{verb}: refused]"),
                Line(sequence: 2, stream: CliProcessOutputStream.Stdout, text: "[wire.errors: 1 rejected]"),
            ]
        );

        Assert.Contains(
            collection: wrongRefusedStream,
            filter: result => ((result.Detail == $"{verb} occurrence 1 was refused") && !result.Passed)
        );
    }
    // The World writes a multi-line answer to one stream while the other stream carries narration from the same frame,
    // and the runner reads the two pipes concurrently, so a stderr line may be sequenced between an answer's lines.
    [Fact]
    public void AStderrLineSequencedInsideAMultiLineAnswerNeverSplitsIt() {
        var dump = Framed(record: string.Join(
            separator: "\n",
            values: [
                "[world.state: rows 3/1024, arena 96/67108864 bytes]",
                "[world.state.row 'a' kind=Int value=1 domain=slot]",
                "[world.state.row 'b' kind=Int value=2 domain=slot]",
                "[world.state.row 'c' kind=Int value=3 domain=slot]",
            ]
        ));
        var lines = new[] {
            Line(
            text: dump[0],
            sequence: 1
        ),
            Line(
            sequence: 2,
            stream: CliProcessOutputStream.Stderr,
            text: "[world.mutation: UpsertStateCell 'a' applied]"
        ),
            Line(
            text: dump[1],
            sequence: 3
        ),
            Line(
            text: dump[2],
            sequence: 4
        ),
            Line(
            text: dump[3],
            sequence: 5
        ),
        };
        var results = CanaryRun.EvaluateCommandAccounting(
            commands: [
                Accepted(occurrence: 1, verb: "world.state"),
                Accepted(occurrence: 1, streamOverride: CanaryStream.Stderr, verb: "world.mutation"),
            ],
            outputLines: lines
        );

        Assert.Contains(
            collection: results,
            filter: static result => ((result.Detail == "accounted world.state: 1 response(s) for 1 authored occurrence(s)") && result.Passed)
        );
        Assert.Contains(
            collection: results,
            filter: static result => ((result.Detail == "accounted world.mutation: 1 response(s) for 1 authored occurrence(s)") && result.Passed)
        );
    }
    // A script of back-to-back row reads, each a header plus its cells, while the tick-boundary narration of
    // the script's earlier world.state.cell.set lines lands on stderr and is sequenced between a header and its cells.
    [Fact]
    public void StderrNarrationSequencedInsideBackToBackRowAnswersNeverOpensAnExtraResponse() {
        string[][] rows = [
            Framed(record: "[world.state.row 'captured' kind=Int cells=2/8 domain=keys]\n[world.state.cell 'captured'.'1' value=0]\n[world.state.cell 'captured'.'2' value=1]"),
            Framed(record: "[world.state.row 'prisoners' kind=Int cells=2/2 domain=keys]\n[world.state.cell 'prisoners'.'1' value=0]\n[world.state.cell 'prisoners'.'2' value=1]"),
            Framed(record: "[world.state.row 'moves' kind=Int value=7 domain=slot]\n[world.state.cell 'moves'.'$value' value=7]"),
            Framed(record: "[world.state.row 'turn' kind=Int value=2 domain=slot]\n[world.state.cell 'turn'.'$value' value=2]"),
        ];
        var lines = new List<CliProcessOutputLine>();
        var sequence = 0L;

        foreach (var row in rows) {
            lines.Add(item: Line(
                sequence: ++sequence,
                text: row[0]
            ));
            lines.Add(item: Line(
                sequence: ++sequence,
                stream: CliProcessOutputStream.Stderr,
                text: "[world.mutation: UpsertStateCell 'stone' applied]"
            ));

            foreach (var cell in row[1..]) {
                lines.Add(item: Line(
                    sequence: ++sequence,
                    text: cell
                ));
            }
        }

        var results = CanaryRun.EvaluateCommandAccounting(
            commands: [
                .. Enumerable.Range(count: 4, start: 1).Select(selector: static occurrence => Accepted(occurrence: occurrence, verb: "world.state")),
                .. Enumerable.Range(count: 4, start: 1).Select(selector: static occurrence => Accepted(occurrence: occurrence, streamOverride: CanaryStream.Stderr, verb: "world.mutation")),
            ],
            outputLines: lines
        );

        Assert.Contains(
            collection: results,
            filter: static result => ((result.Detail == "accounted world.state: 4 response(s) for 4 authored occurrence(s)") && result.Passed)
        );
        Assert.Contains(
            collection: results,
            filter: static result => ((result.Detail == "accounted world.mutation: 4 response(s) for 4 authored occurrence(s)") && result.Passed)
        );
    }
    [Fact]
    public void AnIndentedLineContinuesTheRecordItFollows() {
        var lines = Framed(record: "[world.rule.trace r: 2/2 captured, complete]\n[world.rule.trace r tick=1 gate=closed: …]\n[world.rule.trace r tick=2 gate=open: …]")
            .Select(selector: static (text, index) => Line(
                sequence: index,
                text: text
            ))
            .ToArray();
        var events = CanaryRun.ResponseEvents(
            outputLines: lines,
            verb: "world.rule.trace"
        );

        Assert.Single(collection: events);
    }
    [Fact]
    public void AnExactAnswerAbsorbsTheFacetLinesItFrames() {
        var lines = Framed(record: "[world.state: rows 2/100]\n[world.state.row 'a' kind=Int value=1 domain=slot]\n[world.state.row 'b' kind=Int value=2 domain=slot]")
            .Select(selector: static (text, index) => Line(
                sequence: index,
                text: text
            ))
            .ToArray();
        var events = CanaryRun.ResponseEvents(
            outputLines: lines,
            verb: "world.state"
        );

        Assert.Single(collection: events);
    }
    [Fact]
    public void AnExactColonAnswerIsOneEvent() {
        var lines = new[] { Line(
            text: "[world.status: kits 2]",
            sequence: 1
        ) };
        var events = CanaryRun.ResponseEvents(
            outputLines: lines,
            verb: "world.status"
        );

        Assert.Single(collection: events);
    }
    [Fact]
    public void ASubNamedVerbsRecordsNeverCountForTheVerbItExtends() {
        var lines = new[] {
            Line(
            text: "[world.state.hash: 0123456789abcdef]",
            sequence: 1
        ),
            Line(
            text: "[world.state.cell 'x'.'k' value=1]",
            sequence: 2
        ),
        };
        var records = CanaryRun.ResponseRecords(
            outputLines: lines,
            verbs: ["world.state", "world.state.hash"]
        );

        Assert.Single(collection: records["world.state"]);
        Assert.Single(collection: records["world.state.hash"]);
    }
    // Two reads of the same cell, one after the other, answer with the same text; each is still its own record.
    [Fact]
    public void TwoBackToBackIdenticalSingleCellAnswersAreTwoResponses() {
        var lines = new[] {
            Line(
            text: "[world.state.cell 'x'.'k' value=1]",
            sequence: 1
        ),
            Line(
            text: "[world.state.cell 'x'.'k' value=1]",
            sequence: 2
        ),
        };
        var results = CanaryRun.EvaluateCommandAccounting(
            commands: [
                Accepted(
                    occurrence: 1,
                    verb: "world.state"
                ),
                Accepted(
                    occurrence: 2,
                    verb: "world.state"
                ),
            ],
            outputLines: lines
        );

        Assert.Contains(
            collection: results,
            filter: static result => ((result.Detail == "accounted world.state: 2 response(s) for 2 authored occurrence(s)") && result.Passed)
        );
    }
    [Fact]
    public void TwoBackToBackCallsOfAMultiLineVerbAreTwoRecords() {
        var lines = Framed(record: "[world.rule.trace r: 1/1 captured, complete]\n[world.rule.trace r tick=1 gate=open: …]")
            .Concat(second: Framed(record: "[world.rule.trace r: 1/1 captured, complete]\n[world.rule.trace r tick=2 gate=open: …]"))
            .Select(selector: static (text, index) => Line(
                sequence: index,
                text: text
            ))
            .ToArray();
        var events = CanaryRun.ResponseEvents(
            outputLines: lines,
            verb: "world.rule.trace"
        );

        Assert.Equal(
            expected: 2,
            actual: events.Count
        );
    }
}
