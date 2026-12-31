# The system behind requests

[`native`](native/native.puck) gives the modules of [`src/std/net`](../std/net) what Windows and Linux have: sockets, TLS
(SChannel, OpenSSL 3), doors and datagrams for other machines, AES-GCM and P-256 (CNG, libcrypto), a seal for files (DPAPI, the keyring) and the shell.
[`web`](web/page_side.puck) gives them what a page has, with [`net.js`](web/net.js) beside
[`system.js`](../host/web/system.js) and [`back.html`](web/back.html) where sign-ins come back to.

A program calls `Native.begin()` or `PageSide.begin()` first. It is linked with one of the two folders, never both, and
with the host of its system:

```
puckc link src/azure src/net/native mine src/host/gates.puck src/host/faults.puck src/host/win --platform windows
puckc link src/azure src/net/web mine src/host/gates.puck src/host/faults.puck src/host/web/os.puck --platform web
```

Both go over the files and the console of [`src/system`](../system/README.md), which `puckc link` finds by itself. So the
`takes` of the program names `Console`, `Disk`, `Services`, `Startup` and `Streams` too, and `puckc check` gets the paths
of these ([Files, arguments and output](../../spec/system.md)).

Linux needs `libssl.so.3` and `libcrypto.so.3`, and for sealed files `libsecret-1.so.0` with a keyring that is open.
A page needs what [threads that take turns](../../spec/web.md#3-threads) need, and an origin that is secure.
