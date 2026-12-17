using Puck.Testing;
using Xunit;

namespace Puck.Mcp.Tests;

[CollectionDefinition(DisableParallelization = true)]
public sealed class LaunchDirectoryCollection;

[Collection<LaunchDirectoryCollection>]
public sealed class RemoteHostDirectoryLawTests {
    [Fact]
    public async Task RemoteHostConfigurationLivesBesideTheProgram() {
        using var files = new TemporaryDirectory(prefix: "puck-remote-config-");
        _ = files.WriteText(name: "appsettings.json", text: "invalid host configuration");
        var original = Environment.CurrentDirectory;
        try {
            Environment.CurrentDirectory = files.RootPath;
            await using var fixture = new RemoteMcpFixture();
            await fixture.StartAsync(token: TestContext.Current.CancellationToken);
            Assert.Equal(actual: Path.TrimEndingDirectorySeparator(path: fixture.App.Environment.ContentRootPath),
                expected: Path.TrimEndingDirectorySeparator(path: AppContext.BaseDirectory));
        } finally {
            Environment.CurrentDirectory = original;
        }
    }
}
