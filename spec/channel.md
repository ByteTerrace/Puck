# Channel

The [server](../src/channel/serving.puck) uses plain HTTP/1.1.
Keep it on a trusted LAN. Clients verify object names and [signatures](release.md#0-signatures-and-names).

## 1. Messages

- Clients send `Host`. Header names ignore case. Lines end in CRLF and the blank line counts toward the 8 KiB
  header limit (`431`, `CHN07`). A malformed first line (`CHN02`) or header
  line (`CHN03`) gets `400`. Paths use lowercase hex digests, and an unknown one gets `404` (`CHN05`). A wrong method gets
  `405` with `Allow` (`CHN06`).
- One [reader](../src/std/net/httpmessages.puck) takes the heads of both sides, and refuses what two readers could understand
  in two ways: a CR or LF alone, a folded line, two lengths. The host passes over responses with 1xx, but refuses `101`.
- Send `Content-Length` (signed 64-bit range, nonnegative) on PUT, POST and every response except `204` and `304`.
  A missing required, repeated or malformed length, also one with zeros in front, gets `411` and `Transfer-Encoding` gets `501` (`CHN04`).
- The server refuses bodies over 1 MiB for manifests, associations and reports or over 2³² − 1 bytes for object uploads
  (`413` before reading). Text uses `text/plain; charset=us-ascii`. All `/o/` objects use `application/octet-stream`.
- Connections persist. On refusal with unread bytes the server sends `Connection: close`, shuts down its write half
  and drains for up to 5 s so a reset cannot erase the answer. The client stops sending and takes that answer.
- `404` means that the system says there is no such file. What is there and cannot be read, a folder that cannot be listed
  and a head whose manifest is missing or damaged get `500`, and the server says why on its standard error. It writes nothing
  then: an old manifest would seem to be the first one, and a report would take the number of another.

## 2. The head: `GET /c/<channel>/head`

| Request | Response |
|---|---|
| plain | `200` with the head manifest and `ETag: "<name>"`, or `404` when empty |
| `If-None-Match: "<name>"` and `Prefer: wait=25` | holds up to 25 s until the head changes (`200`), else `304 Not Modified` with `ETag: "<name>"` and `Preference-Applied: wait=25` |

Without a wait, a matching tag gives `304` immediately.

## 3. Publishing a head: `PUT /c/<channel>/head`

| Request | Response |
|---|---|
| manifest with `If-Match: "<parent>"` | `200` with `ETag: "<new>"` when the head equals `<parent>`, else `412` with the current head's `ETag` |
| initial manifest with `If-None-Match: *` | `201 Created` with `ETag: "<new>"` when the channel has no head, else `412` |
| neither precondition | `428` |
| invalid syntax, channel, lineage, product size, certificate or signature | `422` with the refusal text |
| missing signer certificate | `409` with its hash |
| missing products | `409` listing missing hashes, one per line, once certificate and signature are found good |

Put the head first: only the server knows what it has, and the `409` says what to supply. Then put it again. On `412` compare the returned tag with the
proposed head. An exact match already counts as success. Otherwise rebuild
against the new parent.

## 4. Objects: `/o/<hash>`

| Request | Response |
|---|---|
| `GET` of an object that is given out | `200` with bytes, `ETag: "<hash>"`, `Cache-Control: public, max-age=31536000, immutable`, or `404` |
| `GET` with one `Range: bytes=<first>-<last>` | `206` with `Content-Range: bytes <first>-<end>/<length>` (inclusive, omitted or oversized last clips to EOF), or `416` with `bytes */<length>` if first is past the last byte |
| `HEAD` | `200` with `Content-Length` and no body, or `404` |
| any of these for one that no head names | `404`, also while it waits |
| `PUT` | hashes the body: `200` already given out, else `201`, also if it waits already, `422` hash mismatch, `413` over limit |

Anybody can put an object, so the server gives out only what somebody with a key of the channel signed for:

- An object is **given out** once an accepted head, one of its parents or a [build association](#5-build-associations-dbuild_key)
  names it, or the certificate of one of these. Those lie in `objects/` of the server's store. What a head named stays, since
  a client that skipped releases needs their [plans and code tables](release.md#which-plans-a-machine-takes).
- What was put and is named by none **waits** in `waiting/`, and no answer gives a byte of it. A `PUT` of an object that is
  given out repairs that in its place.
- To accept a head or a build, the server first checks all of it. Then it moves what that names from
  `waiting/` to `objects/`, syncs both folders, and writes the record. If it ends in between, it has given out only what was
  signed, and the same request goes on from there.
- Only who has a key of the channel learns what waits: the server checks certificate and signature before it lists what is
  missing. Before that it says at most that it lacks the certificate. An object that is no certificate counts as missing
  there, and a certificate is no secret, since the heads and builds that it signs name it.
- The two folders are all that it knows, so a restart changes nothing. An upload that was cut off goes on with what the next
  `409` lists. `waiting/` can be emptied while nobody publishes.

The [host](../src/host/channeldownloads.puck) accepts objects up to 2³² − 1 bytes,
as the server does.

- Connect, send and receive share 10 s per request. Charge at most 100 ms
  per poll across suspension. Credit received bytes at 4 KiB/s up to 10 s.
  Progress has no total deadline. A stalled pre-launch check falls back
  to the installed release.
- Reject lengths above the declared size before storing bytes. Allow 1 MiB
  for unsized manifests and certificates. Verify hashes before publication
  and [repair damaged objects](release.md#3-accepting-a-head) even on an unchanged head.
- After creating the store, a launch holding `<store>/open` exclusively sweeps only `tmp/puck-<32 lowercase hex>`
  and `tmp/puck-<64 lowercase hex>` (the latter with `.exe` on Windows). Writers hold a shared lock for life.
  After 0.5 s of contention the process stays read-only and retries the lock on each write.
- Flush the temporary file before renaming. Keep a verified duplicate of an object and
  rename over a missing or corrupt one. A failed flush after rename fails the write even if the new
  bytes are readable. Set execute permission before publishing Linux programs
  and again on launching a stored host, since copying can lose the mode.
- On Linux the host and the server sync `tmp` then the destination directory up through the store root.
  Sync even on a verified duplicate. Another writer may have died immediately after rename.

## 5. Build associations: `/d/<build_key>`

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

- `POST` stores one [report](input.md#6-prepare-switch-and-report). Return
  `201` with `Location: /r/<channel>/<n>` in arrival order starting at 1.
- `GET /r/<channel>/<n>` returns that report.
- `GET /r/<channel>` (default `after=0`) or `GET /r/<channel>?after=<n>` returns `200` and a sequence of
  `report <number> <length>\n<bytes>`, or `204` when none follow. With `Prefer: wait=25`, wait up to
  25 seconds before returning `204`.
