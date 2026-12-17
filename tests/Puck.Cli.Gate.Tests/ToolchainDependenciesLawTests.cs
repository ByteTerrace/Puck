using System.Text.Json.Nodes;
using Puck.Cli.Deps;
using Xunit;

namespace Puck.Cli.Gate.Tests;

public sealed class ToolchainDependenciesLawTests {
    // Synthetic release history so the current, retired, preview and supported majors can coexist
    // permanently. No request reaches a live feed.
    private sealed class Channels : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(result: new HttpResponseMessage {
                Content = new StringContent(content: """
                    {"releases-index":[
                        {"channel-version":"8.0","support-phase":"maintenance","latest-sdk":"8.0.402"},
                        {"channel-version":"9.0","support-phase":"eol","latest-sdk":"9.0.307"},
                        {"channel-version":"10.0","support-phase":"active","latest-sdk":"10.0.100"},
                        {"channel-version":"11.0","support-phase":"preview","latest-sdk":"11.0.100-preview.1"}
                    ]}
                    """),
            });
    }

    [Fact]
    public async Task ThePinAndImageAdvanceTogetherAndOnlySupportedNewMajorsAreReportedAsHeld() {
        using var checkout = new GitScratchCheckout();
        checkout.Write(name: "global.json", text: """{"sdk":{"version":"8.0.100"}}""");
        checkout.Write(name: "Dockerfile", text: "FROM mcr.microsoft.com/dotnet/sdk:8.0.100 AS build\n");
        _ = checkout.Commit(message: "pin");
        using var http = new HttpClient(handler: new Channels());
        var files = new DependencyFiles();
        var report = new DependencyReport();

        await ToolchainDependencies.RunSdkAsync(context: new DependencyContext(
            CancellationToken: TestContext.Current.CancellationToken, Feed: new NuGetFeed(http: http), Files: files,
            Http: http, Major: true, Report: report, RepositoryRoot: checkout.Root
        ));

        Assert.Equal(expected: "8.0.402", actual: JsonNode.Parse(json: checkout.Read(name: "global.json"))!["sdk"]!["version"]!.GetValue<string>());
        Assert.Contains(expectedSubstring: "sdk:8.0.402 AS build", actualString: checkout.Read(name: "Dockerfile"));
        Assert.Equal(expected: "10.0.100", actual: Assert.Single(collection: report.Holds).Available);
        files.Restore();
        Assert.Contains(expectedSubstring: "8.0.100", actualString: checkout.Read(name: "global.json"));
        Assert.Contains(expectedSubstring: "sdk:8.0.100", actualString: checkout.Read(name: "Dockerfile"));
    }
}
