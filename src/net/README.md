# The system behind requests

[`native`](native/native.puck) gives the modules of [`src/std/net`](../std/net) what Windows and Linux have: sockets, TLS
(SChannel, OpenSSL 3), doors and datagrams for other machines, HMAC, AES-GCM, P-256 and signatures (CNG, libcrypto), a seal for files (DPAPI, the keyring) and the shell.
[`web`](web/page_side.puck) gives them what a page has, with [`net.js`](web/net.js) beside
[`system.js`](../stub/web/system.js) and [`back.html`](web/back.html) where sign-ins come back to.

A program calls `Native.begin()` or `PageSide.begin()` first. It is linked with one of the two folders, never both, and
with the stub of its system:

```
puckc link src/azure src/net/native mine src/stub/gates.puck src/stub/faults.puck src/stub/win --platform windows
puckc link src/azure src/net/web mine src/stub/gates.puck src/stub/faults.puck src/stub/web/os.puck --platform web
```

Linux needs `libssl.so.3` and `libcrypto.so.3`, and for sealed files `libsecret-1.so.0` with a keyring that is open.
A page needs what [threads that take turns](../../spec/web.md#3-threads) need, and an origin that is secure.
