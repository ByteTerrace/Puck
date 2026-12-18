# Puck.Mcp

An optional host extension exposes Puck Console sessions and completed screenshots over local
stdio or OAuth-protected remote Streamable HTTP. Both target MCP **2026-07-28**,
with per-request metadata and discovery. Local stdio also answers the initialize
handshake of the earlier revisions, which is what an editor or an agent harness
opens with; remote HTTP serves 2026-07-28 alone.
It depends only on Puck.Hosting and its substrate. Local attachment supports
Windows and Linux x64 under the host's OS user; in-process hosting uses the
neutral `IControlSessionHost` interface. Clients may run on other platforms.
The CLI requires the .NET 11 ASP.NET Core runtime.

## Host extension

Remote MCP is an installed [extension](../../docs/reference/extensions.md).
`McpControlExtension` contributes the host's one `HostedControl`: a host that
exposes `IControlSessionHost` starts it when the deployment names a control
configuration, and a second hosted control is refused at composition. MCP owns
authentication, attachment admission and its HTTP listener. The host retains its
Console pump, target lifetime and shutdown. Closing MCP ingress precedes host drain.

For an owned World silo with `Puck.Mcp` installed in its extensions directory:

```text
puck silo serve --silo silo.json --mcp remote.json
```

which runs the silo's own `--silo silo.json --mcp remote.json`.

The configuration's `services` member decides which remote host the server uses.
Without it, every caller attaches to the configured `target`. With it, exactly one
installed extension must contribute an `McpServicesProvider`, which interprets the
settings and adds its service tools; `services` with no provider, or with more
than one, refuses startup by name. [Puck.Mcp.Azure](../Puck.Mcp.Azure/README.md)
is the provider this repository ships. Puck.Mcp itself references no provider.

Set `target` to the silo's exact World row. Remote configuration has no local capability path.
Each attachment gets a dedicated text session with a fixed row binding and an admitted peer identity.
Retirement closes it; admitting the same row again never revives an old handle.
Discovery describes the admitted command surface from the host's actual registry.
The headless silo omits framebuffer capture from discovery and refuses direct calls. Standalone
`Puck.World.Silo` has no MCP assembly or package dependency; MCP reaches it only
as an installed extension, and only a named control configuration starts it.
Neither the desktop World nor the silo installs MCP implicitly.

An existing ASP.NET Core host can call `RemoteMcpServer.AddServices(services, options)`
and build `RemoteMcpServer.CreateRequestDelegate(app.Services)` once. Dispatch the
original `/mcp`, `/.well-known/oauth-protected-resource/mcp`, and `/healthz` contexts
to that delegate before the host's other endpoint authorization. Preserve the full
request path and scoped `RequestServices`. This composition omits `listenUrl` and
certificate settings: the outer host owns TLS and its listener. MCP keeps its own
authentication schemes, CORS policy and admission limiter, preserving the host's
authentication defaults. The body limit, request deadline, shutdown cancellation
and grant checks still apply. Configure the outer server's header, connection and
header-timeout limits too. Plaintext connections must come from loopback.

A services host may override `RemoteMcpHost.SupportsAttachments` to return
false, as the Azure provider does for a configuration with `services` and no
`target`. Then Console tools are neither advertised nor callable. The provider
still owns each service's authorization and disclosure limits.

A host decides each `tools/call`'s delegated authorization in
`RemoteMcpHost.AuthorizeAsync`, which runs after the caller's bearer token is
validated and before the request reaches the MCP dispatcher. That is where any
token exchange that can require user interaction belongs; a
`RemoteMcpAuthorizationException` thrown there answers that request with an HTTP
401 challenge. The state it returns, such as an exchanged downstream token,
reaches `AttachAsync` or `CallServiceAsync` as `RemoteMcpCaller.Authorization`.
Those two run after dispatch, when the transport may already have streamed the
response headers. When a downstream service rejects the delegated token there,
as continuous access evaluation does after a revocation, they throw
`RemoteMcpAuthorizationException` too: the call fails with a tool error that asks
the caller to sign in again, and the resource server remembers the claims
challenge for that subject. The subject's next request of any kind that presents
the rejected token, or one issued before it, is answered with the 401 challenge
without being dispatched. A token issued since the rejection is the
re-authentication the challenge asked for; it clears the challenge and is served.
One remembered challenge is held per granted subject, and removing a subject's
grant drops it. Any other exception from these two reaches the client as an
ordinary tool failure.

## Local stdio

