# What a world folder may do

A world is data someone else may have written. Opening one, from a download or
a peer, lets it do nothing on the machine that the person did not allow. One
type decides: `WorldFolderTrust` in `Puck.Abstractions`. The World, the silo and
the CLI ask it, and nothing a world folder holds changes its answers. They come
from where the running engine sits, from launch options and host configuration,
and from the checkouts the person enrolled. A refusal says what is missing and
how to allow it.

| A folder would | It happens when | Otherwise |
|---|---|---|
| Reuse assembly validation | The running engine registered its installed version, the world lies in that version's own `worlds/` folder, and the compiled product and every document it read match the installer's pins. | The loader composes, parses and validates the document in full. A byte-identical copy anywhere else, a download included, takes this path. |
| Load native [extensions](extensions.md) | They are installed beside the engine, in the checkout it was built in, or in a folder named with `--extensions-dir`. The CLI adds the enrolled checkout it is run in. | They are not looked for. The current directory is never searched for its own sake. |
| Have its Rust guests built | Its `wasm/` is at the top of an [enrolled checkout](#enrolled-checkouts). | A module file that is there is the module. Without one, a cached product of exactly those sources is used, or the load is refused. No build script runs. |
| Listen for network connections | The person passed `--listen <ip:port>`, or the silo document's row names `listen`. | The world runs without it. Standard error, `world.status` and `world.peers` give the endpoint it asked for and what to write to allow it. |
| Use physical cameras | The person passed `--allow-camera`. | No physical camera is enumerated or opened. |
| Capture windows or monitors | The person passed `--allow-desktop-capture`. | No desktop image is acquired. |
| Be written to by a save | The file is in the person's own folder or a checkout. | A file of an installed release is refused before anything is written, an import included, with the place the person's own copy would go. |

A document's `host.listen` is therefore a request. `world.save`,
`world.save.state`, the `save` rule effect, `world.flag` and `world.slice.save`
all take the same door, and a path is judged by where it lands once its links
are followed.

## Installed world admission

An installed player checks the product beside the document through the
version directory it runs from. The installer's SHA-256 pins cover the
entire product and the source files. The product binds its ordered import
graph to the composed source hash, the drawn definition, the producer
build, the machine catalog and the instance. A source appearing beside a
document also invalidates the proof. The pins name content, not place:
only reads confined to the version directory, which refuse links, tie them
to the install. Neither a per-user cache nor a checkout enrolment confers
this permission.

Only portable checks recorded in the product can be reused. An override
invalidates the checks whose declared inputs it changes. The running host
still supplies the machine and vocabulary checks, neighbour proofs and
rule compilation. A peer delivery never uses a file's validation evidence.

## Enrolled checkouts

A checkout is a directory holding `Puck.slnx`. It is enrolled when either holds:

- It shares its git repository with the checkout the running engine was built
  in, whose code the person already runs. This needs no step and no prompt, and
  covers every worktree, ones made later included.
- The person enrolled its repository with
  [`puck setup`](cli.md#puck-setuppreparing-a-checkout). Every engine that user
  runs then trusts it, an installed one included. `puck setup --withdraw` takes
  it back.

Only what git records inside the repository makes a folder a worktree of it
(`.git/worktrees/<name>/gitdir` names the folder back). A folder whose `.git`
file merely points at someone's repository stays a stranger, and so does a
folder unpacked inside an enrolled checkout. The check reads files and never
starts git, which would read the folder's own configuration.

Enrolments are one file each in `checkouts` under the per-user Puck directory,
and the record of a repository that is gone is dropped at the next enrolment.
A World the CLI builds runs from the per-user build store rather than its
checkout, so the CLI records the checkout it came from, and names the checkout's
`extensions/` to it. It records only a checkout it already trusts.

## What else a folder cannot do

- **Supply host configuration.** The World, silo, silo health service and remote
  MCP server read `appsettings.json` and its environment variants beside the
  running program. A file in the launch folder cannot add a Kestrel endpoint.

- **Supply programs.** A child process named without a path (`git`, `dotnet`) is
  found beside this program or on `PATH`, never in the current directory, which
  Windows and .NET would search first.
- **Supply compiled products.** Prewarmed shaders, firmware and guests are read
  from `derived/` beside the engine alone.
- **Choose where captures go.** `captures.directory` stays inside the world's own
  folder. `--capture-dir` names any.
- **Write outside staging.** Test and federation runs mirror the documents
  they reach below their staging directory, even when a reference names a
  sibling of the source directory.
- **Reach another computer by a path.** On Windows a document, an import or a
  shader include that names a network path is refused, because opening one signs
  in there as the person. A world opened from a share may name files on that
  share.

## What this does not cover

- A folder that is a whole Puck checkout. `puck` run inside one builds and runs
  that checkout's own CLI, as `dotnet build` there would.
- A document can read other local files by their full paths.
- A world with a signing identity dials the authorities its documents name.

## An account in use

One engine at a time writes an account. A second opens it read-only and keeps
none of what happens to its characters. `WorldHostNotices` holds that statement,
and it leads the window's title for as long as the window is open. A read-only
session starts windowed even if the world asks for fullscreen, so the title
is visible before the person chooses fullscreen. The warning is also in a toast
once the world is on screen where the world's theme draws toasts (the gallery's
does not), in the console, in `world.status`, and in the Operator's
`puck_worlds` and `puck_world_start` answers as `notice`.
