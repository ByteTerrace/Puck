# Channel

A channel distributes [releases](release.md) over HTTP/1.1. Its **head** is the
current signed manifest. A new release changes that pointer. Objects referenced
by the manifest keep their names because each name is the SHA-256 digest of
the object's bytes.

Use the [server](../src/channel/serving.puck) on a trusted LAN. Connections
use plain HTTP. Clients verify object digests and
[signatures](release.md#0-signatures-and-names).

| Task | Resource |
|---|---|
| Find or update the current release | [Channel head](#2-the-head-get-cchannelhead) |
| Download or publish bytes by digest | [Object](#4-objects-ohash) |
| Look up the products of a build | [Build association](#5-build-associations-dbuild_key) |
| Send or read a node's report | [Report](#6-reports-rchannel) |

## 1. Messages

Clients send `Host`. Header names are case-insensitive. Terminate each line
with CRLF. The 8 KiB limit includes the first line and the blank line that
ends the headers. Use lowercase hexadecimal digests in paths.

| Request error | HTTP status | Diagnostic |
|---|---|---|
| Malformed request line | `400` | `CHN02` |
| Malformed header line | `400` | `CHN03` |
| Unknown path | `404` | `CHN05` |
| Unsupported method for this path | `405` with `Allow` | `CHN06` |
| Header limit exceeded | `431` | `CHN07` |

The [same parser](../src/std/net/httpmessages.puck) reads requests and
responses. Both sides must agree on where a message ends, especially when
the next one arrives on the same connection. The parser rejects lone CR or
LF characters, folded lines and duplicate lengths. The stub passes over responses with 1xx.

- Send `Content-Length` (signed 64-bit range, nonnegative) on PUT, POST and every response except `204` and `304`.
  Return `411` for a missing required length, a repeated length or a
  malformed value, including leading zeros. Return `501` for
  `Transfer-Encoding` (`CHN04`).
- The server refuses bodies over 1 MiB for manifests, associations and reports or 4 GiB by default for object uploads
  (`413` before reading). Text uses `text/plain; charset=us-ascii`. All `/o/` objects use `application/octet-stream`.
- Connections persist. When rejecting a request with unread bytes, the
  server sends `Connection: close`, shuts down the sending half of the
  connection and reads and discards incoming bytes for up to 5 seconds.
  This gives the client time to stop sending and read the error response
  before a connection reset can discard it.

## 2. The head: `GET /c/<channel>/head`

| Request | Response |
|---|---|
| plain | `200` with the head manifest and `ETag: "<name>"`, or `404` when empty |
| `If-None-Match: "<name>"` and `Prefer: wait=25` | holds up to 25 s until the head changes (`200`), else `304 Not Modified` with `ETag: "<name>"` and `Preference-Applied: wait=25` |

An entity tag (`ETag`) is the quoted digest of the manifest. To poll for
changes, copy that value, including the quotes, into `If-None-Match`.
Without a wait, a matching tag gives `304` immediately. With a wait, the
server can answer as soon as another publisher changes the head.

## 3. Publishing a head: `PUT /c/<channel>/head`

| Request | Response |
|---|---|
| manifest with `If-Match: "<parent>"` | `200` with `ETag: "<new>"` when the head equals `<parent>`, else `412` with the current head's `ETag` |
| initial manifest with `If-None-Match: *` | `201 Created` with `ETag: "<new>"` when the channel has no head, else `412` |
| neither precondition | `428` |
| invalid syntax, channel, lineage, product size, certificate or signature | `422` with the refusal text |
| missing products or signer certificate | `409` listing missing hashes, one per line |

Use the precondition to avoid overwriting a concurrent publication.
For example, two publishers might both prepare release 8 from release 7.
Once one succeeds, the other's `If-Match` still names 7.

- On `409`, upload the missing objects and retry.
- On `412`, compare the returned tag with the proposed head. An exact
  match counts as success, even if the original response was lost.
  Otherwise rebuild against the new parent, including the new sequence
  number and signature.

## 4. Objects: `/o/<hash>`

| Request | Response |
|---|---|
| `GET` | `200` with bytes, `ETag: "<hash>"`, `Cache-Control: public, max-age=31536000, immutable`, or `404` |
| `GET` with one `Range: bytes=<first>-<last>` | `206` with `Content-Range: bytes <first>-<end>/<length>` (inclusive, omitted or oversized last clips to EOF), or `416` with `bytes */<length>` if first is past the last byte |
| `HEAD` | `200` with `Content-Length` and no body, or `404` |
| `PUT` | hashes the body: `201` stored, `200` already present, `422` hash mismatch, `413` over limit |

For a 100-byte object, `Range: bytes=90-120` selects bytes 90 through 99
(10 bytes). A request starting at 100 gets `416`.

### Download limits and recovery

The [stub](../src/stub/channeldownloads.puck) accepts objects up to 2³² − 1 bytes,
one byte below the server's default upload limit.

- Each request starts with a 10-second allowance for connecting, sending
  and receiving combined. Charge at most 100 ms per poll so that suspending
  the process doesn't immediately exhaust the allowance. Each 4 KiB
  received restores one second, up to 10 seconds in reserve. A transfer
  that keeps making progress has no overall deadline. If a pre-launch
  check stalls, run the installed release.
- Reject lengths above the declared size before storing bytes. Allow 1 MiB
  for unsized manifests and certificates. Verify hashes before publication
  and [repair damaged objects](release.md#3-accepting-a-head) even on an unchanged head.

### Publishing files to the local store

- After creating the store, a launch holding `<store>/open` exclusively sweeps only `tmp/puck-<32 lowercase hex>`
  and `tmp/puck-<64 lowercase hex>` (the latter with `.exe` on Windows). Writers hold a shared lock for life.
  After 0.5 s of contention the process stays read-only and retries the lock on each write.
- Flush the temporary file before renaming. If the destination already holds
  a verified copy, keep it. Otherwise rename the temporary file into
  place, replacing any corrupt copy. A failed flush after rename fails the write even if the new
  bytes are readable. Set execute permission before publishing Linux programs
  and again on launching a stored stub, since copying can lose the mode.
- On Linux the stub and the server sync `tmp` then the destination directory up through the store root.
  Sync even on a verified duplicate. Another writer may have died immediately after rename.

## 5. Build associations: `/d/<build_key>`

A signed association identifies the image, interface and shaders produced
for a [build key](plan.md#1-products-and-their-keys). It lets a client look
up the products before downloading the individual objects.

`GET` returns `200` or `404`. `PUT` requires `If-None-Match: *` (`428` if absent) and creates an immutable record
(`201`, `412` if present, `409` for missing objects, `422` for invalid records). Use [manifest text conventions](release.md#1-the-manifest).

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

The server verifies the signature over all preceding bytes through the signer's LF under a root-certified key for
the channel (`REL11`–`REL13`). A consumer must also match the key it computed from trusted inputs.

## 6. Reports: `/r/<channel>`

Report numbers are local to the channel. To resume reading after report
17, use `GET /r/<channel>?after=17`. Read each length in bytes, then
consume exactly that many bytes before looking for another header.

- `POST` stores one [report](input.md#6-prepare-switch-and-report). Return
  `201` with `Location: /r/<channel>/<n>` in arrival order starting at 1.
- `GET /r/<channel>/<n>` returns that report.
- `GET /r/<channel>` (default `after=0`) or `GET /r/<channel>?after=<n>` returns `200` and a sequence of
  `report <number> <length>\n<bytes>`, or `204` when none follow. With `Prefer: wait=25`, wait up to
  25 seconds before returning `204`.