[Install the checkout's CLI on PATH](../../docs/reference/cli.md#installing-the-checkouts-cli-on-path),
start World normally, then enter:

```text
world.control start
```

It prints an attachment file path. A World launched with `--control` starts the
same endpoint at boot and prints the same line on stderr, so a script or agent
that launches World needs no console line. Without either, no endpoint exists.
The checkout's MCP configurations start `puck mcp operator` on PATH.
The [launcher](../../docs/reference/cli.md#installing-the-checkouts-cli-on-path)
and the persistent stdio front follow the checkout tools, independently of
the full CLI. A tools cache miss can include a leased Release publish.
The tools worker owns sessions, operations, agent services and World launches.
Each launch resolves the checkout's World build. Only `puck_compile`,
`puck_library` and `puck_test` select a full CLI worker, the worktree's last
one while the engine does not build. A `puck_wait` or `puck_world_stop` for
something this session started goes straight to the worker that owns it.
No build runs under the session's routing lock, so a busy builder delays only
the calls that need the build.

If the tools no longer build, the adapter logs the failure and keeps its
live worker available. A new session can use the worktree's last tools build.
With no last build, the call reports the failure. If a new worker dies
during initialization, the error includes its exit code and last stderr lines.
When a new backend's tool definitions differ from the last list the client
received, the front sends `notifications/tools/list_changed`. The comparison
includes titles, descriptions, annotations and schemas. Clients can refresh
with `tools/list`. Earlier backends retain their own Worlds,
process streams and leases; stops are routed to the backend that started the
named World. The front checks superseded backends once a second and disposes one
after its in-flight calls, live Worlds and pending operations end. `puck_worlds`
asks all serving workers for their operations. It keeps the eight most recently
ended entries across releases, including workers that have retired. Their
answers remain available by id from the operation records. Session shutdown drains
every remaining backend and stops those Worlds. A session ends only when its
client goes (the end of its input, or a write its end refuses); a client slow to
read keeps the session and its Worlds. Claude Code records a server's standard
error only while it connects, so the adapter also appends each of its own events
to `adapter.log` under the served checkout's `.claude` directory when writable.
The front and workers share this log. `puck_worlds` reports its path and the
serving backend's PID, module id and build directory beside the Worlds and
pending starts it owns, so an agent can verify which build answered and what it
owns.
Use a `world` selector to preserve the target across
activated versions; each backend has its own current attachment.
The configurations allow ten minutes for that first
start: `MCP_TIMEOUT` under `env` in `.claude/settings.json` and
`startup_timeout_sec` in `.codex/config.toml`. Other clients use the same command from the checkout.

Without `--attach`, an unnamed call runs on the adapter's current World: the
newest running World that answers, kept until its attachment closes, so one
configuration serves every run. The checkout carries that configuration for every client:
`.mcp.json` at the root for Claude Code, `.codex/config.toml` for Codex, and
`.vscode/mcp.json`. The adapter outlives Worlds and attaches on each tool call:
started before any World, or after the World exits, a call is refused with
nothing dispatched; once a World runs `world.control start`, the next call
attaches. An operation whose attachment closes is never replayed. While its
World still runs the answer says
[what each line came to](#what-a-closed-operation-came-to). The next
call attaches anew, possibly to a restarted World with fresh state. A World
started while the adapter is attached elsewhere is not followed by unnamed
calls. `--attach <printed-file>` pins one World where several run.

### Choosing a World per call

Every agent of a harness shares the one adapter the checkout's `.mcp.json`
starts, so an unnamed call can reach another agent's World. A call names its
own:

- `puck_worlds` lists the running Worlds that accept an Operator attachment
  through this adapter: each one's `attachmentId`, `processId`, world
  `document` (the path the World booted from), `startedUtc` (its process start),
  whether it is the `current` World, which unnamed calls run on, and whether
  this adapter `started` it. A World this adapter started that still runs but
  answers on no attachment is listed too, `unreachable`, so it can be stopped.
  A World that withholds something says so in `notice`: an account another engine
  holds, so nothing that happens to a character is saved, or a listener its
  document asked for that no one allowed. `puck_world_start` answers with it too.
  Beside the Worlds it lists the session's `operations` (every pending relay wait, test, start,
  exec or capture, then the eight most recently ended by `endedUtc`). Entries include `operationId`, `kind`,
  `summary`, `status`, `stage` while pending, `elapsedSeconds` and the `world`
  it reached. The `adapter` that answered is also listed (`processId`, `moduleId`,
  installed `directory` and event `log`). The operations are read before the
  Worlds, so a start that finishes between the two reads is listed as one or the
  other, never neither. Its text content is the same JSON. It takes no arguments
  and never waits behind a call in flight.
- `puck_exec` and `puck_capture_frame` take an
  optional `world`: an `attachmentId` or a `processId` from that list. The call
  attaches to exactly that World, with an attachment of its own that the adapter
  keeps for the next call naming it, or is refused by name with nothing
  dispatched: no match, a process id that matches several Worlds (name one by
  attachment id), a World that does not accept the attachment, or a name other
  than the pinned World's on an adapter started with `--attach`. It never falls
  back to another World, and naming one does not move the current World.
- A result of these two tools carries a `world` member (`attachmentId` and
  `processId`) naming the World the call reached only when the call named none,
  so a caller that named nothing can see it landed on a wrong one; a call that
  named its World gets no member, and `puck_worlds` reports the document and
  start time.

### Starting and stopping a World

An agent that needs a World of its own starts it through the adapter rather
than writing a boot line:

- `puck_world_start` admits a start as an operation and waits for it as a
  [waiting call](#waiting-for-an-operation) does: it answers `started` once the
  World accepts an attachment, or `pending` with the start's `operationId` and
  its `stage` when the call's wait ends first. It boots a world `document` (default `worlds/gallery/gallery.puck`) from the
  Release build of a `checkout`'s current `src/Puck.World` sources, headless
  unless `windowed`. The build comes from the CLI's World build store, one
  build per state of Puck.World's source closure (`WorldArtifactKey`): a commit
  or an edit outside that closure builds nothing, a changed closure
  is built first (before any GPU lease is taken, under the build's own timeout), so a
  start never boots a binary older than its sources and the checkout's
  `bin/Release` is neither read nor written. A build that fails refuses the
  start with its first errors and the log's path. Builds of different source
  states take the machine's `build` lease (`puck lease build`) one at a time,
  waiting there as long as the CLI's lease wait allows (two hours), which
  `timeoutMs` never shortens. `backend` (`directx` or `vulkan`) is passed
  to the World as `--backend`; `vulkan` also builds with SPIR-V, a separate
  build in the store, since the default build carries Direct3D 12 bytecode
  alone.
  `paused: true` forwards World's `--paused`: the boot instance is paused before
  the host starts, so no simulation tick precedes attachment; `world.rate resume`
  starts simulation again. Presentation and mesh baking continue while paused.
  `lockstep: true` forwards `--lockstep`, pinning presentation clocks to completed
  ticks before the first frame. Combine both with a fresh `cacheDir` for repeated
  cold bakes with identical inputs: pausing alone still animates placements on
  the display clock, changing the poses and keys of their initial baked meshes.
  The checkout is the adapter's own (the default) or a worktree of its
  repository, named by absolute path, so a lane boots its own build; any other
  checkout is refused before a process starts. The document is a package, source
  or JSON relative to that checkout or anywhere by absolute path, such as a tree
  `puck federate` staged: the World resolves its references from its own
  directory, and one that does not resolve exits with its refusal before it
  accepts an attachment. The World always gets `--devices none`, unless
  `ownerPlay` says the owner asked to play in it (`--devices all`); a state
  directory of its own under `puck-mcp-worlds/` in the temporary directory; and
  `--control`. A windowed start first takes the machine's GPU lease (the one
  `puck lease gpu` takes, recorded under `holder`, admitted in rotation between
  `lane`s: the holder's first word, or the checkout's directory name when a start
  names neither) and holds it until the World exits, waiting for it as long as the CLI's lease wait
  allows. Every start, windowed or headless, then waits for the host admission
  (`puck lease` and the gate wait on the same one): free disk and, for a windowed start beside a working one,
  a GPU whose video memory is not full. Memory never holds a start back: a World's own memory account paces what it uses. The
  wait is the start's `host-admission` stage, and a start the admission refuses
  launches nothing and releases its leases. An optional `timeoutMs` (1–7200000)
  bounds the whole admitted start, including build, lease and admission waits and the World's
  boot until it accepts an attachment. The start continues between calls and across
  activated adapter versions; no call's wait bounds a cold build. It runs from the
  build store, leaving the checkout free to rebuild. By default there is no
  overall deadline. The build and host retain their own limits, including
  the normal two-hour admission wait and ten-minute quiet reservation wait.
  Worktree discovery runs Git with its own closed stdin, because Git for Windows
  probes inherited input during startup and can block behind the adapter's MCP
  read. A discovery refusal distinguishes a 30-second timeout, a failure to start
  Git, and Git's own exit code and stderr.
- A pending start's answer names its `stage`: `building` while the World build
  of the checkout's sources resolves, `gpu-lease` while a windowed start waits
  for the lease, `host-admission` or `waiting for <what holds it back>` (for
  example `waiting for the GPU, held by Puck.World 4120`) while the host
  admission (`WorldLaunch.AdmitAsync`) holds the start back, and `booting` once
  the process exists, with its last stderr line in `output`; `elapsedSeconds`
  counts since admission. `puck_wait` with the `operationId` answers the start
  the moment it ends; repeating the start would admit another World. `started`
  returns the World identity, `processId` and `stdoutLog`/`stderrLog` paths.
  `refused` returns `output`, `isError: true` and, when a process was launched,
  `checkout`, `build`, `stateDirectory`, `stdoutLog`, `stderrLog` and any
  `exitCode`, `killed` or `leaseReleased`. `puck_world_stop` with the
  `operationId` cancels a pending start.
  A start with `pins: true` runs `world.pins restore` once the World accepts its
  attachment and reports that line's answer in `output` (a World with no saved
  pins answers that none are saved; the start still succeeds).
- `puck_world_stop` ends a World this adapter started, named by `world` (its
  recorded process or attachment) or by the `operationId` of the start that
  started it. A start still pending is cancelled instead: it stops any World it
  had launched and the stop answers `stopped` with that World's exit, while
  `puck_wait` on the start answers its cancelled end. With `pins: true` it first runs
  `world.pins save` on the World, then
  it sends `quit`, kills the process tree if the World has not exited
  within `timeoutMs`, releases its lease, deletes its state directory and
  reports the exit code, with the save's answer in `output`. The World keys its
  pins file by its own source, so a stop and the next start of the same
  document share it. A World the adapter did not start is refused by name
  and left running.
- When the session exits it cancels pending starts and stops every World it started, so none outlives it
  holding the GPU.

### Waiting for an operation

A start (`puck_world_start`), a console script (`puck_exec`), a capture
(`puck_capture_frame`), a test run (`puck_test`) and a relay wait (`puck_wait` with `relay`) each run as an **operation** with an `operationId`
(`OperatorOperations`). The operation runs on its own: no call's wait bounds it,
and a client that stops waiting (its own timeout, which a client reports as a
cancellation) ends only that call's wait. The call that dispatched it waits for
its answer up to the call's window and then answers `pending` with the
`operationId`, the `kind`, the `stage` (`running`, `queued behind <id>`, or a
start's stage) and `elapsedSeconds`, plus the `world` it reached; the attachment
stays open and the operation keeps its place. `puck_wait` takes the
`operationId` and answers the operation's outcome the moment it ends, in the
shape its own tool answers, or `pending` again when its own window ends first.
`cancel: true` cancels the operation first: a start stops any World it launched;
a console operation drops its queued lines, closes its attachment and answers
what each line came to; one still queued never ran. A cancelled test run answers
at once, and the Worlds it had started finish before the next run begins. Every answer of an operation carries its
`operationId`, and an ended operation's answer repeats.

For a shell wait with no tool-call deadline, run `puck mcp wait "<record>"`
once with the `record` path from a pending answer. Set `waitMs: 0` to get
the path immediately. Pending answers also include the command and path in
their text for clients that hide structured output. An id alone works when the shell and Operator share
a temporary directory. Keep the owning Operator open. The command wakes
on the result, prints one JSON answer (a capture's `imagePath` names its
PNG), and exits 0 on success, 1 on an operation error or 2 for a missing
record. A relay answer uses the relay's exit code. Interrupting this
reader leaves the operation running.

Each World's attachment is one ordered lane: operations on it run one at a time
in arrival order, so a call made while an earlier operation still runs on that
World is `queued behind` it, and calls to other Worlds never wait. If the preceding
operation closes the attachment, the queued operation answers `refused`
before dispatch. Its commands changed nothing. A local
script or capture runs until completion, cancellation or disconnection
unless you set `timeoutMs` (1–3600000). At that deadline a hold still standing
(`world.wait`) ends with a refusal naming
what stands, and other work still running closes the attachment, with the answer
the next section describes. A keyword `world.wait` (`bakes`, `residency`, `ready`, `captures`,
`iteration`) that names no seconds lasts until the condition holds unless the operation ends first.

The window is `waitMs` when the call names it (0 answers at once), else just
under the time the client itself waits for one tool call: the
`puck mcp operator --tool-timeout <seconds>` its configuration passes, else its
known default by the `clientInfo` name it gives, else 55 seconds, less a margin
of a tenth (5 to 30 seconds). The client-facing endpoint decides it, and a front
hands it to its worker in the call's `_meta` (`io.puck/callWindowMs`). The
checkout configures an hour for the adapter's call window calculation in `.codex/config.toml` (`tool_timeout_sec = 3600`),
`.agents/plugins/puck/mcp_config.json` (`timeoutSeconds: 3600`) and `.mcp.json`.

| Client (`clientInfo` name) | Tool-call limit | Progress | Protocol tasks |
|---|---|---|---|
| Claude Code (`claude-code`) | `MCP_TOOL_TIMEOUT`, default 100,000,000 ms, or a server's `timeout`; a 30-minute stdio idle limit | resets the idle limit; interactive sessions move a call past two minutes to a background task | the 2026-07-28 tasks extension only |
| Codex (`codex-mcp-client`) | `tool_timeout_sec`, documented default 60 s, a wall clock | no extension assumed | none relied upon |
| Antigravity (`--tool-timeout 3600` overrides `clientInfo`) | `timeoutSeconds`, default 180 s; `-1` turns it off (`.agents/plugins/puck` passes `3600` and passes `agy plugin validate --strict`; live start, exec, `pending`/`puck mcp wait` and `puck_wait` recall verified) | recorded; not shown to extend the limit | none |

Sources: [Claude Code MCP](https://code.claude.com/docs/en/mcp.md) and
[environment variables](https://code.claude.com/docs/en/env-vars.md);
[Codex MCP](https://developers.openai.com/codex/mcp) and
[Antigravity MCP](https://antigravity.google/docs/mcp). The unconfigured
Codex window uses the documented 60 seconds even on builds allowing 300.
Claude Code's experimental event subscriptions require a local interactive
session. The CLI that runs relay legs uses `--print`.
While a waiting call is open the adapter sends `notifications/progress` every
five seconds when the request carries a `progressToken`, which keeps Claude
Code's idle limit from ending it. No client here offers a protocol feature that
keeps a call alive past its own limit on all three, so the operation, not the
call, is what lasts.

#### What a closed operation came to

The World keeps what every console operation came to under its `operationId`
until the adapter has read the answer, the 16 newest, apart from the connection
that ran it ([outcomes](../../docs/reference/hosting.md#outcomes)). So when an
operation ends without its World's answer (its own deadline passed, it was
cancelled, the connection broke, or the session that ran it died) the adapter
opens a second connection and asks. The answer takes the operation's usual shape
with `closed` naming why the session ended, and each line carries its own status:

| A line that | Answers |
|---|---|
| settled before or after the close | its own status and output |
| was holding (`world.wait`) | `refused`: it no longer waits |
| was never reached | `refused`: not run, so it changed nothing |
| the World took but has not settled (an authority's verdict, a build, a paused World's tick) | `unknown`: in flight |
| was a capture | `refused`: withdrawn, which changes nothing |

An operation ends `unknown` only while a line is in flight, or when its World
has exited or no longer holds the outcome. The adapter waits five seconds for
the last line before it answers `unknown`. A later `puck_wait` on that
`operationId`, from this session or another, or a shell's
`puck mcp wait "<record>"`, asks the World again, waits for the line to settle,
and keeps the answer in the record. Even the original session reads a verdict
another caller recovered after its first report. A late in-flight report cannot
overwrite that verdict. Nothing is replayed.

#### Records

An operation's record (`puck-mcp-operations/<operationId>.json` beside the
Worlds' attachment files, the 512 newest and pending records kept) is written when it is admitted
and again with its answer, a capture's PNG beside it. A `puck_wait` naming an id
this session does not hold reads that record: the recorded answer (with
`recalled` naming the session that left it), `pending` while the adapter holds
the operation's exclusive file handle, or, when the writer disappeared without
leaving an answer, what the World says the operation came to. The wait wakes on a record change and checks the
handle every 30 seconds. This works even when a sandbox shares the record
directory but cannot see the host process list.

Sessions on different builds share these records. Each one carries its `format`
and the `writer` that stamped it (the build's directory and source revision). A
build reads every format up to its own. Format 1 is the first, and a record with
no `format` is format 1. A later format answers `refused`, naming the writer and
how to ask it, and leaves the operation alone. The format rises only when the
build before would misread a record. A member that build can ignore does not
raise it. The records stay beside the attachment files, apart from the coding
runs' versioned store under `.claude/agents`, because an operation belongs to a
World that a session from any checkout can reach.

A World and an adapter built from different sources may not speak the same
control revision
([attachment](../../docs/reference/hosting.md#local-console-attachment)), as
when `checkout` names a worktree on an older commit. `puck_worlds` lists such a
World as `unreachable` with the `reason`, a call naming it is refused with
nothing dispatched, and `puck_world_start` stops the World it booted and answers
`refused` with the same reason.

Every World keeps its newest lines of stdout and stderr in a bounded ring
(`HostLog`, 4096 lines and 1,048,576 characters), each stamped with the tick
it had completed, and the console verb `host.log` reads it with filters by
sequence, tick range, category tag, stream and `match` (any of `|`-separated
terms, the spelling `puck_exec`'s `match` filter reads). It is a verb rather than a
tool so that `puck_exec`, a stdin script and the on-screen console all read it
the same way, from any World, including one this adapter did not start.

A World publishes that identity in its attachment file, beside the capability
secret, when `world.control start` or `--control` opens the endpoint; the
attachment id is the file's incarnation id, new for every start. A file whose
host process has exited, or whose process id another process now holds, is never
listed, followed or named, so the stale files killed Worlds leave in the
temporary directory cost nothing. Only the identity, never the secret, reaches a
tool result.

Never launch the
server from a project's build output: the running server holds every assembly
in that folder, and the next build fails to replace them. Paths containing spaces
must remain one argument in the client configuration. `world.control status`
repeats the path; `world.control stop` closes attachments. Starting an already
started endpoint retains the same path. Stopping and starting creates a new
incarnation and path. These verbs require the host Console principal and work
without restarting World.

The Operator attachment uses the
[control transport](../../docs/reference/hosting.md#local-console-attachment) to authenticate loopback using a
protected per-user capability file. Do not share its contents. The operator has
the full existing Console registry and ordinary host permissions. There is no
MCP verb allowlist or per-command approval layer. Participant profiles remain
future work; other local profiles are usage errors.

## Remote HTTP and OAuth

Copy [remote.example.json](remote.example.json), supply your deployment values,
and use the silo composition above. Point an OAuth-capable MCP client at
`publicUrl`. Protected-resource discovery is published at
`/.well-known/oauth-protected-resource/mcp`. Clients use authorization code with
PKCE and a registered client ID; the configured authorization server owns login,
consent and tokens. JWT signatures, exact issuer, audience, expiry, delegated
scope, subject and tenant are checked on every request. App-only role tokens and
opaque access tokens are refused.

For Entra, use the tenant-specific v2 issuer, API application ID as `audience`,
`subjectClaim: "oid"`, and the tenant UUID as `tenantId`. The delegated scope is
`user_impersonation`; `authorizationScope` is its full `api://<application-id>/user_impersonation`
spelling. First-party and external public clients use the same registration,
redirect URI, PKCE and consent contract. Other standards-based OIDC issuers use
`sub` and `scope`. Puck does not register clients or issue refresh tokens.

`allowedSubjects` permits gateway access. It grants no Console, filesystem or
process authority. The World must separately author an `OAuth` admission row
whose `domain` is the exact issuer and whose `subject` matches; the row authors
no `algorithm` and no `publicKey`. The silo requires explicit `Replica`
disclosure for its text surface: these commands can read the full authored state. This reuses
the existing disclosure contract; peers cannot hold `Observe/all`.

The remote command surface is `world.wait`, `world.admission`,
`world.links`, `world.state`, `world.state.cell.set`, `world.state.cell.remove` and
`world.state.similar`.
A live command guard refuses other verbs, including newly registered local admin
commands. Every accepted command retains its generation-bound Peer principal.
State writes additionally require the ordinary `Mutate/section:state` grant with
budget and mutation-kind mask, plus `Edit/state:<row>`. Empty admission grants
permit no writes. World reset preserves existing revocations; retirement closes
sessions and removes their identity. No bearer token enters command text,
simulation state or recordings. The immutable target binds the session to the
configured owner/World; neither a command nor `silo.use` can select another row.
This release deliberately supports one authoritative worker; it does not offer
distributed attachment routing or arbitrary user-owned World discovery.

The optional [Puck.Mcp.Azure](../Puck.Mcp.Azure/README.md) services provider
reuses [delegated services](../Puck.World.Azure/README.md#delegated-observations).
`puck_onboard` calls the existing Function `/api/self-onboard` with an exchanged
OBO token. It reuses account provisioning, partition selection and protected user
escrow. Attachment also checks onboarding; `Onboarding` requires an explicit retry,
while `Ready` and `Migrating` proceed to World admission. No second account store
or provisioning workflow exists in MCP.

`puck_service_observe` uses the current caller's assertion and the managed
identity's federated client assertion to obtain an ARM token. Per-observation
subject grants and field allowlists still apply. Failed consent never falls back
to host credentials. Discovery includes only the caller's granted observation
names, as an input-schema enum. The Entra exchange for `puck_onboard`,
`puck_attach` and `puck_service_observe` runs before dispatch. A sign-in, consent
or claims challenge from it returns HTTP 401 with `WWW-Authenticate`, the MCP
resource metadata URI and its qualified `user_impersonation` scope, however long
the exchange takes. Validated claims are bounded and encoded; downstream
authority and scope headers are never forwarded. The client must obtain fresh
user authorization before retrying. A downstream API that refuses the exchanged
token once the call is running fails that call and challenges the caller's next
request, as described above. MCP retains no user/downstream tokens after the
request; a remembered challenge holds only the rejected token's SHA-256
fingerprint and issue time. The existing platform onboarding service owns its
protected escrow lifetime.
World simulation grants authorize World changes; they are not Azure permissions.
Host filesystem, process, deployment and cloud-job commands are unavailable
remotely. Durable delegated cloud mutation services remain outside this surface.
For a proxy that authenticates origin requests, configure `trustedProxy` with its
exact `issuer`, `audience`, `subjectClaim`, `subject`, and optional `tenantId`.
Entra uses the proxy managed identity's `oid` and requires `tenantId`. The proxy
must overwrite `ClientAuthorization` with the incoming caller Authorization
header and put its own API access token in Authorization. It must remove any
client-supplied `ClientAuthorization` when no caller Authorization was supplied.
MCP validates the origin token and configured proxy identity before accepting the
forwarded token, then independently validates the caller. An absent forwarded
token never falls back to the origin identity. Without `trustedProxy`, MCP ignores
`ClientAuthorization`. Delegation obtains the saved token from the caller's
validated authentication ticket, never from a raw header.

Discovery remains anonymous to callers through the authenticated proxy. Direct
requests to that origin, including discovery and readiness, require the proxy
identity. Configure the origin health probe accordingly. The Function App's
Front Door/OBO design is the identity reference; MCP stays an optional ASP.NET
Core host extension. Its live Console attachments require deliberate owner
routing and lifetime management, so the Function worker is not its hosting target.

`publicUrl` must be HTTPS and end in `/mcp`. A loopback HTTP `listenUrl` is for a
TLS reverse proxy on the same machine. Preserve the public Host header, disable
response buffering, and allow at least the 125-second request deadline. Direct
HTTPS accepts an IP-literal listener and requires a PFX `certificatePath`; its
optional password comes from the deployment-secret file `certificatePasswordFile`. Relative
file paths resolve beside the configuration file. Public plaintext listeners,
unknown Hosts and unapproved browser Origins are refused. Add browser clients'
exact HTTPS origins to `allowedOrigins` when required. Forwarded headers cannot
change public identity. Gateway access reloads every second.
Removing a subject closes its existing attachments. An unreadable, invalid, or
incompatible replacement revokes all grants until corrected. Endpoint, issuer,
scope, certificate and target changes require restart. Changing the capability
path affects only explicit new attachments; old handles never reconnect.

`GET /healthz` reads host readiness without consuming an attachment or an operation
slot. In local capability mode it checks the private descriptor; an in-process
host supplies target readiness. Operation logs include subject, tool, outcome,
request correlation and elapsed time, excluding arguments, handles and tokens.
Existing OpenTelemetry exporters can subscribe to the `Puck.Mcp` Meter and
ActivitySource. Metrics carry tool and outcome labels without caller identities.

Remote clients first call `puck_attach` with no arguments. It returns an
`attachmentId`; include it in every exec/capture request and release it with
`puck_detach`. The handle preserves the caller's Console session across stateless
HTTP requests and is bound to the validated subject. There are no MCP protocol
session IDs, GET event streams or resumable responses. Route an attachment back
to the same gateway instance; handles are neither distributed nor portable.

The gateway admits four concurrent HTTP requests and four live/opening
attachments, with at most two of each per authenticated subject. Excess HTTP work
returns 429 with `Retry-After: 1`; excess attachments return a tool refusal.
There is no waiting queue. In local capability mode these also
consume the host's four control slots alongside local clients. Each attachment admits one operation. Idle attachments
expire after `idleTimeoutSeconds` (default 300, range 10–3600). Every HTTP request
has a 125-second ceiling shortened to its token expiry; exec/capture retain their
own shorter deadlines. Cancellation or expiry during a dispatched operation
closes its attachment, leaving any already-applied effects uncertain. An idle
handle can be resumed by the same subject with a fresh valid token before its
idle deadline. Restart, explicit detach or unknown host outcomes invalidate it.
Never automatically reattach and replay a mutation. HTTP bodies are limited to
64 KiB, including chunked requests in an embedded host. The standalone listener
also limits headers to 16 KiB and connections to 64, with a ten-second header deadline.

## Tools and results

On local stdio, every call that waits (`puck_exec`, `puck_capture_frame`,
`puck_world_start`, `puck_wait`, `puck_agent_wait`) and `puck_test` report
elapsed seconds every five seconds through `notifications/progress` when the
request includes `_meta.progressToken`. A wait answers within its
[window](#waiting-for-an-operation) while the work continues.

### What an agent reads before it calls anything

A client puts every tool definition and the server's instructions in its
agent's context whether or not the agent calls a tool, and Codex repeats the
instructions beside each one. Definitions therefore say what a tool is for, when
to use it instead of something else, and what prevents a mistake agents made; a
parameter says what its name and schema do not. Defaults, ranges, formats and
consequences are in the tables below. Every answer reaches a client twice, as
structured content and as text, because some clients read only one of them:
Claude Code has shown its agent the structured content, and Antigravity the
text. An answer is therefore kept small by leaving out what was not asked for,
never by dropping a channel. `McpInteropTests` bounds the list and its largest
tool, and `AgentReplyBudgetLawTests` the default answers of a store with
hundreds of runs.

### Coding agents

The local stdio Operator offers these tools when it has a checkout. They use
the same run ids and records as `puck agents` in the main checkout's
`.claude/agents`. Runs outlive the client, adapter and updates. Any process
in any worktree of this repository can read, continue, relay or stop a run by id.
The session owns no agent runs. Closing it leaves them running.

| Tool | Arguments | Result |
|---|---|---|
| `puck_agents` | Optional `clis` array of CLI names (`claude`, `codex`, `agy`, omitted or empty probes all three), `models` (list each CLI's models) and `before` (a run id). | The probe gives `machine` (with `gpuMemoryUsedGb` null if above `gpuMemoryGb`), `clis` (including each CLI's resolved repository `default`) and `runs`. The latter gives the `store`, every `running` run, the eight newest of the rest in `recent`, how many are `older`, and the id to pass as `before` for them. With `before` only `runs` returns, omitting `running`. Each run is a brief. `clis` does not filter the runs. |
| `puck_agent_start` | Required **cli** (`claude`, `codex` or `agy`) and `prompt`. Optional `worktree` (absolute or relative to the adapter checkout, which is the default) or `newWorktree` (create and set up a branch and worktree of this name under the main checkout's `.claude/worktrees`). Only `newWorktree` accepts `base` (default `HEAD`). Optional `constraints`, `obligations` (stable evidence ids), `model`, `effort`, `name` (run id), `timeoutMinutes` and `args` (see below). | A receipt as soon as the supervisor starts. Keep the `id` for later calls. |
| `puck_agent_relay` | Required `id` and **cli**. Optional `model`, `effort`, `name` (next run id), `note`, `timeoutMinutes` and `args`. Optional plan: `then` (array of `cli[:model[:effort]]` legs after the next one), `cycle` (repeat the plan; requires `maxLegs`) and `maxLegs` (2 or more, the first leg included). | The source run's receipt, whose `relay` names the next leg. The next run takes over the same worktree and branch. |
| `puck_agent_status` | Required `id`. | Full status of the latest turn. |
| `puck_agent_stats` | Optional `runs` (answer a page of the runs instead of the totals) and, with it, `before` (a run id: the page older than it). | Totals by CLI, model and effort in `groups`; or ten runs, newest first, in `runs`, with how many are `older` and the id to pass as `before`. `tokens` gives fresh input, cache writes, cache reads and output (reasoning included) apart, null for a class the CLI does not report; a group sums the runs that report each class and counts in `unreportedUsageRuns` those that reported none. A turn's end keeps its commit range's figures, so removing the worktree or branch afterwards erases nothing. Read-only. |
| `puck_agent_wait` | Required `id`. Optional `waitMs` (0–3600000; default the call's [window](#waiting-for-an-operation)). | A receipt the moment the turn ends, with the agent's whole last `message` and any `error`, or without them when the wait ends first. If `state` is `running`, wait again with the same id. |
| `puck_wait` | `relay` set to any leg id, optional `waitMs`. | Follows the entire relay. A completed wait returns the [CLI answer](../../docs/reference/cli.md#puck-agents-waitwait-for-a-turn-or-a-relay) in `relay`, including `legs`, `reason`, `state`, `next` and `exitCode`. A pending wait is an operation. Repeating the leg id joins this session's outstanding wait. Cancelling that operation leaves the relay alone. |
| `puck_agent_send` | Required `id` and `prompt`. Optional `timeoutMinutes`, `goal` and `constraints`. | A receipt. Queues a live correction for Claude or Codex, or a follow-up for Antigravity. After stop, continues the session and restores the plan. Requires the worktree to exist. Settles any queued hand-off first and refuses to resume while the relay is busy. |
| `puck_agent_stop` | Required `id`. | A receipt. Records `stopped`, ends the process tree and holds a queued relay. The supervisor also checks for a stop every five seconds. Send and relay can refuse until the processes exit. Completed turns, worktrees and logs are kept. |

Turns have no time limit by default. An explicit `timeoutMinutes` includes
prompt delivery and bounds the requested turn or the first turn of each leg a plan launches. A later
`puck_agent_send` has its own limit if supplied. The wait tool's `waitMs`
only bounds the call. Full and brief status report `quietMinutes` since
the latest event line the turn's supervisor saw arrive, counting from the
turn's claim before the first. The field is null once the turn has ended.
Only the caller judges whether a long quiet warrants stopping the turn.

When `model` or `effort` is omitted on `puck_agent_start` or
`puck_agent_relay`, the run resolves the repository's default in
`.agents/puck-agents.json` (its family's newest listed model at launch), else the
CLI's configured default. Every answer about a run names it by `id`, with its CLI, `turn`, `worktree` and `state`
(`running`, `succeeded`, `failed`, `exhausted`, `stopped`, `checks-failed`, `timed-out` or `lost`).

- **A brief** is a listing's line: those, with `quietMinutes` and the latest step
  in `activity` while the turn runs, and `endedUtc` and a clipped `error` after it.
- **A receipt** is a brief with `next`, the tool to call next, and `relay`, the
  hand-off after the run: the `next` leg's id and whether it is still `waiting`,
  or why it is `held`.
- **The full status** (`puck_agent_status`) adds the model and effort, session,
  usage and tokens, commits and uncommitted files, the whole message, the
  relay's legs and log paths in `files`.

A failed turn is a valid answer. An operation that was refused returns `isError`
with text that begins `Refused:` or `Invalid argument:`, and no run was started or
changed. Any other error (a worker lost during the call, a failure after the run was recorded)
leaves the outcome unknown: look at `puck_agents` or `puck_agent_status` before
retrying.

The tools' output schemas are the CLI's: `OperatorAgents.Schemas` carries the
schemas `AgentJson` exports from the records the CLI answers with (a receipt, a
status, a probe report, a stats answer), and each answer's structured content is
that record serialized by the same metadata, so a tool's schema and its answers
cannot drift apart. The adapter advertises their outline, as it does for every
output schema (`McpOutput`).

For start and relay, `args` is the argument list after `--` in
[`puck agents`](../../docs/reference/cli.md#puck-agentscoding-agent-clis-and-runs).
Omit the separator and supply one string per argument, for example
`["--add-dir", "two words"]` for Claude. The new run passes them verbatim on every turn. Codex takes `app-server` arguments.

Each run accepts one successor. A new request on an ended turn fires
immediately regardless of outcome. It can replace a held request, whose
records are archived. A queued request is evaluated after turn cleanup and
ends fired or held. A failed, timed-out, stopped or lost turn holds it even
if the turn committed. A provider
refusal in failure events or stderr on an unsuccessful exit reads `exhausted`.
That turn passes unfinished work to a different CLI even without a commit,
and holds for the same CLI. A next leg refused before it starts holds the
request as `not-started`. This includes a queued name taken by another run.
A leg whose supervisor never starts reads `failed`
and holds its own plan leg. The next session gets the current goal and constraints, the previous leg's message and state, commits so far and the optional note,
with its own run id and what its CLI's environment needs.
After an uncertain outcome, check `puck_agent_status` on the source id.

A plan advances automatically after each successful leg unless it declares convergence with current evidence,
as [`puck agents relay`](../../docs/reference/cli.md#puck-agents-relayhand-the-work-to-a-new-run)
describes. Every plan leg gets the note and `timeoutMinutes`. `args` reach only
the next leg. An unknown CLI in `then` is refused.

`relayOf` names the predecessor or is null. Full status for a relay includes
`relay.legs` in order with id, CLI, state and commit count, and `relay.next`
with the pending id, CLI, `waiting: true` and the plan's
remaining `then`, `cycle` and `maxLegs`, or null. Follow any leg with
`puck_wait` and its `relay` argument. `relay.held` says why a relay stopped: `converged`,
`failed`, `timed-out`, `exhausted`, `stopped`, `lost`, `checks-failed`, `max-legs`, or `not-started`. The count ends at the
leg's recorded `endCommit` when available. Stats and plans count first-parent
commits excluding merges and fast-forwards identified by the worktree reflog.
`relay.converged` requires multiple legs, no pending successor and a final leg
that declared convergence with current evidence for each obligation. A dirty hand-off or failed fast gate gets up to three attempts before `checks-failed`.

The supervisor's 30-second heartbeat keeps a running turn visible for up to
90 seconds after each beat even if the reader cannot see the process.
On Windows the open supervisor log writer also shows liveness across a
sandbox even if summary publication fails.
For a lost turn, stats use the last heartbeat or, without one, the launch
as the estimated end for timing, overlap and succession.
After an end event the CLI has 60 seconds to exit before the supervisor ends
its tree. A killed CLI fails. On Windows the turn job prevents explicit
breakaway. A nested supervisor may remain attached to the enclosing job.
CLI turn waits print progress to standard error every 30 seconds. The relay
wait is silent until it answers. MCP waits use
the progress notifications described above.

### Worlds and language tools

| Tool | Arguments | Result |
|---|---|---|
| `puck_compile` | Required `source`: a world `.puck` source relative to the adapter's checkout, or an absolute path. Optional `validate` (default true): compose and validate every root, as `puck compile` does. Local stdio only, with a checkout. | `success`, `documents`, `evaluationWork`, `elapsedMilliseconds`, `allocatedBytes`, `heldBytes` (what the process holds live after a compacting collection) and `diagnostics` (`code`, `severity`, `message`, `path`, `line`, `column`), plus `refusal` for a source it does not check. It writes nothing and runs the adapter checkout's compiler in the worker's one compile session, which stays warm for the worker's life; a worktree whose compiler code changed checks with its own CLI. |
| `puck_library` | Required `query`: words a declaration's name, comment or source path holds; every word must match, ignoring case. Optional `limit` (1 to 200, default 20). Local stdio only, with a checkout. | `searched` (the standard library's declaration count) and `matches`, best first: each `kind` (`template`, `function` or `let`), `signature` with parameter defaults, `summary` (the comment above it), `path` and `line`. It runs the same search as `puck library` over `worlds/standard`, indexed once per change to its sources. |
| `puck_test` | Required `source`: a test world (a `.puck` source with `test` blocks), a canary directory, a disclosure fixture, or a directory of them, inside the adapter's checkout. Optional `filter` (globs over world names, canary ids and fixture names), `reproduce` (default false) and `jobs` (World processes at once, 1 to 8, default 1). Local stdio only, with a checkout. | `exitCode` (0 pass, 1 fail, 2 refused), `verdict`, `elapsedMilliseconds`, `transcript` (what `puck test` printed for this call alone) and `refusal` for a source outside the checkout; a refused run (exit 2) is the call's error, a failing one is not. It runs one test at a time, each batch in a fresh worker that exits with it, as the CLI does. A directory's sweep stays inside this checkout, and a test world in another worktree runs with that worktree's own `puck test`. |
| `puck_worlds` | None (local stdio only). | Structured `worlds`: each running World's `attachmentId`, `processId`, `document`, `startedUtc`, `notice` when it withholds something, and `current`, `started` or `unreachable` when true (with a `reason` for a World built from other sources); `operations`: each pending operation and the eight most recently ended, with `operationId`, `kind`, `summary`, `status`, `stage` while pending, `elapsedSeconds` and `world`; and `adapter`: the answering backend's `processId`, `moduleId`, installed `directory` and, for an installed adapter, its event `log`. The text content is the same JSON. |
| `puck_world_start` | Optional `document` (default `worlds/gallery/gallery.puck`), `checkout` (absolute path; default the adapter's), `backend` (`directx` or `vulkan`), `cacheDir` (absolute path of a private device-cache root, the World's `--cache-dir`; an empty one makes the boot bake every mesh), `windowed`, `paused`, `lockstep`, `measure` (hold the machine's quiet reservation for the World's life, so its timings can stamp quiet), `unbounded` (boots the window able to present unbounded, the World's `--unbounded-presentation`, beginning paced; `world.unbounded on|off` removes or restores the present timer and the refresh wait while the World runs, so a pass timing at a pose sees one GPU state; refused without `windowed`), `captureTool` (`pix` or `renderdoc`, requires windowed; PIX requires Direct3D 12), `withholdGpu` (an array of optional capabilities the device is created without, the World's `--withhold-gpu`: `ray-query`, `mapped-buffers`; requires windowed), `debugLayers` (`basic`, `full` or `off`, the World's `--debug-layers`; requires windowed), `direct3dAgility` (builds the World with the Agility SDK in its `D3D12` folder, `-p:PuckDirect3DAgility=true`, so its Direct3D 12 devices come from that runtime; the build store keeps it apart from a build without), `listen` and `connect` (an `ip:port`, the World's `--listen` and `--connect`), `authorityNamespace` (the World's `--authority-namespace`: with `connect`, the namespace the remote must prove at its handshake; otherwise this run's own, in place of the document's `host.authorityNamespace`), `federationKeyFile` and `federationSubject` (the key the World signs federation claims with and the subject it signs under, `--federation-key-file` and `--federation-subject`), `connectKey` (with `connect`, the remote authority's transport key fingerprint from its `[world.listen: bound … peer=…]` line, `--connect-key`), `ownerPlay`, `environment` (an object of driver and profiler variables the World runs with, such as `RADV_THREAD_TRACE` for a RADV thread trace; only names under `RADV_`, `ACO_`, `MESA_`, `VK_` and `AMD_` pass, `OperatorWorlds.AdmitsEnvironment`), `pins` (run `world.pins restore` once attached), `holder`, `lane`, `timeoutMs` (1–7200000, omitted for no overall deadline; the whole start, including build, lease and admission waits) and `waitMs` (this call's [window](#waiting-for-an-operation)). Local stdio only. | `status: started` with the World, `processId` and log paths once it accepts an attachment; `pending` with `operationId`, `stage`, `elapsedSeconds` and the World's last stderr line when the window ends first; or a refusal (`output`, `isError: true`). Every answer of an admitted start carries its `operationId`. Wait by id or record path. |
| `puck_wait` | Exactly one of `operationId` or `relay` (any leg id). Optional `waitMs` (the call's [window](#waiting-for-an-operation)) and `cancel`. | The operation's own answer the moment it ends, in its tool's shape, or `pending` with its `stage` and `elapsedSeconds` when the window ends first; an ended operation's answer repeats, and an id this session does not hold answers from its record (`recalled`). An id with neither is refused by name. |
| `puck_world_stop` | Exactly one of `world` (the `processId` or `attachmentId` the start answered) and `operationId` (a start's: a pending start is cancelled; a finished one's World is stopped). Optional `timeoutMs` before the kill (1–3600000, default 30000), and `pins` (run `world.pins save` before `quit`). Local stdio only. | The same shape with `status` `stopped` or `refused`, plus `exitCode`, the save's answer in `output` when `pins` was set and, when true, `killed` and `leaseReleased`. |
| `puck_exec` | Required `command`: a console line or newline-separated script, at most 8192 characters total and 64 nonblank, noncomment lines. Optional integer `timeoutMs`: the operation's own deadline, 1–3600000 for the whole local script, omitted for no deadline (remote HTTP defaults to 30000 with a maximum of 120000), and `waitMs`: this call's [window](#waiting-for-an-operation). Optional output filters, applied to each line's answer and never changing what the command does: `lines` (one-based ranges such as `1-20,40,60-`), `match` (keep lines containing any of the case-insensitive literal terms separated by `|`, for example `wall|cpu`), `fields` (array of names: the keys of a `key=value` answer, or property names anywhere in a JSON answer) and integer `maxBytes` (256–1048576; a cut ends in an explicit mark and sets `truncated`). Optional `world` (local stdio only): an attachment id or process id from `puck_worlds`. | Structured decimal-string `requestId`, `status`, `world`, and `output` (single-line text), `data` (single-line JSON) or `commands` (multi-line script), plus `isError`, `clearTranscript` and `truncated` when true. Empty output is `submitted`, not authoritative application. |
| `puck_capture_frame` | Optional `timeoutMs` and `waitMs`, as `puck_exec` takes them, and `world`. Optional `mode`: `settled` (default) or `presented`. Optional `tick` (settled): the simulation tick the still shows. Optional `frames` (presented, 1–120, default 1) and `region` (presented: `{x, y, width, height}` in fractions of the frame, origin top-left). No path. | Settled: completed PNG image content, up to 16 MiB, plus completion metadata; the capture holds presentation from the frame it is armed in until it is served, temporal views converge over the held frame, and the PNG is a render of it. The World steps no tick past the one the still is armed at until it is served, and `output` names that tick, its settled-state stamp (`settled` or `partial(<what is still moving>)`), and its state hashes (`Settled still (<stamp>) held at tick=<T> hash=<world.state.hash at T> pose=<pose hash>; the frame shows tick <T>.`). With `tick`, the call holds its session (`world.wait until <tick>`) and arms the still right after that tick completes, so the still is exactly that tick; a tick the World has already completed is refused. Without it, the still is of whichever tick was last completed when the call reached the World. Presented: nothing is held or settled; each frame is read back as the display presented it. One frame returns its PNG inline with a one-frame report in `output`; a burst writes its PNGs to a private temporary directory on the World's machine, kept for the caller, and returns no image: `output` is the report, a line per frame (path, presentation index, the presentation its image was rendered on, tick, and changed pixels and mean and largest absolute Rec. 709 luma change against the frame before, over the region or whole frame) and a summary line. Both include the composed view and overlays and require an initialized renderer. |

Mutation commands that provide an authority settlement wait for its applied or
refused verdict. This is console output, not a durable persistence receipt.
Local rebuild and undo commands (`world.reload`, `world.load`, `world.reset`,
`world.undo`) wait for their tick-boundary echo and answer with it. A command
that holds its session answers when the hold ends: `world.wait <ticks>` with
its release tick, and `world.wait ready|bakes|captures` with the release
report, a refusal unless the condition came true. A wait the operation's
deadline cannot cover is refused before it arms (`world.wait <ticks>` at the
world's rate), and a hold still standing shortly before the deadline ends with
a refusal that names it, so the attachment stays open and the next operation
runs at once ([local console attachment](../../docs/reference/hosting.md#local-console-attachment)).
A call's own window never shortens the hold: the call answers `pending` and
`puck_wait` answers the release ([waiting for an operation](#waiting-for-an-operation)).
A transport without a local verdict reports that the outcome is unknown.

For HTTP, add the required `attachmentId` to these arguments. Call serially per
attachment; concurrent calls return busy. Capture enters this session's
ordering and simulation barrier, then returns one completed image without
polling. Completion proves the writer closed a PNG, and a settled still's
output names the tick it shows; it does not establish acceptance of a prior
mutation. Human edits may also enter that frame. Human console input remains
independent while this attachment waits.

Send a sequence in one `puck_exec` call, using actual newlines in `command`:

```json
{"world":"<your processId>","command":"body.pose - - - 0 - - 0\nbody.pose - - - 90 - - 0\nworld.wait 2\nbody.where 0"}
```

The World queues the complete script on its existing command pump before any
line runs. Each line waits for the previous line's settlement; successive
Simulation lines therefore apply on adjacent ticks. Reads see preceding writes,
and `world.wait` holds only this script. Blank lines and `#` comments are skipped.
Scripts continue after refusals: inspect every entry of `commands`, which gives
the one-based source `line` (the command text is not echoed; the line number
names it), `status`, and `output` or `data` (plus `clearTranscript` and
`truncated` when true); top-level `output` and `data` are omitted on multi-line
scripts. The aggregate status is refused if any line refused, while the call
itself is not an error: a script that ran answers with `isError` false and a
text that names each refused line and its reason, so a client that shows only
the text of an error result still reads which line failed. A command is a
script when its `command` text contains a newline, even a trailing one over a
single line; a refused command with no newline at all is an ordinary command
error (`isError: true`, the refusal as the text, no `commands`). The existing 1 MiB output allowance is shared across the
script, with truncation marked per line. Cancellation or timeout discards lines
still queued; already dispatched work may have applied. Inspect state before
retrying an uncertain script. A script is ordered, not an atomic transaction.

`data` carries a non-truncated output that is a JSON object or array as a native
value in place of `output`; otherwise it is omitted. Use it with
`world.at --json` or `world.debug-view report contacts --json`, for example.
`commands` is omitted for a call whose `command` has no newline. Non-empty transcript text remains in `output`.

Separate calls are round trips during which the World keeps stepping, so they
never land a fixed number of ticks apart. A script whose commands and stills
must land on exact ticks is armed in one call with `world.at`, which pins
console lines to boot ticks however long the calls take, and is waited for with
`world.wait until <tick>`; the procedure is
the `world-operator` skill's
[tick-exact debug capture](../../.claude/skills/world-operator/references/captures-and-scripts.md#tick-exact-debug-capture).

Each tool's arguments are declared once (`McpInput`, a list of `McpParameter`s): the declaration is both the input
schema a client is shown and the parser that reads a call, so an argument the tool does not declare, a value its
rule refuses and a missing required one are each refused by name, the same way for every tool. Every output schema names
an answer's members one level deep and leaves its objects open to members it does not name, and its values to ones its description does not list (`McpOutput`): a client keeps the tool list
it read at connect while the adapter activates newer builds under it, and a closed schema would make it refuse every
answer from a build that added a member or a value. `world.reload` answers with its cost beside its verdict: one line per row
that reached its authority with the reading's compile, load, text and delta times and the line's total, and one with
the process's compiles, compositions, validations and rule compilations since the line began. Console-backed tools advertise an output schema. The local Operator returns the complete JSON object both in
`structuredContent` and in `content[0].text`, optionally preceded by a single
summary line. Clients that expose only one channel receive the same facts.
Captured images remain separate image blocks. Null and false fields with documented defaults are omitted.
`requestId` is omitted when no reliable host reply exists. `status` is `completed`,
`submitted`, `refused` or `unknown`; an uncertain outcome is never certified as
success. `closed` is present when the operation's session
[closed before its last line](#what-a-closed-operation-came-to).
`world` names the World the call reached (`attachmentId` and `processId`) on
local stdio, including for an unknown outcome, only when the call named none; it
is omitted over HTTP and for a refusal before any World was reached.

Console output arrives whole up to 1,048,576 UTF-16 code units, the control
transport's `ControlLimits.OutputCharacters`. Longer output is cut to that
length: `output` is its head, ending in a marker that names the full length,
`truncated` is true, and `status` is still the command's own, because a long
read is a completed read, never an unknown outcome. Narrow the command to read
the rest. Bare `help` (and `help --names`) lists every verb's name, `help --full`
lists every verb with its description, `help <prefix>` describes
the verbs whose names start with the prefix (`help world.state`), and verbs
such as `world.counters <source>` take their own filters. An MCP client may
cap a tool result well below this limit, so prefer the narrow forms.

Invalid tool arguments, ordinary command errors and capture failures return
`isError`; unknown tools remain protocol errors. Both refusals teach from the
declarations alone (`McpInput.Explain`): an argument no declaration has is
answered with the declared names nearest it (sharing a word, such as
`timeoutSeconds` and `timeoutMs`, or within a third of its length in edits) and
their shapes, then every declared name; a value its rule refuses, with the shape
it takes and the value given; a missing required one, with what it is. An unknown
tool is answered with what took a retired tool's place (`puck_world_start_wait`
is `puck_wait`) or the tools sharing its words, then every tool. A tool whose output schema is
its own (`puck_worlds`, `puck_compile`, `puck_library`, `puck_test`, `puck_agents` and `puck_agent_*`) answers an
argument refusal with the reason as text and no structured content, so the
refusal never breaks the schema it advertises. `isError` means the call could
not do its work: a source that compiles with errors or a proof that fails is an
answer, while a refused test run, a library search that missed an unparsed
source or an uncheckable source is an error. Malformed JSON string escapes
are invalid protocol parameters before tool dispatch. A local call's
cancellation ends only its wait; its operation continues and `puck_wait`
answers it. The operation's own deadline or an explicit `cancel` closes the
attachment and answers what each line came to. A remote call's timeout closes
its attachment and reports an uncertain dispatched outcome.
Explicit cancellation follows the selected SDK protocol's rules; the adapter
sends no extra late result.

A closed attachment never ends the local adapter. An operation's deadline or
cancellation, a host that stopped control or exited, or a transport failure
closes only the attachment: the operation that found it closed answers what its
World says it came to, or `unknown` when the World is gone, and the next call
attaches anew, to the pinned file or the newest World. A new attachment is a new Console session, so waits or
ordering held by the old one do not carry over. Nothing is automatically
replayed: read the lines' own statuses before deciding what to run again. With no World to attach, a
call is refused and nothing runs.
EOF and adapter crashes release the attachment while World and its recordings
retain their own lifetimes. Local Operator `quit` and reload retain their normal meaning; the remote guard refuses them.

## SDK and verification

The adapter uses the official **ModelContextProtocol.Core and
ModelContextProtocol.AspNetCore** packages and ASP.NET Core JWT bearer
authentication, at the version ranges `Puck.Mcp.csproj` declares, with explicit
schemas and low-level handlers. It installs no Harness or model provider.
Result metadata uses a typed, source-generated serializer; standalone schemas use
the framework's `JsonElement.Parse`. The SDK owns the asynchronous message channel.
Admission counters bound that transport without adding another queue; a single
console result uses a completion source, and the ordinary engine pump keeps its
synchronous drain and session barriers.
World uses `Puck.Hosting` and `Puck.Networking`; the CLI references this adapter for
the local stdio profile, and hosts install it for remote HTTP.
The SDK stays outside the base engine. Networking and the adapter retain exact
architecture profiles, and all three libraries retain AOT/trim analysis. MCP input
is strictly UTF-8 with a 64 KiB JSON-RPC line ceiling before SDK buffering. At most
128 nonblank messages may await SDK consumption; malformed messages consume that
budget too. Stdout has no deadline and no reply budget (`WholeReplyMcpTransport`):
a reply waits for the client to drain it however long that takes, because a slow
client is not a gone one and ending the session stops every World it owns. A
request's cancellation never cuts a reply mid-line; only the session's own
shutdown does. Every adapter-side deadline runs on the `TimeProvider` passed to
`OperatorMcpServer.RunAsync` (the system clock by default): each attachment's
five-second connect and handshake, each call and the control connection's own
call deadline. The World's side runs its handshake and request deadlines on the
clock its `LocalControlServer` was given. Exceeding an input budget, or a read or
write the client's end refuses, closes the attachment and exits with failure.
Clean EOF exits successfully. The adapter owns both streams and closes them on
shutdown, including when a pending read ignores cancellation. Stdout is protocol-only;
diagnostics use stderr.

The process tests launch the real CLI and connect the official C# SDK client
over its stdio, pinned to a World and through `--attach latest`: listing,
exec, images and argument errors, plus EOF and oversized-input exits that leave
the World serving. One boots a real headless World on a copy of the debug
world's `.puck` source and holds one attachment through a `world.wait` that
answers at its release tick, a wait refused for outlasting its call, and a
`world.reload` after a source edit that answers and installs the edit. Another
boots two such Worlds side by side and checks that `puck_worlds` lists both, that a
call naming either by attachment id or process id reaches it whichever one the
adapter is on, and that after one is killed, leaving its capability file behind, it
is no longer listed and a call naming it is refused by name. A fourth starts the
checkout's debug world headless through `puck_world_start`, reads the line a
`world.at` pin wrote through `host.log` at the tick it ran, refuses to stop a
World it did not start, and stops its own. Each gives the child a private temporary directory, so
`latest` can only find that test's World. Each connection ends as the stdio
transport specifies: the client closes the adapter's stdin and the adapter must
exit with code 0. The SDK's own `StdioClientTransport` never closes that stdin,
so it kills any server once its `ShutdownTimeout` expires
([csharp-sdk#1836](https://github.com/modelcontextprotocol/csharp-sdk/issues/1836)).
The adapter's laws run in process, with the adapter and the World each on a
test clock that fires a deadline only when the test expires it. They check that
the adapter's deadline, the World's deadline and a client cancellation each
close only the attachment, that the next call attaches anew, that calls with no
World are refused while discovery answers, and that following a directory picks
the newest World that answers, skipping one that is gone. They also cover split
UTF-8 characters, invalid encodings, oversized and malformed input, stalled
output, reply flooding and cancellation-resistant reads.
The remote server explicitly selects this revision; the local one pins none, because a
pinned revision turns the initialize handshake off, and its interop test runs the
handshake revisions beside it. Remote tests use real Kestrel,
signed JWTs, OIDC discovery/JWKS, direct TLS, tenant/subject isolation, scope and
audience refusal, token expiry, cancellation, idle expiry, capacity and shutdown.
Raw HTTP tests check required metadata, header mismatches and absent session
endpoints, claims challenges before and after dispatch and recovery with a newly
issued token, caller fairness, and headless discovery.
This is not a claim that every IDE client or the live Entra tenant
has been tested. The protocol contract is the
[current specification](https://modelcontextprotocol.io/specification/2026-07-28).

Render writer boundary tests are in Commands, Abstractions and Shaders. No
automated check covers a physical device-loss event or a live Entra deployment.

Run `dotnet test --project tests/Puck.Mcp.Tests -c Release` and the `McpInteropTests` in `tests/Puck.Cli.Tests` for SDK interop and the
[Hosting tests](../../tests/Puck.Hosting.Tests/README.md) for engine attachment contracts.
For a live smoke, edit a parameter through MCP and decode the captured PNG; hold
this attachment's call with `world.wait` and confirm human input still answers. Close
the adapter during the wait, reconnect with the same file, then capture again.
Stopping control must remove discovery without stopping World; headless hosts
must refuse capture. These checks run the ordinary engine, with no alternate
simulation loop.

## Documentation

📚 [Engine manual](../../docs/README.md) · 🛠️ [Contributing](../../docs/contributing.md)
