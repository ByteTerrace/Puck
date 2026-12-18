# P3 checks

Run from `experimental/vNext` after a Release build. Node is a development tool for independent checks.
The bootstrap and law runner have no dependency on it.

```text
node design/probes-p3/verify.mjs
puck lease quiet --holder vnext-p3-check -- node design/probes-p3/channel.mjs
```

- `verify.mjs` checks the eight signed fixtures and seven HTTP copies directly with Node's OpenSSL.
  It reads the bytes on disk, checks node names and the transfer's link to the signed genesis, and changes
  one byte of each signing input. The test node and publishing key come from their public fixture seeds
  ([RFC 9881](https://www.rfc-editor.org/rfc/rfc9881.html)). It also checks the external pure signature
  cases in the NIST and OpenSSL tables. The C# laws cover the raw internal cases.
- `channel.mjs` makes a temporary store and fresh keys under the channel build output, runs the actual
  `root`, `key`, `certify`, `serve` and `publish` commands and checks the resulting signatures.
  Node long-polls from a separate process using HTTP/1.1, checks two ranges and a 416, repeats a stale
  compare-and-swap (412), checks a mismatched upload (422 then 404), terminates the server and reopens
  the store. It compares the last head, first manifest and final product byte for byte after restart.

## Loopback measurement

USUL-CUBE, Windows 11 build 26300, 16 logical CPUs, .NET SDK 11.0.101 Release, Node 26.14.0 with OpenSSL
3.5.9. At `dcdbbc951b440520afa875e9b82044161dedcac5` the quiet lease measured a baseline of 1.30 cores
over 30.2 s. Following the initial release, each of ten edits replaces a 4 KiB world product and reuses the
stub, node and certificate. The poll is pending before each publish. The interval includes CLI startup,
signing, upload and head replacement. It ends on receipt of the complete manifest, before verification.
This measures part of M1. Compilation, LAN transport, installation and rendering are outside it.

| Run | Minimum | Median | Maximum |
|---|---:|---:|---:|
| Quiet lease | 88.12 ms | 90.96 ms | 93.65 ms |
| Earlier sandbox run on the shared host, no quiet lease | 256.13 ms | 412.58 ms | 700.55 ms |

The runs differ in both sandbox and load. These measurements do not isolate either effect.

## Store and executable checks

`channel/linux-directory-sync` runs the same store workload under `strace` on Linux and checks
successful calls in order. The Linux .NET 11.0.1 runtime in WSL showed only four file flushes before
the fix at `dcdbbc951b`. After the fix it showed the rename and both directory flushes for an object,
a new head, a replaced head and a report. This traces the system calls without simulating a power loss.

The Windows run at that revision passed 393 laws with zero failures. Nine Linux laws reported
`not run`. See [the executable checks](../../spec/executables.md) for the live frame walk,
the PE/COFF header checks and the Linux tools needed for the ELF laws.
