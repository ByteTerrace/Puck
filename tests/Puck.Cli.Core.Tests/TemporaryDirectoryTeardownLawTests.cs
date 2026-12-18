using Puck.Confinement;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

public sealed class TemporaryDirectoryTeardownLawTests {
    // A link a law leaves under its directory can never be deleted by the teardown, which never deletes through one, so
    // waiting for it gains nothing: the teardown names the link at once instead of retrying until its bound runs out.
    [Fact]
    public void ALinkLeftUnderTheDirectoryIsNamedAtOnceRatherThanWaitedOut() {
        using var outside = new TemporaryDirectory(prefix: "puck-teardown-target-");
        var directory = new TemporaryDirectory(prefix: "puck-teardown-link-", teardownBound: TimeSpan.FromMinutes(minutes: 2));
        var link = directory.PathOf(name: "escape");

        File.WriteAllText(contents: "kept", path: outside.PathOf(name: "evidence.txt"));
        DirectoryLinks.Create(link: link, target: outside.RootPath);

        try {
            directory.Dispose();

            var refusal = Assert.Throws<IOException>(testCode: () => directory.Conclude(passed: true));

            Assert.Contains(expectedSubstring: "'escape'", actualString: refusal.Message);
            Assert.Contains(expectedSubstring: "is a link", actualString: refusal.Message);
            Assert.Equal(expected: "kept", actual: File.ReadAllText(path: outside.PathOf(name: "evidence.txt")));
        } finally {
            DirectoryLinks.Remove(link: link);
            ConfinedDirectory.RemoveTree(path: directory.RootPath);
        }
    }
}
