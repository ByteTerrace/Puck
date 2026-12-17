using Puck.Abstractions;
using Xunit;

namespace Puck.Hosting.Tests;

/// <summary>CONTRACT UNDER TEST: the checkout queries every host shares (<c>SourceTreeStamp</c>) start the <c>git</c> that
/// <c>PATH</c> holds, by its full path. Started by its bare name, Windows and .NET look in the current directory first, so a
/// World opened inside a downloaded checkout would run that folder's own.</summary>
public sealed class SourceTreeProgramLawTests {
    [Fact]
    public void AProgramIsFoundOnPathAloneAndByItsFullPath() {
        var git = SourceTreeStamp.OnPath(name: "git");

        Assert.NotNull(@object: git);
        Assert.True(condition: Path.IsPathFullyQualified(path: git), userMessage: git);

        // A program only the current directory holds, under a name no other law or machine has.
        var name = $"puck-planted-{Guid.NewGuid():N}";
        var planted = Path.Combine(path1: Environment.CurrentDirectory, path2: (OperatingSystem.IsWindows() ? $"{name}.exe" : name));

        File.WriteAllText(contents: string.Empty, path: planted);
        try {
            Assert.Null(@object: SourceTreeStamp.OnPath(name: name));
            _ = Assert.ThrowsAny<System.ComponentModel.Win32Exception>(testCode: () => { using var _ = ChildProcess.StartRedirected(arguments: [], fileName: name); });
        } finally {
            File.Delete(path: planted);
        }
    }
}
