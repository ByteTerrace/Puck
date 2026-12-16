using System.Net;
using System.Net.Sockets;

namespace Puck.Cli;

/// <summary>Hands out loopback ports for Worlds this process starts to listen on, never one port twice: a port is free
/// only until its World binds it, and several Worlds may start at once.</summary>
public static class LoopbackPorts {
    private static readonly HashSet<int> Issued = [];

    /// <summary>Returns a loopback UDP port free on the machine now, never handed out before by this process. A World
    /// listens over QUIC, which is UDP, so the probe binds a UDP socket: a free TCP port says nothing about whether the same
    /// UDP port is taken. The port is picked before the World boots because a document names its own endpoint, which a
    /// port bound after boot could not be written into.</summary>
    /// <returns>The port.</returns>
    public static int Free() => Issue(probe: static () => {
        using var probe = new Socket(addressFamily: AddressFamily.InterNetwork, protocolType: ProtocolType.Udp, socketType: SocketType.Dgram);

        probe.Bind(localEP: new IPEndPoint(address: IPAddress.Loopback, port: 0));

        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    });
    /// <summary>Returns the first port <paramref name="probe"/> finds that this process has not handed out before: the
    /// probe's socket is closed by the time the port returns, and the operating system may offer the same free port to the
    /// next probe.</summary>
    /// <param name="probe">Finds a port free on the machine now.</param>
    /// <returns>The port, recorded as handed out.</returns>
    public static int Issue(Func<int> probe) {
        while (true) {
            var port = probe();

            lock (Issued) {
                if (Issued.Add(item: port)) {
                    return port;
                }
            }
        }
    }
}
