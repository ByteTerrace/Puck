# Channel

The channel's interface (choice 15): HTTP/1.1 over plain sockets, with integrity from hashes and signatures, never from
the transport. It realises choice 15's endpoints with HTTP's own standard mechanisms wherever one fits (the owner's
14:36 ruling: reuse before inventing): conditional requests (RFC 9110 §13) for compare-and-swap and for the long-poll,
`Prefer: wait` (RFC 7240 §4.3) for the long-poll's duration, byte ranges (RFC 9110 §14) for partial fetches, and
`immutable` (RFC 8246) for objects. Messages follow a restricted profile of RFC 9112: no transfer coding, every body sized by `Content-Length` (below). The server is P3's C# bootstrap tool, on developer
machines, never on players; the node serves its own store once the language holds. The message reader and writer the
vectors use are `bootstrap/Formats/Http.cs`.

## 1. Messages

- `HTTP/1.1` only. Every request carries `Host`. A request with a body carries `Content-Length`; `Transfer-Encoding` is
  refused with 501. Every response carries `Content-Length` (never chunked), except 204, which carries none (RFC 9110 §8.6), and 304,
  where the channel omits it. Header names are case-insensitive; the
  vectors write them as below. Connections are persistent (`keep-alive`).
- `HttpMessage.DecodeHead` reads just the header block. Object streams use a 64-bit length. The bootstrap server
  defaults to a 4 GiB object limit and refuses larger declarations with 413 before reading the body.
- A refusal that leaves bytes unread carries `Connection: close`. The server then closes its own side and reads on until the
  client closes, for 5 seconds at most, so that a reset cannot destroy the answer (RFC 9112 §9.6). A client that gets such an
  answer while it is still sending stops, and the refusal is the answer (§9.5).
- The header block is at most 8 KiB (431 otherwise). Paths use lowercase hex for hashes; anything else is 404.
- A wrong method gets 405 with `Allow`. Bodies of texts (manifests, certificates, reports, build associations) are
  `Content-Type: text/plain; charset=us-ascii`; objects are `application/octet-stream`.

## 2. The head: `GET /c/<channel>/head`

| Request | Response |
|---|---|
| plain | `200` with the head manifest and `ETag: "<manifest name>"`; `404` when the channel has none |
| `If-None-Match: "<name>"` and `Prefer: wait=25` (the long-poll) | the server holds the request until the head's name differs, then `200` with the new head; after the wait (at most 25 s, and `Preference-Applied: wait=25`), `304 Not Modified` with `ETag: "<name>"` |

The client verifies every head it is given (`spec/release.md` §3); the server is not trusted.

## 3. Publishing a head: `PUT /c/<channel>/head`

Compare-and-swap, as HTTP's conditional PUT:

