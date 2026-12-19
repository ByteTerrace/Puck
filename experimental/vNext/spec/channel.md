# Channel

HTTP/1.1 distribution over plain sockets with integrity from SHA-256 names and P-384 signatures
(`bootstrap/Formats/Http.cs`, bootstrap server in `bootstrap/Channel`).

## 1. Messages

- Persistent `HTTP/1.1` connections (`keep-alive`) require `Host`, a header block of at most 8 KiB (`431`, `CHN07`), and
  lowercase hex digests in paths (`404` otherwise); disallowed methods return `405` with `Allow`.
- Every request with a body and every response except `204` (none) and `304` (omitted) carries `Content-Length`;
  `Transfer-Encoding` is refused (`501`, `CHN04`). The bootstrap server enforces a 4 GiB default object limit (`413`
  before reading the body). Any refusal leaving request bytes unread sends `Connection: close`, closes its write half
  and drains for up to 5 s.
- Text bodies (`puck-release`, `puck-cert`, `puck-build`, `puck-report`) use `Content-Type: text/plain;
  charset=us-ascii`; binary objects use `application/octet-stream`.

## 2. The head: `GET /c/<channel>/head`

| Request | Response |
|---|---|
| plain | `200` with the head manifest and `ETag: "<name>"`, or `404` when empty |
| `If-None-Match: "<name>"` and `Prefer: wait=25` | holds up to 25 s until the head changes (`200`), else `304 Not Modified` with `ETag: "<name>"` and `Preference-Applied: wait=25` |

Clients verify every fetched head (`spec/release.md` §3) without trusting the server.

## 3. Publishing a head: `PUT /c/<channel>/head`

| Request | Response |
|---|---|
| manifest with `If-Match: "<parent>"` | `200` with `ETag: "<new>"` when the head equals `<parent>`, else `412` with the current head's `ETag` |
| initial manifest with `If-None-Match: *` | `201 Created` with `ETag: "<new>"` when the channel has no head, else `412` |
| invalid syntax, lineage, certificate or signature | `422` with the refusal text (`spec/release.md`) |
| missing closure objects | `409` listing missing hashes, one per line |

## 4. Objects: `/o/<hash>`

| Request | Response |
|---|---|
| `GET` | `200` with bytes, `ETag: "<hash>"`, `Cache-Control: public, max-age=31536000, immutable`, or `404` |
| `GET` with `Range: bytes=<first>-<last>` | `206` with `Content-Range: bytes <first>-<last>/<length>`, or `416` |
| `HEAD` | `200` with `Content-Length` and no body, or `404` |
| `PUT` | hashes the body: `201` stored, `200` already present, `422` hash mismatch, `413` over limit |

**Client fetch and local store:**
- Transfers abort once cumulative stall time reaches 10 s; each receive credits its bytes at 4 KiB/s back toward the
  10 s ceiling (long-poll waits count only until the first response byte, capped at 100 ms per poll). A stalled
  pre-launch check falls back to the installed release.
- Objects exceeding their manifest line size (or 1 MiB for unsized manifests and certificates) are refused before keeping
  any byte (`PKM20`). Missing or damaged local objects are re-fetched and replaced (`PKM20` when offline).
- Writers acquire a shared `<store>/open` lock (waiting up to 0.5 s and staying read-only until acquired). A launch
  holding `<store>/open` exclusively sweeps `tmp/puck-<32 hex>` and `tmp/puck-<64 hex>[.exe]` leftovers (on lockless
  filesystems, removing only reserved `tmp` files more than one day older than a probe file by filesystem mtime).
- Objects move into place via non-replacing rename (falling back to plain rename only where the target is absent). The
  stub sets execute permission on Linux binaries before publishing and on launch, flushes temporary files before rename
  (`EINVAL` fails), and on Linux `fsync`s `tmp` and destination directories up to the store root (`EINVAL` on directory
  flush is logged once and accepted).

## 5. Build associations: `/d/<build_key>`

`GET` returns `200` (`404` if absent) and `PUT` with `If-None-Match: *` publishes immutably (`201`, else `412`):

```
puck-build 1
channel <name>
key <build_key>
image <hash> <size>
interface <hash> <size>
shader <hash> <size>              zero or more, sorted by hash
signer <hash>                     certificate hash (spec/release.md §2)
signature ecdsa-p384-sha384 <192 hex>
```

A client accepts an association only under a root-verified certificate authorized for `<channel>` (`REL11`–`REL13`)
matching a locally computed `build_key`. Open: `puckc` does not query `/d/<build_key>` yet, and composing without
compiling also requires state-layout and pass metadata (`spec/plan.md` §1).

## 6. Reports: `/r/<channel>`

`POST` stores one report (`spec/input.md` §6) and returns `201` with `Location: /r/<channel>/<n>` (1-based arrival
order); `GET /r/<channel>/<n>` returns report `n`; `GET /r/<channel>?after=<n>` returns `200` with
`report <number> <length>\n<bytes>` entries, or holds up to 25 s under `Prefer: wait=25` and returns `204` when none
arrive.

## 7. Open

- Open: transport for `TickInput` streams, prepare acknowledgements and cross-world event deliveries.
- Open: TLS before any channel leaves a trusted LAN.

## Refusals

| Code | Text |
|---|---|
| `CHN02` | `'{line}' is not an HTTP/1.1 {kind} line; write '{expected}'` |
| `CHN03` | `header line '{line}' is not 'Name: value'; write one header per line` |
| `CHN05` | `{target} is not a channel path (/c/<channel>/head, /o/<hash>, /d/<build_key>, /r/<channel>, /r/<channel>/<n>); fix the path` |
| `CHN06` | `{method} is not allowed on {target}; use {allow}` |
| `CHN07` | `the header block is over 8 KiB; send fewer or shorter headers` |

Other HTTP message refusal codes (`Http.cs`): `CHN01`, `CHN04`.

## Vectors

[`channel/`](vectors/README.md#channel) holds hex CRLF exchanges and refusals; build association text is in `release/build.txt`.
