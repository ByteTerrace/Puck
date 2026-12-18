using Xunit;

namespace Puck.Cli.Harness.Tests;

public sealed class CliLauncherLinkerLawTests {
    // The launcher is a Native AOT image, which links with the platform's C toolchain. On Linux a machine with neither
    // clang nor gcc on PATH (SteamOS ships neither, and its system image is read-only) is refused before the publish,
    // with what to install, rather than by the SDK's linker error deep inside the publish.
    [Fact]
    public void ALinuxMachineWithNoCLinkerIsToldWhatToInstallBeforeThePublish() {
        Assert.SkipUnless(condition: OperatingSystem.IsLinux(), reason: "the linker check is Linux's");

        var missing = CliLauncher.MissingLinker(found: static _ => false);

        Assert.NotNull(@object: missing);
        Assert.Contains(actualString: missing, expectedSubstring: "clang or gcc");
        Assert.Contains(actualString: missing, expectedSubstring: "apt install clang");
        Assert.Contains(actualString: missing, expectedSubstring: "SteamOS");
        Assert.Null(@object: CliLauncher.MissingLinker(found: static name => (name == "clang")));
        Assert.Null(@object: CliLauncher.MissingLinker(found: static name => (name == "gcc")));
    }
}
