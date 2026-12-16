using System.Text.Json.Nodes;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>
/// The CLI's streams are routed per async flow: a verb that opens <c>--json</c> records sends its prose to its own
/// standard error and its records to its own standard output, while a verb running beside it in the same process keeps
/// its streams, so neither reads the other's output.
/// </summary>
public sealed class CliConsoleLawTests {
    private static async Task<(int Exit, string Output, string Error)> Verb(bool json, string name, Barrier meet) => await ConsoleCapture.RunSplitAsync(run: () => Task.Run(function: () => {
        using var records = CliJsonLines.Open(json: json);

        meet.SignalAndWait(timeout: TimeSpan.FromSeconds(seconds: 30));
        Console.Out.WriteLine(value: $"prose of {name}");
        records?.Write(record: new JsonObject { ["verb"] = name });
        meet.SignalAndWait(timeout: TimeSpan.FromSeconds(seconds: 30));

        return 0;
    }));

    [Fact]
    public async Task JsonRecordsAndProseStayWithTheirOwnVerbWhileAnotherRunsBeside() {
        using var meet = new Barrier(participantCount: 2);
        var results = await Task.WhenAll(Verb(json: true, meet: meet, name: "records"), Verb(json: false, meet: meet, name: "text"));
        var (records, text) = (results[0], results[1]);

        Assert.Equal(expected: "{\"verb\":\"records\"}", actual: records.Output.Trim());
        Assert.Equal(expected: "prose of records", actual: records.Error.Trim());
        Assert.Equal(expected: "prose of text", actual: text.Output.Trim());
        Assert.Empty(collection: text.Error);
    }
}
