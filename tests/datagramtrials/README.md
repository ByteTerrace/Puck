# Trials of datagram sockets

From the root on Windows run

```
out/puckc.exe link tests/datagramtrials/peer.puck src/os/udp.puck src/host/gates.puck src/host/faults.puck src/host/win --platform windows --out-file out/peer.exe
node tests/datagramtrials/trials.mjs out/puckc.exe out/peer.exe
```

On Linux use `src/host/linux`, `--platform linux`, `out/puckc` and `out/peer`. The trial uses only 127.0.0.1,
ports 18740 through 18743. [The driver](trials.mjs) holds a port while a native node starts [echo](echo/echo.puck)
and releases it after the node reports the conflict. [The peer](peer.puck) uses the launcher's UDP calls to send
0, 120 and 121 bytes and a burst larger than one batch. The driver checks a failed send followed by a good one,
a change of port during traffic, shutdown, replay and a world without a datagram export.

[The relay for a page](relay.puck) has a trial of its own, on the ports 18746 and 18747. It ends with 0 if all datagrams
came through both ways and more than half of them at once:

```
out/puckc.exe link tests/datagramtrials/relay.puck src/puckc/datagramserving.puck src/puckc/httpconnections.puck src/os/udp.puck src/host/gates.puck src/host/faults.puck src/host/win --platform windows --out-file out/relay.exe
out/relay.exe
```

[Udp](../../src/os/udp.puck) tests the change between loopback and all addresses without binding a public socket.
Its examples also supply read errors, interrupted reads and a full batch without relying on network conditions.
