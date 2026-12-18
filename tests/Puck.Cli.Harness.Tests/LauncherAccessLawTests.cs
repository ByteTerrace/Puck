using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

using Puck.Testing;

using Xunit;

namespace Puck.Cli.Harness.Tests;

/// <summary>THE LAW: the launcher's directory lets every local user read and run what it holds, and change none of it. A
/// directory in a user's profile admits that user alone, so a sandboxed agent, whose token passes only where a group is
/// admitted, could not start <c>puck</c> from one.</summary>
public sealed class LauncherAccessLawTests {
    [Fact]
    public void ALauncherInAPrivateDirectoryCanBeRunByEveryLocalUser() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Elsewhere a launcher's mode admits readers already."); } else { AdmitsEveryLocalUser(); }
    }

    [SupportedOSPlatform("windows")]
    private static void AdmitsEveryLocalUser() {
        using var directory = new TemporaryDirectory(prefix: "puck-launcher-access-");
        var launcher = directory.WriteText(name: "bin/puck.exe", text: "launcher");
        var bin = new DirectoryInfo(path: Path.GetDirectoryName(path: launcher)!);
        var security = new DirectorySecurity();

        // As Windows makes a profile: its owner, and nobody by inheritance.
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(rule: new FileSystemAccessRule(
            fileSystemRights: FileSystemRights.FullControl,
            identity: WindowsIdentity.GetCurrent().User!,
            inheritanceFlags: InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            propagationFlags: PropagationFlags.None,
            type: AccessControlType.Allow
        ));
        bin.SetAccessControl(directorySecurity: security);
        Assert.Empty(collection: UsersRights(path: launcher));
        CliLauncher.AdmitReaders(directory: bin.FullName);
        CliLauncher.AdmitReaders(directory: bin.FullName);
        // What is there already, and what a refresh puts there later.
        var later = directory.WriteText(name: "bin/puck-cli/helper.dll", text: "helper");

        foreach (var path in new[] { launcher, later }) { Assert.Equal(actual: UsersRights(path: path), expected: [(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)]); }
    }
    [SupportedOSPlatform("windows")]
    private static FileSystemRights[] UsersRights(string path) {
        var users = new SecurityIdentifier(domainSid: null, sidType: WellKnownSidType.BuiltinUsersSid);

        return [.. new FileInfo(fileName: path).GetAccessControl().GetAccessRules(includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(predicate: rule => (rule.IdentityReference == users)).Select(selector: static rule => rule.FileSystemRights)];
    }
}