| Request | Response |
|---|---|
| the manifest, with `If-Match: "<parent's name>"` | `200` with `ETag: "<new name>"` when the head is that parent; `412 Precondition Failed` (with the current head's `ETag`) when another publisher got there first: recompose on the new head and retry |
| the first manifest of a channel, with `If-None-Match: *` | `201 Created` with `ETag: "<new name>"` if the channel has no head (RFC 9110 §9.3.4), else `412` |
| a manifest that is not the parent's successor, does not parse, or whose certificate or signature fails | `422` with the refusal's text (`spec/release.md`) |
| a manifest whose closure names objects the server lacks | `409` with the missing hashes, one per line: push them, then retry |

## 4. Objects: `/o/<hash>`

| Request | Response |
|---|---|
| `GET` | `200` with the bytes, `ETag: "<hash>"`, `Cache-Control: public, max-age=31536000, immutable`; `404` if absent |
| `GET` with `Range: bytes=<first>-<last>` | `206` with `Content-Range: bytes <first>-<last>/<length>`; `416` when unsatisfiable |
| `HEAD` | `200` with `Content-Length` and no body; `404` |
| `PUT` with the bytes | the server hashes them: `201` stored, `200` already present, `422` when they do not hash to `<hash>`, `413` over its limit |

A client streams an object into its store while hashing it and keeps it only if the hash equals the name
(`spec/abi.md` §5, `fetch`).

The stub asks the channel before it launches, so no server may hold a launch. A request is given up once its waits come to 10 s, and
each receive gives back its bytes' time at 4 KiB/s, up to 10 s. Connection and send waits count too. A long poll adds its own wait
only until the first response byte (law `stub/poll-patience`). Each poll costs at most 100 ms of the budget, including one interrupted
by suspension. A stopped transfer gives way to the installed release (laws `stub/silent-channel` and `stub/suspended-download`).

This bounds time without progress. There is no total launch deadline. A 4 GiB object at 4 KiB/s takes about 12 days by division.
The player can quit during the transfer. Law `stub/large-slow-object` checks continued progress and cleanup on disconnect using
the first 96 KiB of a response declaring that size.

Nor is the server's word for a length taken: an object longer than its manifest line says is refused before a byte of it is kept
(`PKM20`), and a manifest or certificate, which no line sizes, at 1 MiB (law `stub/lying-length`).

An object already in the store is taken for one only while its bytes hash to its name. A launch that meets one missing or damaged
fetches it again and replaces it, whether or not the channel has a new head; with no channel to ask it refuses `PKM20` (law
`stub/damaged-objects`).

The next launch alone in the store removes temporary files left by killed writers. The reserved names under `tmp` are
`puck-` followed by 32 lowercase hex digits for a write or a 64-digit digest for a first install's executable (with `.exe` on Windows).
Other names stay (law `stub/sweep-owns-files`). The cleaner holds `<store>/open` exclusively for the sweep. On a file
system without locks (`spec/release.md` §4) nobody can know to be alone, so a launch takes only those last written more than a day before a file it
makes there at that moment, by the file system's clock and not the machine's (law `stub/lockless-sweep`). Each writer must
then hold a shared lock for the process lifetime. A process unable to join within half a second only reads until it can: each write tries to join again (law `stub/open-held`). Laws
`stub/fault-update` and `stub/fault-install` kill, or refuse by a seam in the os module, every write in turn.
An install makes the store's directory before it enters, so it too is in the store from its first write (law `stub/install-beside`).

An object is renamed into place without replacing one that is there. A file system that knows no such rename (NFS, WSL's view of a
Windows disk, some of FUSE's) gets a plain one where no whole object stands, whose bytes are the same by their name (law
`stub/plain-rename`).

The stub sets execute permission before publishing a program, so on Linux one that is there by its name and bytes is one that starts,
wherever its writer was stopped. A launch still sets the mode of the stub it runs, which a copy of the store may have lost (law
`stub/not-executable`). The stub flushes each temporary file before installing an object or named
record. On Linux it syncs `tmp` and the destination directory up through the store root (law `stub/staging-sync` traces the calls
to the OS module). The bootstrap store on Linux calls
[fsync(2)](https://man7.org/linux/man-pages/man2/fsync.2.html) on the destination directory and `tmp` after
the move, and on the parent of each new directory. A failed directory flush fails the write, but for one answer to the stub's:
`EINVAL`, with which a file system says that it has no such operation. That counts as done, and the log says so once in each program that
meets it. Failing would make nothing safer and leave no store possible there; what a power cut can then undo is a rename, which
leaves the older record, whole, or an object missing or short, which its hash shows. Every other answer fails the write, and so does
`EINVAL` for a file's own flush (law `stub/directory-sync`). The Linux law
`channel/linux-directory-sync` uses `strace -y` on a child writer to check file and directory descriptors in order.

## 5. Build associations: `/d/<build_key>`

`GET` returns `200` with a signed **build association** (`404` if none); `PUT` with `If-None-Match: *` publishes one (`201`)
(`412` if one exists: associations are immutable). A machine that finds one fetches the outputs and does not compile:

```
puck-build 1
channel <name>                    the channel whose signers may vouch for it
key <build_key>
image <hash> <size>
interface <hash> <size>
shader <hash> <size>              zero or more, sorted by hash
signer <hash>                     a certificate (spec/release.md §2)
signature ecdsa-p384-sha384 <192 hex>   by the certificate's key over every byte above this line
```

A node accepts an association only from a certificate its root allows for the association's channel (`REL11`–`REL13`),
for the build_key it computed itself from trusted inputs (`spec/plan.md` §1), so a forged one cannot substitute outputs (the attack on C 4).

## 6. Reports: `/r/<channel>`

`POST` with one report (`spec/input.md` §6) gives `201` and the report's number, assigned in arrival order from 1, in
`Location: /r/<channel>/<n>`; `GET /r/<channel>/<n>` gives that one report. `GET /r/<channel>?after=<n>` gives `200` with every report numbered after `n`, each as a
line `report <number> <length>` and then `<length>` bytes of report; with `Prefer: wait=25` and none newer, the server
holds the request and gives `204` after the wait. A joiner reads the reports to find the plan its world accepted.

## 7. Open

- **The input relay.** A world's `TickInput` stream from its authority to replicas, prepare acknowledgements, and event
  deliveries between authorities need a transport. The candidate is the same subset: `GET /w/<world>/input` long-polled
  by ETag on the authority's node, `POST` for deliveries. The test that settles it: the four-machine M2 run, ten thousand
  ticks with a mid-run update, its stall and catch-up times logged.
- **TLS** before any channel leaves the LAN (choice 15): integrity does not depend on it, confidentiality does.

## Refusals

The server's refusals are HTTP statuses with the texts above; the message reader's own:

| Code | Text |
|---|---|
| `CHN01` | `the message ends inside its {part}; read until the blank line and then Content-Length bytes` |
| `CHN02` | `'{line}' is not an HTTP/1.1 {kind} line; write '{expected}'` |
| `CHN03` | `header line '{line}' is not 'Name: value'; write one header per line` |
| `CHN04` | `the message has a body but no Content-Length, or Transfer-Encoding: the channel takes neither chunked bodies nor bodies without a length` |
| `CHN05` | `{target} is not a channel path (/c/<channel>/head, /o/<hash>, /d/<build_key>, /r/<channel>, /r/<channel>/<n>); fix the path` |
| `CHN06` | `{method} is not allowed on {target}; use {allow}` |
| `CHN07` | `the header block is over 8 KiB; send fewer or shorter headers` |

## Vectors

[`channel/`](vectors/README.md#channel): each endpoint's request and response, and the refusals. They are hex because HTTP lines end in CRLF. The build association's text is
`release/build.txt`.
