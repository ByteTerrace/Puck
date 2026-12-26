# Credentials and storage

The [network library](../src/std/net) defines a common interface for
signing in, sending requests and storing objects. Provider modules such as
[Azure](../src/azure/README.md) and [AWS](../src/aws/README.md) translate
those operations into service-specific requests. A separate
[system interface](#6-platform-services) supplies operating system or
browser functions.

Network operations depend on the machine and the external service. The
checker rejects them in simulation
([`E002`](../cases/refused/E002-net.puck)). Pass any external data the
simulation needs to the world as [tick input](input.md#2-tickinput).

A [base](../src/std/net/jobs.puck) owns shared settings and cached grants.
A **job** holds temporary storage, a connection and the result of an
operation. Keep the base alive while any of its jobs are in use.

## 1. Credentials and grants

A [`Credential`](../src/std/net/credentials.puck) describes how to obtain
and use a **grant**, such as a service token. A `Want` describes the
requested access. The credential holds the address of its settings and
three callback addresses. Its settings must remain valid for the lifetime
of the base.

| Function | Signature | Meaning |
|---|---|---|
| `gives` | `(job, own, want, to) -> u32` | Returns 1 after writing the grant to `to`. On failure, records the reason in the job. |
| `applies` | `(job, own, want, request, grant) -> u32` | Applies the grant to the request. A zero callback address selects the default `Authorization: Bearer` header. |
| `hears` | `(job, own, want, response) -> u32` | Handles HTTP 400, 401 or 403. Returns 1 to retry with a revised `Want`. |

### Scope, refresh and fallback

An **origin** consists of a scheme, host and port. For example,
`https://example.com/a` and `https://example.com/b` have the same origin.
Changing the port to 8443 selects a different origin.

- A grant holds for one `Want`: scope, origin, region, tenant and claims. It goes to `Want.origin` alone, compared by
  scheme, host and port, on every try. No redirect is followed.
- All jobs of a base share the kept grants, under the SHA-256 of the name and settings of the credential and of the
  want. Grants on behalf of a caller have the token of that caller in it.
- At `refresh_at`, one thread requests a replacement while other threads
  continue using the cached grant. If the service gives an expiration
  time but no refresh time, refresh five minutes before expiration.
  For a lifetime of ten minutes or less, refresh halfway through it.
  Nobody takes a grant with less than 30 seconds left. If refresh fails,
  continue using the old grant and retry after 30 seconds.
- After a refusal that `hears` understands there are two more requests at most.
- A chain asks its members in their order. `unavailable` passes to the next one. Every other failure ends the chain. The
  member that supplied the grant applies it to the request and handles
  the response. The failure reason lists each member tried.

## 2. HTTP requests and retries

A request can fail before it reaches the service, while the response is
being read or with a status returned by the service. A retry sends the
request again. The pause between attempts increases to give the service
time to recover.

| Rule | Value |
|---|---|
| TLS | Use the system's TLS implementation and validation checks. Callers cannot disable validation. |
| Without TLS | Allow only loopback and the fixed addresses of metadata services ([`Trusted`](../src/std/net/trusted.puck)) |
| Retry conditions | Connection failure, interrupted response, or HTTP 408, 429, 500, 502, 503 or 504 |
| Attempts and delay | By default, 4 attempts including the first. Delay starts at 0.8 s and doubles with each retry, varying by up to 20%. A `Retry-After` value can specify a delay of up to 60 s. |
| Limits | 64 KiB for the response header section, 4 MiB for the body unless overridden, 100 s of inactivity |
| Agent | `http-client/1.0`, unless the program sets another one |

`Jobs.limit` bounds all that a job does. A proxy of `HTTPS_PROXY`, with an address in `http`
and without a name and password, gets `CONNECT` for each host that `NO_PROXY` does not name, and nothing else.

## 3. Storage operations

A [`Box`](../src/std/net/storage.puck) represents a storage provider.
The provider implements a single callback of type
`(job, own, act, call) -> u32`. The `Storage.Act` argument selects
the operation. The provider fills the corresponding fields of `Call`.

| Task | Operations |
|---|---|
| Create a container and list its contents | `make`, `list` |
| Write, read, inspect or remove an object | `put`, `get`, `look`, `remove` |
| Update metadata or request a link | `note`, `link` |
| Start, transfer, complete or cancel a multipart upload | `begin`, `part`, `finish`, `drop` |

Report the outcome once. Use `unmet` if a precondition fails, `unchanged`
for a conditional read when the object hasn't changed and `refused` when
the service denies the operation.

A thing of more than a part (8 MiB) goes up in parts and appears with the last step.

For example, a multipart upload starts with `begin`. Use `part` to send
each piece, then `finish` to publish the result. Use `drop` to cancel
the upload.

`download_file` first requests the object's metadata. It requires an
entity tag (`ETag`) and uses it as a condition on every range request.
This prevents a download from combining parts of different versions.
It writes bytes to `<path>.part`, records completed parts in
`<path>.parts` and moves the file to `<path>` only after all parts arrive.

## 4. Data retention and storage

| Storage location | Contents | Lifetime or protection |
|---|---|---|
| Base memory | Grants | wiped when they are replaced, and by `forget_all` and `close_base` |
| Job memory | Requests and responses | wiped by `begin` and `close` |
| File selected by `keep_in` | Grants for credentials with `lasts` | Windows uses the current user's DPAPI. Linux uses AES-256-GCM with a key in the desktop keyring. If the keyring is unavailable, refuse persistence unless the program permits a file with mode `0600`. |
| Browser `sessionStorage` selected by `keep_in` | Grants for credentials with `lasts` | Accessible to scripts of that origin for the lifetime of the window |
| `~/.aws/sso/cache`, `~/.aws/login/cache` | Sign-ins shared with AWS tools | Uses the AWS tools’ cache format |

## 5. Security and caller responsibilities

- The library delegates TLS and private-key operations to the system.
- The library writes no log. A failure reason must omit tokens, keys and
  signatures. Filter service-provided text before including it.
- Reading a token's expiration time or checking a sign-in nonce does
  not authenticate a caller. A nonce is a value chosen for one sign-in
  so the program can match a response to that request. A server must
  verify the signature itself or delegate verification to the authority,
  as in an on-behalf-of flow.
- In a browser, the library accepts no application secret, certificate,
  account key or user key.
- The library never requests version 1 of the AWS metadata service.

## 6. Platform services

At startup, the program supplies a [`Surroundings`](../src/std/net/surroundings.puck)
table with 39 function slots. [`Native`](../src/net/native/native.puck)
populates it on Windows and Linux. [`PageSide`](../src/net/web/page_side.puck)
does so in a browser. An empty slot reports the operation as unavailable.
