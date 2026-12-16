using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="LoopbackPorts"/> hands out ports a World listening over QUIC can bind, a UDP
/// socket's, and never one port twice in one process, even when the probe repeats one.</summary>
public sealed class LoopbackPortLawTests {
    [Fact]
    public void TheProbeHandsOutDistinctPortsAUdpSocketCanBind() {
        var ports = Enumerable.Range(count: 16, start: 0).Select(selector: static _ => LoopbackPorts.Free()).ToArray();

        Assert.Equal(actual: ports.Distinct().Count(), expected: ports.Length);
        foreach (var port in ports) {
            using var socket = new Socket(addressFamily: AddressFamily.InterNetwork, protocolType: ProtocolType.Udp, socketType: SocketType.Dgram);

            socket.Bind(localEP: new IPEndPoint(address: IPAddress.Loopback, port: port));
        }
    }
    [Fact]
    public void NoTwoCallersAreHandedTheSamePortEvenWhenTheProbeRepeatsOne() {
        // Values no real probe returns, so no port another law issued in this process can collide with them.
        int[] offered = [70_001, 70_001, 70_002, 70_001, 70_002, 70_003];
        var probes = 0;

        int Probe() => offered[probes++];

        int[] issued = [LoopbackPorts.Issue(probe: Probe), LoopbackPorts.Issue(probe: Probe), LoopbackPorts.Issue(probe: Probe)];

        Assert.Equal(actual: issued, expected: [70_001, 70_002, 70_003]);
        Assert.Equal(expected: offered.Length, actual: probes);
    }
}
