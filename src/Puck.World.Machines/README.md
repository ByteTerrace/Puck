# Puck.World.Machines

This project hosts deterministic machine extensions for World. It owns boot,
stepping, links, content pins, and symbol resolution through the contracts in
`Puck.Abstractions.Machines`. It references no Gaming Brick core or forge project.

`WorldMachineCatalog.From` builds a host's immutable catalog from the
`IMachineEngine` and `IMachineContentProvider` contributions of its composed
[extensions](../../docs/reference/extensions.md). Composition already refuses a
duplicate engine or provider identifier by name; the catalog also refuses a
provider without an engine. A catalog contains factory and content-provider
registrations, not running machines, and can be shared by that host's replay and
instance factories. Composing another catalog cannot change an existing host.

`WorldMachineHost` implements `IWorldMachineHost`. Its `ValidationCatalog` is the
same catalog used to construct machines. World admission supplies that catalog to
`WorldDefinitionValidator`; structural decoding without one collects deferred
machine checks. Semantic author tools report those missing checks. There is no
machine registration fallback or machine vocabulary module initializer.

Machine preparation accepts the current operation's `WorldDefinitionAdmission`
from the server, so it need not validate the whole unchanged world again. The
receipt must name this exact candidate and catalog; prepared assets and runtime
outputs still pass the machine host's own checks. See the
[admission ownership contract](../Puck.World.Schema/README.md#the-rules-documentthe-per-body-action-primitive-one-level-up).

Every engine publishes a `MachineEngineDescriptor` for its versioned configuration,
ports, operations, and hardware spaces. Structured construction takes a
`MachineCreationRequest` containing host-prepared assets. Field metadata distinguishes
ordinary values, document references, content paths, and auxiliary asset paths;
the same field walker reaches nested objects and array elements. Missing prepared
assets, unknown fields, and invalid schema tags refuse before construction.

A named machine's lease is a closed pair, `MachineLease.Running` or
`MachineLease.Refused`. Resource or provider failures while creating a runtime
(`CreateRunning`) produce a refused lease, reported as
`MachineRuntimeStatus.Refused`, in the same inventory. Other instances still
prepare and the World boots. `CommitInstances` logs each new refusal once; the
lease's fault is shared by `machine.state`, `screen.state`, `world.status` and the
screen's ordinary text decal. Document admission (a screen route the provider's
declared ports cannot take, a memory binding the runtime cannot serve) and
live-link ownership conflicts still refuse the transaction. A refused lease
schedules no work, is never kept across a rebuild (so a fixed cause recovers on
the next `world.reload`), and is checkpointed as a `Refused` row with no runtime
image.

A checkpoint restore applies completely or changes nothing. `CheckpointRestore`
is the only plan `RestoreCheckpoint` applies, and only its `Validate` builds one:
every row's name, engine and kind against the live lease, every running row's
image through the runtime's `TryValidateCheckpoint`, and every slot and link are
checked before anything moves. A runtime holding no content (its declaration's
content file was absent, or its configuration names none) has no image to
capture and never advances, and is checkpointed as an `Empty` row with no
runtime image. A `Refused` or `Empty` row may land on a refused lease or on a
running lease that has neither stepped nor queued a step: the machine keeps what
it booted with, its power-on image when its content is now present, so a hosted
world checkpointed while its content was missing recovers once the content is
present. A running row never lands on a refused or empty lease, so its image is
never discarded; that restore is refused by name.

`IMachineRuntime` requires execution status, exact-tick advancement, and disposal.
Video, audio, normalized input ports, and removable content are optional capabilities.
Outputs have provider-owned names and stable identities for the runtime's lifetime.
World resolves video through `IMachineVideoOutputs`; a runtime without it can still
advance headlessly. The brick adapters keep their synchronous hardware entry points
and capture input when each queued tick segment is submitted. The host's
`AudioSampleRate` is the rate every machine it creates synthesizes audio at; the
World's composition sets it only where an audio device exists, so the machines of a
headless or offscreen host synthesize none. Audio is not machine state, so the rate
changes no machine's state.

The neutral hardware contract carries unsigned addresses and explicit availability.
`Inspect`, `Patch`, and `Bus` have separate semantics. Both brick adapters implement
coherent worker-boundary reads and validated writes; AGB bus operations use native
access widths and wait states, while SM83 bus operations occur at the current clock
boundary. A patch cannot silently become a hardware-register write.

Named machine memory bindings resolve unsigned raw addresses or prepared content
symbols before admission. Scalar formats cover signed and unsigned 8-, 16-, 32-,
and 64-bit values where the provider supports those widths. Conversion defaults
to checked; truncation is explicit. Bindings run after rules and before machine
advance, in authored order. Reads preserve the last accepted world value on an
unavailable observation. Writes declare on-change or explicit every-tick behavior,
including hardware-visible bus writes. Overlapping writes refuse. Cache identity
includes the instance generation and complete binding declaration.

