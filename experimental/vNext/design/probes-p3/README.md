# P3 checks

Run from `experimental/vNext` after a Release build. Node is a development tool for independent checks.
The bootstrap and law runner have no dependency on it.

```text
node design/probes-p3/verify.mjs
puck lease quiet --holder vnext-p3-check -- node design/probes-p3/channel.mjs
```

- `verify.mjs` derives all three public points from the published test scalars. It reads the eight signed fixtures
  and seven HTTP copies directly, reconstructs their signing inputs and checks both low S and the SHA-384
  signature using [Node's OpenSSL IEEE P1363 mode](https://nodejs.org/api/crypto.html#cryptoverifyalgorithm-data-key-signature-callback).
  It also checks identities, parent links, the transfer's genesis hash and a change to each final signed byte.
- `channel.mjs` creates a temporary store and fresh keys under the channel build output. It runs
  `root`, `key`, `certify`, `serve`, `publish` and `sign`. It verifies the certificate, 11 heads, a build, a lease,
  a prepare and a report. It exercises long polling, ranges, stale updates, hash mismatch and a restart of the server.
  The loopback intervals include CLI startup, signing, upload and replacement until receipt of the polled head.

The `sign` commands take the exact signing input in a file and write the complete signed record to standard output.
Lease and prepare use binary I/O. Build and report take LF-terminated ASCII without the signature line.

```text
puck-channel sign build <publisher-secret> <body> <certificate>
puck-channel sign lease <holder-secret> <body>
puck-channel sign prepare <node-secret> <body>
puck-channel sign report <node-secret> <body>
```

For signing and verification times alone, see the [P-384 probe](pq-sign/RESULTS.md).

## Store and executable checks

`channel/linux-directory-sync` runs the same store workload under `strace` on Linux and checks
successful calls in order. The Linux .NET 11.0.1 runtime in WSL showed only four file flushes before
the fix at `dcdbbc951b`. After the fix it showed the rename and both directory flushes for an object,
a new head, a replaced head and a report. This traces the system calls without simulating a power loss.

The Windows run at that revision passed 393 laws with zero failures. Nine Linux laws reported
`not run`. See [the executable checks](../../spec/executables.md) for the live frame walk,
the PE/COFF header checks and the Linux tools needed for the ELF laws.
