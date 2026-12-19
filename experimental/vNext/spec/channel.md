# Channel

The bootstrap server (`bootstrap/Channel`) serves HTTP/1.1 over plain sockets. Clients verify SHA-256 names and P-384 signatures.

## 1. Messages

- Clients send `Host`. Header names ignore case. Lines end in CRLF and the blank line counts toward the 8 KiB
  header limit (`431`, `CHN07`). Paths use lowercase hex digests (`404` otherwise). A wrong method gets `405` with `Allow`.
- Send `Content-Length` (signed 64-bit range, nonnegative) on PUT, POST and every response except `204` and `304`.
  A missing required or malformed length gets `411` and `Transfer-Encoding` gets `501` (`CHN04`).
- The server refuses bodies over 1 MiB for manifests, associations and reports or 4 GiB by default for object uploads
  (`413` before reading). Text uses `text/plain; charset=us-ascii`. All `/o/` objects use `application/octet-stream`.
- Connections persist. On refusal with unread bytes the server sends `Connection: close`, shuts down its write half
  and drains for up to 5 s so a reset cannot erase the answer. The client stops sending and takes that answer.

## 2. The head: `GET /c/<channel>/head`

| Request | Response |
|---|---|
| plain | `200` with the head manifest and `ETag: "<name>"`, or `404` when empty |
| `If-None-Match: "<name>"` and `Prefer: wait=25` | holds up to 25 s until the head changes (`200`), else `304 Not Modified` with `ETag: "<name>"` and `Preference-Applied: wait=25` |

Clients verify every head ([release §3](release.md)). Without a wait, a matching tag gives `304` immediately.

## 3. Publishing a head: `PUT /c/<channel>/head`

| Request | Response |
|---|---|
| manifest with `If-Match: "<parent>"` | `200` with `ETag: "<new>"` when the head equals `<parent>`, else `412` with the current head's `ETag` |
| initial manifest with `If-None-Match: *` | `201 Created` with `ETag: "<new>"` when the channel has no head, else `412` |
| neither precondition | `428` |
| invalid syntax, channel, lineage, product size, certificate or signature | `422` with the refusal text |
| missing products or signer certificate | `409` listing missing hashes, one per line |

On `409` push the missing objects and retry. On `412` recompose against the new head before retrying.

## 4. Objects: `/o/<hash>`

| Request | Response |
|---|---|
| `GET` | `200` with bytes, `ETag: "<hash>"`, `Cache-Control: public, max-age=31536000, immutable`, or `404` |
| `GET` with one `Range: bytes=<first>-<last>` | `206` with `Content-Range: bytes <first>-<end>/<length>` (inclusive, omitted or oversized last clips to EOF), or `416` with `bytes */<length>` if first is past the last byte |
| `HEAD` | `200` with `Content-Length` and no body, or `404` |
| `PUT` | hashes the body: `201` stored, `200` already present, `422` hash mismatch, `413` over limit |

The stub uses these rules when fetching into its local store.

- Connect, send and receive waits share 10 s per request. Each poll costs at most 100 ms even across suspension.
  A long poll adds its wait until the first byte arrives. Receiving earns back time at 4 KiB/s up to 10 s.
  Progress has no total deadline. A stalled pre-launch check falls back to the installed release.
- Refuse lengths over the manifest size (1 MiB for unsized manifests and certificates) before keeping bytes.
  Hash each download before publishing it. Even with an unchanged head, recheck stored bytes against their names
  and replace missing or damaged objects (`PKM20` if unavailable).
- After creating the store, a launch holding `<store>/open` exclusively sweeps only `tmp/puck-<32 lowercase hex>`
  and `tmp/puck-<64 lowercase hex>` (the latter with `.exe` on Windows). Without locks it takes only files over a day
  older than a fresh probe by filesystem time. Writers hold a shared lock for life. After 0.5 s of contention the
  process stays read-only and retries the lock on each write.
- Flush the temporary file before renaming. Try a non-replacing rename for objects, keep a verified duplicate
  and allow replacement only for missing or corrupt objects. Set execute permission before publishing Linux programs
  and again on launching a stored stub, since copying can lose the mode.
- On Linux the stub syncs `tmp` then the destination directory up through the store root. Only directory `EINVAL`
  counts as success with a warning once per process. A power cut may then undo the rename. The bootstrap store
  syncs each newly created directory's parent and, after a move, the destination directory then `tmp`.

## 5. Build associations: `/d/<build_key>`

`GET` returns `200` or `404`. `PUT` requires `If-None-Match: *` (`428` if absent) and creates an immutable record
(`201`, `412` if present, `409` for missing objects, `422` for invalid records). The format follows [release §1](release.md).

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

Open: `puckc` does not query `/d/`. Composition also needs state layouts and pass metadata ([plan §1](plan.md)).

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

`HttpMessage.Decode` reports `CHN01` for a truncated message or bytes after one complete message and `CHN04` for a framing error (§1).

## Example of a range

For a 208-byte object, `Range: bytes=0-95` requests the image header. The server sends these lines,
each with CRLF, then an empty CRLF line and the first 96 bytes of the object.

```http
HTTP/1.1 206 Partial Content
Content-Type: application/octet-stream
Content-Range: bytes 0-95/208
Content-Length: 96
```

See also the [build association for this object](release.md#example-of-a-signing-input).