Content providers own format recognition, validation, compilation, and exported
symbols. The host reads and pins input bytes, asks the selected provider to prepare
recognized source with its resolved path for import resolution, and mounts the
resulting image. `PreparedMachineAsset` retains
the exact host-read source bytes separately from that executable image;
`PreparedMachineContent` carries the image, canonical source identity, addresses,
and any provider-verified format marker independently of cartridge schemas. Provider
validation failures retain the provider's diagnostic.

Named `machines` declarations construct independently of screens and content slots.
Their running flag pauses advancement without discarding hardware state. Named
instances prepare replacement resources before commit; failed and abandoned plans
dispose their staged resources and retain the live device. A replacement receives
a new generation, and a stale plan cannot overwrite a subsequent commit. Runtime
ports must agree with the provider descriptor. `machine.state` reports this state;
`world.row.set machines` and `world.row.remove machines` use ordinary document
mutation and undo authority.

Screens and speakers reference an instance and a provider output name. Removing a
consumer does not remove or restart its machine. An engaged display's input
reaches the input port its seat holds among the ports its route names
(`route.ports`, one seat a port, given at engage by `WorldEngagement.Compose` and
carried on each pad as `ScreenPadSnapshot.Port`); a route that names none reaches
the machine's sole port, so an engageable display of a machine with several ports
(the Humble Gaming Deck's `controls` and `controls-2`) is refused by name until
its route names them. A port no engaged seat holds has neutral input, and a
passive display routes none. A screen owns no machine:
every machine is a declared row, and content mounts only into one.
Named screen inspection, output selection, symbol lookup, and memory access
resolve directly against the named runtime instance. An aliased screen or speaker
source rewrites its producer name under import aliasing, and provider asset paths
resolve relative to the document that declares them. Screen-index cable commands
resolve named members and step a linked device once. A linked device must be
unlinked before an operation, replacement, pause, or removal; link membership is
checked at both preparation and commit, so an unsafe replacement is refused at
either stage.

`machine.operation <instance> <generation> <operationId> <json>` submits a typed
provider operation through the ordered authority domain. It requires Control over
`machine:<instance>` and returns Applied, Unsupported, Refused, or Faulted. The
submitted JSON retains its original string quoting through descriptor validation
and includes the provider operation's schema identifier. Preparation and complete
world validation precede runtime commit; a successful configuration change becomes
the canonical machine declaration. `screen.insert` and `forge.play` resolve their
named producer and use this same operation path. `screen.eject` detaches the display.

A declaration's optional `contentFolders` lists the folders, each beside the
declaring document, that hold what the machine can swap to; a listed folder
need not exist on every machine. `machine.content <instance>` lists every file
directly in them, folder by folder, as mountable or refused with the reason:
mountable when the engine's content provider prepares it or the engine judges
the raw image runnable by its header (`IMachineImageRecognizer`), and every
file for a raw-content engine with neither. It names each folder present or
absent and marks the one mounted, or `no cartridge`. `machine.swap <instance>
<name>` mounts one by file name, `<folder>/<file>`, or the part before its first
`.`, through the same `content.insert` operation, and refuses an unknown,
ambiguous or unmountable name by name. Nothing outside the folders is listed or
mounted (`WorldMachineContentFolder`): every operation the host prepares, whatever
verb or wire submission asked for it, may name only content its declaration
already names or a file directly in one of its folders (`TryAdmit`: the path
resolves beside the document with its `..` segments collapsed, its directory is
the folder or the folder's own link target, and a file that is a link leads into
that folder), and anything else is refused by name. A machine with no folders
keeps the content it was authored with. A screen showing no declared machine
mounts nothing: the server refuses `screen.insert` and `forge.play` onto it by
name. A declaration whose content file
is absent boots its machine with no cartridge rather than refusing the world, and
the world checkpoints it as an `Empty` row; an operation naming absent content is
refused.

A folder may name a default in its own `folder.json`
(`WorldMachineContentFolder.SettingsFile`, schema `puck.content-folder.v1`),
which `machine.default <instance> <name>|none` writes and the listing never
shows as content. A declaration setting `preferFolderDefault` boots the first
folder's default, in authored order, when the folder holds it and the engine
mounts it, and its authored content otherwise; each preparation (boot, reload,
a machine-affecting mutation) decides it afresh, refusing a bad default on
stderr by folder rather than by file name. The host runs the default while the
document, `CaptureInstances` and an operation plan's `Current` and `Candidate`
keep the authored configuration, so a default's name never reaches a saved
document or a replay tape.

The host checks its selected content-admission policy against the exact source and
executable bytes during preparation. The local default permits content and assets;
a restricted host supplies its own immutable policy at construction.

Provider operations are currently refused while recording. Reaching their runtime
commit barrier also closes boot-only replay/checkpoint capture, since existing
formats cannot reconstruct prior hardware execution. Full machine receipts,
snapshots, authored screen names and explicit control/link routes are still
tracked in
[the machines and cartridges programme](../../docs/plans/machines-and-cartridges.md).

## Documentation

📚 [Worlds and federation](../../docs/architecture/worlds.md) · 🛠️ [Contributing to Puck](../../docs/development/contributing.md)
