using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Puck.Cli.Locks;
using Xunit;

namespace Puck.Cli.Gate.Tests;

/// <summary>A package the SDK references on its own is locked at the version the SDK <c>global.json</c> pins ships, so a lock
/// file restores the same on every machine with that SDK. An installed workload or another SDK can make a restore here
/// agree with a lock file every other machine refuses (NU1004), which no restore on this machine can show.</summary>
public sealed class SdkPackageLocksLawTests {
    private static readonly string[] Referenced = ["Microsoft.NET.ILLink.Tasks", "Microsoft.NET.Sdk.WebAssembly.Pack"];

    [Fact]
    public void EveryLockedSdkPackageIsThePinnedSdksOwnVersion() {
        var root = RepositoryPaths.RequireRoot();
        using var pins = JsonDocument.Parse(json: File.ReadAllText(path: Path.Combine(path1: root, path2: "global.json")));
        var sdk = pins.RootElement.GetProperty(propertyName: "sdk").GetProperty(propertyName: "version").GetString()!;
        var dotnet = Path.GetFullPath(path: Path.Combine(path1: RuntimeEnvironment.GetRuntimeDirectory(), path2: "..", path3: "..", path4: ".."));
        var shipped = Regex.Match(input: File.ReadAllText(path: Path.Combine(dotnet, "sdk", sdk, "Microsoft.NETCoreSdk.BundledVersions.props")), pattern: "<BundledNETCoreAppPackageVersion>([^<]+)<").Groups[1].Value;
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        Assert.NotEmpty(collection: shipped);
        foreach (var project in LockFiles.Projects(repositoryRoot: root)) {
            using var locked = JsonDocument.Parse(json: File.ReadAllText(path: Path.Combine(path1: Path.GetDirectoryName(path: project)!, path2: LockFiles.FileName)));

            foreach (var framework in locked.RootElement.GetProperty(propertyName: "dependencies").EnumerateObject()) {
                foreach (var package in framework.Value.EnumerateObject().Where(predicate: static package => Referenced.Contains(value: package.Name))) {
                    Assert.True(condition: (package.Value.GetProperty(propertyName: "resolved").GetString() == shipped), userMessage: $"{Path.GetFileName(path: project)} locks {package.Name} at {package.Value.GetProperty(propertyName: "resolved").GetString()}, and SDK {sdk} ships {shipped}");
                    _ = seen.Add(item: package.Name);
                }
            }
        }
        Assert.Equal(actual: seen.Order(comparer: StringComparer.Ordinal), expected: Referenced);
    }
}
