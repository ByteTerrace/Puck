using System.Text.RegularExpressions;
using Puck.Cli.Channel;
using Xunit;
using YamlDotNet.RepresentationModel;

namespace Puck.Cli.Release.Tests.Automation;

/// <summary>
/// The player release waits for no deployment: the workflow that makes it starts by itself and needs only its own jobs, and
/// the deployment's workflow publishes no player. Both platforms are rehearsed before anything is signed, and every
/// <c>puck channel</c> line it runs is one this CLI takes.
/// </summary>
public sealed class PlayerWorkflowLawTests {
    private const string Workflow = ".github/workflows/player.yml";

    private static string Text(string workflow) => File.ReadAllText(path: Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: workflow));
    private static YamlMappingNode Root() {
        var stream = new YamlStream();

        using (var reader = new StringReader(s: Text(workflow: Workflow))) { stream.Load(input: reader); }
        return ((YamlMappingNode)stream.Documents.Single().RootNode);
    }
    private static string[] Needs(YamlNode job) => (((YamlMappingNode)job).Children.TryGetValue(key: new YamlScalarNode(value: "needs"), value: out var needs)
        ? [.. needs.AllNodes.OfType<YamlScalarNode>().Select(selector: static node => node.Value!)]
        : []);

    [Fact]
    public void ThePlayerReleaseNeedsNoDeployment() {
        var root = Root();
        var jobs = ((YamlMappingNode)root["jobs"]);
        var own = jobs.Children.Keys.Select(selector: static key => ((YamlScalarNode)key).Value!).ToArray();

        Assert.Equal(expected: ["pull_request", "push", "workflow_dispatch"], actual: ((YamlMappingNode)root["on"]).Children.Keys.Select(selector: static key => ((YamlScalarNode)key).Value!));
        Assert.All(collection: jobs.Children.Values.SelectMany(selector: Needs), action: need => Assert.Contains(collection: own, expected: need));
        // GitHub launches bash with errexit. A failed lookup must reach the same fallback as a missing artifact.
        var lookup = jobs["release"]["steps"].AllNodes.OfType<YamlScalarNode>().Single(predicate: static node => (node.Value?.Contains(comparisonType: StringComparison.Ordinal, value: "gh run list") == true));

        Assert.StartsWith(actualString: lookup.Value, expectedStartString: "if run=\"$(gh run list");
        Assert.DoesNotContain(actualString: Text(workflow: ".github/workflows/azure.yml"), expectedSubstring: "--channel player");
    }
    [Fact]
    public void NothingIsSignedBeforeBothPlatformsAreRehearsed() {
        var jobs = Root()["jobs"];

        Assert.Equal(expected: ["release", "rehearse"], actual: Needs(job: jobs["publish"]));
        Assert.Equal(expected: ["Linux", "Windows"], actual: jobs["rehearse"]["strategy"]["matrix"]["include"].AllNodes.OfType<YamlMappingNode>().Select(selector: static row => ((YamlScalarNode)row["platform"]).Value!).Order(comparer: StringComparer.Ordinal));
        Assert.DoesNotContain(actualString: Text(workflow: Workflow), expectedSubstring: "--signing-key");
    }
    [Fact]
    public void EveryChannelLineIsOneThisCliTakes() {
        var lines = Root()["jobs"].AllNodes.OfType<YamlScalarNode>().Select(selector: static node => (node.Value ?? string.Empty)).Where(predicate: static run => run.StartsWith(comparisonType: StringComparison.Ordinal, value: "puck channel ")).ToArray();

        Assert.Equal(expected: ["caches", "push", "rehearse", "release"], actual: lines.Select(selector: static line => line.Split(separator: ' ')[2]).Order(comparer: StringComparer.Ordinal));
        Assert.All(collection: lines, action: static line => {
            var plain = Regex.Replace(input: line["puck channel ".Length..].Replace(comparisonType: StringComparison.Ordinal, newValue: "--extension a --sign-in b", oldValue: "$SIGN_IN"), pattern: @"\$\{\{.*?\}\}", replacement: "--on \"docker exec -i clean\"");

            plain = Regex.Replace(input: plain, pattern: "\"[^\"]*\\$[^\"]*\"", replacement: "7");
            Assert.Empty(collection: ChannelCommand.Create(clock: TimeProvider.System).Parse(commandLine: plain).Errors.Select(selector: static error => error.Message));
        });
    }
}
