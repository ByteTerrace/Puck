# Credentials and storage

What the modules of [`src/std/net`](../src/std/net) promise to a program, and what the section of a service has to give
them. [Azure](../src/azure/README.md) and [GitHub](../src/github/README.md) are such sections. No name of a vendor stands in the standard modules.

None of it is for a world. What it does depends on the machine and on a service, so the checker refuses it in a
simulation ([`E002`](../cases/refused/E002-net.puck)). What a world needs from outside comes to a tick as an input.

## 1. A credential

A [`Credential`](../src/std/net/credentials.puck) is a value with the addresses of three functions and of its settings.

| Function | Signature | Meaning |
|---|---|---|
| `gives` | `(job, own, want, to) -> u32` | gets a grant for what is wanted, or notes in the job why not. 1 if it did. |
| `applies` | `(job, own, want, request, grant) -> u32` | puts the grant on a request. 0 stands for `Authorization: Bearer`. |
| `hears` | `(job, own, want, response) -> u32` | reads a refusal (401 or 403). 1 if a changed want is worth one more request. |

- A grant is got for one `Want`: scope, origin, tenant and claims. It goes to `Want.origin` alone, compared by
  scheme, host and port, on every try. No redirect is followed.
- All jobs of a base share the kept grants, under the SHA-256 of the name and `key` of the credential and of scope,
  tenant and claims. The origin is not in it, as it is checked for each request. A grant that a service turned down is
  replaced by the new one. Grants on behalf of a caller have the token of that caller in the `key`.
- A kept grant that is over gives its place to the next one. So the table has as many as are good at a time.
- From `refresh_at` on one thread gets a new grant, and the others go on with the old one. Where a service names no such
  time it is 5 minutes ahead of the end, or half of a life of 10 minutes or less. The renewal may take 30 seconds,
  and it asks no user (`Want.is_quiet`). If it fails, the old one holds, and the next try is 30 seconds later.
- A kept grant with 30 seconds or less left is not used again. A new one, and a token that the program was given, are
  used as long as they hold.
- A refusal that `hears` understands gets a new grant, twice at most. These do not count as tries, so a request is sent
  at most `tries` + 2 times.
- `Credentials.anonymous` puts nothing on a request, for what is public. The empty credential is a mistake, and is told
  as one.
- A chain asks its members in their order. `unavailable` passes to the next one. Every other failure ends the chain. The
  member that gave a grant puts it on the request and hears the answer. The reason names each member asked.
  With `sticks`, as the usual chain of Azure has it, the first member that gave a grant is the only one that is
  asked from then on.

## 2. A request

| Rule | Value |
|---|---|
| TLS | that of the system, with its checks, always. No option turns it off. |
| Without TLS | only to loopback and to the addresses of the link, 169.254.0.0/16, where a platform has its endpoints ([`Trusted`](../src/std/net/trusted.puck)) |
| Tried again | no connection, a broken answer, silence, and 408, 429, 500, 502, 503, 504; and what a request names beside them, as that to the endpoint of a machine does with 404 and 410 |
| Tries, pause | 4, and 0.8 s doubled each time up to 60 s, a fifth more or less, and never less than `Retry-After`. If that is more than 60 s there is no other try, and the reason says it |
| Once | a write with a condition: only after a 429 or a 503, since behind a lost answer it would meet itself |
| Bounds | 64 KiB for a head, 4 MiB for a body unless the caller says otherwise, 100 s of silence |
| Agent | `http-client/1.0`, unless the program sets another one. In a page it is that of the browser |

`Jobs.limit` sets one end for all that a job does from then on: connecting, TLS, every byte that goes or comes, the
tries with their pauses, and the wait for a sign-in. At that end the job fails as `late`, also if bytes still come. A
pause that would go beyond it is not begun, and the last answer stands. The system is not cut short where it waits
within one call: when it looks up the name of a host and when it checks a certificate. The job is late once that returns.

A proxy of `HTTPS_PROXY`, with an address in `http` and without a name and password, gets `CONNECT` for each host that
`NO_PROXY` does not name, and nothing else. The names in lower case win. In a page the browser chooses the way, and a
request with a pinned certificate or to a host of `Trusted` takes no proxy.

## 3. A service for storage

A [`Box`](../src/std/net/storage.puck) has one function, `(job, own, act, call) -> u32`, for the eleven acts of
`Storage.Act`. The service fills the fields of `Call` that belong to the act. It answers a condition that does not hold
as `unmet`, a read of what did not change as `unchanged`, and a refusal as `refused`, once.

A thing of more than a part goes up in parts and appears with the last step. A part has 8 MiB, or what
`How.part_bytes` says from 1 MiB to 1 GiB, and more where there would be over 50,000. Four go at a time, or as many as
`How.lanes` says, up to 16. `download_file` takes all ranges by
the tag of the first answer. It writes to `<path>.part`, notes the parts in `<path>.parts`, and moves the file into its
place at the end.

## 4. What is kept

| Where | What | How |
|---|---|---|
| memory of the base | grants | wiped when they are replaced, and by `forget_for`, `forget_all` and `close_base` |
| memory of a job | requests and answers | wiped by `begin` and `close` |
| a file, if the program calls `keep_in` | grants of credentials with `lasts` | Windows: DPAPI for the user. Linux: AES-256-GCM with a key in the keyring of the desktop, else refused, or with the consent of the program a file of mode 0600 |
| `sessionStorage` of a page, if it calls `keep_in` | the same | open to every script of that origin, and gone with the window |

## 5. What it never does

- It has no TLS of its own, and it holds no private key.
- It writes no log. A reason has no token, key or signature in it, and text of a service goes through a filter first.
- It takes a token on trust in no place: what it reads from one is when it ends, and whether its nonce is that of this
  sign-in. A server that has to know its caller must check the signature itself, or let the authority do that, as on
  behalf of a caller.
- It takes no secret and no certificate of an application. In a page it takes no key of an account either.

## 6. The system behind it

[`Surroundings`](../src/std/net/surroundings.puck) is a table of 33 functions that the program hands over at its start.
[`Native`](../src/net/native/native.puck) fills it on Windows and Linux, and
[`PageSide`](../src/net/web/page_side.puck) in a page. A function that is missing answers as one that cannot.
