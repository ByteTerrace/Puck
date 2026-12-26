# Trials of datagram sockets

[`trials.mjs`](trials.mjs) plays the world [`echo`](echo/echo.puck) in a native node with `--network`, and is the program on
the other side, all of it on 127.0.0.1. It needs nothing but node:

```
node tests/datagramtrials/trials.mjs out/puckc.exe
```

It holds the port of the world first, and lets it go. Then it sends datagrams of 0, 120 and 121 bytes and 20 at once, has
the world take other machines too and then this one alone again, and ends the world. It reads what the node logs, says
what held, and ends with 1 if something did not. It takes the ports 18740 and 18741. A node binds
[DatagramSockets](../../src/os/datagramsockets.puck) to the module of its system, and a program that `puckc link` makes
does not, so the trial goes through a node. On Linux give the path of `puckc` there.
