using System.Net;
using System.Net.Quic;
using System.Net.Sockets;

using Puck.Cli.Automation;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Release.Tests;

/// <summary>A verb's deadline runs on the clock its composition root hands it: work that never finishes ends exactly
/// when the deadline expires on a <see cref="VirtualClock"/>, not before.</summary>
public sealed class WorldProbeDeadlineLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A world endpoint that never answers the QUIC handshake fails the probe when
    /// <see cref="SiloProbe.ProbeTimeout"/> expires on the clock.</summary>
    [Fact]
    public async Task WorldProbe_FailsWhenItsTimeoutExpiresOnTheClock() {
        if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) || !QuicConnection.IsSupported) {
            Assert.Skip(reason: "QUIC is not available on this host.");
        }

        using var silent = new UdpClient(localEP: new IPEndPoint(
            address: IPAddress.Loopback,
            port: 0
        ));
        using var scratch = new TemporaryDirectory(prefix: "puck-probe-");
        var keyFile = scratch.PathOf(name: "probe.spki");

        await File.WriteAllBytesAsync(
            bytes: new byte[91],
            cancellationToken: Token,
            path: keyFile
        );

        var clock = new VirtualClock();
        var probe = SiloProbe.RunAsync(
            clock: clock,
            host: IPAddress.Loopback.ToString(),
            keyFile: keyFile,
            port: ((IPEndPoint)silent.Client.LocalEndPoint!).Port
        );

        await clock.ExpireAsync(
            ct: Token,
            dueTime: SiloProbe.ProbeTimeout,
            pending: probe
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(testCode: () => probe);
    }
    /// <summary>LAW: <c>puck silo probe</c> against an endpoint that never proves the key is a failed check (exit 1), not
    /// a refusal; before <c>silo</c>, <c>world probe</c> let the timeout escape and exited 2, as for a missing key file.</summary>
    [Fact]
    public async Task SiloProbe_ASilentEndpointIsAFailedCheck() {
        if (!(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) || !QuicConnection.IsSupported) {
            Assert.Skip(reason: "QUIC is not available on this host.");
        }

        using var silent = new UdpClient(localEP: new IPEndPoint(
            address: IPAddress.Loopback,
            port: 0
        ));
        using var scratch = new TemporaryDirectory(prefix: "puck-probe-");
        var keyFile = scratch.PathOf(name: "probe.spki");

        await File.WriteAllBytesAsync(
            bytes: new byte[91],
            cancellationToken: Token,
            path: keyFile
        );

        var clock = new VirtualClock();
        var root = CliRoot.Compose(description: "The silo verb on a virtual clock.", verbs: [SiloCommand.Create(clock: clock)]);
        var port = ((IPEndPoint)silent.Client.LocalEndPoint!).Port.ToString(provider: System.Globalization.CultureInfo.InvariantCulture);
        var run = ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: ["silo", "probe", IPAddress.Loopback.ToString(), port, keyFile], root: root));

        await clock.ExpireAsync(
            ct: Token,
            dueTime: SiloProbe.ProbeTimeout,
            pending: run
        );

        var (exitCode, _, error) = await run;

        Assert.True(condition: (exitCode == CliExit.Failed), userMessage: error);
        Assert.Contains(expectedSubstring: "did not prove the expected key", actualString: error, comparisonType: StringComparison.Ordinal);
    }
    /// <summary>LAW: <c>puck silo probe</c> refuses a port outside 1 to 65535 at parse time (exit 2), where
    /// <c>world probe</c> took any int.</summary>
    [Fact]
    public void SiloProbe_RefusesAPortOutsideItsRange() {
        var root = CliRoot.Compose(description: "The silo verb.", verbs: [SiloCommand.Create(clock: TimeProvider.System)]);
        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["silo", "probe", "127.0.0.1", "70000", "unused.spki"], root: root));

        Assert.Equal(expected: CliExit.Refused, actual: exitCode);
        Assert.Contains(expectedSubstring: "port must be 1 to 65535", actualString: error, comparisonType: StringComparison.Ordinal);
    }
}
