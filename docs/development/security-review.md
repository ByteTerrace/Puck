# Security review

Puck is a pre-release C# engine for document-defined worlds. We would value an independent review of how it decides **who may act, what they may see, and which code it may run**. The most useful starting points are world-to-world identity, hidden game state and interrupted software updates. Local review has repaired concrete defects, each with an executable regression; this page gives you the context, the source map, what has been repaired and what still needs evidence. Passing these tests is not a security certification.

Azure Front Door is out of scope (the owner's ruling): its configuration, including the `api` rule set's handling of the `Authorization` header, is taken as correct, so a finding counts only if it stands without assuming a Front Door misconfiguration.

## A little context

A **world** is a running simulation hosted by a server. Players have a **principal** (the identity attached to an action) and **grants** (permissions to act on parts of that world). Some state is private to particular players, such as a hand of cards.

**Federation** lets independently hosted worlds transfer players and forward actions. An **attestation** is a signed statement the receiver checks against its trusted keys and policy; for example, a destination must prove which world it is before the source trusts it with a transfer. A valid signature identifies the speaker; it cannot prove the speaker simulated the game honestly. **Replay protection** keeps an old valid statement from authorizing a fresh effect: for sequenced claims, verification returns a replay requirement the receiving effect must commit durably.

Puck also installs signed releases and runs addons compiled to WebAssembly (WASM), which add boundaries around downloaded files, guest permissions and CPU and memory use.

## Trust boundaries

| Actor | Authority to assume | Boundary to try to cross |
|---|---|---|
| Unauthenticated network peer | Can create its own key and complete the generic QUIC peer handshake. | World admission, an expected federation namespace, or unbounded pre-admission work. |
| Admitted player | Only its stamped principal, current grants and disclosed state. | Another player's effects, hidden state, console-only operations, or grants surviving retirement. |
| Federated authority | Can sign claims as its trusted namespace; claims can still be dishonest. | Another source's transfer, stale ownership, duplicate arrivals, or unauthorized forwarded commands. |
| Account controlling its own blob storage | Can replace its public key files and copy public attestations. | Renewal of another account's binding, or excessive issuer work. |
| Release source or CDN | Can suppress, reorder, substitute, truncate or enlarge responses. | Installation without the expected signed app and channel, payload hash and length, replay policy and confined paths. |
| Addon author | Controls guest bytecode and every output cell. | Host effects beyond granted channels, host memory, or excessive compilation and runtime resources. |
| Another process under the same OS user | Already shares the local-control trust boundary. | Treat separately from a remote peer or another OS user. |

## Where to start

If time is short, start with world identity and transfer.

| Area | Question | Start reading |
|---|---|---|
| World identity and transfer | Can a hostile peer impersonate a world, reuse a proof on another connection, or leave two live owners after an interrupted transfer? | [Remote authority](../../src/Puck.World.Server/WorldRemoteAuthority.cs), [peer host](../../src/Puck.World.Server/WorldPeerHost.cs), [escrow](../../src/Puck.World.Server/WorldTransferEscrow.cs), [authentication tests](../../tests/Puck.World.Presentation.Tests/FederationTransferLawTests.Authentication.cs) |
| Hidden state and permissions | Can a player learn a hidden value through a public result, or cause an effect after a grant is withdrawn? | [Transform checks](../../src/Puck.State.Rules/Compiler/RuleCompiler.Transforms.cs), [mutation admission](../../src/Puck.World.Server/WorldDocument.StateTransformAdmission.cs), [disclosure tests](../../tests/Puck.World.Server.Tests/TransformDisclosureLawTests.cs) |
| Update recovery | Can interruption, rollback or concurrent processes install bytes outside the accepted release, activate an unauthorized older version, or revive a rejected one? | [Update service](../../src/Puck.Launcher/Release/UpdateService.cs), [verifier](../../src/Puck.Launcher/Release/AttestationReleaseVerifier.cs), [stager](../../src/Puck.Launcher/Release/ContentAddressedUpdateStager.cs), [applier](../../src/Puck.Launcher/Release/FileUpdateApplier.cs), [stub](../../src/Puck.Launcher.Stub/Program.cs), [transaction tests](../../tests/Puck.Launcher.Tests/Release/UpdateInstallTransactionTests.cs) |
| Attestation and cryptography | Do both verification entry points enforce the profile, and are signed bytes, roles and sealing composed soundly? | [Verifier](../../src/Puck.Attestation/AttestationVerifier.cs), [profile](../../src/Puck.Attestation/AttestationProfile.cs), [CBOR codec](../../src/Puck.Attestation/CborAttestationCodec.cs), [sealing](../../src/Puck.Attestation/SealedAttestation.cs) |
| Peer transport | Do wrong certificates or keys, malformed claims and stalled operations stay bounded? | [Handshake](../../src/Puck.Networking/Peers/PeerHandshake.cs), [peer link](../../src/Puck.Networking/Peers/PeerLink.cs), [wire codec](../../src/Puck.Networking/WireCodec.cs) |
| Key issuance and MCP | Does the authenticated account reach only its own storage, subject and key, and does MCP authorization sit on the effect's path? | [Key endpoint](../../src/Puck.Azure.Functions/HttpTriggers/AttestKeys.cs), [binding service](../../src/Puck.Azure.Functions/Services/DefaultBindingService.cs), [MCP](../../src/Puck.Mcp/README.md), [local capability](../../src/Puck.Networking/LocalEndpointCapability.cs) |
| Guest execution | Are imports refused, channels intersected with grants, principals host-stamped, and resources bounded before compilation? | [Scripting](../../src/Puck.Scripting/README.md), [addons](../../src/Puck.World.Addons/README.md) |

The peer certificate proves possession of a key; authority names need application authentication. Deployed identity, storage and key-management settings need a separate operational review: the local fixtures use generated keys and do not establish them.

## Independent review priorities

1. **Federation failure schedules.** Interrupt at each reserve, detach, commit, acknowledgement, checkpoint and publication boundary, and reorder or duplicate requests across reconnection and restart. A hostile authenticated authority must not obtain two live owners or act with a retired epoch. Exercise directly pinned keys, root/issuer/subject chains and the pinned Entra transport path. Authentication and the federation disclosure ceiling are chosen when a connection opens, so establish when trust removal, token expiry or a policy change must end or restrict an existing connection; immediate revocation is not established, and per-effect grants are a separate gate.
2. **Authorization and disclosure composition.** Follow actions to their final receiving world rather than stopping at signature verification: live grant changes, entity-slot reuse, forwarded commands and observation after transfer. Challenge the resolved transform dependencies, runtime privacy checks and intentional disclosure through a rule's own writes.
3. **Release crash consistency.** Treat replay-store advancement, staging, rollout eligibility and the install pointer as one recovery problem. Local fault injection and real child-process termination cover both sides of replay reservation and pointer activation; extend them to stub rollback races and storage or power faults. `AtomicFile` flushes contents before rename, which alone does not establish durable directory ordering on every filesystem. Check install-root ownership and adversarial symlink and reparse behaviour on each supported OS.
4. **Deployed identity policy.** Inspect the actual JWT audience, issuer and tenant settings, app roles, consent and delegated scopes, storage ACLs, key custody, endpoint exposure and revocation procedures.
5. **Hostile resource use.** Input and guest caps do not bound the total number of guests or native compilation work, and bound authenticated federation connections only per host. Measure aggregate unauthenticated connections, invalid-signature traffic, key enumeration, document depth and expansion, WASM compilation and guest lifetime. Pre-admission handshakes are capped (`MaxConcurrentHandshakes`) with a deadline, and federation sessions per host by `WorldPeerHost.MaximumFederationConnections`; aggregate retained bytes across hosts remain open.
6. **Cryptographic composition and portability.** Review exact signed bytes, purpose and role separation, curve import across platforms, key rotation, replay-horizon changes and the custom sealing construction. Puck uses ECDSA P-256/SHA-256 and ephemeral/static ECDH with HKDF and AES-GCM, not the HPKE wire protocol; its static recipient key can decrypt recorded payloads after compromise, as discussed in [RFC 9180 section 9.7.4](https://www.rfc-editor.org/rfc/rfc9180.html#section-9.7.4).

## Local findings and regression cases

Each row is a source-confirmed defect the local review corrected, with the regression that fails without the fix. The attacker's prerequisites differ: malformed input, a trusted but hostile authority, and an attacker holding someone else's private key are different threat models.

| Boundary | Check now enforced | Regression |
|---|---|---|
| A federation sender's autonomy claim against the `networkPlayers` cap | A traveller with the Live source or the sender's human statement lands as a human, reserve checks the cap over admitted and leased humans, and a forwarded intent reaches only a remote human's body. | [`NetworkPlayersCapLawTests`](../../tests/Puck.World.Server.Tests/NetworkPlayersCapLawTests.cs) |
| A direct key pin inheriting another trust mode's grants | `WorldAdmissionDoor.TryMatchEntry` requires the trust entry's provenance (`AttestationVerifyResult.TrustEntry`), which peer events and checkpoints retain. | `AdmissionSecurityLawTests.DirectSignerNeverReceivesAnotherTrustModesPolicy` |
| The destination's federation identity | Reciprocal proofs bind both nonces, ordered transport-key fingerprints, direction and the destination name; `WorldRemoteAuthority` requires an intended namespace from the local document, never from the answering peer. | `FederationTransferLawTests` |
| Public federation disclosure | Requires an explicit federated-authority admission row, and a public stream ends when its admission policy changes. Invalidation itself remains observable. | `FederationTransferLawTests.PublicObservationRequiresExplicitFederationDisclosure` and `PublicReplicaObservationEndsWhenItsAdmissionTierChanges` |
| Transfer arithmetic | Wide deadline arithmetic and an epoch that must advance refuse before admission changes. | `AdmissionArrivalLawTests` |
| Verification profile limits | Both public verifier entry points apply the selected profile's payload ceiling. | `ConformanceProfileTests.VerifierEntryPoint_EnforcesTheSelectedProfilesPayloadCeiling` |
| Binding renewal by another account | Renewal matches the authenticated subject, algorithm, fingerprint and exact public key. | `SubjectBindingRenewalTests` |
| Unbounded key-material and counterpart reads | PEM, binding and [counterpart](../../src/Puck.World.Azure/WorldApiCounterpartResolver.cs) reads are bounded, skip error bodies and keep the operation deadline. | `StoredKeyMaterialTests`, [counterpart transport cases](../../tests/Puck.World.Azure.Tests/CounterpartAttestationLawTests.Transport.cs) |
| Release paths, names and metadata | Portable relative paths, single-component versions and channels, case aliases, devices, leading spaces, null members and the reserved install-record name are refused before filesystem use. | `ReleaseManifestTests`, `AttestationReleaseVerifierTests` |
| Release channel, subject and replay marks | The configured channel must match the manifest, the signing subject must equal the manifest app, and each signer keeps its own mark, written only under the `InstallTransaction` lease. | `UpdateServiceTests`, `AttestationReleaseVerifierTests.Verify_Refuses_ClaimSubjectMismatchingManifestApp`, `ReleaseSequenceStoreTests` |
| Release byte limits | Manifest intake is capped, payloads stream under their signed length, and staging checks size and SHA-256. | `HttpReleaseSourceTests` |
| Downgrade and case-alias activation | Apply compares against the current pointer, and a case alias of an active directory is refused by both the service and the applier. | `FileUpdateApplierTests`, `Apply_RefusesCaseInsensitiveVersionCollisionWithActiveInstall` |
| Interrupted updates | A persisted install intent and exact-manifest replay reservation follow rollout and staging; recovery revalidates trust, rebuilds the inactive version from the declared file set, and checks the current pointer's minimum supported version. | `UpdateInstallTransactionTests` (including [real process termination](../../tests/Puck.Launcher.Tests/Release/UpdateInstallTransactionTests.Process.cs)), `UpdateRecoveryHardeningTests` |
| Hidden inputs to public transforms | Resolved dependencies cover whole read rows, runtime cell visibility, containing zones, rule locals and decision-local reads, and a parenthesized vector operand names its underlying row as the read subject; this is conservative admission, not precise taint tracking. | [Compiler and evaluator cases](../../tests/Puck.State.Rules.Tests/TransformDisclosureLawTests.cs), [server cases](../../tests/Puck.World.Server.Tests/TransformDisclosureLawTests.cs), `DecisionDisclosureTests`, `PushRayDisclosureChecksThePoolsOwnBackingRows`, `ParenthesizedVectorCellOperandListsUnderlyingRowAsReadSubject` |
| Addon identity and resources | Pins and cache keys use full SHA-256; bounded source reads and declaration checks precede native compilation; the store limits instances, memories and tables. | [Asset cases](../../tests/Puck.Assets.Tests/BoundedAssetLoadingTests.cs), [guest cases](../../tests/Puck.World.Server.Tests/AddonGuestLawTests.cs) |
| Binding-overlay admission | A host-stamped addon with only a binding-overlay grant cannot bind an unbindable command such as `world.grant`. It proves metadata admission, not every command's classification. | [`AuthoredBindingAuthorityLawTests`](../../tests/Puck.World.Presentation.Tests/AuthoredBindingAuthorityLawTests.cs) |

Two release findings remain open ([security packet](../plans/open-items.md#security-review)): fresh signed authorization can retry a rejected payload, and rollback does not apply retained revocation policy. They require shared persisted install-selection state across the updater, stub and retention pass; the repairs above do not close them.

### Policy choices to review

- Install recovery treats a protected local intent as already-authorized work: it checks trust at the original verification instant, so expiry alone does not cancel it. The signed manifest is pinned, a network response cannot replace a pending intent, and a newer replay mark stops an older intent. The stub shares the updater's writer lease and cancels a matching rejected-version intent before rolling back.
- The SAS trigger uses the caller's on-behalf-of storage credential, and initial key issuance binds the caller's subject. Whether storage honours only the caller's authority, and any proof-of-possession requirement, needs deployment evidence. The Entra path is a bearer token with a pinned server transport key.
- MCP review found no further authorization bypass. An equal or absent token `iat` during claims-challenge recovery is a policy question, since same-second tokens can be legitimate and downstream services still authorize their effects.

## Guest and control-plane limits

The WASM path refuses imports, freezes declared channels, validates whole output batches, stamps the addon principal in the host and checks live grants before effects; no host-authority escape was established there (`AddonGuestLawTests`, `AddonPrepareGateLawTests`), and Wasmtime's native implementation was not audited. The [scripting reference](../reference/scripting.md) owns the per-guest limits. Document admission caps addon count, per-tick fuel, capability requests and memory watches (`WorldAddonLimits`); native loading and compilation share a few process-wide slots and refuse with a retryable error when full; transfer escrow caps lease duration, retained transactions and mobility admissions (`WorldTransferLimits`).

Open questions:

- WAT conversion and `Module.FromBytes` run native code with no proven CPU deadline or workspace bound; execution fuel covers the guest, not its compiler.
- Per-store limits and the module cache's entry count do not make an aggregate retained-byte budget across worlds, guests and modules.
- A full SHA-256 pin identifies approved bytes, not who may approve an addon; no ordinary remote-player upload-to-mount route was found.
- Hostile document and package parsing outside the named paths was not exhaustively reviewed.

## Running local checks

Use PowerShell at the repository root. Install the SDK pinned in [global.json](../../global.json); restore needs the feeds in [nuget.config](../../nuget.config). Build each test project before running it; a build failure means there is no result to interpret. These selections need no cloud account or GPU, and the tests supply their own temporary state and loopback peers. Start with attestation and release:

```powershell
dotnet build tests/Puck.Attestation.Tests -c Release -nodeReuse:false
dotnet tests/Puck.Attestation.Tests/bin/Release/net11.0/Puck.Attestation.Tests.dll --progress off

dotnet build tests/Puck.Launcher.Tests -c Release -nodeReuse:false
dotnet tests/Puck.Launcher.Tests/bin/Release/net11.0/Puck.Launcher.Tests.dll --filter-namespace Puck.Launcher.Tests.Release --progress off
```

For federation, admission, key renewal, local control and addons:

```powershell
dotnet build tests/Puck.Networking.Tests -c Release -nodeReuse:false
dotnet tests/Puck.Networking.Tests/bin/Release/net11.0/Puck.Networking.Tests.dll --progress off

dotnet build tests/Puck.Azure.Tests -c Release -nodeReuse:false
dotnet tests/Puck.Azure.Tests/bin/Release/net11.0/Puck.Azure.Tests.dll --progress off

dotnet build tests/Puck.Mcp.Tests -c Release -nodeReuse:false
dotnet tests/Puck.Mcp.Tests/bin/Release/net11.0/Puck.Mcp.Tests.dll --filter-not-trait Category=Gpu --progress off

dotnet build tests/Puck.World.Presentation.Tests -c Release -nodeReuse:false
dotnet tests/Puck.World.Presentation.Tests/bin/Release/net11.0/Puck.World.Presentation.Tests.dll --filter-class '*FederationTransferLawTests' --filter-class '*FederationOnwardRouteLawTests' --filter-class '*SessionObservationLawTests' --filter-class '*AuthoredBindingAuthorityLawTests' --filter-not-trait Category=Gpu --progress off

dotnet build tests/Puck.State.Rules.Tests -c Release -nodeReuse:false
dotnet tests/Puck.State.Rules.Tests/bin/Release/net11.0/Puck.State.Rules.Tests.dll --filter-class '*TransformDisclosureLawTests' --progress off

dotnet build tests/Puck.World.Server.Tests -c Release -nodeReuse:false
dotnet tests/Puck.World.Server.Tests/bin/Release/net11.0/Puck.World.Server.Tests.dll --filter-class '*Admission*' --filter-class '*Grant*' --filter-class '*Disclosure*' --filter-class '*Transfer*' --filter-class '*Recovery*' --filter-class '*SessionPrincipalLawTests' --filter-class '*AddonGuestLawTests' --filter-class '*AddonPrepareGateLawTests' --filter-not-trait Category=Gpu --progress off

dotnet build tests/Puck.World.Azure.Tests -c Release -nodeReuse:false
dotnet tests/Puck.World.Azure.Tests/bin/Release/net11.0/Puck.World.Azure.Tests.dll --filter-not-trait Category=Gpu --progress off
```

Expect the selected cases to pass. Some cases skip by design: child-process helpers run only under their parent cases, two Networking cases need Unix, and on Linux the Windows ACL case skips. The attestation, networking and release selections also run on Linux with the pinned runtime on `PATH`, which covers those fixtures, not every distribution, filesystem or deployment.

## A useful finding

Please include the entry point, what the attacker controls, any permissions or keys they need, a small reproducer, and the expected versus observed outcome. For an interrupted operation, name the last durable write and the first incorrect action after restart. A source-level concern with explicit assumptions is useful too; say what still needs reproduction. That lets us repair the issue and keep a regression that proves the boundary.
